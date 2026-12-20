using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>The 已安裝程式 tab: pick a program by its icon, then choose where to move it.</summary>
internal sealed partial class MainForm
{
    private const string DefaultIconKey = "?default";

    private readonly TabPage appsPage = new(Loc.T("已安裝程式"));
    private readonly TextBox appSearch = new() { Width = 260, PlaceholderText = Loc.T("搜尋名稱、發行者或路徑") };
    private readonly ComboBox appView = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly CheckBox onlyMovable = new() { Text = Loc.T("只顯示可搬移的"), AutoSize = true, Margin = new Padding(12, 6, 3, 3) };
    private readonly Button appsRefreshButton = new() { Enabled = true };
    private readonly Button moveAppButton = new() { Enabled = false };
    private readonly Button repairIconsButton = new() { Enabled = true };
    private readonly ListView appsList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    private readonly Label appDetail = new() { AutoSize = true, MaximumSize = new Size(900, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 6, 3, 3) };
    private readonly ImageList smallIcons = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly ImageList largeIcons = new() { ColorDepth = ColorDepth.Depth32Bit };

    private List<InstalledApp> allApps = [];
    private readonly Dictionary<InstalledApp, string> iconKeys = [];
    private static readonly string[] appColumnNames = [Loc.T("名稱"), Loc.T("狀態"), Loc.T("預估大小"), Loc.T("發行者"), Loc.T("版本"), Loc.T("安裝位置"), Loc.T("來源")];
    private int appSortColumn;
    private bool appSortAscending = true;
    private CancellationTokenSource? iconCts;
    private bool appsLoading;
    private bool appsDirty = true;

