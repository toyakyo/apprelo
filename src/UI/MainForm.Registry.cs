using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>The registry workflow: search, review, apply and restore.</summary>
internal sealed partial class MainForm
{
    private readonly RegistryUpdateService registry = new();
    private readonly Button registryUpdateButton = new() { Text = Loc.T("更新登錄檔…"), AutoSize = true };
    private readonly Button registryRestoreButton = new() { Text = Loc.T("還原登錄檔"), AutoSize = true };

    private readonly Button siblingsButton = new() { Text = Loc.T("檢查新版本資料夾"), AutoSize = true };

    private void InitRegistryButtons()
    {
        siblingsButton.Click += (_, _) => ShowSiblingFolders();
        InitRegistryClicks();
    }

    /// <summary>Lists version folders next to the moved one that were created on the original drive afterwards.</summary>
    private void ShowSiblingFolders()
    {
        if (Selected is not { Status: OperationStatus.Completed } r) return;
        var scan = SiblingVersions.Scan(r.Source);
        var siblings = scan.Folders;
        if (siblings.Count == 0)
        {
            MessageBox.Show(this, scan.Complete ? Loc.T("原磁碟上沒有發現同一個產品的其他版本資料夾。") : Loc.T("無法完整檢查原磁碟（可能是權限不足，或磁碟無法讀取），所以不能確定沒有其他版本資料夾。"),
                Loc.T("檢查新版本資料夾"), MessageBoxButtons.OK, scan.Complete ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            return;
        }
        using var dialog = new SiblingFoldersDialog(r, siblings, scan.Complete);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Selected is { } chosen && !busy)
            PrepareMove(chosen.Path, chosen.Name);
    }

    /// <summary>At start-up: tells (in the log) which completed moves have new version folders left on the original drive.</summary>
    private async Task ScanSiblingVersionsAsync()
    {
        var records = journal.Operations.Where(o => o.Status == OperationStatus.Completed).ToList();
        if (records.Count == 0) return;
        var found = await Task.Run(() => records.Select(r => { var s = SiblingVersions.Scan(r.Source); return (r, count: s.Folders.Count, s.Complete); }).Where(x => x.count > 0 || !x.Complete).ToList());
        foreach (var (r, count, complete) in found)
            if (count == 0)
                Log(Loc.F("「{0}」搬移後，無法完整檢查原磁碟上是否有其他版本資料夾。可在「紀錄與還原」選取它，按「檢查新版本資料夾」重試。", r.AppName.Length > 0 ? r.AppName : Path.GetFileName(r.Source)));
            else
                Log(Loc.F("「{0}」搬移後，原磁碟上還有 {1} 個同產品的其他版本資料夾{2}。可在「紀錄與還原」選取它，按「檢查新版本資料夾」。", r.AppName.Length > 0 ? r.AppName : Path.GetFileName(r.Source), count, complete ? "" : Loc.T("（檢查沒有完整完成，可能還有更多）")));
    }

    private void InitRegistryClicks()
    {
        registryUpdateButton.Click += async (_, _) => await UpdateRegistryFromHistoryAsync();
        registryRestoreButton.Click += async (_, _) => await RestoreRegistryFromHistoryAsync();
    }

    private void UpdateRegistryButtons()
    {
        var r = Selected;
        bool idle = !busy && journalReady && r is not null;
        siblingsButton.Enabled = idle && r!.Status == OperationStatus.Completed;
        registryUpdateButton.Enabled = idle && r!.Status == OperationStatus.Completed;
        registryRestoreButton.Enabled = idle && registry.ActiveCount(r!.Id) > 0;
    }

