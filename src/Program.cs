using AppRelo.Core;
using AppRelo.UI;

namespace AppRelo;

internal static class Program
{
    /// <summary>Passed by AppRelo to the copy it starts when it restarts itself, e.g. after a language change.</summary>
    internal const string RestartArgument = "--restarted";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Loc.Initialize(UserSettings.Load().Language);
        CrashHandler.Install();
        if (!AppInfo.IsAdministrator())
        {
            MessageBox.Show(Loc.T("請以系統管理員身分執行 AppRelo。"), Loc.T("需要提高權限"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Two copies working on the same journal could undo each other's work.
        using var mutex = new Mutex(true, @"Global\AppRelo.SingleInstance", out bool owned);
        // A restarted copy starts while the old one is still closing, so it waits for the old one to let go.
        if (!owned && args.Contains(RestartArgument, StringComparer.OrdinalIgnoreCase)) owned = WaitForPreviousInstance(mutex);
        if (!owned)
        {
            MessageBox.Show(Loc.T("AppRelo 已經在執行中。"), "AppRelo", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try { Application.Run(new MainForm()); }
        finally { mutex.ReleaseMutex(); }
    }

    private static bool WaitForPreviousInstance(Mutex mutex)
    {
        try { return mutex.WaitOne(TimeSpan.FromSeconds(15)); }
        catch (AbandonedMutexException) { return true; } // the old copy ended without releasing it; we own it now
    }
}
