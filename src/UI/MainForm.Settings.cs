using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>Remembers the window position and size, the movable-only filter and the app list's sort between runs.</summary>
internal sealed partial class MainForm
{
    private readonly UserSettings settings = UserSettings.Load();

    private void RestoreWindow()
    {
        Width = 980; Height = 720;
        StartPosition = FormStartPosition.CenterScreen;

        if (settings is { Left: { } left, Top: { } top, Width: { } width, Height: { } height }
            && width >= MinimumSize.Width && height >= MinimumSize.Height)
        {
            var saved = new Rectangle(left, top, width, height);
            // Ignore a position that is (almost) off every screen, for example after a monitor was unplugged.
            bool visible = Screen.AllScreens.Any(s =>
            {
                var overlap = Rectangle.Intersect(s.WorkingArea, saved);
                return overlap.Width >= 120 && overlap.Height >= 60;
            });
            if (visible)
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = saved;
            }
        }
        if (settings.Maximized) WindowState = FormWindowState.Maximized;
    }

    private void SaveSettings()
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        settings.Left = bounds.Left;
        settings.Top = bounds.Top;
        settings.Width = bounds.Width;
        settings.Height = bounds.Height;
        settings.Maximized = WindowState == FormWindowState.Maximized;
        settings.VerifyContent = verifyContent.Checked;
        settings.OnlyMovable = onlyMovable.Checked;
        settings.AppSortColumn = appSortColumn;
        settings.AppSortAscending = appSortAscending;
        settings.AppView = appView.SelectedIndex;
        settings.Save();
    }
}
