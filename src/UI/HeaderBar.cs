using System.Runtime.InteropServices;

namespace AppRelo.UI;

/// <summary>
/// The dark band under the title bar: app icon and name on the left, then the page tabs. The title bar is painted in the same
/// colour (<see cref="ApplyTitleBar"/>), so the two read as one piece instead of a window with a toolbar.
/// </summary>
internal sealed class HeaderBar : Control
{
    public static readonly Color Back = Theme.Pick(Color.FromArgb(31, 42, 58), SystemColors.Control);
    private static readonly Color Idle = Theme.Pick(Color.FromArgb(172, 186, 206), SystemColors.ControlText);
    private static readonly Color Active = Theme.Pick(Color.White, SystemColors.HighlightText);
    private static readonly Color Brand = Theme.Pick(Color.White, SystemColors.ControlText);
    private static readonly Color SelectedFill = Theme.Pick(Color.FromArgb(46, 62, 86), SystemColors.Highlight);
    private static readonly Color HoverFill = Theme.Pick(Color.FromArgb(38, 52, 72), SystemColors.Highlight);
    private static readonly Color Divider = Theme.Pick(Color.FromArgb(58, 74, 98), SystemColors.ControlText);
    private static readonly Color[] Underline = [Color.FromArgb(84, 170, 240), Color.FromArgb(184, 146, 245), Color.FromArgb(255, 165, 70), Color.FromArgb(90, 205, 130)];

    private static readonly Func<Color, int, Bitmap>[] Icons = [ToolIcons.Apps, ToolIcons.Move, ToolIcons.History, ToolIcons.Update];
    private readonly List<string> titles = [];
    private readonly List<Rectangle> hits = [];
    private readonly Icon? appIcon;
    private int selected;
    private int hover = -1;
    private readonly HashSet<int> badges = [];

    public event EventHandler? SelectedChanged;

    public HeaderBar(Icon? icon)
    {
        appIcon = icon;
        Dock = DockStyle.Top;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Back;
        TabStop = false;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => selected;
        set { if (value != selected && value >= 0 && value < titles.Count) { selected = value; Invalidate(); SelectedChanged?.Invoke(this, EventArgs.Empty); } }
    }

    public void SetTabs(IEnumerable<string> names) { titles.Clear(); titles.AddRange(names); Invalidate(); }
    /// <summary>A small dot on a tab, for "something new here".</summary>
    public void SetBadge(int index, bool on) { if (on ? badges.Add(index) : badges.Remove(index)) Invalidate(); }
    public void SetTitle(int index, string text) { if (index < titles.Count && titles[index] != text) { titles[index] = text; Invalidate(); } }

    protected override Size DefaultSize => new(800, 64);

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        Height = Math.Max(LogicalToDeviceUnits(64), Font.Height * 4);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Back);
        hits.Clear();
        int pad = LogicalToDeviceUnits(14);
        int x = pad;

        if (appIcon is not null)
        {
            int size = LogicalToDeviceUnits(24);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawIcon(appIcon, new Rectangle(x, (Height - size) / 2, size, size));
            x += size + LogicalToDeviceUnits(8);
        }
        using (var brand = new Font(Font.FontFamily, Font.Size + 3f, FontStyle.Bold))
        {
            var sz = TextRenderer.MeasureText(g, "AppRelo", brand, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "AppRelo", brand, new Point(x, (Height - sz.Height) / 2), Brand, TextFormatFlags.NoPadding);
            x += sz.Width + LogicalToDeviceUnits(30);
        }

        int padX = LogicalToDeviceUnits(22), iconSize = LogicalToDeviceUnits(22), iconGap = LogicalToDeviceUnits(9);
        for (int i = 0; i < titles.Count; i++)
        {
            bool isSelected = i == selected;
            using var font = new Font(Font.FontFamily, Font.Size + 1.5f, isSelected ? FontStyle.Bold : FontStyle.Regular);
            var size = TextRenderer.MeasureText(g, titles[i], font, Size.Empty, TextFormatFlags.NoPadding);
            int width = padX + iconSize + iconGap + size.Width + padX;
            var rect = new Rectangle(x, 0, width, Height);
            hits.Add(rect);
            var textColor = isSelected || i == hover ? Active : Idle;

            // selected tab: lighter block; hovered: a faint one. A thin divider after each tab keeps them apart.
            if (isSelected || i == hover)
                using (var fill = new SolidBrush(isSelected ? SelectedFill : HoverFill)) g.FillRectangle(fill, rect);
            using (var line = new Pen(Divider)) g.DrawLine(line, rect.Right - 1, Height / 5, rect.Right - 1, Height - Height / 5);

            // icon + text, vertically centred as one group
            using (var icon = Icons[i % Icons.Length](isSelected || i == hover ? Active : Idle, iconSize))
                g.DrawImage(icon, rect.X + padX, (Height - iconSize) / 2);
            TextRenderer.DrawText(g, titles[i], font, new Point(rect.X + padX + iconSize + iconGap, (Height - size.Height) / 2),
                textColor, TextFormatFlags.NoPadding);

            if (badges.Contains(i))
                using (var dot = new SolidBrush(Color.FromArgb(255, 99, 71))) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.FillEllipse(dot, rect.Right - padX + LogicalToDeviceUnits(4), Height / 2 - iconSize / 2 - LogicalToDeviceUnits(2), LogicalToDeviceUnits(10), LogicalToDeviceUnits(10)); }
            if (isSelected)
                using (var bar = new SolidBrush(Theme.Pick(Underline[i % Underline.Length], SystemColors.HighlightText)))
                    g.FillRectangle(bar, rect.X, Height - LogicalToDeviceUnits(4), rect.Width - 1, LogicalToDeviceUnits(4));
            x += width;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = hits.FindIndex(r => r.Contains(e.Location));
        if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover != -1) { hover = -1; Invalidate(); } }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int h = hits.FindIndex(r => r.Contains(e.Location));
        if (h >= 0) SelectedIndex = h;
    }

    // ------------------------------------------------------------ title bar

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Paints the title bar in the band's colour (Windows 11 22000+; older Windows keeps its normal title bar).</summary>
    public static void ApplyTitleBar(Form form)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || Theme.HighContrast) return;
        int dark = 1, caption = ToColorRef(Back), text = ToColorRef(Color.White), border = ToColorRef(Color.FromArgb(48, 62, 84));
        DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));     // dark caption buttons
        DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));  // DWMWA_CAPTION_COLOR
        DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));     // DWMWA_TEXT_COLOR
        DwmSetWindowAttribute(form.Handle, 34, ref border, sizeof(int));   // DWMWA_BORDER_COLOR
    }

    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
}

/// <summary>A TabControl whose own header row is hidden: the pages fill it completely and <see cref="HeaderBar"/> does the switching.</summary>
internal sealed class HeaderlessTabControl : TabControl
{
    private const int TcmAdjustRect = 0x1328;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == TcmAdjustRect && !DesignMode) { m.Result = 1; return; }
        base.WndProc(ref m);
    }
}
