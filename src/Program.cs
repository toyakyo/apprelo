using AppRelo.Core;
using AppRelo.UI;

namespace AppRelo;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        if (!AppInfo.IsAdministrator())
        {
            MessageBox.Show("請以系統管理員身分執行 AppRelo。", "需要提高權限", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Two copies working on the same journal could undo each other's work.
        using var mutex = new Mutex(true, @"Global\AppRelo.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("AppRelo 已經在執行中。", "AppRelo", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.Run(new MainForm());
    }
}