    /// <summary>Right after a move: offers to search the registry for settings that still name the original folder.</summary>
    private async Task OfferRegistryUpdateAsync(OperationRecord record)
    {
        var answer = MessageBox.Show(this,
            Loc.T("有些程式會把安裝路徑寫進登錄檔（例如解除安裝資訊、檔案關聯）。原路徑現在是連結，程式通常仍能正常使用；但如果要讓這些設定直接指向新位置，可以現在搜尋並檢視。\r\n\r\n")
            + Loc.T("搜尋只會讀取登錄檔，你逐項確認後才會修改。要現在搜尋嗎？\r\n（之後也可以在「紀錄與還原」按「更新登錄檔…」）"),
            Loc.T("更新登錄檔？"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
        if (answer == DialogResult.Yes) await UpdateRegistryAsync(record);
        else Log(Loc.T("沒有更新登錄檔。之後可在「紀錄與還原」按「更新登錄檔…」。"));
    }

    private async Task UpdateRegistryFromHistoryAsync()
    {
        if (Selected is not { Status: OperationStatus.Completed } r || busy) return;
        SetBusy(true, cancellable: false);
        try { await UpdateRegistryAsync(r); }
        finally { SetBusy(false); RefreshHistory(); }
    }

    private async Task UpdateRegistryAsync(OperationRecord r)
    {
        string oldPath = r.Source, newPath = r.CurrentTarget;
        RegistryScanResult scan;
        using (var scanning = new RegistryScanDialog(oldPath, newPath))
        {
            var outcome = scanning.ShowDialog(this);
            if (outcome == DialogResult.Cancel) { Log(Loc.T("已取消搜尋登錄檔。")); return; }
            if (outcome == DialogResult.Abort || scanning.Result is null)
            {
                Warn(Loc.T("搜尋登錄檔失敗"), scanning.Error?.Message ?? "");
                return;
            }
            scan = scanning.Result;
        }
        Log(Loc.F("登錄檔：搜尋完成，檢查了 {0:N0} 個機碼，找到 {1} 個可更新的值。", scan.KeysScanned, scan.Changes.Count));

        if (scan.Changes.Count == 0)
        {
            MessageBox.Show(this,
                Loc.F("沒有找到登錄檔中指向「{0}」的文字值，不需要更新。", oldPath)
                + (scan.BinaryValues > 0 ? "\r\n\r\n" + Loc.F("另外有 {0} 個二進位值也含有原路徑，AppRelo 不會修改這類值。", scan.BinaryValues) : ""),
                Loc.T("登錄檔"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        IReadOnlyList<RegistryChange> chosen;
        using (var review = new RegistryReviewDialog(oldPath, newPath, scan))
        {
            if (review.ShowDialog(this) != DialogResult.OK) { Log(Loc.T("沒有更新登錄檔。")); return; }
            chosen = review.Selected;
        }
        if (chosen.Count == 0) return;

        ShowStage(Loc.T("更新登錄檔…"));
        try
        {
            var result = await Task.Run(() => registry.Apply(r.Id, oldPath, newPath, chosen));
            Log(Loc.F("登錄檔：已更新 {0} 個值，備份：{1}", result.Applied, result.BackupFile));
            MessageBox.Show(this,
                Loc.F("已更新 {0} 個登錄檔值。\r\n\r\n原本的內容已備份到：\r\n{1}\r\n\r\n之後想還原，可在「紀錄與還原」按「還原登錄檔」。", result.Applied, result.BackupFile)
                + (result.Skipped.Count > 0 ? "\r\n\r\n" + Loc.F("有 {0} 個值沒有更新：\r\n{1}", result.Skipped.Count, string.Join("\r\n", result.Skipped.Take(8))) : ""),
                Loc.T("登錄檔已更新"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Log(Loc.T("更新登錄檔失敗：") + ex.Message);
            Warn(Loc.T("更新登錄檔失敗"), ex.Message);
        }
    }

    private async Task RestoreRegistryFromHistoryAsync()
    {
        if (Selected is not { } r || busy) return;
        int count = registry.ActiveCount(r.Id);
        if (count == 0) return;
        if (!ConfirmDanger(Loc.F("要把 {0} 個登錄檔值還原成搬移前的路徑嗎？\r\n\r\n之後若又被其他程式改動的值不會被動到。", count))) return;
        SetBusy(true, cancellable: false);
        try { await RestoreRegistryAsync(r); }
        finally { SetBusy(false); RefreshHistory(); }
    }

    private async Task RestoreRegistryAsync(OperationRecord r)
    {
        ShowStage(Loc.T("還原登錄檔…"));
        try
        {
            var result = await Task.Run(() => registry.Restore(r.Id));
            Log(Loc.F("登錄檔：已還原 {0} 個值。", result.Restored));
            MessageBox.Show(this,
                Loc.F("已還原 {0} 個登錄檔值。", result.Restored)
                + (result.Skipped.Count > 0 ? "\r\n\r\n" + Loc.F("有 {0} 個值沒有還原：\r\n{1}", result.Skipped.Count, string.Join("\r\n", result.Skipped.Take(8))) : ""),
                Loc.T("登錄檔已還原"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Log(Loc.T("還原登錄檔失敗：") + ex.Message);
            Warn(Loc.T("還原登錄檔失敗"), ex.Message);
        }
    }

    /// <summary>After a rollback of the move: offers to put the registry values back too.</summary>
    private async Task OfferRegistryRestoreAsync(OperationRecord r)
    {
        int count = registry.ActiveCount(r.Id);
        if (count == 0) return;
        var answer = MessageBox.Show(this,
            Loc.F("這筆搬移曾更新 {0} 個登錄檔值，讓它們指向新目錄。\r\n\r\n要一併還原成原本的路徑嗎？", count),
            Loc.T("還原登錄檔"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
        if (answer == DialogResult.Yes) await RestoreRegistryAsync(r);
        else Log(Loc.T("登錄檔仍指向新目錄，之後可在「紀錄與還原」按「還原登錄檔」。"));
    }
}
