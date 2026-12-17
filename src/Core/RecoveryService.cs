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
        if (target is null || !LinkPaths.SamePath(target, r.Target)) return LinkHealth.WrongTarget;
        return Directory.Exists(r.Target) ? LinkHealth.Ok : LinkHealth.TargetMissing;
    }

    public static string Describe(LinkHealth state) => state switch
    {
        LinkHealth.Ok => "連結正常：原路徑指向新目錄，新目錄存在。",
        LinkHealth.SourceMissing => "原路徑不存在（連結可能被刪除）。",
        LinkHealth.NotALink => "原路徑是一般資料夾，不是連結（可能已還原或被重新安裝）。",
        LinkHealth.WrongTarget => "原路徑的連結指向其他位置。",
        LinkHealth.TargetMissing => "連結存在，但新目錄已不存在。",
        _ => state.ToString(),
    };

    public static bool BackupAvailable(OperationRecord r) => !r.BackupDeleted && r.Backup.Length > 0 && Directory.Exists(r.Backup);

    /// <summary>
    /// Restores the original folder for a completed move. Run on a worker thread.
    /// Every step is journaled first so a crash can be settled with <see cref="PlanInterrupted"/>.
    /// </summary>
    public void Rollback(OperationRecord r, RollbackMode mode, IProgress<ProgressInfo> progress, CancellationToken token)
    {
        if (r.Status != OperationStatus.Completed) throw new InvalidOperationException("只有「已搬移」的紀錄可以還原。");
        var state = Inspect(r);
        if (state != LinkHealth.Ok) throw new InvalidOperationException("無法還原：" + Describe(state));
        if (mode == RollbackMode.FromBackup && !BackupAvailable(r)) throw new InvalidOperationException("備份已不存在，只能從新目錄複製回來。");

        string restoreFrom = mode == RollbackMode.FromBackup
            ? r.Backup
            : r.Source + ".apprelo-restore-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        if (mode == RollbackMode.FromTarget && (Directory.Exists(restoreFrom) || File.Exists(restoreFrom)))
            throw new IOException($"暫存路徑「{restoreFrom}」已存在，請稍後再試。");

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
            log($"從新目錄複製回原磁碟：{r.Target} → {restoreFrom}");
            bool created = false;
            try
            {
                Native.CreateDirectoryExclusive(restoreFrom);
                created = true;
                string? restoreId = Native.GetDirectoryId(restoreFrom);
                journal.Update(r, x => x.RestoreFromId = restoreId);
                var manifest = TreeScanner.Scan(r.Target, token);
                var meter = new ProgressMeter(progress, "複製回原位置", manifest.TotalBytes, manifest.FileCount);
                TreeCopier.Copy(manifest, restoreFrom, meter.AddBytes, meter.SetFiles, log, token);
                meter.Flush();
                progress.Report(new ProgressInfo("比對檔案清單", 0, 0, 0, 0));
                var problems = TreeVerifier.CompareStructure(TreeScanner.Scan(r.Target, token), TreeScanner.Scan(restoreFrom, token));
                if (problems.Count > 0)
                {
                    foreach (var p in problems.Take(10)) log("驗證不一致：" + p);
                    throw new IOException($"複製回來的資料有 {problems.Count} 處不一致（程式可能還在寫入新目錄）。");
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
                    x.LastError = ex is OperationCanceledException ? null : "上次還原失敗：" + ex.Message;
                });
                throw;
            }
            journal.Update(r, x => x.Phase = "RollbackSwitching");
        }

        progress.Report(new ProgressInfo("切換回原目錄", 0, 0, 0, 0));
        try
        {
            Directory.Delete(r.Source, false); // removes only the link
        }
        catch (Exception ex)
        {
            string note = "";
            if (mode == RollbackMode.FromTarget) note = TryDeleteRestoreCopy(r, restoreFrom);
            string message = $"無法移除原路徑的連結（可能有程式正在使用）：{ex.Message}。沒有任何變動。{note}";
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
                if (r.Link == LinkKind.Junction) Native.CreateJunction(r.Source, r.Target);
                else Directory.CreateSymbolicLink(r.Source, r.Target);
                relinked = true;
            }
            catch (Exception relink) { log($"重新建立連結失敗：{relink.Message}"); }

            if (relinked)
            {
                string note = "";
                if (mode == RollbackMode.FromTarget) note = TryDeleteRestoreCopy(r, restoreFrom);
                string message = $"無法把資料放回原路徑：{ex.Message}。已重新建立連結，程式可照常使用。{note}";
                journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = message; });
                throw new IOException(message, ex);
            }
            string stuck = $"無法把資料放回原路徑（{ex.Message}），也無法重新建立連結。原路徑目前是空的；資料在「{restoreFrom}」，新目錄「{r.Target}」也還在。請按「處理中斷」。";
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
        log($"已還原：{r.Source}");
        if (mode == RollbackMode.FromTarget && BackupAvailable(r))
            log($"舊備份仍保留在「{r.Backup}」，確認沒問題後可在紀錄中刪除。");
    }

    /// <summary>Removes the temporary copy a rollback made, only while it is still the folder that rollback created.</summary>
    private string TryDeleteRestoreCopy(OperationRecord r, string restoreFrom)
    {
        if (!Directory.Exists(restoreFrom)) return "";
        if (!Native.IsSameDirectory(restoreFrom, r.RestoreFromId))
        {
            log($"暫存資料夾「{restoreFrom}」無法確認是這次建立的，為了安全沒有刪除。");
            return $"（暫存資料夾「{restoreFrom}」無法確認是這次建立的，沒有自動刪除）";
        }
        try { SafeDelete.Tree(restoreFrom); return ""; }
        catch (Exception del) { log($"未能刪除暫存資料夾「{restoreFrom}」：{del.Message}"); return $"（暫存資料夾「{restoreFrom}」未能刪除）"; }
    }

    /// <summary>Deletes the retained backup once the user is satisfied with a completed move, or after a rollback from the new location.</summary>
    public void DeleteBackup(OperationRecord r)
    {
        if (!BackupAvailable(r)) throw new InvalidOperationException("備份已不存在。");
        if (r.Status == OperationStatus.Completed && Inspect(r) != LinkHealth.Ok)
            throw new InvalidOperationException("連結狀態異常，為了安全不刪除備份：" + Describe(Inspect(r)));
        if (r.Status == OperationStatus.RolledBack && Inspect(r) != LinkHealth.NotALink)
            throw new InvalidOperationException("原路徑不是一般資料夾，為了安全不刪除備份。");
        if (r.Status is not (OperationStatus.Completed or OperationStatus.RolledBack))
            throw new InvalidOperationException("這筆紀錄的狀態不能刪除備份。");
        log($"刪除備份：{r.Backup}");
        SafeDelete.Tree(r.Backup);
        journal.Update(r, x => x.BackupDeleted = true);
        log("備份已刪除。");
    }

    /// <summary>Deletes the copy at the new location after the original has been restored.</summary>
    public void DeleteTarget(OperationRecord r)
    {
        if (r.Status != OperationStatus.RolledBack) throw new InvalidOperationException("只有「已還原」的紀錄可以刪除新目錄的副本。");
        if (Inspect(r) != LinkHealth.NotALink) throw new InvalidOperationException("原路徑不是一般資料夾，為了安全不刪除新目錄。");
        if (!Directory.Exists(r.Target)) { journal.Update(r, x => x.TargetDeleted = true); return; }
        // Records from 0.1 have no identity; for those the user's confirmation is all we have.
        if (r.TargetId is not null && !Native.IsSameDirectory(r.Target, r.TargetId))
            throw new InvalidOperationException($"「{r.Target}」已經不是當初搬移建立的資料夾（可能被刪除後重建），為了安全不刪除。");
        log($"刪除新目錄的副本：{r.Target}");
        SafeDelete.Tree(r.Target);
        journal.Update(r, x => x.TargetDeleted = true);
        log("新目錄的副本已刪除。");
    }

    /// <summary>Works out how to settle an operation that was interrupted by a crash or power loss.</summary>
    public RecoveryPlan PlanInterrupted(OperationRecord r)
    {
        if (r.Phase.StartsWith("Rollback", StringComparison.Ordinal)) return PlanInterruptedRollback(r);
        var sourceInfo = new DirectoryInfo(r.Source);
        bool sourceIsFolder = sourceInfo.Exists && (sourceInfo.Attributes & FileAttributes.ReparsePoint) == 0;
        bool backupExists = r.Backup.Length > 0 && Directory.Exists(r.Backup);
        bool targetExists = Directory.Exists(r.Target) || File.Exists(r.Target);
        // Only a folder whose identity still matches the one this operation created is ever deleted automatically.
        bool targetOwned = targetExists && Native.IsSameDirectory(r.Target, r.TargetId);
        string keptNote = $"「{r.Target}」無法確認是這次搬移建立的資料夾，不會自動刪除，請手動確認。";

        if (sourceIsFolder && !backupExists)
        {
            string description = !targetExists ? "原目錄沒有被動到，也沒有留下副本。將把紀錄標為失敗。"
                : targetOwned ? $"原目錄沒有被動到。將刪除未完成的副本「{r.Target}」。"
                : "原目錄沒有被動到。將把紀錄標為失敗。" + keptNote;
            return new RecoveryPlan(description,
                logLine =>
                {
                    bool ownedNow = targetExists && Native.IsSameDirectory(r.Target, r.TargetId);
                    if (ownedNow) SafeDelete.Tree(r.Target);
                    bool gone = !targetExists || ownedNow;
                    journal.Update(r, x => { x.Status = OperationStatus.Failed; x.TargetDeleted = gone; x.LastError = gone ? "中斷後已清除未完成的副本。" : "中斷後原目錄完好。" + keptNote; });
                    logLine(gone ? "已清除中斷的搬移。" : "已把紀錄標為失敗。" + keptNote);
                });
        }
        if (!sourceInfo.Exists && backupExists)
        {
            return new RecoveryPlan(
                $"中斷時原目錄已改名為備份，但連結還沒建立。將把「{r.Backup}」改回原路徑"
                    + (!targetExists ? "。" : targetOwned ? $"，並刪除副本「{r.Target}」。" : "。" + keptNote),
                logLine =>
                {
                    Directory.Move(r.Backup, r.Source);
                    bool ownedNow = targetExists && Native.IsSameDirectory(r.Target, r.TargetId);
                    if (ownedNow) SafeDelete.Tree(r.Target);
                    bool gone = !targetExists || ownedNow;
                    journal.Update(r, x => { x.Status = OperationStatus.Failed; x.BackupDeleted = true; x.TargetDeleted = gone; x.LastError = "中斷後已把原目錄放回。" + (gone ? "" : keptNote); });
                    logLine("原目錄已放回。" + (gone ? "" : keptNote));
                });
        }
        if (Inspect(r) == LinkHealth.Ok && backupExists)
        {
            return new RecoveryPlan("搬移其實已完成：連結正常，備份也在。將把紀錄標為「已搬移」。",
                logLine =>
                {
                    journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.LastError = null; });
                    logLine("紀錄已更新為已搬移。");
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
                "還原在切換前就中斷了，連結仍然正常。"
                    + (fromOwned ? $"將刪除複製到一半的暫存資料夾「{from}」，"
                        : fromExists && !fromIsBackup ? $"暫存資料夾「{from}」無法確認是這次建立的，不會自動刪除；" : "")
                    + "紀錄改回「已搬移」。",
                logLine =>
                {
                    if (fromOwned && Native.IsSameDirectory(from!, r.RestoreFromId)) SafeDelete.Tree(from!);
                    journal.Update(r, x => { x.Status = OperationStatus.Completed; x.Phase = "Done"; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = null; });
                    logLine("已恢復為已搬移狀態。");
                });
        }
        if (sourceIsFolder && !fromExists)
        {
            return new RecoveryPlan("還原其實已完成：原路徑已是一般資料夾。將把紀錄標為「已還原」。",
                logLine =>
                {
                    journal.Update(r, x => { x.Status = OperationStatus.RolledBack; x.Phase = "Done"; x.BackupDeleted |= fromIsBackup; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = null; });
                    logLine("紀錄已更新為已還原。");
                });
        }
        if (!sourceInfo.Exists && fromExists && r.Phase == "RollbackSwitching")
        {
            return new RecoveryPlan($"還原在切換途中中斷，原路徑目前是空的。將把「{from}」放回原路徑，新目錄保留。",
                logLine =>
                {
                    Directory.Move(from!, r.Source);
                    journal.Update(r, x => { x.Status = OperationStatus.RolledBack; x.Phase = "Done"; x.BackupDeleted |= fromIsBackup; x.RestoreFrom = null; x.RestoreFromId = null; x.LastError = null; });
                    logLine("原目錄已放回。");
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
        return "無法自動判斷狀態，AppRelo 不會動任何檔案。請手動檢查：\r\n"
            + $"原路徑：{r.Source}（{(sourceInfo.Exists ? (sourceIsFolder ? "一般資料夾" : "連結") : "不存在")}）\r\n"
            + $"備份：{r.Backup}（{(backupExists ? "存在" : "不存在")}）\r\n"
            + $"新目錄：{r.Target}（{(targetExists ? "存在" : "不存在")}）"
            + (r.RestoreFrom is { } from ? $"\r\n還原來源：{from}（{(Directory.Exists(from) ? "存在" : "不存在")}）" : "");
    }
}
