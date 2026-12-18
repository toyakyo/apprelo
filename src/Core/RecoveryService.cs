namespace AppRelo.Core;

internal enum LinkHealth { Ok, SourceMissing, NotALink, WrongTarget, TargetMissing }

internal enum RollbackMode
{
    /// <summary>Rename the retained backup back to the original path. Fast; drops changes made after the move.</summary>
    FromBackup,
    /// <summary>Copy the current contents of the new location back. Slower; keeps changes made after the move.</summary>
    FromTarget,
}

internal sealed record RecoveryPlan(string Description, Action<Action<string>>? Execute);

internal sealed class RecoveryService(Journal journal, Action<string> log)
{
    public static LinkHealth Inspect(OperationRecord r)
    {
        var info = new DirectoryInfo(r.Source);
        if (!info.Exists) return LinkHealth.SourceMissing;
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return LinkHealth.NotALink;
        string? target = LinkPaths.ReadDirectoryLink(r.Source);
        if (target is null || !LinkPaths.SameLink(target, r.DiskTarget)) return LinkHealth.WrongTarget;
        return Directory.Exists(r.DiskTarget) ? LinkHealth.Ok : LinkHealth.TargetMissing;
    }

    private static readonly System.Text.RegularExpressions.Regex VolumeRootPattern = new(@"^\\\\\?\\Volume\{[0-9a-fA-F-]+\}\\", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The root of the volume a record's new folder is on: <c>\\?\Volume{guid}\</c> when the link names the volume, otherwise the drive root.</summary>
    internal static string TargetVolumeRoot(OperationRecord r)
    {
        var match = VolumeRootPattern.Match(r.TargetLinkPath);
        return match.Success ? match.Value : Path.GetPathRoot(r.Target) ?? "";
    }

    /// <summary>
    /// True when a finished move's new folder is on a volume that is not there right now (for example an unplugged USB disk), so
    /// the program that was moved cannot start. Only the volume is checked, not the folder, so a deleted folder is not reported as a missing drive.
    /// </summary>
    public static bool TargetDriveOffline(OperationRecord r)
    {
        if (r.Status != OperationStatus.Completed) return false;
        string root = TargetVolumeRoot(r);
        return root.Length > 0 && !Directory.Exists(root);
    }

    public static string Describe(LinkHealth state) => state switch
    {
        LinkHealth.Ok => Loc.T("連結正常：原路徑指向新目錄，新目錄存在。"),
        LinkHealth.SourceMissing => Loc.T("原路徑不存在（連結可能被刪除）。"),
        LinkHealth.NotALink => Loc.T("原路徑是一般資料夾，不是連結（可能已還原或被重新安裝）。"),
        LinkHealth.WrongTarget => Loc.T("原路徑的連結指向其他位置。"),
        LinkHealth.TargetMissing => Loc.T("連結存在，但新目錄已不存在。"),
        _ => state.ToString(),
    };

    /// <summary>True when the link still names the target by drive letter (made before 0.4.0) and can be rebuilt to use the volume instead.</summary>
    public static bool CanUpgradeLink(OperationRecord r)
    {
        if (r.Status != OperationStatus.Completed || Inspect(r) != LinkHealth.Ok) return false;
        string? current = LinkPaths.ReadDirectoryLink(r.Source);
        if (current is null || current.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase)) return false;
        return Native.GetVolumeTargetPath(r.DiskTarget) is not null;
    }

