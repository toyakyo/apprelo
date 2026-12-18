using System.Text.RegularExpressions;

namespace AppRelo.Core;

/// <summary>Refuses folders that must never be relocated with a link.</summary>
internal static class PathGuard
{
    private static readonly string[] ProtectedProgramFilesChildren =
    [
        "Common Files", "Internet Explorer", "Microsoft Update Health Tools", "dotnet", "ModifiableWindowsApps",
    ];

    private static readonly string[] ProtectedRootNames =
    [
        "System Volume Information", "Recovery", "Boot", "PerfLogs", "Config.Msi", "Documents and Settings",
    ];

    private static readonly Regex VersionDirectoryName = new(
        @"^(?:v)?\d+(?:\.\d+){1,4}(?:[-+][0-9A-Za-z][0-9A-Za-z.-]*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A name that ends in a version: "IntelliJ IDEA 2025.3.3", "Python-3.12", "Studio 2024".</summary>
    private static readonly Regex VersionSuffixName = new(
        @"[\s_-]v?(?:\d+(?:\.\d+){1,4}|(?:19|20)\d{2})$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Returns a warning when a selected install path appears to be a version-specific directory.</summary>
    public static string? VersionedFolderWarning(string path, string? displayVersion = null)
    {
        string leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        string version = displayVersion?.Trim() ?? "";
        bool matchesDisplayVersion = version.Length > 0
            && (leaf.Equals(version, StringComparison.OrdinalIgnoreCase)
                || leaf.Equals("v" + version.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase));
        if (!matchesDisplayVersion && !VersionDirectoryName.IsMatch(leaf) && !VersionSuffixName.IsMatch(leaf)) return null;

        return Loc.F("路徑最後一層「{0}」看起來是版本號資料夾。若更新程式在產品父資料夾建立新版本目錄，這個連結只涵蓋目前版本，新版本仍可能寫入原磁碟。請先確認更新程式支援此安裝方式；若要改搬父資料夾，請確認裡面沒有其他程式或共用元件。建議優先使用軟體原廠提供的搬移或更新方式。", leaf);
    }

    /// <summary>Returns a reason when <paramref name="path"/> is in a protected area, otherwise null.</summary>
    public static string? ProtectedReason(string path)
    {
        string full = LinkPaths.Normalize(Path.GetFullPath(path));
        string root = Path.GetPathRoot(full) ?? "";
        if (LinkPaths.SamePath(full, root)) return Loc.T("不能使用磁碟根目錄。");

        foreach (string segment in full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment.StartsWith('$')) return Loc.T("不能使用以 $ 開頭的系統資料夾。");
            if (segment.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) || segment.Equals("WpSystem", StringComparison.OrdinalIgnoreCase))
                return Loc.T("Microsoft Store（WindowsApps）程式由 Windows 管理，不支援搬移。請用「設定 > 應用程式」內建的移動功能。");
        }
        string first = full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries)[0];
        if (ProtectedRootNames.Contains(first, StringComparer.OrdinalIgnoreCase)) return Loc.F("「{0}」是系統資料夾，不支援搬移。", first);

        if (Under(full, Environment.SpecialFolder.Windows)) return Loc.T("Windows 系統目錄不支援搬移。");
        if (Under(full, Environment.SpecialFolder.CommonApplicationData)) return Loc.T("ProgramData 內的資料夾常被服務與安裝程式共用，不支援搬移。");

        string profiles = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "";
        if (profiles.Length > 0 && LinkPaths.IsUnder(full, profiles)) return Loc.T("使用者資料夾（含 AppData、OneDrive）不支援搬移。");

        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string programFiles = Environment.GetFolderPath(special);
            if (programFiles.Length == 0) continue;
            if (LinkPaths.SamePath(full, programFiles)) return Loc.T("不能搬移整個 Program Files，請選擇其中單一程式的資料夾。");
            if (!LinkPaths.IsUnder(full, programFiles)) continue;
            string child = full[(LinkPaths.Normalize(programFiles).Length + 1)..].Split('\\')[0];
            if (child.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) || ProtectedProgramFilesChildren.Contains(child, StringComparer.OrdinalIgnoreCase))
                return Loc.F("「{0}」屬於 Windows 或系統元件（含 WindowsApps 商店程式），不支援搬移。", child);
        }
        return null;
    }

    /// <summary>Checks the source folder. Returns a reason to refuse, or null when it may be moved.</summary>
    public static string? CheckSource(string source)
    {
        if (!Directory.Exists(source)) return Loc.T("原始目錄不存在。");
        if (ProtectedReason(source) is { } reason) return reason;
        if (source.Contains(".apprelo-", StringComparison.OrdinalIgnoreCase)) return Loc.T("這是 AppRelo 的備份或暫存資料夾。");
        if ((new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0) return Loc.T("這個目錄已經是連結（可能已經搬移過）。請到「紀錄與還原」處理。");
        for (var parent = Directory.GetParent(source); parent is not null && parent.Parent is not null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
                return Loc.F("路徑經過連結「{0}」。請改選它實際所在位置的資料夾。", parent.FullName);
        if (!IsLocalNtfsFixed(source, out string? why)) return Loc.T("原始目錄所在磁碟：") + why;
        return null;
    }

    /// <summary>Checks the destination folder against the already-validated source.</summary>
    public static string? CheckDestination(string destination, string source)
    {
        if (Directory.Exists(destination) || File.Exists(destination)) return Loc.T("新目錄必須是尚不存在的路徑（AppRelo 會自動建立）。");
        if (LinkPaths.IsUnder(destination, source)) return Loc.T("新目錄不能放在原始目錄裡面。");
        if (ProtectedReason(destination) is { } reason) return Loc.T("新目錄位置：") + reason;
        if (destination.Contains(".apprelo-", StringComparison.OrdinalIgnoreCase)) return Loc.T("新目錄名稱不能包含「.apprelo-」。");
        if (Native.IsSubstDrive(source) || Native.IsSubstDrive(destination))
            return Loc.T("不支援 subst 虛擬磁碟（重新開機後會消失，連結就會失效）。請使用實際的磁碟代號。");
        string? sourceVolume = Native.GetVolumeId(source);
        string? destinationVolume = Native.GetVolumeId(destination);
        if (sourceVolume is null || destinationVolume is null)
            return Loc.T("無法辨識磁碟區（可能是 subst 虛擬磁碟或網路位置）。請直接使用實際的磁碟代號。");
        if (string.Equals(sourceVolume, destinationVolume, StringComparison.OrdinalIgnoreCase))
            return Loc.T("新目錄和原始目錄在同一個磁碟區，搬移不會省下空間。");
        for (var parent = Directory.GetParent(destination); parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0 && parent.Parent is not null)
                return Loc.F("新目錄的路徑經過連結「{0}」。請改選實際位置。", parent.FullName);
        if (!IsLocalNtfsFixed(destination, out string? why)) return Loc.T("新目錄所在磁碟：") + why;
        return null;
    }

    private static bool IsLocalNtfsFixed(string path, out string? why)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
        why = !drive.IsReady ? Loc.T("磁碟尚未就緒。")
            : !DriveRules.CanHostPrograms(drive.DriveType) ? Loc.T("必須是本機固定磁碟（不支援網路磁碟、光碟或隨身碟）。")
            : !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase) ? Loc.F("必須是 NTFS（目前是 {0}）。", drive.DriveFormat)
            : null;
        return why is null;
    }

    private static bool Under(string path, Environment.SpecialFolder folder)
    {
        string root = Environment.GetFolderPath(folder);
        return root.Length > 0 && LinkPaths.IsUnder(path, root);
    }
}
