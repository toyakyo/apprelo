using System.Diagnostics;
using AppRelo.Core;

namespace AppRelo.UI;

internal sealed partial class MainForm : Form
{
    private const long SpaceMargin = 256L * 1024 * 1024;

    private readonly Journal journal = new();
    private readonly DriveStrip driveStrip = new();
    private readonly MigrationService migration;
    private readonly RecoveryService recovery;
    private CancellationTokenSource? cts;
    private bool busy;
    private bool journalReady;

    // Move tab
    private readonly TextBox source = new() { Dock = DockStyle.Fill, PlaceholderText = @"例：C:\Program Files\SomeApp" };
    private readonly TextBox destination = new() { Dock = DockStyle.Fill, PlaceholderText = @"例：D:\Apps\SomeApp（必須尚不存在，會自動建立）" };
    private readonly ComboBox linkType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly CheckBox verifyContent = new() { Text = "逐檔比對內容（SHA-256，較慢但最確實）", AutoSize = true };
    private readonly Button migrateButton = new() { Text = "開始搬移", AutoSize = true, Enabled = false };
    private readonly Button cancelButton = new() { Text = "取消", AutoSize = true, Enabled = false };
    private readonly ProgressBar progressBar = new() { Dock = DockStyle.Fill, Maximum = 1000, Height = 22 };
    private readonly Label progressLabel = new() { AutoSize = true, Text = "" };

    // History tab
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage movePage = new("搬移");
    private readonly TabPage historyPage = new("紀錄與還原");
    private readonly ListView history = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    private readonly Button rollbackButton = new() { Text = "還原", AutoSize = true };
    private readonly Button deleteBackupButton = new() { Text = "刪除備份", AutoSize = true };
    private readonly Button deleteTargetButton = new() { Text = "刪除新目錄副本", AutoSize = true };
    private readonly Button recoverButton = new() { Text = "處理中斷", AutoSize = true };
    private readonly Button inspectButton = new() { Text = "檢查連結", AutoSize = true };
    private readonly Button openSourceButton = new() { Text = "開啟原路徑", AutoSize = true };
    private readonly Button openTargetButton = new() { Text = "開啟新目錄", AutoSize = true };
    private readonly Button refreshButton = new() { Text = "重新整理", AutoSize = true };

    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

