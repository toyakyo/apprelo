using System.Diagnostics;

namespace AppRelo.Core;

/// <param name="Switching">True for the stage after which the move can no longer be cancelled.</param>
internal sealed record ProgressInfo(string Stage, long Done, long Total, int FilesDone, int FilesTotal, bool Switching = false);

/// <summary>Collects byte counts from worker threads and reports to the UI at most ten times a second.</summary>
internal sealed class ProgressMeter(IProgress<ProgressInfo> sink, string stage, long total, int filesTotal)
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private long done;
    private int filesDone;
    private long lastReport = -1000;

    public void AddBytes(long bytes) { Interlocked.Add(ref done, bytes); Maybe(); }
    public void SetFiles(int files) { filesDone = files; Maybe(); }
    public void Flush() => sink.Report(new ProgressInfo(stage, Math.Min(done, total), total, filesDone, filesTotal));

    private void Maybe()
    {
        long now = clock.ElapsedMilliseconds;
        if (now - Interlocked.Read(ref lastReport) < 100) return;
        Interlocked.Exchange(ref lastReport, now);
        Flush();
    }
}

/// <param name="BeforeSwitch">Called on the worker thread right before the point of no return (the UI disables Cancel).</param>
/// <param name="ConfirmAclProblems">
/// Called on the worker thread when some permissions could not be copied. Return true to keep going anyway; when it is
/// null or returns false the move is cancelled, because the copy would not have the original's access rights.
/// </param>
internal sealed record MigrationRequest(string Source, string Target, LinkKind Link, bool VerifyContent, Action? BeforeSwitch,
    Func<CopyReport, bool>? ConfirmAclProblems = null, string AppName = "");

/// <summary>Raised when permissions could not be copied and the user did not accept the difference.</summary>
internal sealed class AclCopyException(CopyReport report, string? action = null)
    : IOException(Loc.F("有 {0:N0} 個項目的權限無法複製，副本的存取權限會和原本不同，已取消{1}。", report.AclFailures, action ?? Loc.T("搬移作業")))
{
    public CopyReport Report { get; } = report;
}

