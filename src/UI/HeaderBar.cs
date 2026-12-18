using System.Runtime.InteropServices;

namespace AppRelo.UI;

/// <summary>
/// The dark band under the title bar: app icon and name on the left, then the page tabs. The title bar is painted in the same
/// colour (<see cref="ApplyTitleBar"/>), so the two read as one piece instead of a window with a toolbar.
/// </summary>
internal sealed class HeaderBar : Control
{
    public static readonly Color Back = Color.FromArgb(31, 42, 58);
    private static readonly Color Idle = Color.FromArgb(172, 186, 206);
    private static readonly Color[] Underline = [Color.FromArgb(84, 170, 240), Color.FromArgb(184, 146, 245), Color.FromArgb(255, 165, 70)];

    private readonly List<string> titles = [];
    private readonly List<Rectangle> hits = [];
    private readonly Icon? appIcon;
    private int selected;
    private int hover = -1;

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

    public int SelectedIndex
    {
        get => selected;
        set { if (value != selected && value >= 0 && value < titles.Count) { selected = value; Invalidate(); SelectedChanged?.Invoke(this, EventArgs.Empty); } }
    }

    public void SetTabs(IEnumerable<string> names) { titles.Clear(); titles.AddRange(names); Invalidate(); }
    public void SetTitle(int index, string text) { if (index < titles.Count && titles[index] != text) { titles[index] = text; Invalidate(); } }

    protected override Size DefaultSize => new(800, 52);

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        Height = Math.Max(LogicalToDeviceUnits(50), Font.Height * 3);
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
            TextRenderer.DrawText(g, "AppRelo", brand, new Point(x, (Height - sz.Height) / 2), Color.White, TextFormatFlags.NoPadding);
            x += sz.Width + LogicalToDeviceUnits(28);
        }

        int gap = LogicalToDeviceUnits(22);
        for (int i = 0; i < titles.Count; i++)
        {
            bool isSelected = i == selected;
            using var font = new Font(Font.FontFamily, Font.Size + 1f, isSelected ? FontStyle.Bold : FontStyle.Regular);
            var size = TextRenderer.MeasureText(g, titles[i], font, Size.Empty, TextFormatFlags.NoPadding);
            var rect = new Rectangle(x - gap / 2, 0, size.Width + gap, Height);
            hits.Add(rect);
            if (i == hover && !isSelected)
                using (var glow = new SolidBrush(Color.FromArgb(28, 255, 255, 255))) g.FillRectangle(glow, rect.X, LogicalToDeviceUnits(8), rect.Width, Height - LogicalToDeviceUnits(8));
            TextRenderer.DrawText(g, titles[i], font, new Point(x, (Height - size.Height) / 2 - 1),
                isSelected || i == hover ? Color.White : Idle, TextFormatFlags.NoPadding);
            if (isSelected)
                using (var bar = new SolidBrush(Underline[i % Underline.Length]))
                    g.FillRectangle(bar, rect.X + gap / 4, Height - LogicalToDeviceUnits(4), rect.Width - gap / 2, LogicalToDeviceUnits(3));
            x += size.Width + gap;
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
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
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
