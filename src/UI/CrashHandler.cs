using AppRelo.Core;

namespace AppRelo.UI;

/// <summary>
/// Writes unexpected errors to the daily log instead of losing them, and tells the user where to look.
/// Moves and rollbacks are journaled step by step, so a crash mid-operation shows up for recovery on the next start.
/// </summary>
internal static class CrashHandler
{
    private static int showing;

    public static void Install()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Report(e.Exception, fatal: false);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report(e.ExceptionObject as Exception, fatal: e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log(e.Exception, Loc.T("背景工作")); e.SetObserved(); };
    }

    private static void Report(Exception? ex, bool fatal)
    {
        Log(ex, fatal ? Loc.T("程式即將關閉") : Loc.T("介面"));
        // One dialog at a time: a failing paint or timer handler would otherwise stack them up.
        if (Interlocked.Exchange(ref showing, 1) == 1) return;
        try
        {
            string text = (fatal
                    ? Loc.T("AppRelo 發生未預期的錯誤，必須關閉。")
                    : Loc.T("AppRelo 發生未預期的錯誤。"))
                + "\r\n\r\n" + (ex?.Message ?? "")
                + "\r\n\r\n" + Loc.F("詳細內容已寫入紀錄檔：{0}", AppLog.Directory)
                + "\r\n\r\n" + Loc.T("若剛才正在搬移或還原，請重新開啟 AppRelo，到「紀錄與還原」檢查那一筆紀錄。");
            MessageBox.Show(text, "AppRelo", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { /* nothing more can be done */ }
        finally { Volatile.Write(ref showing, 0); }
    }

    private static void Log(Exception? ex, string where)
        => AppLog.Write(Loc.F("未預期的錯誤（{0}）：{1}", where, ex?.ToString() ?? "(no details)"));
}
