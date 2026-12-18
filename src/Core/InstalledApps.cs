using Microsoft.Win32;

namespace AppRelo.Core;

/// <summary>One program from the Windows uninstall list, with what AppRelo can do with it.</summary>
internal sealed class InstalledApp
{
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    /// <summary>Folder to move, or empty when it could not be found.</summary>
    public string Location { get; set; } = "";
    /// <summary>True when <see cref="Location"/> was taken from the uninstaller's folder rather than InstallLocation.</summary>
    public bool LocationGuessed { get; init; }
    /// <summary>Icon file and index from DisplayIcon, or the folder's first exe.</summary>
    public string IconFile { get; set; } = "";
    public int IconIndex { get; set; }
    public long EstimatedBytes { get; init; }
    /// <summary>電腦（64 位元）, 電腦（32 位元） or 目前使用者.</summary>
    public string Scope { get; init; } = "";

    /// <summary>Null when the folder can be moved; otherwise why not.</summary>
    public string? Blocked { get; set; }
    /// <summary>Shown even when the folder can be moved, for example when other programs share it.</summary>
    public string? Note { get; set; }
    /// <summary>Set when the folder is already linked by a completed AppRelo move.</summary>
    public OperationRecord? MovedBy { get; set; }

    public string StatusText => MovedBy is not null ? Loc.T("已搬移") : Blocked is not null ? Loc.T("無法搬移") : Note is not null ? Loc.T("可搬移（注意）") : Loc.T("可搬移");
}

