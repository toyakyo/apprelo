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
    /// <summary>The raw UninstallString command line (its executable is a late icon source).</summary>
    public string UninstallString { get; init; } = "";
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
            UninstallString = Text(key, "UninstallString"),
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
        if (operations.FirstOrDefault(o => o.Status == OperationStatus.Completed && LinkPaths.IsUnder(full, o.Source) && !LinkPaths.SamePath(o.Source, full)) is { } parentMoved)
        {
            app.MovedBy = parentMoved;
            app.Blocked = Loc.F("它的上層資料夾已搬移到「{0}」。要搬回請到「紀錄與還原」。", parentMoved.Target);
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

    /// <summary>
    /// Where an app's icon might come from, best first: its DisplayIcon (unless that is a generic Windows file such as msiexec.exe),
    /// then executables in its folder. <paramref name="deep"/> also looks one folder down, prefers an executable named like the app,
    /// and tries the App Paths entry and the uninstaller's own icon.
    /// </summary>
    public static IEnumerable<(string File, int Index)> IconCandidates(InstalledApp app, bool deep)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasLocation = app.Location.Length > 0 && Directory.Exists(app.Location);
        (string, int)? generic = null;

        if (app.IconFile.Length > 0 && File.Exists(app.IconFile))
        {
            if (IsGenericIconFile(app.IconFile)) generic = (app.IconFile, app.IconIndex);
            else if (seen.Add(app.IconFile + "," + app.IconIndex)) yield return (app.IconFile, app.IconIndex);
        }

        if (hasLocation)
            foreach (string exe in FolderExecutables(app, deep))
                if (seen.Add(exe + ",0")) yield return (exe, 0);

        if (deep)
        {
            foreach (string exe in AppPathsExecutables(app))
                if (seen.Add(exe + ",0")) yield return (exe, 0);
            string uninstaller = ExePath(app.UninstallString);
            if (uninstaller.Length > 0 && File.Exists(uninstaller) && !IsSystemExe(uninstaller) && seen.Add(uninstaller + ",0")) yield return (uninstaller, 0);
        }

        if (generic is { } g) yield return g; // last resort: better a generic icon than none
    }

    /// <summary>True for icons that come from Windows itself (msiexec.exe, system DLLs): every MSI program would look the same.</summary>
    public static bool IsGenericIconFile(string file) => IsSystemExe(file);

    private static IEnumerable<string> FolderExecutables(InstalledApp app, bool deep)
    {
        var found = new List<string>();
        try
        {
            found.AddRange(Directory.EnumerateFiles(app.Location, "*.exe").Take(60));
            if (deep)
                foreach (string dir in Directory.EnumerateDirectories(app.Location).Take(30))
                    try { found.AddRange(Directory.EnumerateFiles(dir, "*.exe").Take(20)); } catch (Exception) { /* unreadable subfolder */ }
        }
        catch (Exception) { /* unreadable folder: no candidates */ }

        string key = Normalize(app.Name);
        static bool Noise(string file)
        {
            string n = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            return n.StartsWith("unins") || n.Contains("uninstall") || n.Contains("setup") || n.Contains("crash") || n.Contains("update")
                || n.Contains("helper") || n.Contains("report") || n.Contains("vc_redist") || n.Contains("install");
        }
        long Size(string f) { try { return new FileInfo(f).Length; } catch (Exception) { return 0; } }

        var usable = found.Where(f => !Noise(f)).ToList();
        if (!deep) return usable.Take(1).Concat(found.Where(f => !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase)).Take(1));
        return usable
            .OrderByDescending(f => { string n = Normalize(Path.GetFileNameWithoutExtension(f)); return n.Length >= 3 && (key.Contains(n) || n.Contains(key)) ? 1 : 0; })
            .ThenByDescending(Size)
            .Take(6);
    }

    private static IEnumerable<string> AppPathsExecutables(InstalledApp app)
    {
        if (app.Location.Length == 0) yield break;
        var results = new List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var paths = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (paths is null) continue;
                foreach (string name in paths.GetSubKeyNames())
                {
                    using var sub = paths.OpenSubKey(name);
                    string exe = ((sub?.GetValue("") as string) ?? "").Trim().Trim('"');
                    if (exe.Length > 0 && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && LinkPaths.IsUnder(exe, app.Location) && File.Exists(exe)) results.Add(exe);
                }
            }
            catch (Exception) { /* registry unreadable: skip */ }
        }
        foreach (string r in results.Distinct(StringComparer.OrdinalIgnoreCase)) yield return r;
    }

    private static string Normalize(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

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
