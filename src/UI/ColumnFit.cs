namespace AppRelo.UI;

/// <summary>Keeps a details ListView's columns spread over its full width, in proportion to the widths they were created with.</summary>
internal static class ColumnFit
{
    public static void Attach(ListView list)
    {
        var weights = list.Columns.Cast<ColumnHeader>().Select(c => (double)c.Width).ToArray();
        bool fitting = false;

        void Fit()
        {
            if (fitting || list.Columns.Count != weights.Length || !list.IsHandleCreated) return;
            int available = list.ClientSize.Width;
            if (available <= 0) return;
            double total = weights.Sum();
            fitting = true;
            list.BeginUpdate();
            try
            {
                for (int i = 0; i < weights.Length; i++)
                {
                    int min = list.LogicalToDeviceUnits((int)(weights[i] * 0.55));
                    list.Columns[i].Width = Math.Max(min, (int)(available * weights[i] / total));
                }
            }
            finally { list.EndUpdate(); fitting = false; }
        }

        list.Resize += (_, _) => Fit();
        list.HandleCreated += (_, _) => Fit();
        list.VisibleChanged += (_, _) => { if (list.Visible) Fit(); };
        Fit();
    }
}
