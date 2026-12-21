using System.Drawing.Drawing2D;
using AppRelo.Core;

namespace AppRelo.UI;

internal sealed record DriveSnapshot(string Name, string Label, string Format, long Total, long Free, bool ProgramFolders = false, DriveType Type = DriveType.Fixed, bool Ready = true, bool External = false)
{
    /// <summary>CD-ROM and removable drives are listed so no drive seems to be missing, but they cannot be a move destination.</summary>
    public bool CanHost => DriveRules.CanHostPrograms(Type);

    public long Used => Total - Free;
    public double FreeRatio => Total > 0 ? (double)Free / Total : 0;

    /// <summary>Free space below 10% is red, below 20% amber, otherwise green. Moving a program off a full drive turns it green again.</summary>
    public DriveLevel Level => !CanHost ? DriveLevel.Warning : FreeRatio < DriveThresholds.Critical ? DriveLevel.Critical
        : FreeRatio < DriveThresholds.Warning || External ? DriveLevel.Warning : DriveLevel.Healthy;
}

internal enum DriveLevel { Healthy, Warning, Critical }

internal static class DriveThresholds
{
    public const double Critical = 0.10;
    public const double Warning = 0.20;
}

/// <summary>A row of drive cards (one hard-disk icon and capacity bar per drive) that refreshes itself every two seconds.</summary>
internal sealed class DriveStrip : FlowLayoutPanel
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    private readonly List<DriveCard> cards = [];
    private bool refreshing;

    /// <summary>False stops the timer and the first read, so a caller (or a test) can supply its own drives through Apply.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AutoRefresh { get; set; } = true;

    /// <summary>Raised on the UI thread when the set of drives changes (and after the first read), e.g. a USB disk is plugged or unplugged.</summary>
    public event Action? DrivesChanged;

    /// <summary>Raised when the user presses the one-click button on a drive card.</summary>
    public event Action<DriveSnapshot>? CreateProgramFoldersRequested;

    /// <summary>Re-reads the drives now instead of waiting for the next tick.</summary>
    public void RefreshNow() => _ = RefreshAsync();

    public DriveStrip()
    {
        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = true;
        FlowDirection = FlowDirection.LeftToRight;
        Margin = new Padding(0, 0, 0, 4);
        DoubleBuffered = true;
        timer.Tick += async (_, _) => { if (AutoRefresh) await RefreshAsync(); };
        HandleCreated += async (_, _) => { if (!AutoRefresh) return; await RefreshAsync(); timer.Start(); };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }

    private async Task RefreshAsync()
    {
        if (refreshing || IsDisposed) return;
        refreshing = true;
        try
        {
            var snapshot = await Task.Run(Collect);
            if (!IsDisposed) Apply(snapshot);
        }
        catch (Exception) { /* keep showing the last values */ }
        finally { refreshing = false; }
    }

    private static List<DriveSnapshot> Collect()
    {
        var list = new List<DriveSnapshot>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom)) continue;
            try
            {
                if (!drive.IsReady)
                {
                    // An empty optical drive is still listed; an empty card reader is not.
                    if (drive.DriveType == DriveType.CDRom) list.Add(new DriveSnapshot(drive.Name.TrimEnd('\\'), "", "", 0, 0, false, DriveType.CDRom, false));
                    continue;
                }
                list.Add(new DriveSnapshot(drive.Name.TrimEnd('\\'), drive.VolumeLabel, drive.DriveFormat, drive.TotalSize, drive.AvailableFreeSpace,
                    !Core.ProgramFolders.IsSystemDrive(drive.Name) && Core.ProgramFolders.AllExist(drive.Name), drive.DriveType, true,
                    drive.DriveType == DriveType.Fixed && !Core.ProgramFolders.IsSystemDrive(drive.Name) && DriveRules.IsExternal(drive.Name)));
            }
            catch (Exception) { /* a drive that disappears while reading is simply skipped */ }
        }
        return list;
    }

    internal void Apply(List<DriveSnapshot> snapshot)
    {
        bool sameDrives = snapshot.Count == cards.Count && snapshot.Select(s => s.Name).SequenceEqual(cards.Select(c => c.Snapshot.Name));
        if (!sameDrives)
        {
            SuspendLayout();
            foreach (var old in cards) { Controls.Remove(old); old.Dispose(); }
            cards.Clear();
            foreach (var s in snapshot)
            {
                var card = new DriveCard(s);
                card.CreateProgramFoldersRequested += d => CreateProgramFoldersRequested?.Invoke(d);
                cards.Add(card);
                Controls.Add(card);
            }
            ResumeLayout(true);
            DrivesChanged?.Invoke();
            return;
        }
        for (int i = 0; i < cards.Count; i++) cards[i].SetSnapshot(snapshot[i]);
    }
}

