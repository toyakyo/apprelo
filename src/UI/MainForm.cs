using System.Diagnostics;
using AppRelo.Core;

namespace AppRelo.UI;

internal sealed partial class MainForm : Form
{
    private const long SpaceMargin = 256L * 1024 * 1024;

    private readonly Journal journal = new();
    private readonly DriveStripArea driveArea = new();
    private DriveStrip driveStrip => driveArea.Strip;
    private readonly MigrationService migration;
    private readonly RecoveryService recovery;
    private CancellationTokenSource? cts;
    private bool busy;
    private bool journalReady;

    // Move tab
    private readonly TextBox source = new() { Dock = DockStyle.Fill, PlaceholderText = Loc.T(@"例：C:\Program Files\SomeApp") };
    private readonly TextBox destination = new() { Dock = DockStyle.Fill, PlaceholderText = Loc.T(@"例：D:\Apps\SomeApp（必須尚不存在，會自動建立）") };
    private readonly ComboBox linkType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly CheckBox verifyContent = new() { Text = Loc.T("逐檔比對內容（SHA-256，較慢但最確實，建議保持勾選）"), AutoSize = true };
    private readonly Button migrateButton = new() { Text = Loc.T("開始搬移"), AutoSize = true, Enabled = false };
    private readonly Button cancelButton = new() { Text = Loc.T("取消"), AutoSize = true, Enabled = false };
    private readonly ProgressBar progressBar = new() { Dock = DockStyle.Fill, Maximum = 1000, Height = 22 };
    private readonly Label progressLabel = new() { AutoSize = true, Text = "" };