    public MainForm()
    {
        migration = new MigrationService(journal, Log);
        recovery = new RecoveryService(journal, Log);

        Text = $"AppRelo {AppInfo.Version} — 應用程式目錄搬移助手";
        Font = new Font("Microsoft JhengHei UI", 9F);
        MinimumSize = new Size(820, 600);
        RestoreWindow();
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch (Exception) { /* keep the default icon */ }

        appsPage.Controls.Add(BuildAppsPage());
        movePage.Controls.Add(BuildMovePage());
        historyPage.Controls.Add(BuildHistoryPage());
        tabs.TabPages.Add(appsPage);
        tabs.TabPages.Add(movePage);
        tabs.TabPages.Add(historyPage);
        tabs.SelectedIndexChanged += async (_, _) => { if (tabs.SelectedTab == appsPage && appsDirty) await LoadAppsAsync(); };

        var logGroup = new GroupBox { Text = "紀錄", Dock = DockStyle.Fill, Padding = new Padding(8) };
        logGroup.Controls.Add(log);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        root.Controls.Add(driveStrip, 0, 0);
        root.Controls.Add(tabs, 0, 1);
        root.Controls.Add(logGroup, 0, 2);
        Controls.Add(root);

        FormClosing += (_, e) =>
        {
            if (!busy) { SaveSettings(); return; }
            e.Cancel = true;
            MessageBox.Show(this, "作業進行中。請先按「取消」或等它完成再關閉。", "AppRelo", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        Shown += async (_, _) => { LoadJournal(); await LoadAppsAsync(); };
    }

    // ------------------------------------------------------------------ layout

    private Control BuildMovePage()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 9, AutoScroll = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < 8; i++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        grid.Controls.Add(FieldLabel("原始目錄"), 0, 0);
        grid.Controls.Add(source, 1, 0);
        grid.Controls.Add(BrowseSourceButton(), 2, 0);

        grid.Controls.Add(FieldLabel("新目錄"), 0, 1);
        grid.Controls.Add(destination, 1, 1);
        grid.Controls.Add(BrowseDestinationButton(), 2, 1);

        grid.Controls.Add(FieldLabel("連結方式"), 0, 2);
        linkType.Items.AddRange(["Junction（建議）", "目錄 symbolic link"]);
        linkType.SelectedIndex = 0;
        grid.Controls.Add(linkType, 1, 2);

        grid.Controls.Add(verifyContent, 1, 3);

        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(820, 0),
            ForeColor = SystemColors.GrayText,
            Text = "搬移前請關閉目標程式。若程式有官方的搬移或重新安裝功能，請優先使用。AppRelo 不修改登錄檔；"
                 + "Windows、ProgramData、使用者資料夾與系統元件會被拒絕。原目錄會改名保留為備份，確認程式正常後再到「紀錄與還原」刪除。",
        };
        grid.Controls.Add(hint, 0, 4);
        grid.SetColumnSpan(hint, 3);

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        buttons.Controls.Add(migrateButton);
        buttons.Controls.Add(cancelButton);
        grid.Controls.Add(buttons, 1, 5);

        grid.Controls.Add(progressBar, 0, 6);
        grid.SetColumnSpan(progressBar, 3);
        grid.Controls.Add(progressLabel, 0, 7);
        grid.SetColumnSpan(progressLabel, 3);

        migrateButton.Click += async (_, _) => await MigrateAsync();
        cancelButton.Click += (_, _) => { cts?.Cancel(); cancelButton.Enabled = false; Log("正在取消…"); };
        return grid;
    }