/// <summary>
/// Hosts the <see cref="DriveStrip"/> with a height limit: up to two rows of cards are shown, and with more drives (Windows allows
/// 26) a vertical scroll bar appears inside this area, so the tabs and the log below always keep their room.
/// </summary>
internal sealed class DriveStripArea : Panel
{
    private const int MaxRows = 2;
    public DriveStrip Strip { get; } = new();

    public DriveStripArea()
    {
        AutoScroll = true;
        Strip.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        Strip.Location = new Point(0, 0);
        Controls.Add(Strip);
        Strip.SizeChanged += (_, _) => FitHeight();
        Strip.ControlAdded += (_, _) => FitHeight();
        Resize += (_, _) => FitWidth();
        Height = 80;
    }

    /// <summary>The height of <see cref="MaxRows"/> rows of cards, taken from the real cards (a row is as tall as its tallest card).</summary>
    private int MaxHeight
    {
        get
        {
            int row = Strip.Controls.Cast<Control>().Select(c => c.Height + c.Margin.Vertical).DefaultIfEmpty(80).Max();
            return row * MaxRows + Strip.Margin.Bottom;
        }
    }

    private void FitWidth()
    {
        // The scroll bar's width is always reserved so showing or hiding it never changes how the cards wrap.
        int width = Math.Max(100, ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
        Strip.MaximumSize = new Size(width, 0);
        Strip.Width = width;
        FitHeight();
    }

    private void FitHeight()
    {
        int wanted = Math.Min(Strip.Height + Strip.Margin.Bottom, MaxHeight);
        if (Height != wanted) Height = wanted;
    }
}

/// <summary>One drive: a small hard-disk icon, its letter and label, a capacity bar and a short text.</summary>
internal sealed class DriveCard : Control
{
    private static readonly Color Green = Theme.Pick(Color.FromArgb(46, 160, 82), SystemColors.Highlight);
    private static readonly Color Amber = Theme.Pick(Color.FromArgb(230, 160, 0), SystemColors.Highlight);
    private static readonly Color Red = Theme.Pick(Color.FromArgb(211, 47, 47), SystemColors.Highlight);

    private const int BaseHeight = 62;
    private readonly ToolTip tip = new();
    private readonly Button createButton = new() { UseVisualStyleBackColor = true };

    public event Action<DriveSnapshot>? CreateProgramFoldersRequested;

    public DriveSnapshot Snapshot { get; private set; }

    public DriveCard(DriveSnapshot snapshot)
    {
        Snapshot = snapshot;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        bool offerButton = !ProgramFolders.IsSystemDrive(snapshot.Name);
        Size = new Size(240, BaseHeight);
        if (offerButton)
        {
            createButton.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            ButtonStyle.Neutral(createButton);
            createButton.Click += (_, _) => CreateProgramFoldersRequested?.Invoke(Snapshot);
            Controls.Add(createButton);
        }
        Margin = new Padding(0, 0, 8, 6);
        SetTip();
        if (offerButton) UpdateButton();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tip.Dispose();
        base.Dispose(disposing);
    }

    public void SetSnapshot(DriveSnapshot next)
    {
        if (next == Snapshot) return;
        Snapshot = next;
        SetTip();
        if (!ProgramFolders.IsSystemDrive(next.Name)) UpdateButton();
        Invalidate();
    }

    private void UpdateButton()
    {
        createButton.Text = !Snapshot.CanHost ? Loc.T("不可作為搬移目的地") : Snapshot.ProgramFolders
            ? Loc.T("Program Files 已建立")
            : Loc.T("一鍵建立 Program Files");
        createButton.Enabled = Snapshot.CanHost && !Snapshot.ProgramFolders;
        // Size the button to its text so a long translation wraps inside the button instead of being clipped.
        int textHeight = TextRenderer.MeasureText(createButton.Text, createButton.Font, new Size(Width - 1 - 24, int.MaxValue), TextFormatFlags.WordBreak).Height;
        int buttonHeight = Math.Max(26, textHeight + 12);
        createButton.SetBounds(0, BaseHeight + 4, Width - 1, buttonHeight);
        Height = BaseHeight + 4 + buttonHeight + 2;
    }

