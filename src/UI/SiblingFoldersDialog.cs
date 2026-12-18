using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>Shows version folders that appeared next to a moved one on the original drive, and lets the user start moving one.</summary>
internal sealed class SiblingFoldersDialog : Form
{
    private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
    private readonly Button moveButton = new() { Text = Loc.T("搬移選取的資料夾…"), AutoSize = true, MinimumSize = new Size(150, 30), Enabled = false, DialogResult = DialogResult.OK };
    private readonly Button openButton = new() { Text = Loc.T("在檔案總管中開啟"), AutoSize = true, MinimumSize = new Size(130, 30), Enabled = false };

    public SiblingFolder? Selected => list.SelectedItems.Count > 0 ? (SiblingFolder)list.SelectedItems[0].Tag! : null;

    public SiblingFoldersDialog(OperationRecord record, IReadOnlyList<SiblingFolder> siblings, bool complete = true)
    {
        Text = Loc.T("原磁碟上的其他版本資料夾");
        Font = SystemFonts.MessageBoxFont ?? Font;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(760, 380);
        ClientSize = new Size(900, 440);
        ShowInTaskbar = false;
        MinimizeBox = false;
        Padding = new Padding(14);

        var info = new Label
        {
            AutoSize = true, MaximumSize = new Size(860, 0), Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 8),
            Text = Loc.F("「{0}」已搬到新磁碟，但同一個位置還有下列看起來是同一個產品其他版本的資料夾，仍在原磁碟上（可能是更新程式另外建立的新版本）。\r\n\r\n", record.AppName.Length > 0 ? record.AppName : Path.GetFileName(record.Source))
                + Loc.T("AppRelo 不會自動處理它們。請先確認程式已關閉，也確認資料夾裡沒有其他程式或共用元件，再決定要不要也搬走。")
                + (complete ? "" : Loc.T("\r\n\r\n⚠ 檢查沒有完整完成（有些資料夾讀不到），這份清單可能不完整。")),
        };
        list.Columns.Add(Loc.T("資料夾"), 330);
        list.Columns.Add(Loc.T("最後修改"), 140);
        list.Columns.Add(Loc.T("位置"), 380);
        foreach (var s in siblings)
            list.Items.Add(new ListViewItem([s.Name, s.LastWrite.ToString("yyyy-MM-dd HH:mm"), s.Path]) { Tag = s });
        ColumnFit.Attach(list);
        CellToolTip.Attach(list);
        list.SelectedIndexChanged += (_, _) => { moveButton.Enabled = openButton.Enabled = Selected is not null; };
        list.DoubleClick += (_, _) => { if (Selected is not null) DialogResult = DialogResult.OK; };
        openButton.Click += (_, _) =>
        {
            if (Selected is { } s) try { System.Diagnostics.Process.Start("explorer.exe", $"\"{s.Path}\""); } catch (Exception) { /* explorer unavailable */ }
        };

        var close = new Button { Text = Loc.T("關閉"), AutoSize = true, MinimumSize = new Size(88, 30), DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange([close, moveButton, openButton]);

        Controls.Add(list);
        Controls.Add(info);
        Controls.Add(buttons);
        ButtonStyle.NeutralAll(this);
        CancelButton = close;
    }
}