    private Control BuildAppsPage()
    {
        smallIcons.ImageSize = new Size(LogicalToDeviceUnits(16), LogicalToDeviceUnits(16));
        largeIcons.ImageSize = new Size(LogicalToDeviceUnits(32), LogicalToDeviceUnits(32));
        smallIcons.Images.Add(DefaultIconKey, SystemIcons.Application.ToBitmap());
        largeIcons.Images.Add(DefaultIconKey, SystemIcons.Application.ToBitmap());
        appsList.SmallImageList = smallIcons;
        appsList.LargeImageList = largeIcons;

        appsList.Columns.Add(appColumnNames[0], 260);
        appsList.Columns.Add(appColumnNames[1], 100);
        appsList.Columns.Add(appColumnNames[2], 80, HorizontalAlignment.Right);
        appsList.Columns.Add(appColumnNames[3], 160);
        appsList.Columns.Add(appColumnNames[4], 90);
        appsList.Columns.Add(appColumnNames[5], 300);
        appsList.Columns.Add(appColumnNames[6], 110);
        ColumnFit.Attach(appsList);

        appView.Items.AddRange([Loc.T("詳細清單"), Loc.T("大圖示")]);
        appView.SelectedIndex = Math.Clamp(settings.AppView, 0, 1);
        appsList.View = appView.SelectedIndex == 0 ? View.Details : View.LargeIcon;
        onlyMovable.Checked = settings.OnlyMovable;
        appSortColumn = Math.Clamp(settings.AppSortColumn, 0, appColumnNames.Length - 1);
        appSortAscending = settings.AppSortAscending;
        appView.SelectedIndexChanged += (_, _) => appsList.View = appView.SelectedIndex == 0 ? View.Details : View.LargeIcon;
        appSearch.TextChanged += (_, _) => FillApps();
        onlyMovable.CheckedChanged += (_, _) => FillApps();
        appsRefreshButton.Click += async (_, _) => await LoadAppsAsync();
        moveAppButton.Click += (_, _) => StartMoveSelectedApp();
        repairIconsButton.Click += (_, _) => RepairIcons();
        appsList.ItemActivate += (_, _) => StartMoveSelectedApp();
        appsList.SelectedIndexChanged += (_, _) => { ShowAppDetail(); UpdateAppButtons(); };
        appsList.ColumnClick += (_, e) =>
        {
            if (appSortColumn == e.Column) appSortAscending = !appSortAscending;
            else { appSortColumn = e.Column; appSortAscending = true; }
            UpdateAppSortHeaders();
            FillApps();
        };
        UpdateAppSortHeaders();

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        toolbar.Controls.AddRange([appSearch, appView, onlyMovable, appsRefreshButton, moveAppButton, repairIconsButton]);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 3 };
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(toolbar, 0, 0);
        grid.Controls.Add(appsList, 0, 1);
        grid.Controls.Add(appDetail, 0, 2);
        appDetail.Text = Loc.T("點兩下程式，或選取後按「搬移這個程式…」，再選擇要放到哪個磁碟。");
        return grid;
    }

    private InstalledApp? SelectedApp => appsList.SelectedItems.Count == 1 ? appsList.SelectedItems[0].Tag as InstalledApp : null;

    private async Task LoadAppsAsync()
    {
        if (appsLoading) return;
        appsLoading = true;
        appsDirty = false;
        UpdateAppButtons();
        appDetail.Text = Loc.T("正在讀取已安裝程式…");
        try
        {
            var operations = journal.Operations;
            allApps = await Task.Run(() => InstalledApps.Load(operations));
            FillApps();
            int movable = allApps.Count(a => a.Blocked is null);
            appDetail.Text = Loc.F("共 {0} 個程式，其中 {1} 個可以搬移。點兩下程式，或選取後按「搬移這個程式…」。", allApps.Count, movable);
            LoadIconsInBackground();
        }
        catch (Exception ex)
        {
            Log(Loc.T("讀取已安裝程式失敗：") + ex.Message);
            appDetail.Text = Loc.T("讀取已安裝程式失敗，仍可在「搬移」分頁手動選擇資料夾。");
        }
        finally
        {
            appsLoading = false;
            UpdateAppButtons();
        }
    }

    private void FillApps()
    {
        var keep = SelectedApp;
        string query = appSearch.Text.Trim();
        appsList.BeginUpdate();
        appsList.Items.Clear();
        var visibleApps = allApps.Where(app =>
        {
            if (onlyMovable.Checked && app.Blocked is not null) return false;
            return query.Length == 0
                || app.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || app.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || app.Location.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();
        visibleApps.Sort(CompareApps);

        foreach (var app in visibleApps)
        {
            var item = new ListViewItem([
                app.Name,
                app.StatusText,
                app.EstimatedBytes > 0 ? AppInfo.FormatBytes(app.EstimatedBytes) : "",
                app.Publisher,
                app.Version,
                app.Location,
                app.Scope,
            ])
            {
                Tag = app,
                ImageKey = iconKeys.TryGetValue(app, out var key) ? key : DefaultIconKey,
                ToolTipText = app.Blocked ?? app.Note ?? app.Location,
            };
            if (app.MovedBy is not null) item.ForeColor = Theme.Pick(Color.SteelBlue, SystemColors.WindowText);
            else if (app.Blocked is not null) item.ForeColor = SystemColors.GrayText;
            appsList.Items.Add(item);
            if (ReferenceEquals(app, keep)) item.Selected = true;
        }
        appsList.ShowItemToolTips = true;
        appsList.EndUpdate();
        ShowAppDetail();
        UpdateAppButtons();
    }

    private int CompareApps(InstalledApp left, InstalledApp right)
    {
        int result = appSortColumn switch
        {
            0 => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name),
            1 => StringComparer.CurrentCultureIgnoreCase.Compare(left.StatusText, right.StatusText),
            2 => left.EstimatedBytes.CompareTo(right.EstimatedBytes),
            3 => StringComparer.CurrentCultureIgnoreCase.Compare(left.Publisher, right.Publisher),
            4 => StringComparer.CurrentCultureIgnoreCase.Compare(left.Version, right.Version),
            5 => StringComparer.CurrentCultureIgnoreCase.Compare(left.Location, right.Location),
            6 => StringComparer.CurrentCultureIgnoreCase.Compare(left.Scope, right.Scope),
            _ => 0,
        };
        if (result == 0 && appSortColumn != 0)
            result = StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
        return appSortAscending ? result : -result;
    }

    private void UpdateAppSortHeaders()
    {
        for (int i = 0; i < appsList.Columns.Count; i++)
            appsList.Columns[i].Text = appColumnNames[i] + (i == appSortColumn ? (appSortAscending ? " ▲" : " ▼") : "");
    }

    /// <summary>
    /// Extracts icons on a worker thread, once per icon file, and fills them in as they arrive. With <paramref name="repair"/> it
    /// searches harder (more folders, App Paths, the uninstaller) for apps that have no icon or only a generic Windows one.
    /// </summary>
    private void LoadIconsInBackground(bool repair = false)
    {
        iconCts?.Cancel();
        iconCts = new CancellationTokenSource();
        var token = iconCts.Token;
        var apps = allApps.Where(a => !iconKeys.TryGetValue(a, out var k) || (repair && InstalledApps.IsGenericIconFile(k[..Math.Max(0, k.LastIndexOf(','))]))).ToList();
        _ = Task.Run(() =>
        {
            var batch = new List<(InstalledApp App, string Key, Bitmap? Large, Bitmap? Small)>();
            var seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            int found = 0;
            foreach (var app in apps)
            {
                if (token.IsCancellationRequested) break;
                foreach (var (file, index) in InstalledApps.IconCandidates(app, deep: true))
                {
                    if (token.IsCancellationRequested) break;
                    string key = file + "," + index;
                    if (seen.TryGetValue(key, out bool ok))
                    {
                        if (!ok) continue;
                        batch.Add((app, key, null, null));
                    }
                    else
                    {
                        var (large, small) = AppIcons.Extract(file, index);
                        seen[key] = large is not null || small is not null;
                        if (!seen[key]) continue;
                        batch.Add((app, key, large, small));
                    }
                    found++;
                    break; // the best candidate that works wins
                }
                if (batch.Count >= 24) { PostIcons(batch, token); batch = []; }
            }
            if (batch.Count > 0) PostIcons(batch, token);
            if (repair) BeginInvoke(() => { if (!IsDisposed) { Log(Loc.F("修復圖示：重新檢查了 {0} 個程式，找到 {1} 個圖示。", apps.Count, found)); UpdateAppButtons(); } });
        }, token);
    }

    private void RepairIcons()
    {
        if (appsLoading || allApps.Count == 0) return;
        int missing = allApps.Count(a => !iconKeys.ContainsKey(a));
        Log(Loc.F("修復圖示：正在重新尋找 {0} 個沒有圖示的程式…", missing));
        LoadIconsInBackground(repair: true);
    }

    private void PostIcons(List<(InstalledApp App, string Key, Bitmap? Large, Bitmap? Small)> batch, CancellationToken token)
    {
        if (IsDisposed || token.IsCancellationRequested) { DisposeIcons(batch); return; }
        BeginInvoke(() =>
        {
            if (IsDisposed || token.IsCancellationRequested) { DisposeIcons(batch); return; }
            foreach (var (app, key, large, small) in batch)
            {
                if (!smallIcons.Images.ContainsKey(key) && (large ?? small) is { } any)
                {
                    // The image lists keep these bitmaps for the life of the window.
                    smallIcons.Images.Add(key, small ?? any);
                    largeIcons.Images.Add(key, large ?? any);
                }
                else
                {
                    large?.Dispose();
                    small?.Dispose();
                }
                if (smallIcons.Images.ContainsKey(key)) iconKeys[app] = key;
            }
            appsList.BeginUpdate();
            foreach (ListViewItem item in appsList.Items)
                if (item.Tag is InstalledApp a && iconKeys.TryGetValue(a, out var k) && item.ImageKey != k) item.ImageKey = k;
            appsList.EndUpdate();
        });
    }

    private static void DisposeIcons(List<(InstalledApp App, string Key, Bitmap? Large, Bitmap? Small)> batch)
    {
        foreach (var entry in batch) { entry.Large?.Dispose(); entry.Small?.Dispose(); }
    }

    private void ShowAppDetail()
    {
        if (SelectedApp is not { } app) return;
        string where = app.Location.Length > 0 ? app.Location : Loc.T("（沒有記錄安裝位置）");
        appDetail.Text = Loc.F("{0}：{1}\r\n", app.Name, where)
            + (app.Blocked ?? (app.Note is not null ? Loc.T("可以搬移。注意：") + app.Note : Loc.T("可以搬移。點兩下或按「搬移這個程式…」選擇目的地。")));
    }

    private void UpdateAppButtons()
    {
        moveAppButton.Enabled = !busy && journalReady && SelectedApp is { Blocked: null };
        appsRefreshButton.Enabled = !busy && !appsLoading;
        repairIconsButton.Enabled = !appsLoading && allApps.Count > 0;
    }

    /// <summary>Fills in the 搬移 tab for the selected program and asks where to put it. The move itself still needs 開始搬移.</summary>
    private string chosenAppName = "", chosenAppLocation = "";

    /// <summary>The name to show for a history record: the recorded one, else the installed program at that folder, else the folder's name.</summary>
    private string AppNameOf(OperationRecord r)
    {
        if (r.AppName.Length > 0) return r.AppName;
        var app = allApps.FirstOrDefault(a => a.Location.Length > 0 && LinkPaths.SamePath(a.Location, r.Source));
        if (app is not null) return app.Name;
        string leaf = Path.GetFileName(r.Source.TrimEnd('\\', '/'));
        return leaf.Length > 0 ? leaf : r.Source;
    }

    private static string More(int n) => n > 0 ? Loc.F("（另有 {0} 項未列出）", n) : "";

    /// <summary>Yes = move the parent folder, No = move only this version folder, Cancel = stop.</summary>
    private DialogResult AskParentFolder(InstalledApp app, ParentSuggestion s)
    {
        string text = Loc.F("「{0}」安裝在版本號資料夾：\r\n{1}\r\n\r\n", app.Name, app.Location)
            + Loc.T("更新程式通常會在旁邊建立新版本的資料夾。連結只涵蓋被搬的那一個資料夾，所以只搬這一個版本，新版本仍會裝回原本的磁碟。\r\n\r\n")
            + Loc.F("建議改搬上層資料夾，之後各版本都會跟著放到新磁碟：\r\n{0}\r\n", s.Parent);
        if (s.OtherApps.Count > 0) text += Loc.F("\r\n會一起搬移的其他程式：{0}\r\n", string.Join(Loc.T("、"), s.OtherApps) + More(s.OtherAppsMore));
        if (s.UnlistedFolders.Count > 0)
            text += Loc.F("\r\n⚠ 上層裡還有不在已安裝程式清單中的資料夾或檔案：{0}\r\n請確認它們可以一起搬移。\r\n", string.Join(Loc.T("、"), s.UnlistedFolders) + More(s.UnlistedMore));
        text += Loc.T("\r\n是：改搬上層資料夾（建議）\r\n否：只搬這個版本資料夾\r\n取消：不搬移");
        return MessageBox.Show(this, text, Loc.T("要搬上層資料夾嗎？"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
    }

    private void StartMoveSelectedApp()
    {
        if (busy || !journalReady || SelectedApp is not { } app) return;
        if (app.Blocked is not null) { Warn(Loc.T("無法搬移"), $"{app.Name}\r\n\r\n{app.Blocked}"); return; }
        string location = app.Location;
        bool parentChosen = false;
        if (ParentFolderAdvisor.Suggest(app, allApps) is { } suggestion)
        {
            switch (AskParentFolder(app, suggestion))
            {
                case DialogResult.Yes: location = suggestion.Parent; parentChosen = true; break;
                case DialogResult.Cancel: return;
            }
        }
        if (!parentChosen && app.Note is not null && !ConfirmDanger(Loc.F("{0}\r\n{1}\r\n\r\n{2}\r\n\r\n要繼續選擇目的地嗎？", app.Name, app.Location, app.Note))) return;

        PrepareMove(location, app.Name);
    }

    /// <summary>Fills the Move tab for a folder and, when possible, proposes the matching destination.</summary>
    private void PrepareMove(string location, string name)
    {
        source.Text = location;
        chosenAppName = name;
        chosenAppLocation = location;
        destination.Clear();
        tabs.SelectedTab = movePage;
        Log(Loc.F("已選擇「{0}」：{1}", name, location));
        var plan = DestinationPlanner.Plan(location, DestinationPlanner.EligibleRoots());
        if (plan.Destination is not null)
        {
            destination.Text = plan.Destination;
            Log(Loc.F("已依原本的位置自動對應目的地：{0} → {1}", location, plan.Destination));
            Log(Loc.T("請確認新目錄並關閉程式，然後按「開始搬移」。"));
            migrateButton.Focus();
            return;
        }
        if (!plan.Standard)
            Log(Loc.T("這個程式不在預設的 Program Files 位置，請自己選擇目的地。"));
        else if (plan.Candidates.Count > 1)
            Log(Loc.T("有不只一個磁碟有對應的 Program Files 資料夾，請自己選擇目的地。"));
        else if (plan.Candidates.Count == 0)
            Log(Loc.T("其他磁碟沒有對應的 Program Files 資料夾（可用磁碟卡片下的「一鍵建立」建立），請自己選擇目的地。"));
        else
            Log(Loc.T("對應的目的地已經存在，請自己選擇目的地。"));
        if (PickDestination(plan.SuggestedParent))
        {
            Log(Loc.T("請確認新目錄並關閉程式，然後按「開始搬移」。"));
            migrateButton.Focus();
        }
    }
}
