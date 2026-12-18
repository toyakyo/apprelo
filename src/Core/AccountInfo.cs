using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AppRelo.Core;

/// <summary>
/// Which user's <c>HKCU</c> the registry search reads. AppRelo runs elevated; if the elevation was approved with another
/// administrator's credentials, that account's HKCU is read, not the one of the person signed in at the desktop.
/// </summary>
internal static class AccountInfo
{
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, uint session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr memory);
    private const int WtsUserName = 5, WtsDomainName = 7;

    /// <summary>The account this process runs as (its HKCU is the one that is read), as DOMAIN\user.</summary>
    public static string Process()
    {
        try { return WindowsIdentity.GetCurrent().Name; }
        catch (Exception) { return ""; }
    }

    /// <summary>The account signed in at the physical console, as DOMAIN\user; empty when it cannot be determined.</summary>
    public static string ConsoleUser()
    {
        try
        {
            uint session = WTSGetActiveConsoleSessionId();
            if (session == 0xFFFFFFFF) return "";
            string user = Query(session, WtsUserName), domain = Query(session, WtsDomainName);
            return user.Length == 0 ? "" : domain.Length > 0 ? domain + "\\" + user : user;
        }
        catch (Exception) { return ""; }
    }

    private static string Query(uint session, int infoClass)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, infoClass, out var buffer, out _)) return "";
        try { return Marshal.PtrToStringUni(buffer) ?? ""; }
        finally { WTSFreeMemory(buffer); }
    }

    /// <summary>True when both are known and name different accounts (the domain part is ignored when one side lacks it).</summary>
    public static bool Differ(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        string ua = User(a), ub = User(b);
        if (!ua.Equals(ub, StringComparison.OrdinalIgnoreCase)) return true;
        string da = Domain(a), db = Domain(b);
        return da.Length > 0 && db.Length > 0 && !da.Equals(db, StringComparison.OrdinalIgnoreCase);
    }

    private static string User(string name) => name[(name.LastIndexOf('\\') + 1)..];
    private static string Domain(string name) => name.Contains('\\') ? name[..name.IndexOf('\\')] : "";
}