internal sealed class MigrationService(Journal journal, Action<string> log)
{
    /// <summary>
    /// Copies, verifies, renames the source to a backup and links the original path to the copy.
    /// The copy can be cancelled until the switch starts; any failure before the switch removes the partial copy
    /// (only a folder this run created) and leaves the source untouched.
    /// </summary>
    public OperationRecord Run(MigrationRequest request, IProgress<ProgressInfo> progress, CancellationToken token)
    {
        string source = request.Source;
        string target = request.Target;
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException(Loc.F("新目錄「{0}」已經存在（可能在確認期間被建立），為了不動到既有資料，已停止。", target));

        progress.Report(new ProgressInfo(Loc.T("重新掃描來源"), 0, 0, 0, 0));
        var manifest = TreeScanner.Scan(source, token);
        var record = new OperationRecord
        {
            AppName = request.AppName,
            Source = source,
            Target = target,
            Backup = source + ".apprelo-backup-" + DateTime.Now.ToString("yyyyMMddHHmmss"),
            Link = request.Link,
            Status = OperationStatus.InProgress,
            Phase = "Copying",
            TotalBytes = manifest.TotalBytes,
            FileCount = manifest.FileCount,
        };
        journal.Add(record);
        log(Loc.F("開始搬移：{0} → {1}", source, target));

        bool createdTarget = false;
        try
        {
            // Fails if anything appeared at the target since the check above, so a folder created by someone
            // else is never mistaken for ours. Its identity is recorded so later cleanup can prove ownership.
            Native.CreateDirectoryExclusive(target);
            createdTarget = true;
            string? targetId = Native.GetDirectoryId(target);
            string linkPath = Native.GetVolumeTargetPath(target) ?? "";
            journal.Update(record, r => { r.TargetId = targetId; r.TargetLinkPath = linkPath; });
            var copyMeter = new ProgressMeter(progress, Loc.T("複製中"), manifest.TotalBytes, manifest.FileCount);
            var copyReport = TreeCopier.Copy(manifest, target, copyMeter.AddBytes, copyMeter.SetFiles, log, token);
            copyMeter.Flush();
            if (copyReport.AclFailures > 0)
            {
                foreach (string sample in copyReport.AclSamples) log(Loc.T("權限未能複製：") + sample);
                if (request.ConfirmAclProblems?.Invoke(copyReport) != true) throw new AclCopyException(copyReport);
                log(Loc.F("使用者接受 {0:N0} 個項目的權限差異，繼續搬移。", copyReport.AclFailures));
            }

            journal.Update(record, r => r.Phase = "Verifying");
            progress.Report(new ProgressInfo(Loc.T("比對檔案清單"), 0, 0, 0, 0));
            // Rescan the source too, so files written while the copy ran (for example by an app that was
            // closing) are caught instead of being left behind in the backup.
            var sourceNow = TreeScanner.Scan(source, token);
            var problems = TreeVerifier.CompareStructure(sourceNow, TreeScanner.Scan(target, token));
            if (problems.Count == 0 && request.VerifyContent)
            {
                var hashMeter = new ProgressMeter(progress, Loc.T("比對檔案內容（SHA-256）"), sourceNow.TotalBytes, sourceNow.FileCount);
                problems = TreeVerifier.CompareContent(sourceNow, target, hashMeter.AddBytes, token);
            }
            if (problems.Count > 0)
            {
                foreach (var p in problems.Take(10)) log(Loc.T("驗證不一致：") + p);
                throw new IOException(Loc.F("副本與來源有 {0} 處不一致（若程式在複製期間仍在寫入檔案，請關閉後重試），已取消搬移。", problems.Count));
            }
            log(Loc.F("驗證通過：{0:N0} 個檔案、{1:N0} 個資料夾、{2:N0} 個連結。", sourceNow.FileCount, sourceNow.DirectoryCount, sourceNow.LinkCount));

            request.BeforeSwitch?.Invoke();
            token.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            bool cancelled = ex is OperationCanceledException;
            log(cancelled ? Loc.T("已取消，正在清除未完成的副本…") : Loc.F("失敗：{0}。正在清除未完成的副本…", ex.Message));
            string cleanup = createdTarget ? TryDeleteCopy(record) : "";
            journal.Update(record, r =>
            {
                r.Status = cancelled ? OperationStatus.Cancelled : OperationStatus.Failed;
                r.LastError = (cancelled ? Loc.T("使用者取消") : ex.Message) + cleanup;
                r.TargetDeleted = createdTarget && cleanup.Length == 0;
            });
            if (cancelled) throw;
            throw new IOException(ex.Message + cleanup, ex);
        }

        // From here on the switch must run to completion; cancellation is no longer honoured.
        journal.Update(record, r => r.Phase = "Swapping");
        progress.Report(new ProgressInfo(Loc.T("切換連結"), 0, 0, 0, 0, Switching: true));
        try
        {
            Directory.Move(source, record.Backup);
        }
        catch (Exception ex)
        {
            string cleanup = TryDeleteCopy(record);
            string message = Loc.F("無法把原目錄改名為備份，通常是還有程式在使用它：{0}", ex.Message);
            journal.Update(record, r => { r.Status = OperationStatus.Failed; r.LastError = message + cleanup; r.TargetDeleted = cleanup.Length == 0; });
            throw new IOException(message + cleanup, ex);
        }

        try
        {
            // Point the link at the volume (\\?\Volume{guid}\...) instead of a drive letter, so it survives letter changes.
            string linkTarget = record.TargetLinkPath.Length > 0 ? record.TargetLinkPath : target;
            if (request.Link == LinkKind.Junction) Native.CreateJunction(source, linkTarget, target);
            else Directory.CreateSymbolicLink(source, linkTarget);
            string? actual = LinkPaths.ReadDirectoryLink(source);
            if (actual is null || !LinkPaths.SameLink(actual, target)) throw new IOException(Loc.T("建立的連結沒有指向新目錄。"));
        }
        catch (Exception ex)
        {
            string message = Loc.F("建立連結失敗：{0}", ex.Message);
            try
            {
                if (Directory.Exists(source) && (new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0)
                    Directory.Delete(source, false);
                Directory.Move(record.Backup, source);
                message += Loc.T("。原目錄已復原") + TryDeleteCopy(record);
                journal.Update(record, r => { r.Status = OperationStatus.Failed; r.LastError = message; });
            }
            catch (Exception restore)
            {
                // Leave the record actionable: 處理中斷 knows how to put the backup back.
                message += Loc.F("。自動復原失敗（{0}），原資料在「{1}」。請到「紀錄與還原」按「處理中斷」。", restore.Message, record.Backup);
                journal.Update(record, r => { r.Status = OperationStatus.Interrupted; r.LastError = message; });
            }
            throw new IOException(message, ex);
        }

        journal.Update(record, r => { r.Status = OperationStatus.Completed; r.Phase = "Done"; r.LastError = null; });
        log(Loc.F("完成。原路徑已連到新目錄；原始資料備份保留在「{0}」，確認程式正常後可到「紀錄與還原」刪除備份。", record.Backup));
        return record;
    }

    /// <summary>
    /// Removes a partial copy, but only if the folder at the target is still the one this run created.
    /// Returns an empty string on success, or a note for the user.
    /// </summary>
    private string TryDeleteCopy(OperationRecord record)
    {
        string target = record.Target;
        if (!Directory.Exists(target) && !File.Exists(target)) return "";
        if (!Native.IsSameDirectory(target, record.TargetId))
        {
            log(Loc.F("「{0}」無法確認是這次建立的資料夾，為了安全沒有刪除。", target));
            return Loc.F("（「{0}」無法確認是這次建立的資料夾，沒有自動刪除，請手動確認）", target);
        }
        try { SafeDelete.Tree(target); return ""; }
        catch (Exception ex)
        {
            log(Loc.F("未能刪除不完整的副本：{0}", ex.Message));
            return Loc.F("（不完整的副本「{0}」未能自動刪除，請手動確認後刪除）", target);
        }
    }
}