    /// <summary>
    /// Replaces a drive-letter link by one that points at the volume itself, so it keeps working if the drive letter changes.
    /// Only the link is touched; no data is copied or deleted. A crash in between is settled by <see cref="PlanInterrupted"/>.
    /// </summary>
    public void UpgradeLink(OperationRecord r)
    {
        if (!CanUpgradeLink(r)) throw new InvalidOperationException(Loc.T("這個連結不需要升級，或目前無法升級。"));
        string volumePath = Native.GetVolumeTargetPath(r.DiskTarget)!;
        string oldLinkPath = r.TargetLinkPath;
        journal.Update(r, x => { x.Status = OperationStatus.InProgress; x.Phase = "Relinking"; x.TargetLinkPath = volumePath; });
        try
        {
            Directory.Delete(r.Source, false); // removes only the link
            CreateLink(r, volumePath);
            string? actual = LinkPaths.ReadDirectoryLink(r.Source);
            if (actual is null || !LinkPaths.SameLink(actual, volumePath)) throw new IOException(Loc.T("新連結沒有指向新目錄。"));
        }
        catch (Exception ex)
        {
            string note = "";
            try
            {
                if (!Directory.Exists(r.Source)) CreateLink(r, r.Target);
            }
            catch (Exception again)
            {
                journal.Update(r, x => { x.Status = OperationStatus.Interrupted; x.LastError = Loc.F("升級連結失敗（{0}），也無法還原舊連結（{1}）。請按「處理中斷」。", ex.Message, again.Message); });
                throw new IOException(Loc.F("升級連結失敗（{0}），也無法還原舊連結。請按「處理中斷」。", ex.Message), ex);
            }
            journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.TargetLinkPath = oldLinkPath; x.LastError = Loc.T("上次升級連結失敗：") + ex.Message + note; });
            throw new IOException(Loc.F("升級連結失敗：{0}。原連結仍在使用。", ex.Message), ex);
        }
        journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.LastError = null; });
        log(Loc.F("連結已改為以磁碟區指向新目錄：{0}", r.Source));
    }

    private static void CreateLink(OperationRecord r, string linkTarget)
    {
        if (r.Link == LinkKind.Junction) Native.CreateJunction(r.Source, linkTarget, r.Target);
        else Directory.CreateSymbolicLink(r.Source, linkTarget);
    }

    public static bool BackupAvailable(OperationRecord r) => !r.BackupDeleted && r.Backup.Length > 0 && Directory.Exists(r.Backup);

    /// <summary>
    /// Restores the original folder for a completed move. Run on a worker thread.
    /// Every step is journaled first so a crash can be settled with <see cref="PlanInterrupted"/>.
    /// </summary>
    public void Rollback(OperationRecord r, RollbackMode mode, IProgress<ProgressInfo> progress, CancellationToken token,
        Func<CopyReport, bool>? confirmAclProblems = null)
    {
        if (r.Status != OperationStatus.Completed) throw new InvalidOperationException(Loc.T("只有「已搬移」的紀錄可以還原。"));
        var state = Inspect(r);
        if (state != LinkHealth.Ok) throw new InvalidOperationException(Loc.T("無法還原：") + Describe(state));
        if (mode == RollbackMode.FromBackup && !BackupAvailable(r)) throw new InvalidOperationException(Loc.T("備份已不存在，只能從新目錄複製回來。"));

        string restoreFrom = mode == RollbackMode.FromBackup
            ? r.Backup
            : r.Source + ".apprelo-restore-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        if (mode == RollbackMode.FromTarget && (Directory.Exists(restoreFrom) || File.Exists(restoreFrom)))
            throw new IOException(Loc.F("暫存路徑「{0}」已存在，請稍後再試。", restoreFrom));

        journal.Update(r, x =>
        {
            x.Status = OperationStatus.InProgress;
            x.Phase = mode == RollbackMode.FromTarget ? "RollbackCopying" : "RollbackSwitching";
            x.RestoreFrom = restoreFrom;
            x.RestoreFromId = null;
            x.LastError = null;
        });

        if (mode == RollbackMode.FromTarget)
        {
            log(Loc.F("從新目錄複製回原磁碟：{0} → {1}", r.Target, restoreFrom));
            bool created = false;
            try
            {
                Native.CreateDirectoryExclusive(restoreFrom);
                created = true;
                string? restoreId = Native.GetDirectoryId(restoreFrom);
                journal.Update(r, x => x.RestoreFromId = restoreId);
                var manifest = TreeScanner.Scan(r.DiskTarget, token);
                var meter = new ProgressMeter(progress, Loc.T("複製回原位置"), manifest.TotalBytes, manifest.FileCount);
                var copyReport = TreeCopier.Copy(manifest, restoreFrom, meter.AddBytes, meter.SetFiles, log, token);
                meter.Flush();
                if (copyReport.AclFailures > 0)
                {
                    foreach (string sample in copyReport.AclSamples) log(Loc.T("權限未能複製：") + sample);
                    if (confirmAclProblems?.Invoke(copyReport) != true) throw new AclCopyException(copyReport, Loc.T("還原作業"));
                    log(Loc.F("使用者接受 {0:N0} 個項目的權限差異，繼續還原。", copyReport.AclFailures));
                }
                progress.Report(new ProgressInfo(Loc.T("比對檔案清單"), 0, 0, 0, 0));
                var problems = TreeVerifier.CompareStructure(TreeScanner.Scan(r.DiskTarget, token), TreeScanner.Scan(restoreFrom, token));
                if (problems.Count > 0)
                {
                    foreach (var p in problems.Take(10)) log(Loc.T("驗證不一致：") + p);
                    throw new IOException(Loc.F("複製回來的資料有 {0} 處不一致（程式可能還在寫入新目錄）。", problems.Count));
                }
            }
            catch (Exception ex)
            {
                if (created) TryDeleteRestoreCopy(r, restoreFrom);
                journal.Update(r, x =>
                {
                    x.Status = OperationStatus.Completed;
                    x.Phase = "Done";
                    x.RestoreFrom = null; x.RestoreFromId = null;
                    x.LastError = ex is OperationCanceledException ? null : Loc.T("上次還原失敗：") + ex.Message;
                });
                throw;
            }
            journal.Update(r, x => x.Phase = "RollbackSwitching");
        }

        progress.Report(new ProgressInfo(Loc.T("切換回原目錄"), 0, 0, 0, 0, Switching: true));
        try
        {
            Directory.Delete(r.Source, false); // removes only the link
        }
        catch (Exception ex)
        {
            string note = "";
            if (mode == RollbackMode.FromTarget) note = TryDeleteRestoreCopy(r, restoreFrom);
            string message = Loc.F("無法移除原路徑的連結（可能有程式正在使用）：{0}。沒有任何變動。{1}", ex.Message, note);
            journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = message; });
            throw new IOException(message, ex);
        }
        try
        {
            Directory.Move(restoreFrom, r.Source);
        }
        catch (Exception ex)
        {
            bool relinked = false;
            try
            {
                CreateLink(r, r.DiskTarget);
                relinked = true;
            }
            catch (Exception relink) { log(Loc.F("重新建立連結失敗：{0}", relink.Message)); }

            if (relinked)
            {
                string note = "";
                if (mode == RollbackMode.FromTarget) note = TryDeleteRestoreCopy(r, restoreFrom);
                string message = Loc.F("無法把資料放回原路徑：{0}。已重新建立連結，程式可照常使用。{1}", ex.Message, note);
                journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = message; });
                throw new IOException(message, ex);
            }
            string stuck = Loc.F("無法把資料放回原路徑（{0}），也無法重新建立連結。原路徑目前是空的；資料在「{1}」，新目錄「{2}」也還在。請按「處理中斷」。", ex.Message, restoreFrom, r.Target);
            journal.Update(r, x => { x.Status = OperationStatus.Interrupted; x.LastError = stuck; });
            throw new IOException(stuck, ex);
        }

        journal.Update(r, x =>
        {
            x.Status = OperationStatus.RolledBack;
            x.Phase = "Done";
            if (mode == RollbackMode.FromBackup) x.BackupDeleted = true; // the backup became the original again
            x.RestoreFrom = null; x.RestoreFromId = null;
            x.LastError = null;
        });
        log(Loc.F("已還原：{0}", r.Source));
        if (mode == RollbackMode.FromTarget && BackupAvailable(r))
            log(Loc.F("舊備份仍保留在「{0}」，確認沒問題後可在紀錄中刪除。", r.Backup));
    }

    /// <summary>Removes the temporary copy a rollback made, only while it is still the folder that rollback created.</summary>
    private string TryDeleteRestoreCopy(OperationRecord r, string restoreFrom)
    {
        if (!Directory.Exists(restoreFrom)) return "";
        if (!Native.IsSameDirectory(restoreFrom, r.RestoreFromId))
        {
            log(Loc.F("暫存資料夾「{0}」無法確認是這次建立的，為了安全沒有刪除。", restoreFrom));
            return Loc.F("（暫存資料夾「{0}」無法確認是這次建立的，沒有自動刪除）", restoreFrom);
        }
        try { SafeDelete.Tree(restoreFrom); return ""; }
        catch (Exception del) { log(Loc.F("未能刪除暫存資料夾「{0}」：{1}", restoreFrom, del.Message)); return Loc.F("（暫存資料夾「{0}」未能刪除）", restoreFrom); }
    }

    /// <summary>Deletes the retained backup once the user is satisfied with a completed move, or after a rollback from the new location.</summary>
    public void DeleteBackup(OperationRecord r)
    {
        if (!BackupAvailable(r)) throw new InvalidOperationException(Loc.T("備份已不存在。"));
        if (r.Status == OperationStatus.Completed && Inspect(r) != LinkHealth.Ok)
            throw new InvalidOperationException(Loc.T("連結狀態異常，為了安全不刪除備份：") + Describe(Inspect(r)));
        if (r.Status == OperationStatus.RolledBack && Inspect(r) != LinkHealth.NotALink)
            throw new InvalidOperationException(Loc.T("原路徑不是一般資料夾，為了安全不刪除備份。"));
        if (r.Status is not (OperationStatus.Completed or OperationStatus.RolledBack))
            throw new InvalidOperationException(Loc.T("這筆紀錄的狀態不能刪除備份。"));
        log(Loc.F("刪除備份：{0}", r.Backup));
        SafeDelete.Tree(r.Backup);
        journal.Update(r, x => x.BackupDeleted = true);
        log(Loc.T("備份已刪除。"));
    }

    /// <summary>Deletes the copy at the new location after the original has been restored.</summary>
    public void DeleteTarget(OperationRecord r)
    {
        if (r.Status != OperationStatus.RolledBack) throw new InvalidOperationException(Loc.T("只有「已還原」的紀錄可以刪除新目錄的副本。"));
        if (Inspect(r) != LinkHealth.NotALink) throw new InvalidOperationException(Loc.T("原路徑不是一般資料夾，為了安全不刪除新目錄。"));
        if (!Directory.Exists(r.DiskTarget)) { journal.Update(r, x => x.TargetDeleted = true); return; }
        // Records from 0.1 have no identity; for those the user's confirmation is all we have.
        if (r.TargetId is not null && !Native.IsSameDirectory(r.DiskTarget, r.TargetId))
            throw new InvalidOperationException(Loc.F("「{0}」已經不是當初搬移建立的資料夾（可能被刪除後重建），為了安全不刪除。", r.CurrentTarget));
        log(Loc.F("刪除新目錄的副本：{0}", r.CurrentTarget));
        SafeDelete.Tree(r.DiskTarget);
        journal.Update(r, x => x.TargetDeleted = true);
        log(Loc.T("新目錄的副本已刪除。"));
    }

    /// <summary>Works out how to settle an operation that was interrupted by a crash or power loss.</summary>
    public RecoveryPlan PlanInterrupted(OperationRecord r)
    {
        if (r.Phase.StartsWith("Rollback", StringComparison.Ordinal)) return PlanInterruptedRollback(r);
        if (r.Phase == "Relinking") return PlanInterruptedRelink(r);
        var sourceInfo = new DirectoryInfo(r.Source);
        bool sourceIsFolder = sourceInfo.Exists && (sourceInfo.Attributes & FileAttributes.ReparsePoint) == 0;
        bool backupExists = r.Backup.Length > 0 && Directory.Exists(r.Backup);
        bool targetExists = Directory.Exists(r.Target) || File.Exists(r.Target);
        // Only a folder whose identity still matches the one this operation created is ever deleted automatically.
        bool targetOwned = targetExists && Native.IsSameDirectory(r.Target, r.TargetId);
        string keptNote = Loc.F("「{0}」無法確認是這次搬移建立的資料夾，不會自動刪除，請手動確認。", r.Target);

        if (sourceIsFolder && !backupExists)
        {
            string description = !targetExists ? Loc.T("原目錄沒有被動到，也沒有留下副本。將把紀錄標為失敗。")
                : targetOwned ? Loc.F("原目錄沒有被動到。將刪除未完成的副本「{0}」。", r.Target)
                : Loc.T("原目錄沒有被動到。將把紀錄標為失敗。") + keptNote;
            return new RecoveryPlan(description,
                logLine =>
                {
                    bool ownedNow = targetExists && Native.IsSameDirectory(r.Target, r.TargetId);
                    if (ownedNow) SafeDelete.Tree(r.Target);
                    bool gone = !targetExists || ownedNow;
                    journal.Update(r, x => { x.Status = OperationStatus.Failed; x.TargetDeleted = gone; x.LastError = gone ? Loc.T("中斷後已清除未完成的副本。") : Loc.T("中斷後原目錄完好。") + keptNote; });
                    logLine(gone ? Loc.T("已清除中斷的搬移。") : Loc.T("已把紀錄標為失敗。") + keptNote);
                });
        }
        if (!sourceInfo.Exists && backupExists)
        {
            return new RecoveryPlan(
                Loc.F("中斷時原目錄已改名為備份，但連結還沒建立。將把「{0}」改回原路徑", r.Backup)
                    + (!targetExists ? Loc.T("。") : targetOwned ? Loc.F("，並刪除副本「{0}」。", r.Target) : Loc.T("。") + keptNote),
                logLine =>
                {
                    Directory.Move(r.Backup, r.Source);
                    bool ownedNow = targetExists && Native.IsSameDirectory(r.Target, r.TargetId);
                    if (ownedNow) SafeDelete.Tree(r.Target);
                    bool gone = !targetExists || ownedNow;
                    journal.Update(r, x => { x.Status = OperationStatus.Failed; x.BackupDeleted = true; x.TargetDeleted = gone; x.LastError = Loc.T("中斷後已把原目錄放回。") + (gone ? "" : keptNote); });
                    logLine(Loc.T("原目錄已放回。") + (gone ? "" : keptNote));
                });
        }
        if (Inspect(r) == LinkHealth.Ok && backupExists)
        {
            return new RecoveryPlan(Loc.T("搬移其實已完成：連結正常，備份也在。將把紀錄標為「已搬移」。"),
                logLine =>
                {
                    journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.LastError = null; });
                    logLine(Loc.T("紀錄已更新為已搬移。"));
                });
        }
        return new RecoveryPlan(Unclear(r), null);
    }

    private RecoveryPlan PlanInterruptedRelink(OperationRecord r)
    {
        if (Inspect(r) == LinkHealth.Ok)
        {
            return new RecoveryPlan(Loc.T("連結升級其實已完成，連結正常。將把紀錄標為「已搬移」。"),
                logLine =>
                {
                    journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.LastError = null; });
                    logLine(Loc.T("紀錄已更新為已搬移。"));
                });
        }
        if (!Directory.Exists(r.Source) && !File.Exists(r.Source) && Directory.Exists(r.DiskTarget))
        {
            return new RecoveryPlan(Loc.F("連結升級在移除舊連結後中斷。將重新建立「{0}」到新目錄的連結。", r.Source),
                logLine =>
                {
                    CreateLink(r, r.DiskTarget);
                    journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.LastError = null; });
                    logLine(Loc.T("連結已重新建立。"));
                });
        }
        return new RecoveryPlan(Unclear(r), null);
    }

    private RecoveryPlan PlanInterruptedRollback(OperationRecord r)
    {
        var sourceInfo = new DirectoryInfo(r.Source);
        bool sourceIsFolder = sourceInfo.Exists && (sourceInfo.Attributes & FileAttributes.ReparsePoint) == 0;
        string? from = r.RestoreFrom;
        bool fromExists = from is not null && Directory.Exists(from);
        bool fromIsBackup = from is not null && LinkPaths.SamePath(from, r.Backup);
        bool fromOwned = fromExists && !fromIsBackup && Native.IsSameDirectory(from!, r.RestoreFromId);

        if (Inspect(r) == LinkHealth.Ok)
        {
            return new RecoveryPlan(
                Loc.T("還原在切換前就中斷了，連結仍然正常。")
                    + (fromOwned ? Loc.F("將刪除複製到一半的暫存資料夾「{0}」，", from)
                        : fromExists && !fromIsBackup ? Loc.F("暫存資料夾「{0}」無法確認是這次建立的，不會自動刪除；", from) : "")
                    + Loc.T("紀錄改回「已搬移」。"),
                logLine =>
                {
                    if (fromOwned && Native.IsSameDirectory(from!, r.RestoreFromId)) SafeDelete.Tree(from!);
                    journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = null; });
                    logLine(Loc.T("已恢復為已搬移狀態。"));
                });
        }
        if (sourceIsFolder && !fromExists)
        {
            return new RecoveryPlan(Loc.T("還原其實已完成：原路徑已是一般資料夾。將把紀錄標為「已還原」。"),
                logLine =>
                {
                    journal.Update(r, x => { x.Status = OperationStatus.RolledBack; x.Phase = "Done"; x.BackupDeleted |= fromIsBackup; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = null; });
                    logLine(Loc.T("紀錄已更新為已還原。"));
                });
        }
        if (!sourceInfo.Exists && fromExists && r.Phase == "RollbackSwitching")
        {
            return new RecoveryPlan(Loc.F("還原在切換途中中斷，原路徑目前是空的。將把「{0}」放回原路徑，新目錄保留。", from),
                logLine =>
                {
                    Directory.Move(from!, r.Source);
                    journal.Update(r, x => { x.Status = OperationStatus.RolledBack; x.Phase = "Done"; x.BackupDeleted |= fromIsBackup; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = null; });
                    logLine(Loc.T("原目錄已放回。"));
                });
        }
        return new RecoveryPlan(Unclear(r), null);
    }

    private static string Unclear(OperationRecord r)
    {
        var sourceInfo = new DirectoryInfo(r.Source);
        bool sourceIsFolder = sourceInfo.Exists && (sourceInfo.Attributes & FileAttributes.ReparsePoint) == 0;
        bool backupExists = r.Backup.Length > 0 && Directory.Exists(r.Backup);
        bool targetExists = Directory.Exists(r.Target);
        return Loc.T("無法自動判斷狀態，AppRelo 不會動任何檔案。請手動檢查：\r\n")
            + Loc.F("原路徑：{0}（{1}）\r\n", r.Source, (sourceInfo.Exists ? (sourceIsFolder ? Loc.T("一般資料夾") : Loc.T("連結")) : Loc.T("不存在")))
            + Loc.F("備份：{0}（{1}）\r\n", r.Backup, (backupExists ? Loc.T("存在") : Loc.T("不存在")))
            + Loc.F("新目錄：{0}（{1}）", r.Target, (targetExists ? Loc.T("存在") : Loc.T("不存在")))
            + (r.RestoreFrom is { } from ? Loc.F("\r\n還原來源：{0}（{1}）", from, (Directory.Exists(from) ? Loc.T("存在") : Loc.T("不存在"))) : "");
    }
}
