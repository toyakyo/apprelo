using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>Runs the (read-only) registry search in the background while showing how far it is, with a cancel button.</summary>
internal sealed class RegistryScanDialog : Form
{
    private readonly CancellationTokenSource cts = new();
    private readonly Label count = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 10) };

    public RegistryScanResult? Result { get; private set; }
    public Exception? Error { get; private set; }

    public RegistryScanDialog(string oldPath, string newPath)
    {
        Text = Loc.T("搜尋登錄檔");
        Font = SystemFonts.MessageBoxFont ?? Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        ClientSize = new Size(440, 150);
        Padding = new Padding(16);

        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        layout.Controls.Add(new Label { Text = Loc.T("正在搜尋登錄檔中指向原路徑的設定…"), AutoSize = true, MaximumSize = new Size(400, 0), Font = new Font(Font, FontStyle.Bold) });
        layout.Controls.Add(count);
        layout.Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Width = 400, Height = 14, Margin = new Padding(0, 0, 0, 12) });
        var cancel = new Button { Text = Loc.T("取消"), AutoSize = true, MinimumSize = new Size(88, 28), DialogResult = DialogResult.Cancel };
        layout.Controls.Add(cancel);
        Controls.Add(layout);
        CancelButton = cancel;
        count.Text = Loc.F("已檢查 {0:N0} 個機碼", 0);

        cancel.Click += (_, _) => cts.Cancel();
        FormClosing += (_, e) => { if (Result is null && Error is null) cts.Cancel(); };
        Shown += async (_, _) =>
        {
            var progress = new Progress<int>(n => count.Text = Loc.F("已檢查 {0:N0} 個機碼", n));
            try
            {
                Result = await Task.Run(() => RegistryScanner.Scan(oldPath, newPath, RegistryScanner.DefaultRoots, progress, cts.Token));
                DialogResult = DialogResult.OK;
            }
            catch (OperationCanceledException) { DialogResult = DialogResult.Cancel; }
            catch (Exception ex) { Error = ex; DialogResult = DialogResult.Abort; }
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cts.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Lists every registry value that would change and lets the user tick exactly the ones to update.</summary>
internal sealed class RegistryReviewDialog : Form
{
    private readonly ListView list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, ShowGroups = true,
        HideSelection = false, ShowItemToolTips = true, GridLines = true,
    };
    private readonly Label counter = new() { AutoSize = true, Margin = new Padding(0, 8, 16, 0) };
    private readonly Button apply = new() { Text = Loc.T("套用選取項目"), AutoSize = true, MinimumSize = new Size(130, 30), DialogResult = DialogResult.OK };

    public IReadOnlyList<RegistryChange> Selected => list.CheckedItems.Cast<ListViewItem>().Select(i => (RegistryChange)i.Tag!).ToList();

    public RegistryReviewDialog(string oldPath, string newPath, RegistryScanResult scan)
    {
        Text = Loc.T("檢視要更新的登錄檔項目");
        Font = SystemFonts.MessageBoxFont ?? Font;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(900, 480);
        ClientSize = new Size(1180, 640);
        ShowInTaskbar = false;
        MinimizeBox = false;
        Padding = new Padding(14);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        int width = 1120;
        top.Controls.Add(Paragraph(Loc.F("下列登錄檔值裡含有原路徑「{0}」。勾選要改成新路徑「{1}」的項目。AppRelo 只會替換路徑本身，不會改動值裡的其他文字，也不會碰 Windows Installer 的資料。", oldPath, newPath), width, bold: true));
        top.Controls.Add(Paragraph(Loc.T("套用前請先關閉這個程式。AppRelo 會先把原本的內容存成 .reg 備份，之後可在「紀錄與還原」按「還原登錄檔」復原。"), width, bold: false));
        if (scan.BinaryValues > 0)
            top.Controls.Add(Paragraph(Loc.F("另外有 {0} 個二進位值也含有原路徑，AppRelo 不會修改這類值。", scan.BinaryValues), width, bold: false, gray: true));
        string account = AccountInfo.Process(), desktop = AccountInfo.DesktopUser();
        if (account.Length > 0)
            top.Controls.Add(Paragraph(Loc.F("「HKCU」的設定來自目前執行 AppRelo 的帳戶：{0}", account), width, bold: false, gray: true));
        if (AccountInfo.Differ(account, desktop))
            top.Controls.Add(Paragraph(Loc.F("⚠ 目前登入桌面的帳戶是 {0}，和上面的帳戶不同。{0} 自己的 HKCU 設定不會被搜尋，也不會被更新。", desktop), width, bold: true, color: Theme.Pick(Color.FromArgb(194, 94, 0), SystemColors.ControlText)));
        if (scan.Unreadable > 0)
            top.Controls.Add(Paragraph(Loc.F("有 {0} 處因權限或讀取問題被略過。", scan.Unreadable), width, bold: false, gray: true));

        list.Columns.Add(Loc.T("機碼"), 450);
        list.Columns.Add(Loc.T("值名稱"), 100);
        list.Columns.Add(Loc.T("目前的內容"), 280);
        list.Columns.Add(Loc.T("更新後的內容"), 280);
        ColumnFit.Attach(list);
        BuildItems(scan.Changes);
        list.ItemChecked += (_, _) => UpdateCounter();

        var selectAll = new Button { Text = Loc.T("全選"), AutoSize = true, MinimumSize = new Size(80, 30) };
        var selectNone = new Button { Text = Loc.T("全不選"), AutoSize = true, MinimumSize = new Size(80, 30) };
        var cancel = new Button { Text = Loc.T("取消"), AutoSize = true, MinimumSize = new Size(88, 30), DialogResult = DialogResult.Cancel };
        selectAll.Click += (_, _) => SetAll(true);
        selectNone.Click += (_, _) => SetAll(false);
        if (!Theme.HighContrast)
        {
            apply.BackColor = Color.FromArgb(15, 108, 189);
            apply.ForeColor = Color.White;
            apply.FlatStyle = FlatStyle.Flat;
            apply.FlatAppearance.BorderSize = 0;
        }
        apply.Font = new Font(Font, FontStyle.Bold);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
        bottom.Controls.AddRange([selectAll, selectNone, counter]);
        var rightButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 4, 0, 0) };
        rightButtons.Controls.AddRange([cancel, apply]);

        Controls.Add(list);
        Controls.Add(top);
        Controls.Add(rightButtons);
        Controls.Add(bottom);
        AcceptButton = apply;
        CancelButton = cancel;
        UpdateCounter();
    }

    private static Label Paragraph(string text, int width, bool bold, bool gray = false, Color? color = null)
        => new() { Text = text, AutoSize = true, MaximumSize = new Size(width, 0), Margin = new Padding(0, 0, 0, 6), ForeColor = color ?? (gray ? SystemColors.GrayText : SystemColors.ControlText) };

    private void BuildItems(List<RegistryChange> changes)
    {
        var groups = new Dictionary<RegistryCategory, ListViewGroup>();
        foreach (var category in Enum.GetValues<RegistryCategory>())
        {
            var group = new ListViewGroup(GroupTitle(category), HorizontalAlignment.Left);
            groups[category] = group;
            list.Groups.Add(group);
        }
        list.BeginUpdate();
        foreach (var change in changes.OrderBy(c => c.Category).ThenBy(c => c.FullKey, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.ValueName, StringComparer.OrdinalIgnoreCase))
        {
            string name = change.ValueName.Length > 0 ? change.ValueName : Loc.T("(預設值)");
            var item = new ListViewItem([change.FullKey, name, change.OldText, change.NewText])
            {
                Tag = change,
                Group = groups[change.Category],
                Checked = DefaultChecked(change.Category),
                ToolTipText = Loc.F("{0}\r\n值：{1}（{2}）\r\n\r\n目前：{3}\r\n更新後：{4}", change.FullKey, name, change.Kind, change.OldText, change.NewText),
            };
            list.Items.Add(item);
        }
        list.EndUpdate();
    }

    /// <summary>Uninstall data, App Paths, startup entries and file associations are checked; services and unknown settings are left for the user.</summary>
    internal static bool DefaultChecked(RegistryCategory category) => category is not (RegistryCategory.Service or RegistryCategory.Other);

    private static string GroupTitle(RegistryCategory category) => category switch
    {
        RegistryCategory.Uninstall => Loc.T("解除安裝資訊"),
        RegistryCategory.AppPath => Loc.T("應用程式路徑（App Paths）"),
        RegistryCategory.Startup => Loc.T("開機啟動"),
        RegistryCategory.Association => Loc.T("檔案關聯與右鍵選單"),
        RegistryCategory.Service => Loc.T("Windows 服務（風險較高，預設不勾選）"),
        _ => Loc.T("其他設定（請自行確認，預設不勾選）"),
    };

    private void SetAll(bool value)
    {
        list.BeginUpdate();
        foreach (ListViewItem item in list.Items) item.Checked = value;
        list.EndUpdate();
        UpdateCounter();
    }

    private void UpdateCounter()
    {
        int chosen = list.CheckedItems.Count;
        counter.Text = Loc.F("已選取 {0} / {1} 項", chosen, list.Items.Count);
        apply.Enabled = chosen > 0;
    }
}