/// <summary>
/// Reads installed programs from the registry's uninstall keys (read only) and decides which can be moved.
/// No folder sizes are computed here so the list stays fast; the move itself rescans.
/// </summary>
internal static class InstalledApps
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> Load(IReadOnlyList<OperationRecord> operations)
    {
        var apps = new List<InstalledApp>();
        Read(apps, RegistryHive.LocalMachine, RegistryView.Registry64, Loc.T("電腦（64 位元）"));
        Read(apps, RegistryHive.LocalMachine, RegistryView.Registry32, Loc.T("電腦（32 位元）"));
        Read(apps, RegistryHive.CurrentUser, RegistryView.Default, Loc.T("目前使用者"));

        // The 64- and 32-bit views are the same key on 32-bit Windows, and some installers write both.
        apps = apps
            .GroupBy(a => (a.Name.ToUpperInvariant(), LinkPaths.Normalize(a.Location).ToUpperInvariant()))
            .Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var app in apps) Classify(app, apps, operations);
        return apps;
    }

    private static void Read(List<InstalledApp> apps, RegistryHive hive, RegistryView view, string scope)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = baseKey.OpenSubKey(UninstallKey);
            if (uninstall is null) return;
            foreach (string name in uninstall.GetSubKeyNames())
            {
                try
                {
                    using var key = uninstall.OpenSubKey(name);
                    if (key is null) continue;
                    if (ReadApp(key, scope) is { } app) apps.Add(app);
                }
                catch (Exception) { /* one unreadable entry should not hide the rest */ }
            }
        }
        catch (Exception) { /* missing view or no access: nothing to list from it */ }
    }

    private static InstalledApp? ReadApp(RegistryKey key, string scope)
    {
        string name = Text(key, "DisplayName");
        if (name.Length == 0) return null;
        if (key.GetValue("SystemComponent") is int system && system == 1) return null;
        if (Text(key, "ParentKeyName").Length > 0) return null; // updates listed under their product
        string release = Text(key, "ReleaseType");
        if (release.Contains("Update", StringComparison.OrdinalIgnoreCase) || release.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)) return null;

        string location = CleanPath(Text(key, "InstallLocation"));
        bool guessed = false;
        if (location.Length == 0)
        {
            // Inno Setup (unins000.exe) and most NSIS uninstallers sit in the program's own folder.
            string uninstaller = ExePath(Text(key, "UninstallString"));
            if (uninstaller.Length > 0 && !IsSystemExe(uninstaller) && Path.GetDirectoryName(uninstaller) is { Length: > 0 } dir)
            {
                // Some installers keep the uninstaller in a subfolder such as "uninst"; the program is its parent.
                string leaf = Path.GetFileName(dir);
                if (leaf.StartsWith("unins", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith("_unins", StringComparison.OrdinalIgnoreCase))
                    dir = Path.GetDirectoryName(dir) ?? dir;
                location = dir;
                guessed = true;
            }
        }

        var (iconFile, iconIndex) = ParseIcon(Text(key, "DisplayIcon"));
        long sizeKb = key.GetValue("EstimatedSize") is int kb && kb > 0 ? kb : 0;
        return new InstalledApp
        {
            Name = name,
            Publisher = Text(key, "Publisher"),
            Version = Text(key, "DisplayVersion"),
            Location = location,
            LocationGuessed = guessed,
            IconFile = iconFile,
            IconIndex = iconIndex,
            EstimatedBytes = sizeKb * 1024,
            Scope = scope,
        };
    }

    private static void Classify(InstalledApp app, List<InstalledApp> all, IReadOnlyList<OperationRecord> operations)
    {
        if (app.Location.Length == 0) { app.Blocked = Loc.T("安裝資訊沒有記錄安裝資料夾，請改用「搬移」分頁手動選擇。"); return; }
        string full;
        try { full = LinkPaths.Normalize(Path.GetFullPath(app.Location)); }
        catch (Exception) { app.Blocked = Loc.T("安裝資料夾路徑無效。"); return; }
        app.Location = full;

        if (operations.FirstOrDefault(o => o.Status == OperationStatus.Completed && LinkPaths.SamePath(o.Source, full)) is { } moved)
        {
            app.MovedBy = moved;
            app.Blocked = Loc.F("已搬移到「{0}」。要搬回請到「紀錄與還原」。", moved.Target);
            return;
        }
        try
        {
            if (!Directory.Exists(full)) { app.Blocked = Loc.T("安裝資料夾不存在（程式可能已移除）。"); return; }
            if (PathGuard.CheckSource(full) is { } reason) { app.Blocked = reason; return; }
        }
        catch (Exception ex) { app.Blocked = Loc.T("無法檢查安裝資料夾：") + ex.Message; return; }

        var notes = new List<string>();
        if (app.LocationGuessed) notes.Add(Loc.T("安裝資料夾是從解除安裝程式的位置推測的，請確認路徑正確"));
        if (PathGuard.VersionedFolderWarning(full, app.Version) is { } versionWarning)
            notes.Add(versionWarning);
        int sharing = all.Count(o => !ReferenceEquals(o, app) && o.Location.Length > 0
            && (LinkPaths.SamePath(o.Location, full) || LinkPaths.IsUnder(o.Location, full)));
        if (sharing > 0) notes.Add(Loc.F("這個資料夾裡還有另外 {0} 個程式，會一起搬移", sharing));
        if (all.Any(o => !ReferenceEquals(o, app) && o.Location.Length > 0 && LinkPaths.IsUnder(full, o.Location) && !LinkPaths.SamePath(full, o.Location)))
            notes.Add(Loc.T("這個資料夾位在另一個程式的資料夾裡面"));
        if (notes.Count > 0) app.Note = string.Join(Loc.T("；"), notes) + Loc.T("。");
    }

    /// <summary>Finds an icon source for an app whose DisplayIcon is missing or unusable.</summary>
    public static (string File, int Index) IconSource(InstalledApp app)
    {
        if (app.IconFile.Length > 0 && File.Exists(app.IconFile)) return (app.IconFile, app.IconIndex);
        if (app.Location.Length > 0 && Directory.Exists(app.Location))
        {
            try
            {
                string? exe = Directory.EnumerateFiles(app.Location, "*.exe")
                    .FirstOrDefault(f => !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase));
                if (exe is not null) return (exe, 0);
            }
            catch (Exception) { /* fall through to no icon */ }
        }
        return ("", 0);
    }

    private static string Text(RegistryKey key, string name)
        => (key.GetValue(name) as string)?.Trim() ?? "";

    private static string CleanPath(string value)
    {
        value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"').Trim());
        if (value.Length > 3) value = value.TrimEnd('\\');
        return value;
    }

    /// <summary>Extracts the executable path from a command line such as "C:\X\unins000.exe" /SILENT.</summary>
    private static string ExePath(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.Length == 0) return "";
        if (command[0] == '"')
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : "";
        }
        int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? command[..(exe + 4)] : "";
    }

    private static bool IsSystemExe(string path)
    {
        string name = Path.GetFileName(path);
        return name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
            || name.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase)
            || LinkPaths.IsUnder(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    }

    private static (string File, int Index) ParseIcon(string value)
    {
        value = Environment.ExpandEnvironmentVariables(value.Trim());
        if (value.Length == 0) return ("", 0);
        int index = 0;
        string file = value;
        int comma = value.LastIndexOf(',');
        if (comma > 0 && int.TryParse(value[(comma + 1)..].Trim(), out int parsed))
        {
            file = value[..comma];
            index = parsed;
        }
        return (file.Trim().Trim('"'), index);
    }
}
