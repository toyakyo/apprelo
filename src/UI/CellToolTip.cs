namespace AppRelo.UI;

/// <summary>Shows the full text of a details-list cell in a tooltip when the column is too narrow to show all of it.</summary>
internal sealed class CellToolTip
{
    private readonly ListView list;
    private readonly ToolTip tip = new() { InitialDelay = 350, ReshowDelay = 100, AutoPopDelay = 30000 };
    private ListViewItem? lastItem;
    private int lastColumn = -1;

    private CellToolTip(ListView list)
    {
        this.list = list;
        list.ShowItemToolTips = false; // the built-in one only covers the first column and only when it is cut off
        list.MouseMove += (_, e) => Update(e.Location);
        list.MouseLeave += (_, _) => Hide();
        list.MouseWheel += (_, _) => Hide();
        list.Disposed += (_, _) => tip.Dispose();
    }

    public static void Attach(ListView list) => _ = new CellToolTip(list);

    private void Hide()
    {
        tip.Hide(list);
        lastItem = null;
        lastColumn = -1;
    }

    private void Update(Point point)
    {
        var hit = list.HitTest(point);
        if (hit.Item is null || hit.SubItem is null) { Hide(); return; }
        int column = hit.Item.SubItems.IndexOf(hit.SubItem);
        if (hit.Item == lastItem && column == lastColumn) return;
        lastItem = hit.Item;
        lastColumn = column;

        string text = hit.SubItem.Text;
        if (string.IsNullOrWhiteSpace(text) || column < 0 || column >= list.Columns.Count) { tip.Hide(list); return; }
        int room = list.Columns[column].Width - list.LogicalToDeviceUnits(column == 0 ? 28 : 12);
        bool cutOff = text.Contains('\n') || TextRenderer.MeasureText(text, list.Font).Width > room;
        if (!cutOff) { tip.Hide(list); return; }
        tip.Show(Wrap(text, 90), list, point.X + 16, point.Y + 22);
    }

    private static string Wrap(string text, int width)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            string rest = paragraph;
            while (rest.Length > width) { lines.Add(rest[..width]); rest = rest[width..]; }
            lines.Add(rest);
        }
        return string.Join("\r\n", lines);
    }
}
