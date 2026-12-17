using System.Diagnostics;

namespace AppRelo.Core;

internal sealed record ProgressInfo(string Stage, long Done, long Total, int FilesDone, int FilesTotal);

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
internal sealed record MigrationRequest(string Source, string Target, LinkKind Link, bool VerifyContent, Action? BeforeSwitch);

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
            throw new IOException($"新目錄「{target}」已經存在（可能在確認期間被建立），為了不動到既有資料，已停止。");

        progress.Report(new ProgressInfo("重新掃描來源", 0, 0, 0, 0));
        var manifest = TreeScanner.Scan(source, token);
        var record = new OperationRecord
        {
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
        log($"開始搬移：{source} → {target}");

        bool createdTarget = false;
        try
        {
            // Fails if anything appeared at the target since the check above, so a folder created by someone
            // else is never mistaken for ours. Its identity is recorded so later cleanup can prove ownership.
            Native.CreateDirectoryExclusive(target);
            createdTarget = true;
            string? targetId = Native.GetDirectoryId(target);
            journal.Update(record, r => r.TargetId = targetId);
            var copyMeter = new ProgressMeter(progress, "複製中", manifest.TotalBytes, manifest.FileCount);
            TreeCopier.Copy(manifest, target, copyMeter.AddBytes, copyMeter.SetFiles, log, token);
            copyMeter.Flush();

            journal.Update(record, r => r.Phase = "Verifying");
            progress.Report(new ProgressInfo("比對檔案清單", 0, 0, 0, 0));
            // Rescan the source too, so files written while the copy ran (for example by an app that was
            // closing) are caught instead of being left behind in the backup.
            var sourceNow = TreeScanner.Scan(source, token);
            var problems = TreeVerifier.CompareStructure(sourceNow, TreeScanner.Scan(target, token));
            if (problems.Count == 0 && request.VerifyContent)
            {
                var hashMeter = new ProgressMeter(progress, "比對檔案內容（SHA-256）", sourceNow.TotalBytes, sourceNow.FileCount);
                problems = TreeVerifier.CompareContent(sourceNow, target, hashMeter.AddBytes, token);
            }
            if (problems.Count > 0)
            {
                foreach (var p in problems.Take(10)) log("驗證不一致：" + p);
                throw new IOException($"副本與來源有 {problems.Count} 處不一致（若程式在複製期間仍在寫入檔案，請關閉後重試），已取消搬移。");
            }
            log($"驗證通過：{sourceNow.FileCount:N0} 個檔案、{sourceNow.DirectoryCount:N0} 個資料夾、{sourceNow.LinkCount:N0} 個連結。");

            request.BeforeSwitch?.Invoke();
            token.ThrowIfCancellationRequested();
        }
        catch (Exception ex)
        {
            bool cancelled = ex is OperationCanceledException;
            log(cancelled ? "已取消，正在清除未完成的副本…" : $"失敗：{ex.Message}。正在清除未完成的副本…");
            string cleanup = createdTarget ? TryDeleteCopy(record) : "";
            journal.Update(record, r =>
            {
                r.Status = cancelled ? OperationStatus.Cancelled : OperationStatus.Failed;
                r.LastError = (cancelled ? "使用者取消" : ex.Message) + cleanup;
                r.TargetDeleted = createdTarget && cleanup.Length == 0;
            });
            if (cancelled) throw;
            throw new IOException(ex.Message + cleanup, ex);
        }

        // From here on the switch must run to completion; cancellation is no longer honoured.
        journal.Update(record, r => r.Phase = "Swapping");
        progress.Report(new ProgressInfo("切換連結", 0, 0, 0, 0));
        try
        {
            Directory.Move(source, record.Backup);
        }
        catch (Exception ex)
        {
            string cleanup = TryDeleteCopy(record);
            string message = $"無法把原目錄改名為備份，通常是還有程式在使用它：{ex.Message}";
            journal.Update(record, r => { r.Status = OperationStatus.Failed; r.LastError = message + cleanup; r.TargetDeleted = cleanup.Length == 0; });
            throw new IOException(message + cleanup, ex);
        }

        try
        {
            if (request.Link == LinkKind.Junction) Native.CreateJunction(source, target);
            else Directory.CreateSymbolicLink(source, target);
            string? actual = LinkPaths.ReadDirectoryLink(source);
            if (actual is null || !LinkPaths.SamePath(actual, target)) throw new IOException("建立的連結沒有指向新目錄。");
        }
        catch (Exception ex)
        {
            string message = $"建立連結失敗：{ex.Message}";
            try
            {
                if (Directory.Exists(source) && (new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0)
                    Directory.Delete(source, false);
                Directory.Move(record.Backup, source);
                message += "。原目錄已復原" + TryDeleteCopy(record);
                journal.Update(record, r => { r.Status = OperationStatus.Failed; r.LastError = message; });
            }
            catch (Exception restore)
            {
                // Leave the record actionable: 處理中斷 knows how to put the backup back.
                message += $"。自動復原失敗（{restore.Message}），原資料在「{record.Backup}」。請到「紀錄與還原」按「處理中斷」。";
                journal.Update(record, r => { r.Status = OperationStatus.Interrupted; r.LastError = message; });
            }
            throw new IOException(message, ex);
        }

        journal.Update(record, r => { r.Status = OperationStatus.Completed; r.Phase = "Done"; r.LastError = null; });
        log($"完成。原路徑已連到新目錄；原始資料備份保留在「{record.Backup}」，確認程式正常後可到「紀錄與還原」刪除備份。");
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
            log($"「{target}」無法確認是這次建立的資料夾，為了安全沒有刪除。");
            return $"（「{target}」無法確認是這次建立的資料夾，沒有自動刪除，請手動確認）";
        }
        try { SafeDelete.Tree(target); return ""; }
        catch (Exception ex)
        {
            log($"未能刪除不完整的副本：{ex.Message}");
            return $"（不完整的副本「{target}」未能自動刪除，請手動確認後刪除）";
        }
    }
}