    private Control BuildHistoryPage()
    {
        history.Columns.Add("時間", 130);
        history.Columns.Add("狀態", 90);
        history.Columns.Add("原路徑", 230);
        history.Columns.Add("新目錄", 230);
        history.Columns.Add("大小", 80, HorizontalAlignment.Right);
        history.Columns.Add("備份", 60);
        history.Columns.Add("說明", 300);
        history.SelectedIndexChanged += (_, _) => UpdateHistoryButtons();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        buttons.Controls.AddRange([rollbackButton, deleteBackupButton, deleteTargetButton, recoverButton, inspectButton, openSourceButton, openTargetButton, refreshButton]);

        rollbackButton.Click += async (_, _) => await RollbackAsync();
        deleteBackupButton.Click += async (_, _) => await DeleteBackupAsync();
        deleteTargetButton.Click += async (_, _) => await DeleteTargetAsync();
        recoverButton.Click += async (_, _) => await RecoverAsync();
        inspectButton.Click += (_, _) => InspectSelected();
        openSourceButton.Click += (_, _) => { if (Selected is { } r) OpenInExplorer(r.Source); };
        openTargetButton.Click += (_, _) => { if (Selected is { } r) OpenInExplorer(r.Target); };
        refreshButton.Click += (_, _) => RefreshHistory();

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 2 };
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(history, 0, 0);
        grid.Controls.Add(buttons, 0, 1);
        UpdateHistoryButtons();
        return grid;
    }

    private static Label FieldLabel(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 3) };

    private Button BrowseSourceButton()
    {
        var button = new Button { Text = "瀏覽…", AutoSize = true };
        button.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "選擇要搬移的程式資料夾", UseDescriptionForTitle = true };
            if (Directory.Exists(source.Text)) dialog.SelectedPath = source.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) source.Text = dialog.SelectedPath;
        };
        return button;
    }

    private Button BrowseDestinationButton()
    {
        var button = new Button { Text = "瀏覽…", AutoSize = true };
        button.Click += (_, _) => PickDestination();
        return button;
    }

    /// <summary>Asks for the parent folder and fills in a destination named like the source. Returns false if cancelled.</summary>
    private bool PickDestination()
    {
        using var dialog = new FolderBrowserDialog { Description = "選擇要放到哪個資料夾底下（會在裡面建立和原目錄同名的資料夾）", UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        string name = Path.GetFileName(source.Text.Trim().Trim('"').TrimEnd('\\'));
        destination.Text = name.Length > 0 ? Path.Combine(dialog.SelectedPath, name) : dialog.SelectedPath;
        return true;
    }

    // ------------------------------------------------------------------ move

    private async Task MigrateAsync()
    {
        if (busy) return;
        string from, to;
        try
        {
            from = LinkPaths.Normalize(Path.GetFullPath(source.Text.Trim().Trim('"')));
            to = LinkPaths.Normalize(Path.GetFullPath(destination.Text.Trim().Trim('"')));
        }
        catch (Exception ex) { Warn("路徑無效", ex.Message); return; }

        string? refusal;
        try { refusal = PathGuard.CheckSource(from) ?? PathGuard.CheckDestination(to, from); }
        catch (Exception ex) { refusal = ex.Message; }
        if (refusal is not null) { Warn("無法搬移", refusal); return; }

        SetBusy(true);
        var token = cts!.Token;
        try
        {
            ShowStage("掃描來源…");
            var counter = new Progress<int>(n => progressLabel.Text = $"掃描來源… 已找到 {n:N0} 個項目");
            var manifest = await Task.Run(() => TreeScanner.Scan(from, token, n => ((IProgress<int>)counter).Report(n)), token);
            Log($"來源：{manifest.FileCount:N0} 個檔案、{manifest.DirectoryCount:N0} 個資料夾、{manifest.LinkCount:N0} 個連結，共 {AppInfo.FormatBytes(manifest.TotalBytes)}。");

            var drive = new DriveInfo(Path.GetPathRoot(to)!);
            if (drive.AvailableFreeSpace < manifest.TotalBytes + SpaceMargin)
            {
                Warn("空間不足", $"新目錄所在磁碟只剩 {AppInfo.FormatBytes(drive.AvailableFreeSpace)}，需要 {AppInfo.FormatBytes(manifest.TotalBytes + SpaceMargin)}（含 256 MB 緩衝）。");
                return;
            }

            if (!await ConfirmNoLocksAsync(manifest, token)) return;

            var link = linkType.SelectedIndex == 0 ? LinkKind.Junction : LinkKind.SymbolicLink;
            var answer = MessageBox.Show(this,
                $"即將搬移：\r\n{from}\r\n→ {to}\r\n\r\n"
                + $"{manifest.FileCount:N0} 個檔案，共 {AppInfo.FormatBytes(manifest.TotalBytes)}\r\n"
                + $"連結方式：{linkType.Text}\r\n驗證：{(verifyContent.Checked ? "檔案清單、大小與 SHA-256 內容" : "檔案清單與大小")}\r\n\r\n"
                + "AppRelo 會先完整複製並驗證，再把原目錄改名為備份，最後建立連結。複製或驗證失敗時會自動刪除副本，原目錄不受影響。\r\n\r\n"
                + (PathGuard.VersionedFolderWarning(from) is { } updateWarning ? $"⚠ 更新相容性提醒：{updateWarning}\r\n\r\n" : "")
                + "請確認程式已關閉。要開始嗎？",
                "確認搬移", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) { Log("已取消搬移。"); return; }

            var request = new MigrationRequest(from, to, link, verifyContent.Checked,
                BeforeSwitch: () => Invoke(() => cancelButton.Enabled = false));
            var record = await Task.Run(() => migration.Run(request, ProgressSink(), token));
            MessageBox.Show(this,
                $"搬移完成。\r\n\r\n原路徑：{record.Source}\r\n已連到：{record.Target}\r\n備份：{record.Backup}\r\n\r\n請先開啟程式確認正常，再到「紀錄與還原」刪除備份釋放空間。",
                "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            source.Clear();
            destination.Clear();
        }
        catch (OperationCanceledException) { Log("已取消。原目錄沒有任何變動。"); }
        catch (Exception ex) { Log("失敗：" + ex.Message); Warn("搬移失敗", ex.Message); }
        finally
        {
            SetBusy(false);
            RefreshHistory();
        }
    }

    /// <summary>Lists programs that hold files open and lets the user close them and retry. Returns false to stop.</summary>
    private async Task<bool> ConfirmNoLocksAsync(TreeManifest manifest, CancellationToken token)
    {
        while (true)
        {
            ShowStage("檢查是否有程式正在使用這些檔案…");
            var processes = await Task.Run(() => LockCheck.Find(manifest), token);
            if (processes is null)
            {
                Log("無法確認是否有程式正在使用這些檔案。");
                return MessageBox.Show(this, "Windows 無法確認是否有程式正在使用這個資料夾的檔案。\r\n\r\n請自行確認相關程式都已關閉。要繼續嗎？",
                    "無法檢查檔案使用狀態", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            }
            if (processes.Count == 0) return true;
            string list = string.Join("\r\n", processes.Take(10).Select(p => $"• {p.Name}（PID {p.Pid}）"));
            if (processes.Count > 10) list += $"\r\n…還有 {processes.Count - 10} 個";
            Log("以下程式正在使用來源檔案：" + string.Join("、", processes.Select(p => p.Name)));
            var answer = MessageBox.Show(this, $"以下程式正在使用這個資料夾裡的檔案：\r\n\r\n{list}\r\n\r\n請關閉它們後按「重試」。AppRelo 不會自動結束任何程式。",
                "檔案使用中", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.Retry) { Log("已取消搬移。"); return false; }
        }
    }

    // ------------------------------------------------------------------ history actions

    private OperationRecord? Selected => history.SelectedItems.Count == 1 ? history.SelectedItems[0].Tag as OperationRecord : null;

    private async Task RollbackAsync()
    {
        if (busy || Selected is not { } r) return;
        var state = RecoveryService.Inspect(r);
        if (state != LinkHealth.Ok) { Warn("無法還原", RecoveryService.Describe(state)); return; }

        RollbackMode mode;
        if (RecoveryService.BackupAvailable(r))
        {
            var choice = MessageBox.Show(this,
                $"要怎麼還原「{r.Source}」？\r\n\r\n"
                + "是：從新目錄複製回來。會保留搬移之後的變更（例如更新、設定、存檔），比較慢，原磁碟需要足夠空間。\r\n\r\n"
                + "否：用搬移前的備份還原。很快，但搬移之後的變更會遺失。\r\n\r\n"
                + "兩種方式都會保留新目錄，確認後可再按「刪除新目錄副本」。請先關閉程式。",
                "選擇還原方式", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);
            if (choice == DialogResult.Cancel) return;
            mode = choice == DialogResult.Yes ? RollbackMode.FromTarget : RollbackMode.FromBackup;
        }
        else
        {
            var answer = MessageBox.Show(this, $"備份已刪除，將從新目錄把資料複製回「{r.Source}」，新目錄會保留。請先關閉程式。要繼續嗎？",
                "還原", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            mode = RollbackMode.FromTarget;
        }

        SetBusy(true);
        var token = cts!.Token;
        try
        {
            ShowStage("掃描新目錄…");
            var manifest = await Task.Run(() => TreeScanner.Scan(r.Target, token), token);
            if (mode == RollbackMode.FromTarget)
            {
                var drive = new DriveInfo(Path.GetPathRoot(r.Source)!);
                if (drive.AvailableFreeSpace < manifest.TotalBytes + SpaceMargin)
                {
                    Warn("空間不足", $"原磁碟只剩 {AppInfo.FormatBytes(drive.AvailableFreeSpace)}，需要 {AppInfo.FormatBytes(manifest.TotalBytes + SpaceMargin)}。可改用備份還原。");
                    return;
                }
            }
            if (!await ConfirmNoLocksAsync(manifest, token)) return;
            await Task.Run(() => recovery.Rollback(r, mode, ProgressSink(), token), token);
            MessageBox.Show(this, $"已還原「{r.Source}」。\r\n\r\n新目錄「{r.Target}」仍保留，確認程式正常後可在紀錄中刪除。", "還原完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) { Log("已取消還原，沒有任何變動。"); }
        catch (Exception ex) { Log("還原失敗：" + ex.Message); Warn("還原失敗", ex.Message); }
        finally { SetBusy(false); RefreshHistory(); }
    }

    private async Task DeleteBackupAsync()
    {
        if (busy || Selected is not { } r) return;
        string after = r.Status == OperationStatus.Completed ? "刪除後若要還原，只能從新目錄複製回來。" : "原目錄已還原，這份備份已用不到。";
        if (!ConfirmDanger($"確定要永久刪除備份嗎？\r\n\r\n{r.Backup}\r\n\r\n{after}")) return;
        await RunSimpleAsync("刪除備份", () => recovery.DeleteBackup(r));
    }

    private async Task DeleteTargetAsync()
    {
        if (busy || Selected is not { } r) return;
        if (!ConfirmDanger($"確定要永久刪除新目錄的副本嗎？\r\n\r\n{r.Target}\r\n\r\n原目錄已還原在「{r.Source}」。")) return;
        await RunSimpleAsync("刪除新目錄副本", () => recovery.DeleteTarget(r));
    }

    private async Task RecoverAsync()
    {
        if (busy || Selected is not { } r) return;
        var plan = recovery.PlanInterrupted(r);
        if (plan.Execute is null) { MessageBox.Show(this, plan.Description, "處理中斷", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (!ConfirmDanger(plan.Description + "\r\n\r\n要執行嗎？")) return;
        await RunSimpleAsync("處理中斷", () => plan.Execute(Log));
    }

    private async Task RunSimpleAsync(string name, Action action)
    {
        SetBusy(true, cancellable: false);
        try
        {
            ShowStage(name + "中…");
            await Task.Run(action);
        }
        catch (Exception ex) { Log($"{name}失敗：{ex.Message}"); Warn(name + "失敗", ex.Message); }
        finally { SetBusy(false); RefreshHistory(); }
    }

    private void InspectSelected()
    {
        if (Selected is not { } r) return;
        string backup = RecoveryService.BackupAvailable(r) ? $"備份存在：{r.Backup}" : "備份：已刪除或不存在";
        string link = r.Status is OperationStatus.Completed or OperationStatus.Interrupted
            ? RecoveryService.Describe(RecoveryService.Inspect(r))
            : $"這筆紀錄的狀態是「{Journal.StatusName(r.Status)}」。原路徑{(Directory.Exists(r.Source) ? "存在" : "不存在")}。";
        MessageBox.Show(this, $"{link}\r\n\r\n{backup}\r\n新目錄{(Directory.Exists(r.Target) ? "存在" : "不存在")}：{r.Target}", "檢查連結", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static void OpenInExplorer(string path)
    {
        if (!Directory.Exists(path)) return;
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        start.ArgumentList.Add(path);
        Process.Start(start)?.Dispose();
    }

    // ------------------------------------------------------------------ state

    private void LoadJournal()
    {
        try { journal.Load(Log); journalReady = true; }
        catch (Exception ex)
        {
            Log($"無法讀取紀錄檔「{journal.FilePath}」：{ex.Message}");
            Warn("無法讀取紀錄檔", $"「{journal.FilePath}」無法讀取，為了不覆蓋既有紀錄，這次不能搬移或還原。\r\n\r\n{ex.Message}");
        }
        SetBusy(false);
        Log($"AppRelo {AppInfo.Version}。紀錄檔：{journal.FilePath}");
        RefreshHistory();
        int interrupted = journal.Operations.Count(o => o.Status == OperationStatus.Interrupted);
        if (interrupted > 0)
        {
            tabs.SelectedTab = historyPage;
            MessageBox.Show(this, $"有 {interrupted} 筆搬移上次沒有正常結束。請在「紀錄與還原」選取它，按「處理中斷」。", "需要處理", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RefreshHistory()
    {
        Guid? selectedId = Selected?.Id;
        history.BeginUpdate();
        history.Items.Clear();
        foreach (var r in journal.Operations)
        {
            string backup = r.Status is OperationStatus.Completed or OperationStatus.RolledBack
                ? (RecoveryService.BackupAvailable(r) ? "保留" : "已刪除") : "—";
            var item = new ListViewItem([
                r.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                Journal.StatusName(r.Status),
                r.Source,
                r.Target,
                r.TotalBytes > 0 ? AppInfo.FormatBytes(r.TotalBytes) : "",
                backup,
                r.LastError ?? "",
            ]) { Tag = r };
            if (r.Status == OperationStatus.Interrupted) item.ForeColor = Color.Firebrick;
            history.Items.Add(item);
            if (r.Id == selectedId) item.Selected = true;
        }
        history.EndUpdate();
        UpdateHistoryButtons();
        appsDirty = true; // a move or rollback changes which programs are already moved
    }

    private void UpdateHistoryButtons()
    {
        var r = Selected;
        bool idle = !busy && journalReady && r is not null;
        rollbackButton.Enabled = idle && r!.Status == OperationStatus.Completed;
        deleteBackupButton.Enabled = idle && (r!.Status is OperationStatus.Completed or OperationStatus.RolledBack) && RecoveryService.BackupAvailable(r);
        deleteTargetButton.Enabled = idle && r!.Status == OperationStatus.RolledBack && !r.TargetDeleted && Directory.Exists(r.Target);
        recoverButton.Enabled = idle && r!.Status == OperationStatus.Interrupted;
        inspectButton.Enabled = r is not null;
        openSourceButton.Enabled = r is not null && Directory.Exists(r.Source);
        openTargetButton.Enabled = r is not null && Directory.Exists(r.Target);
        refreshButton.Enabled = !busy;
    }

    private void SetBusy(bool value, bool cancellable = true)
    {
        busy = value;
        if (value) { cts?.Dispose(); cts = new CancellationTokenSource(); }
        migrateButton.Enabled = !value && journalReady;
        cancelButton.Enabled = value && cancellable;
        source.ReadOnly = destination.ReadOnly = value;
        linkType.Enabled = verifyContent.Enabled = !value;
        UpdateAppButtons();
        if (!value)
        {
            progressBar.Style = ProgressBarStyle.Continuous;
            progressBar.Value = 0;
            progressLabel.Text = "";
        }
        UpdateHistoryButtons();
    }

    private void ShowStage(string text)
    {
        progressBar.Style = ProgressBarStyle.Marquee;
        progressLabel.Text = text;
    }

    private IProgress<ProgressInfo> ProgressSink() => new Progress<ProgressInfo>(p =>
    {
        if (p.Stage.StartsWith("切換", StringComparison.Ordinal)) cancelButton.Enabled = false;
        if (p.Total <= 0) { ShowStage(p.Stage + "…"); return; }
        progressBar.Style = ProgressBarStyle.Continuous;
        progressBar.Value = (int)Math.Clamp(p.Done * 1000 / p.Total, 0, 1000);
        progressLabel.Text = $"{p.Stage}：{AppInfo.FormatBytes(p.Done)} / {AppInfo.FormatBytes(p.Total)}（{p.FilesDone:N0} / {p.FilesTotal:N0} 個檔案）";
    });

    private void Log(string message)
    {
        AppLog.Write(message);
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => AppendLog(message)); return; }
        AppendLog(message);
    }

    private void AppendLog(string message) => log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\r\n");

    private void Warn(string title, string message) => MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private bool ConfirmDanger(string message) =>
        MessageBox.Show(this, message, "請確認", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
}
