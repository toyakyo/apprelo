using System.Reflection;
using System.Security.Principal;

namespace AppRelo.Core;

internal static class AppInfo
{
    public static string Version { get; } = FormatVersion(Assembly.GetExecutingAssembly().GetName().Version);

    private static string FormatVersion(Version? v) => v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";

    public static bool IsAdministrator() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes:N0} B" : $"{value:0.##} {units[unit]}";
    }
}

/// <summary>Appends log lines to %ProgramData%\AppRelo\logs\yyyy-MM-dd.log so a failed run can be reviewed later.</summary>
internal static class AppLog
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                string dir = Path.Combine(Journal.DataDirectory, "logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd}.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break an operation */ }
    }
}

internal static class SafeDelete
{
    /// <summary>
    /// Deletes a folder tree that AppRelo created or retained. Links inside it are removed as links,
    /// never followed, and read-only attributes are cleared first.
    /// </summary>
    public static void Tree(string path)
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists) return;
        if (root.Parent is null) throw new InvalidOperationException("拒絕刪除磁碟根目錄。");
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException($"「{path}」是連結，拒絕當成資料夾刪除。");
        DeleteContents(root);
        root.Attributes = FileAttributes.Directory;
        root.Delete(false);
    }

    private static void DeleteContents(DirectoryInfo dir)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var info in dir.EnumerateFileSystemInfos("*", options).ToList())
        {
            bool isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
            bool isLink = (info.Attributes & FileAttributes.ReparsePoint) != 0;
            if (isDirectory && !isLink)
            {
                DeleteContents((DirectoryInfo)info);
                info.Attributes = FileAttributes.Directory;
                ((DirectoryInfo)info).Delete(false);
            }
            else if (isDirectory)
            {
                // Removing a junction or directory symlink only removes the link itself.
                Directory.Delete(info.FullName, false);
            }
            else
            {
                if ((info.Attributes & FileAttributes.ReadOnly) != 0) info.Attributes &= ~FileAttributes.ReadOnly;
                info.Delete();
            }
        }
    }
}

internal static class LockCheck
{
    private static readonly string[] Priority = [".exe", ".dll", ".sys", ".node", ".pak", ".db", ".sqlite"];
    private const int MaxFiles = 5000;

    /// <summary>
    /// Lists processes holding files of the tree open. Checks program files first and at most 5000 files.
    /// Returns null when the check itself could not run.
    /// </summary>
    public static IReadOnlyList<(int Pid, string Name)>? Find(TreeManifest manifest)
    {
        var files = manifest.FilePaths()
            .OrderBy(f => Priority.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase) ? 0 : 1)
            .Take(MaxFiles).ToList();
        try { return Native.FindLockingProcesses(files); }
        catch { return null; }
    }
}
