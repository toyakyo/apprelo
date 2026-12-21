using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>
/// Asks before creating the "Program Files" folders on another drive. A real form instead of a MessageBox so the benefits
/// line up as a bulleted list with a hanging indent instead of wrapping at odd places.
/// </summary>
internal sealed class ProgramFoldersDialog : Form
{
    private const int TextWidth = 430;

    public ProgramFoldersDialog(string drive, IEnumerable<string> folders)
    {
        Text = Loc.T("建立 Program Files 資料夾");
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(20, 18, 20, 14);

        var body = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Fill, Margin = new Padding(0) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        // Question
        AddFullRow(body, Wrap(Loc.F("要在 {0} 建立下面兩個資料夾嗎？", drive), bold: true), new Padding(0, 0, 0, 8));

        // The folders, in a light box
        var box = new Label
        {
            AutoSize = true,
            Text = string.Join(Environment.NewLine, folders),
            BackColor = Theme.Pick(Color.FromArgb(243, 243, 243), SystemColors.Window),
            Padding = new Padding(10, 7, 10, 7),
            Margin = new Padding(0, 0, 0, 14),
            Font = new Font("Consolas", Font.Size + 0.5f),
        };
        AddFullRow(body, box, new Padding(0));

        // Benefits: bullet column + wrapping text column
        AddFullRow(body, Wrap(Loc.T("好處："), bold: true), new Padding(0, 0, 0, 4));
        foreach (string benefit in new[]
        {
            Loc.T("搬移時，AppRelo 會依程式原本所在的資料夾（Program Files 或 Program Files (x86)）自動對應到同名資料夾，不必每次手動選目的地。"),
            Loc.T("程式集中放在固定位置，之後好找、好管理，也能一次把 C 槽的空間釋放出來。"),
            Loc.T("只會建立空資料夾，不會更動任何現有資料；已經存在的會直接略過。"),
        })
        {
            int row = body.RowCount++;
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.Controls.Add(new Label { Text = "•", AutoSize = true, Margin = new Padding(8, 0, 6, 6) }, 0, row);
            var text = Wrap(benefit, bold: false);
            text.MaximumSize = new Size(TextWidth - 28, 0);
            text.Margin = new Padding(0, 0, 0, 6);
            body.Controls.Add(text, 1, row);
        }

        // Buttons
        var ok = new Button { Text = Loc.T("繼續"), DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(96, 28), Margin = new Padding(8, 0, 0, 0) };
        var cancel = new Button { Text = Loc.T("取消"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(96, 28), Margin = new Padding(0) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        AddFullRow(body, buttons, new Padding(0));

        Controls.Add(body);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private static Label Wrap(string text, bool bold)
    {
        var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(TextWidth, 0) };
        if (bold) label.Font = new Font(label.Font, FontStyle.Bold);
        return label;
    }

    private static void AddFullRow(TableLayoutPanel table, Control control, Padding margin)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        control.Margin = new Padding(control.Margin.Left, margin.Top, control.Margin.Right, Math.Max(margin.Bottom, control.Margin.Bottom));
        table.Controls.Add(control, 0, row);
        table.SetColumnSpan(control, 2);
    }
}