    // History tab
    private readonly HeaderlessTabControl tabs = new() { Dock = DockStyle.Fill };
    private HeaderBar header = null!;
    private readonly TabPage movePage = new(Loc.T("搬移"));
    private readonly TabPage historyPage = new(Loc.T("紀錄與還原"));
    private readonly ListView history = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    private readonly Button rollbackButton = new() { Text = Loc.T("還原"), AutoSize = true };
    private readonly Button deleteBackupButton = new() { Text = Loc.T("刪除備份"), AutoSize = true };
    private readonly Button deleteTargetButton = new() { Text = Loc.T("刪除新目錄副本"), AutoSize = true };
    private readonly Button recoverButton = new() { Text = Loc.T("處理中斷"), AutoSize = true };
    private readonly Button upgradeLinkButton = new() { Text = Loc.T("升級連結"), AutoSize = true };
    private readonly Button inspectButton = new() { Text = Loc.T("檢查連結"), AutoSize = true };
    private readonly Button openSourceButton = new() { Text = Loc.T("開啟原路徑"), AutoSize = true };
    private readonly Button openTargetButton = new() { Text = Loc.T("開啟新目錄"), AutoSize = true };
    private readonly Button refreshButton = new() { Text = Loc.T("重新整理"), AutoSize = true };

    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Theme.Pick(Color.White, SystemColors.Window), BorderStyle = BorderStyle.FixedSingle };

    public MainForm()
    {
        migration = new MigrationService(journal, Log);
        recovery = new RecoveryService(journal, Log);

        Text = Loc.F("AppRelo {0} — 應用程式目錄搬移助手", AppInfo.Version);
        Font = new Font("Microsoft JhengHei UI", 9F);
        MinimumSize = new Size(820, 600);
        RestoreWindow();
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch (Exception) { /* keep the default icon */ }

        appsPage.Controls.Add(BuildAppsPage());
        movePage.Controls.Add(BuildMovePage());
        historyPage.Controls.Add(BuildHistoryPage());
        tabs.TabPages.Add(appsPage);
        tabs.TabPages.Add(movePage);
        updatePage.Controls.Add(BuildUpdatePage());
        tabs.TabPages.Add(historyPage);
        tabs.TabPages.Add(updatePage);
        tabs.Appearance = TabAppearance.Normal;
        header = new HeaderBar(Icon);
        header.SetTabs(tabs.TabPages.Cast<TabPage>().Select(p => p.Text));
        header.SelectedChanged += (_, _) => tabs.SelectedIndex = header.SelectedIndex;
        tabs.SelectedIndexChanged += (_, _) => header.SelectedIndex = tabs.SelectedIndex;
        tabs.SelectedIndexChanged += async (_, _) => { if (tabs.SelectedTab == appsPage && appsDirty) await LoadAppsAsync(); };

        var logGroup = new GroupBox { Text = Loc.T("紀錄"), Dock = DockStyle.Fill, Padding = new Padding(8) };
        logGroup.Controls.Add(log);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        root.Controls.Add(BuildTopRow(), 0, 0);
        root.Controls.Add(tabs, 0, 1);
        root.Controls.Add(logGroup, 0, 2);
        Controls.Add(root);
        Controls.Add(header);
        BackColor = PageBack;
        foreach (TabPage page in tabs.TabPages) page.BackColor = PageBack;
        HandleCreated += (_, _) => HeaderBar.ApplyTitleBar(this);

        FormClosing += (_, e) =>
        {
            if (!busy) { SaveSettings(); return; }
            e.Cancel = true;
            MessageBox.Show(this, Loc.T("作業進行中。請先按「取消」或等它完成再關閉。"), "AppRelo", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        StyleButtons();
        ButtonStyle.NeutralAll(this);
        Shown += async (_, _) => { LoadJournal(); await LoadAppsAsync(); _ = ScanSiblingVersionsAsync(); await CheckForUpdateOnStartAsync(); };
    }

    // ------------------------------------------------------------------ colours

    private static readonly Color PageBack = Theme.Pick(Color.FromArgb(244, 246, 249), SystemColors.Control);
    private static readonly Color Accent = Color.FromArgb(15, 108, 189);
    private static readonly Color IconColor = Theme.Pick(Color.FromArgb(50, 50, 50), SystemColors.ControlText);
    private static readonly Color IconDisabledColor = Theme.Pick(Color.FromArgb(160, 160, 160), SystemColors.GrayText);

    /// <summary>The main actions are blue, the destructive ones red, so they stand out from the neutral buttons.</summary>
    private void StyleButtons()
    {
        MakePrimary(migrateButton);
        MakeIconButton(appsRefreshButton, Loc.T("重新整理已安裝程式清單"), ToolIcons.Refresh, IconColor, IconDisabledColor, primary: false);
        MakeIconButton(repairIconsButton, Loc.T("修復圖示：重新尋找沒有圖示（或只有通用圖示）的程式圖示"), ToolIcons.Picture, IconColor, IconDisabledColor, primary: false);
        MakeIconButton(moveAppButton, Loc.T("搬移這個程式…（先選取程式，再選擇要放到哪個磁碟）"), ToolIcons.Move, Theme.Pick(Color.White, SystemColors.ControlText), Theme.Pick(Color.FromArgb(130, 134, 140), SystemColors.GrayText), primary: true);
        if (!Theme.HighContrast) foreach (var button in new[] { deleteBackupButton, deleteTargetButton }) button.ForeColor = Color.FromArgb(176, 32, 32);
    }

    private readonly ToolTip toolTips = new();

    /// <summary>An icon-only toolbar button: the icon is redrawn grey when the button is disabled, and the tooltip names the action.</summary>
    private void MakeIconButton(Button button, string tip, Func<Color, int, Bitmap> draw, Color enabledColor, Color disabledColor, bool primary)
    {
        int icon = (int)Math.Round(20 * DeviceDpi / 96.0);
        button.AutoSize = false;
        button.Size = new Size((int)Math.Round(40 * DeviceDpi / 96.0), (int)Math.Round(30 * DeviceDpi / 96.0));
        button.Text = "";
        button.ImageAlign = ContentAlignment.MiddleCenter;
        button.Margin = new Padding(6, 2, 3, 2);
        button.AccessibleName = tip;
        toolTips.SetToolTip(button, tip);
        if (primary && !Theme.HighContrast) { button.FlatStyle = FlatStyle.Flat; button.FlatAppearance.BorderSize = 0; }
        void Paint()
        {
            var old = button.Image;
            button.Image = draw(button.Enabled ? enabledColor : disabledColor, icon);
            old?.Dispose();
            if (primary && !Theme.HighContrast) button.BackColor = button.Enabled ? Accent : Color.FromArgb(214, 218, 224);
        }
        button.EnabledChanged += (_, _) => Paint();
        Paint();
    }

    private static void MakePrimary(Button button)
    {
        button.Padding = new Padding(10, 2, 10, 2);
        // Both fonts are made once and released with the button; making a new one on every enable/disable leaked GDI handles.
        var regular = button.Font;
        var bold = new Font(regular, FontStyle.Bold);
        button.Disposed += (_, _) => bold.Dispose();
        if (Theme.HighContrast)
        {
            // Keep the system button and colours; bold alone marks it as the main action.
            button.Font = bold;
            return;
        }
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        void Paint()
        {
            button.BackColor = button.Enabled ? Accent : Color.FromArgb(214, 218, 224);
            button.ForeColor = button.Enabled ? Color.White : Color.FromArgb(130, 134, 140);
            button.Font = button.Enabled ? bold : regular;
        }
        button.EnabledChanged += (_, _) => Paint();
        Paint();
    }

    /// <summary>
    /// Starts a new copy and closes this one. Application.Restart would start the copy while this one still holds the
    /// single-instance lock, so it would report "already running" and quit; the argument makes it wait for the lock instead.
    /// </summary>
    private void RestartApp()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null) { Application.Restart(); return; }
        try { Process.Start(new ProcessStartInfo(exe, Program.RestartArgument) { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex)
        {
            Warn(Loc.T("語言"), ex.Message);
            return;
        }
        Close();
    }

    // ------------------------------------------------------------------ layout

    /// <summary>The drive cards on the left and the language box on the right.</summary>
    private Control BuildTopRow()
    {
        var languageBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        languageBox.Items.AddRange(Loc.LanguageNames);
        languageBox.SelectedIndex = Math.Max(0, Array.IndexOf(Loc.LanguageCodes, settings.Language));
        languageBox.SelectedIndexChanged += (_, _) =>
        {
            string code = Loc.LanguageCodes[languageBox.SelectedIndex];
            if (code == settings.Language) return;
            settings.Language = code;
            settings.Save();
            if (busy)
            {
                MessageBox.Show(this, Loc.T("語言變更會在重新啟動 AppRelo 後生效。目前有作業進行中，請等它完成後再重新啟動。"), Loc.T("語言"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var restart = MessageBox.Show(this, Loc.T("語言變更需要重新啟動 AppRelo 才會生效。\r\n\r\n要現在關閉並重新啟動嗎？"), Loc.T("語言"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (restart == DialogResult.Yes) RestartApp();
        };
        var languagePanel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Top | AnchorStyles.Right, Margin = new Padding(0) };
        languagePanel.Controls.Add(new Label { Text = Loc.T("語言"), AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
        languagePanel.Controls.Add(languageBox);

        // The drive area keeps its own height (at most two rows, then it scrolls); this row follows it, with the language box at the right.
        var row = new Panel { Dock = DockStyle.Fill, Height = 80, Margin = new Padding(0), Padding = new Padding(0, 0, languagePanel.PreferredSize.Width + 8, 0) };
        languagePanel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        languagePanel.Location = new Point(Math.Max(0, row.Width - languagePanel.PreferredSize.Width), 0);
        driveStrip.CreateProgramFoldersRequested += CreateProgramFolders;
        driveStrip.DrivesChanged += () => _ = CheckOfflineTargetsAsync();
        row.Controls.Add(languagePanel);
        row.Controls.Add(driveArea);
        driveArea.Location = new Point(0, 0);
        driveArea.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        void FitRow() { row.Height = Math.Max(languagePanel.Height, driveArea.Height); }
        driveArea.SizeChanged += (_, _) => FitRow();
        row.Resize += (_, _) => driveArea.Width = Math.Max(100, row.Width - row.Padding.Right);
        FitRow();
        return row;
    }

    private Control BuildMovePage()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 9, AutoScroll = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < 8; i++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        grid.Controls.Add(FieldLabel(Loc.T("原始目錄")), 0, 0);
        grid.Controls.Add(source, 1, 0);
        grid.Controls.Add(BrowseSourceButton(), 2, 0);

        grid.Controls.Add(FieldLabel(Loc.T("新目錄")), 0, 1);
        grid.Controls.Add(destination, 1, 1);
        grid.Controls.Add(BrowseDestinationButton(), 2, 1);

        grid.Controls.Add(FieldLabel(Loc.T("連結方式")), 0, 2);
        linkType.Items.AddRange([Loc.T("Junction（建議）"), Loc.T("目錄 symbolic link")]);
        linkType.SelectedIndex = 0;
        grid.Controls.Add(linkType, 1, 2);

        verifyContent.Checked = settings.VerifyContent;
        grid.Controls.Add(verifyContent, 1, 3);

        var hint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(820, 0),
            ForeColor = SystemColors.GrayText,
            Text = Loc.T("搬移前請關閉目標程式。若程式有官方的搬移或重新安裝功能，請優先使用。搬移後可以選擇更新登錄檔中指向原路徑的設定（每一項都要你確認）；")
                 + Loc.T("Windows、ProgramData、使用者資料夾與系統元件會被拒絕。原目錄會改名保留為備份，確認程式正常後再到「紀錄與還原」刪除。"),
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
        cancelButton.Click += (_, _) => { cts?.Cancel(); cancelButton.Enabled = false; Log(Loc.T("正在取消…")); };
        return grid;
    }

    private Control BuildHistoryPage()
    {
        history.Columns.Add(Loc.T("程式"), 150);
        history.Columns.Add(Loc.T("時間"), 130);
        history.Columns.Add(Loc.T("狀態"), 90);
        history.Columns.Add(Loc.T("原路徑"), 230);
        history.Columns.Add(Loc.T("新目錄"), 230);
        history.Columns.Add(Loc.T("大小"), 80, HorizontalAlignment.Right);
        history.Columns.Add(Loc.T("備份"), 60);
        history.Columns.Add(Loc.T("說明"), 300);
        ColumnFit.Attach(history);
        CellToolTip.Attach(history);
        history.SelectedIndexChanged += (_, _) => UpdateHistoryButtons();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        buttons.Controls.AddRange([rollbackButton, deleteBackupButton, deleteTargetButton, recoverButton, upgradeLinkButton, registryUpdateButton, registryRestoreButton, siblingsButton, inspectButton, openSourceButton, openTargetButton, refreshButton]);
        InitRegistryButtons();

        rollbackButton.Click += async (_, _) => await RollbackAsync();
        deleteBackupButton.Click += async (_, _) => await DeleteBackupAsync();
        deleteTargetButton.Click += async (_, _) => await DeleteTargetAsync();
        recoverButton.Click += async (_, _) => await RecoverAsync();
        upgradeLinkButton.Click += async (_, _) => await UpgradeLinkAsync();
        inspectButton.Click += (_, _) => InspectSelected();
        openSourceButton.Click += (_, _) => { if (Selected is { } r) OpenInExplorer(r.Source); };
        openTargetButton.Click += (_, _) => { if (Selected is { } r) OpenInExplorer(r.CurrentTarget); };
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
        var button = new Button { Text = Loc.T("瀏覽…"), AutoSize = true };
        button.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = Loc.T("選擇要搬移的程式資料夾"), UseDescriptionForTitle = true };
            if (Directory.Exists(source.Text)) dialog.SelectedPath = source.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) source.Text = dialog.SelectedPath;
        };
        return button;
    }

    private Button BrowseDestinationButton()
    {
        var button = new Button { Text = Loc.T("瀏覽…"), AutoSize = true };
        button.Click += (_, _) => PickDestination();
        return button;
    }

    /// <summary>Asks for the parent folder and fills in a destination named like the source. Returns false if cancelled.</summary>
    private bool PickDestination(string? startIn = null)
    {
        using var dialog = new FolderBrowserDialog { Description = Loc.T("選擇要放到哪個資料夾底下（會在裡面建立和原目錄同名的資料夾）"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (startIn is not null && Directory.Exists(startIn)) dialog.SelectedPath = startIn;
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
        catch (Exception ex) { Warn(Loc.T("路徑無效"), ex.Message); return; }

        string? refusal;
        try { refusal = PathGuard.CheckSource(from) ?? PathGuard.CheckDestination(to, from); }
        catch (Exception ex) { refusal = ex.Message; }
        if (refusal is not null) { Warn(Loc.T("無法搬移"), refusal); return; }

        SetBusy(true);
        var token = cts!.Token;
        try
        {
            ShowStage(Loc.T("掃描來源…"));
            var counter = new Progress<int>(n => progressLabel.Text = Loc.F("掃描來源… 已找到 {0:N0} 個項目", n));
            var manifest = await Task.Run(() => TreeScanner.Scan(from, token, n => ((IProgress<int>)counter).Report(n)), token);
            Log(Loc.F("來源：{0:N0} 個檔案、{1:N0} 個資料夾、{2:N0} 個連結，共 {3}。", manifest.FileCount, manifest.DirectoryCount, manifest.LinkCount, AppInfo.FormatBytes(manifest.TotalBytes)));

            var drive = new DriveInfo(Path.GetPathRoot(to)!);
            if (drive.AvailableFreeSpace < manifest.TotalBytes + SpaceMargin)
            {
                Warn(Loc.T("空間不足"), Loc.F("新目錄所在磁碟只剩 {0}，需要 {1}（含 256 MB 緩衝）。", AppInfo.FormatBytes(drive.AvailableFreeSpace), AppInfo.FormatBytes(manifest.TotalBytes + SpaceMargin)));
                return;
            }

            if (!await ConfirmNoLocksAsync(manifest, token)) return;

            var link = linkType.SelectedIndex == 0 ? LinkKind.Junction : LinkKind.SymbolicLink;
            var answer = MessageBox.Show(this,
                Loc.F("即將搬移：\r\n{0}\r\n→ {1}\r\n\r\n", from, to)
                + Loc.F("{0:N0} 個檔案，共 {1}\r\n", manifest.FileCount, AppInfo.FormatBytes(manifest.TotalBytes))
                + Loc.F("連結方式：{0}\r\n驗證：{1}\r\n\r\n", linkType.Text, (verifyContent.Checked ? Loc.T("檔案清單、大小與 SHA-256 內容") : Loc.T("檔案清單與大小")))
                + Loc.T("AppRelo 會先完整複製並驗證，再把原目錄改名為備份，最後建立連結。複製或驗證失敗時會自動刪除副本，原目錄不受影響。\r\n\r\n")
                + (DriveRules.IsExternal(Path.GetPathRoot(to) ?? "") ? Loc.T("⚠ 目的磁碟是外接磁碟（USB 等）：拔除後，搬到這裡的程式會無法使用。\r\n\r\n") : "")
                + (PathGuard.VersionedFolderWarning(from) is { } updateWarning ? Loc.F("⚠ 更新相容性提醒：{0}\r\n\r\n", updateWarning) : "")
                + Loc.T("請確認程式已關閉。要開始嗎？"),
                Loc.T("確認搬移"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) { Log(Loc.T("已取消搬移。")); return; }

            var request = new MigrationRequest(from, to, link, verifyContent.Checked,
                BeforeSwitch: () => Invoke(() => cancelButton.Enabled = false),
                ConfirmAclProblems: report => ConfirmAclProblems(report, Loc.T("搬移作業")),
                AppName: chosenAppLocation.Length > 0 && LinkPaths.SamePath(chosenAppLocation, from) ? chosenAppName : "");
            var sink = ProgressSink(); // created here so Progress<T> captures the UI thread and reports back on it
            var record = await Task.Run(() => migration.Run(request, sink, token));
            source.Clear();
            destination.Clear();
            await OfferDeleteBackupAsync(record);
            await OfferRegistryUpdateAsync(record);
        }
        catch (OperationCanceledException) { Log(Loc.T("已取消。原目錄沒有任何變動。")); }
        catch (Exception ex) { Log(Loc.T("失敗：") + ex.Message); Warn(Loc.T("搬移失敗"), ex.Message); }
        finally
        {
            SetBusy(false);
            RefreshHistory();
        }
    }

    /// <summary>Asks (from the worker thread) whether to go on when some permissions could not be copied.</summary>
    private bool ConfirmAclProblems(CopyReport report, string action) => (bool)Invoke(new Func<bool>(() =>
        MessageBox.Show(this,
            Loc.F("有 {0:N0} 個項目的權限無法複製，例如：\r\n\r\n{1}\r\n\r\n", report.AclFailures, string.Join("\r\n", report.AclSamples.Take(5)))
            + Loc.T("若繼續，這些項目在新位置的存取權限會和原本不同，程式可能無法正常讀寫。\r\n\r\n")
            + Loc.F("要繼續{0}嗎？選「否」會取消，原目錄不受影響。", action),
            Loc.T("權限無法完整複製"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes));

    /// <summary>After a successful move: asks the user to try the program, then whether to delete the backup right away.</summary>
    private async Task OfferDeleteBackupAsync(OperationRecord record)
    {
        var answer = MessageBox.Show(this,
            Loc.F("搬移完成。\r\n\r\n原路徑：{0}\r\n已連到：{1}\r\n備份：{2}\r\n\r\n", record.Source, record.Target, record.Backup)
            + Loc.T("請現在開啟這個程式，確認它可以正常執行。\r\n\r\n確認沒問題後，是否直接刪除備份以釋放原磁碟的空間？\r\n")
            + Loc.T("是：永久刪除備份（之後若要還原，只能從新目錄複製回來）\r\n")
            + Loc.T("否：先保留備份，之後可到「紀錄與還原」再刪除"),
            Loc.T("搬移完成"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) { Log(Loc.T("備份已保留，確認程式正常後可到「紀錄與還原」刪除。")); return; }
        ShowStage(Loc.T("刪除備份…"));
        try { await Task.Run(() => recovery.DeleteBackup(record)); }
        catch (Exception ex)
        {
            Log(Loc.T("刪除備份失敗：") + ex.Message);
            Warn(Loc.T("刪除備份失敗"), ex.Message + Loc.T("\r\n\r\n備份仍保留，可到「紀錄與還原」再試。"));
        }
    }

    /// <summary>Lists programs that hold files open and lets the user close them and retry. Returns false to stop.</summary>
    private async Task<bool> ConfirmNoLocksAsync(TreeManifest manifest, CancellationToken token)
    {
        while (true)
        {
            ShowStage(Loc.T("檢查是否有程式正在使用這些檔案…"));
            var processes = await Task.Run(() => LockCheck.Find(manifest, token), token);
            if (processes is null)
            {
                Log(Loc.T("無法確認是否有程式正在使用這些檔案。"));
                return MessageBox.Show(this, Loc.T("Windows 無法確認是否有程式正在使用這個資料夾的檔案。\r\n\r\n請自行確認相關程式都已關閉。要繼續嗎？"),
                    Loc.T("無法檢查檔案使用狀態"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            }
            if (processes.Count == 0) return true;
            string list = string.Join("\r\n", processes.Take(10).Select(p => Loc.F("• {0}（PID {1}）", p.Name, p.Pid)));
            if (processes.Count > 10) list += Loc.F("\r\n…還有 {0} 個", processes.Count - 10);
            Log(Loc.T("以下程式正在使用來源檔案：") + string.Join(Loc.T("、"), processes.Select(p => p.Name)));
            var answer = MessageBox.Show(this, Loc.F("以下程式正在使用這個資料夾裡的檔案：\r\n\r\n{0}\r\n\r\n請關閉它們後按「重試」。AppRelo 不會自動結束任何程式。", list),
                Loc.T("檔案使用中"), MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.Retry) { Log(Loc.T("已取消搬移。")); return false; }
        }
    }

    // ------------------------------------------------------------------ history actions

    private OperationRecord? Selected => history.SelectedItems.Count == 1 ? history.SelectedItems[0].Tag as OperationRecord : null;

    private async Task RollbackAsync()
    {
        if (busy || Selected is not { } r) return;
        var state = RecoveryService.Inspect(r);
        if (state != LinkHealth.Ok) { Warn(Loc.T("無法還原"), RecoveryService.Describe(state)); return; }

        RollbackMode mode;
        if (RecoveryService.BackupAvailable(r))
        {
            var choice = MessageBox.Show(this,
                Loc.F("要怎麼還原「{0}」？\r\n\r\n", r.Source)
                + Loc.T("是：從新目錄複製回來。會保留搬移之後的變更（例如更新、設定、存檔），比較慢，原磁碟需要足夠空間。\r\n\r\n")
                + Loc.T("否：用搬移前的備份還原。很快，但搬移之後的變更會遺失。\r\n\r\n")
                + Loc.T("兩種方式都會保留新目錄，確認後可再按「刪除新目錄副本」。請先關閉程式。"),
                Loc.T("選擇還原方式"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);
            if (choice == DialogResult.Cancel) return;
            mode = choice == DialogResult.Yes ? RollbackMode.FromTarget : RollbackMode.FromBackup;
        }
        else
        {
            var answer = MessageBox.Show(this, Loc.F("備份已刪除，將從新目錄把資料複製回「{0}」，新目錄會保留。請先關閉程式。要繼續嗎？", r.Source),
                Loc.T("還原"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            mode = RollbackMode.FromTarget;
        }

        SetBusy(true);
        var token = cts!.Token;
        try
        {
            ShowStage(Loc.T("掃描新目錄…"));
            var manifest = await Task.Run(() => TreeScanner.Scan(r.DiskTarget, token), token);
            if (mode == RollbackMode.FromTarget)
            {
                var drive = new DriveInfo(Path.GetPathRoot(r.Source)!);
                if (drive.AvailableFreeSpace < manifest.TotalBytes + SpaceMargin)
                {
                    Warn(Loc.T("空間不足"), Loc.F("原磁碟只剩 {0}，需要 {1}。可改用備份還原。", AppInfo.FormatBytes(drive.AvailableFreeSpace), AppInfo.FormatBytes(manifest.TotalBytes + SpaceMargin)));
                    return;
                }
            }
            if (!await ConfirmNoLocksAsync(manifest, token)) return;
            var sink = ProgressSink(); // created on the UI thread so progress is reported back on it
            await Task.Run(() => recovery.Rollback(r, mode, sink, token, report => ConfirmAclProblems(report, Loc.T("還原作業"))), token);
            MessageBox.Show(this, Loc.F("已還原「{0}」。\r\n\r\n新目錄「{1}」仍保留，確認程式正常後可在紀錄中刪除。", r.Source, r.Target), Loc.T("還原完成"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            await OfferRegistryRestoreAsync(r);
        }
        catch (OperationCanceledException) { Log(Loc.T("已取消還原，沒有任何變動。")); }
        catch (Exception ex) { Log(Loc.T("還原失敗：") + ex.Message); Warn(Loc.T("還原失敗"), ex.Message); }
        finally { SetBusy(false); RefreshHistory(); }
    }

    private async Task DeleteBackupAsync()
    {
        if (busy || Selected is not { } r) return;
        string after = r.Status == OperationStatus.Completed ? Loc.T("刪除後若要還原，只能從新目錄複製回來。") : Loc.T("原目錄已還原，這份備份已用不到。");
        if (!ConfirmDanger(Loc.F("確定要永久刪除備份嗎？\r\n\r\n{0}\r\n\r\n{1}", r.Backup, after))) return;
        await RunSimpleAsync(Loc.T("刪除備份"), () => recovery.DeleteBackup(r));
    }

    private async Task DeleteTargetAsync()
    {
        if (busy || Selected is not { } r) return;
        if (!ConfirmDanger(Loc.F("確定要永久刪除新目錄的副本嗎？\r\n\r\n{0}\r\n\r\n原目錄已還原在「{1}」。", r.Target, r.Source))) return;
        await RunSimpleAsync(Loc.T("刪除新目錄副本"), () => recovery.DeleteTarget(r));
    }

    private async Task UpgradeLinkAsync()
    {
        if (busy || Selected is not { } r) return;
        if (!ConfirmDanger(Loc.F("要把「{0}」的連結改成以磁碟區指向新目錄嗎？\r\n\r\n", r.Source)
            + Loc.T("目前的連結用磁碟代號指向新目錄，磁碟代號被重新分配時會失效。升級後連結直接指向磁碟區，不受代號影響。\r\n")
            + Loc.T("只會換掉連結本身，不會複製或刪除任何資料。請先關閉使用它的程式。"))) return;
        await RunSimpleAsync(Loc.T("升級連結"), () => recovery.UpgradeLink(r));
    }

    private async Task RecoverAsync()
    {
        if (busy || Selected is not { } r) return;
        var plan = recovery.PlanInterrupted(r);
        if (plan.Execute is null) { MessageBox.Show(this, plan.Description, Loc.T("處理中斷"), MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        if (!ConfirmDanger(plan.Description + Loc.T("\r\n\r\n要執行嗎？"))) return;
        await RunSimpleAsync(Loc.T("處理中斷"), () => plan.Execute(Log));
    }

    private async Task RunSimpleAsync(string name, Action action)
    {
        SetBusy(true, cancellable: false);
        try
        {
            ShowStage(Loc.F("{0}中…", name));
            await Task.Run(action);
        }
        catch (Exception ex) { Log(Loc.F("{0}失敗：{1}", name, ex.Message)); Warn(Loc.F("{0}失敗", name), ex.Message); }
        finally { SetBusy(false); RefreshHistory(); }
    }

    private void InspectSelected()
    {
        if (Selected is not { } r) return;
        string backup = RecoveryService.BackupAvailable(r) ? Loc.F("備份存在：{0}", r.Backup) : Loc.T("備份：已刪除或不存在");
        string link = r.Status is OperationStatus.Completed or OperationStatus.Interrupted
            ? RecoveryService.Describe(RecoveryService.Inspect(r))
            : Loc.F("這筆紀錄的狀態是「{0}」。原路徑{1}。", Journal.StatusName(r.Status), (Directory.Exists(r.Source) ? Loc.T("存在") : Loc.T("不存在")));
        MessageBox.Show(this, Loc.F("{0}\r\n\r\n{1}\r\n新目錄{2}：{3}", link, backup, (Directory.Exists(r.DiskTarget) ? Loc.T("存在") : Loc.T("不存在")), r.CurrentTarget), Loc.T("檢查連結"), MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            Log(Loc.F("無法讀取紀錄檔「{0}」：{1}", journal.FilePath, ex.Message));
            Warn(Loc.T("無法讀取紀錄檔"), Loc.F("「{0}」無法讀取，為了不覆蓋既有紀錄，這次不能搬移或還原。\r\n\r\n{1}", journal.FilePath, ex.Message));
        }
        SetBusy(false);
        Log(Loc.F("AppRelo {0}。紀錄檔：{1}", AppInfo.Version, journal.FilePath));
        RefreshHistory();
        _ = CheckOfflineTargetsAsync();
        int interrupted = journal.Operations.Count(o => o.Status == OperationStatus.Interrupted);
        if (interrupted > 0)
        {
            tabs.SelectedTab = historyPage;
            MessageBox.Show(this, Loc.F("有 {0} 筆搬移上次沒有正常結束。請在「紀錄與還原」選取它，按「處理中斷」。", interrupted), Loc.T("需要處理"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private HashSet<Guid> offlineTargets = [];

    /// <summary>
    /// Finds finished moves whose new folder is on a drive that is not there (an unplugged USB disk), marks them in the history, puts a
    /// warning on the tab and writes one log line when the situation changes. Runs at start and whenever the set of drives changes.
    /// </summary>
    private async Task CheckOfflineTargetsAsync()
    {
        if (!journalReady) return;
        var records = journal.Operations.Where(o => o.Status == OperationStatus.Completed).ToList();
        var offline = await Task.Run(() => records.Where(RecoveryService.TargetDriveOffline).ToList());
        var ids = offline.Select(r => r.Id).ToHashSet();
        if (ids.SetEquals(offlineTargets)) return;

        bool someReturned = offlineTargets.Except(ids).Any();
        offlineTargets = ids;
        historyPage.Text = ids.Count > 0 ? Loc.T("紀錄與還原") + "  ⚠ " + ids.Count : Loc.T("紀錄與還原");
        header.SetTitle(2, historyPage.Text);
        if (ids.Count > 0)
        {
            string where = string.Join(Loc.T("、"), offline.Select(r => RecoveryService.TargetVolumeRoot(r) is { Length: > 0 } && r.Target.Length >= 2 ? r.Target[..2] : r.Target).Distinct().Take(4));
            Log(Loc.F("有 {0} 筆搬移的目的磁碟目前找不到（磁碟可能被拔除，{1}），相關程式暫時無法使用。接回磁碟後會自動恢復。", ids.Count, where));
        }
        else if (someReturned) Log(Loc.T("先前找不到的目的磁碟都已重新接上。"));
        RefreshHistory();
    }

    private void RefreshHistory()
    {
        Guid? selectedId = Selected?.Id;
        history.BeginUpdate();
        history.Items.Clear();
        foreach (var r in journal.Operations)
        {
            string backup = r.Status is OperationStatus.Completed or OperationStatus.RolledBack
                ? (RecoveryService.BackupAvailable(r) ? Loc.T("保留") : Loc.T("已刪除")) : "—";
            var item = new ListViewItem([
                AppNameOf(r),
                r.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                Journal.StatusName(r.Status),
                r.Source,
                r.CurrentTarget,
                r.TotalBytes > 0 ? AppInfo.FormatBytes(r.TotalBytes) : "",
                backup,
                registry.ActiveCount(r.Id) is > 0 and var changed ? Loc.F("登錄檔已更新 {0} 個值", changed) + (r.LastError is { Length: > 0 } ? Loc.T("；") + r.LastError : "") : r.LastError ?? "",
            ]) { Tag = r };
            if (r.Status == OperationStatus.Interrupted) item.ForeColor = Theme.Pick(Color.Firebrick, SystemColors.WindowText);
            if (offlineTargets.Contains(r.Id))
            {
                item.SubItems[2].Text = Loc.T("目的磁碟不在");
                item.ForeColor = Theme.Pick(Color.FromArgb(194, 94, 0), SystemColors.WindowText);
            }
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
        deleteTargetButton.Enabled = idle && r!.Status == OperationStatus.RolledBack && !r.TargetDeleted && Directory.Exists(r.DiskTarget);
        recoverButton.Enabled = idle && r!.Status == OperationStatus.Interrupted;
        upgradeLinkButton.Enabled = idle && r!.Status == OperationStatus.Completed && RecoveryService.CanUpgradeLink(r);
        inspectButton.Enabled = r is not null;
        openSourceButton.Enabled = r is not null && Directory.Exists(r.Source);
        openTargetButton.Enabled = r is not null && Directory.Exists(r.DiskTarget);
        refreshButton.Enabled = !busy;
        UpdateRegistryButtons();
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
        if (p.Switching) cancelButton.Enabled = false;
        if (p.Total <= 0) { ShowStage(p.Stage + "…"); return; }
        progressBar.Style = ProgressBarStyle.Continuous;
        progressBar.Value = (int)Math.Clamp(p.Done * 1000 / p.Total, 0, 1000);
        progressLabel.Text = Loc.F("{0}：{1} / {2}（{3:N0} / {4:N0} 個檔案）", p.Stage, AppInfo.FormatBytes(p.Done), AppInfo.FormatBytes(p.Total), p.FilesDone, p.FilesTotal);
    });

    private void Log(string message)
    {
        AppLog.Write(message);
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(() => AppendLog(message)); return; }
        AppendLog(message);
    }

    private void AppendLog(string message) => log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\r\n");

    /// <summary>The one-click button under a non-Windows drive: creates "Program Files" and "Program Files (x86)" at its root.</summary>
    private void CreateProgramFolders(DriveSnapshot drive)
    {
        string root = ProgramFolders.RootOf(drive.Name);
        using (var dialog = new ProgramFoldersDialog(drive.Name, ProgramFolders.Names.Select(n => Path.Combine(root, n))))
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

        ProgramFoldersResult result;
        try { result = ProgramFolders.Create(drive.Name); }
        catch (Exception ex)
        {
            Warn(Loc.T("無法建立資料夾"), ex.Message);
            return;
        }
        foreach (string path in result.Created) Log(Loc.F("已建立資料夾：{0}", path));
        foreach (string path in result.Existing) Log(Loc.F("資料夾已存在：{0}", path));
        foreach (var (path, error) in result.Failed) Log(Loc.F("無法建立「{0}」：{1}", path, error));
        if (result.Failed.Count > 0)
            Warn(Loc.T("無法建立資料夾"), string.Join("\r\n", result.Failed.Select(f => Loc.F("無法建立「{0}」：{1}", f.Path, f.Error))));
        driveStrip.RefreshNow();
    }

    private void Warn(string title, string message) => MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private bool ConfirmDanger(string message) =>
        MessageBox.Show(this, message, Loc.T("請確認"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
}
