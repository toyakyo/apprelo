using System.Drawing.Drawing2D;

namespace AppRelo.UI;

/// <summary>Small vector icons for the toolbar buttons, drawn at the button's DPI so they stay sharp.</summary>
internal static class ToolIcons
{
    /// <summary>A circular arrow (reload).</summary>
    public static Bitmap Refresh(Color color, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = Math.Max(1.8f, size / 9f), pad = size * 0.2f;
        var rect = new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad);
        using var pen = new Pen(color, w) { StartCap = LineCap.Round, EndCap = LineCap.Flat };
        g.DrawArc(pen, rect, -60, 290);
        // arrow head at the end of the arc (the arc ends at angle 230°)
        double angle = 230 * Math.PI / 180;
        var center = new PointF(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        float r = rect.Width / 2;
        var tip = new PointF(center.X + r * (float)Math.Cos(angle), center.Y + r * (float)Math.Sin(angle));
        float a = size * 0.26f;
        // tangent direction at the end of a clockwise arc
        double tx = -Math.Sin(angle), ty = Math.Cos(angle);
        double nx = Math.Cos(angle), ny = Math.Sin(angle);
        var head = new[]
        {
            new PointF((float)(tip.X + tx * a * 0.9), (float)(tip.Y + ty * a * 0.9)),
            new PointF((float)(tip.X + nx * a * 0.75), (float)(tip.Y + ny * a * 0.75)),
            new PointF((float)(tip.X - nx * a * 0.75), (float)(tip.Y - ny * a * 0.75)),
        };
        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, head);
        return bmp;
    }

    /// <summary>A folder with an arrow leaving it (move out).</summary>
    public static Bitmap Move(Color color, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float u = size / 24f;
        using var brush = new SolidBrush(color);
        // folder body with a tab
        using (var folder = new GraphicsPath())
        {
            folder.AddPolygon([new PointF(2 * u, 6 * u), new PointF(8 * u, 6 * u), new PointF(10 * u, 8 * u), new PointF(15 * u, 8 * u),
                               new PointF(15 * u, 20 * u), new PointF(2 * u, 20 * u)]);
            g.FillPath(brush, folder);
        }
        // arrow pointing right, leaving the folder
        using var pen = new Pen(color, Math.Max(1.8f, 2.2f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, 12 * u, 14 * u, 20 * u, 14 * u);
        g.FillPolygon(brush, [new PointF(22.5f * u, 14 * u), new PointF(17.5f * u, 9.8f * u), new PointF(17.5f * u, 18.2f * u)]);
        return bmp;
    }
}