    private void SetTip()
    {
        var s = Snapshot;
        if (!s.CanHost)
        {
            tip.SetToolTip(this, Loc.F("{0} {1}\r\n光碟機與卸除式磁碟不建議作為搬移目的地：搬移後程式必須持續可用，而這類磁碟可能沒有媒體、唯讀或被拔除。", s.Name, s.Label));
            return;
        }
        string text = Loc.F("{0} {1}\r\n{2}\r\n已使用 {3}\r\n剩餘 {4}（{5:P0}）\r\n總容量 {6}", s.Name, s.Label, s.Format, AppInfo.FormatBytes(s.Used), AppInfo.FormatBytes(s.Free), s.FreeRatio, AppInfo.FormatBytes(s.Total));
        tip.SetToolTip(this, s.External ? text + "\r\n" + Loc.T("⚠ 外接磁碟：拔除後，搬到這裡的程式會無法使用。") : text);
    }

    public static Color LevelColor(DriveLevel level) => level switch
    {
        DriveLevel.Critical => Red,
        DriveLevel.Warning => Amber,
        _ => Green,
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var s = Snapshot;
        var level = LevelColor(s.Level);

        var card = new Rectangle(0, 0, Width - 1, BaseHeight - 1);
        using (var path = Rounded(card, 8))
        using (var fill = new SolidBrush(Theme.Pick(SystemColors.ControlLightLight, SystemColors.Window)))
        using (var border = new Pen(Theme.Pick(Color.FromArgb(200, 200, 205), SystemColors.WindowText)))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        // hard-disk icon: grey body, a slot line and a status light in the drive's colour
        float iconW = BaseHeight * 0.62f, iconH = BaseHeight * 0.42f;
        float ix = 10, iy = (BaseHeight - iconH) / 2;
        var body = new RectangleF(ix, iy, iconW, iconH);
        using (var bodyPath = Rounded(Rectangle.Round(body), 5))
        using (var bodyBrush = new LinearGradientBrush(body, Color.FromArgb(235, 238, 242), Color.FromArgb(150, 158, 170), 90f))
        using (var bodyPen = new Pen(Color.FromArgb(105, 112, 124), 1.2f))
        {
            g.FillPath(bodyBrush, bodyPath);
            g.DrawPath(bodyPen, bodyPath);
            g.DrawLine(bodyPen, ix + 5, iy + iconH * 0.45f, ix + iconW - 5, iy + iconH * 0.45f);
        }
        using (var led = new SolidBrush(level))
            g.FillEllipse(led, ix + iconW - 13, iy + iconH - 11, 7, 7);

        float tx = ix + iconW + 10;
        float tw = Width - tx - 8;
        var boldFont = new Font(Font, FontStyle.Bold);
        var smallFont = new Font(Font.FontFamily, Math.Max(7.5f, Font.Size - 0.5f));
        try
        {
            string title = s.Label.Length > 0 ? $"{s.Name}  {s.Label}" : s.Name;
            if (s.External) title += "  [" + Loc.T("外接") + "]";
            TextRenderer.DrawText(g, title, boldFont, new Rectangle((int)tx, 6, (int)tw, 18), Theme.Pick(ForeColor, SystemColors.WindowText),
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            // capacity bar: filled part is the used space
            var bar = new Rectangle((int)tx, 27, (int)tw, 9);
            using (var track = Rounded(bar, 4))
            using (var trackBrush = new SolidBrush(Theme.Pick(Color.FromArgb(222, 225, 230), SystemColors.Window)))
            {
                g.FillPath(trackBrush, track);
                if (Theme.HighContrast)
                    using (var trackPen = new Pen(SystemColors.WindowText))
                        g.DrawPath(trackPen, track);
            }
            int usedWidth = s.Total > 0 ? (int)Math.Round(bar.Width * (double)s.Used / s.Total) : 0;
            if (usedWidth > 0)
            {
                var filled = new Rectangle(bar.X, bar.Y, Math.Max(usedWidth, 8), bar.Height);
                using var fillPath = Rounded(filled, 4);
                using var fillBrush = new SolidBrush(level);
                g.FillPath(fillBrush, fillPath);
            }

            string text = !s.Ready ? Loc.T("沒有光碟") : Loc.F("剩餘 {0} / {1}", AppInfo.FormatBytes(s.Free), AppInfo.FormatBytes(s.Total));
            TextRenderer.DrawText(g, text, smallFont, new Rectangle((int)tx, 40, (int)tw, 16),
                Theme.HighContrast ? SystemColors.WindowText : s.Level == DriveLevel.Critical ? Red : SystemColors.GrayText,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
        finally { boldFont.Dispose(); smallFont.Dispose(); }
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Max(1, radius * 2);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
