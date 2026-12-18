namespace AppRelo.Core;

/// <param name="Destination">A complete destination that can be used without asking, or null when the user has to choose.</param>
/// <param name="SuggestedParent">A folder to start the folder picker in (a "Program Files" folder on another drive), or null.</param>
/// <param name="Standard">True when the program sits directly in the Windows "Program Files" or "Program Files (x86)" folder.</param>
/// <param name="Candidates">The matching folders found on other drives (for example <c>D:\Program Files</c>).</param>
internal sealed record DestinationPlan(string? Destination, string? SuggestedParent, bool Standard, IReadOnlyList<string> Candidates);

/// <summary>
/// Maps a program in the Windows <c>Program Files</c> / <c>Program Files (x86)</c> folder onto the same-named folder on another
/// drive when that folder exists there, so the user does not have to pick it every time. Programs installed anywhere else are
/// left to the user (the picker starts in the other drive's "Program Files").
/// </summary>
internal static class DestinationPlanner
{
    /// <summary>The root of every ready, fixed NTFS drive except the Windows drive.</summary>
    public static IReadOnlyList<string> EligibleRoots()
    {
        var list = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!DriveRules.CanHostPrograms(drive.DriveType) || !drive.IsReady) continue;
                if (!string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) continue;
                if (ProgramFolders.IsSystemDrive(drive.Name)) continue;
                if (DriveRules.IsExternal(drive.Name)) continue; // never choose an unpluggable disk automatically
                list.Add(drive.RootDirectory.FullName);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    public static DestinationPlan Plan(string source, IReadOnlyList<string> roots)
        => Plan(source, roots,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

    internal static DestinationPlan Plan(string source, IReadOnlyList<string> roots, string programFiles, string programFilesX86)
    {
        string trimmed = source.Trim().Trim('"').TrimEnd('\\', '/');
        string? folderName = StandardFolderName(trimmed, programFiles, programFilesX86);
        string leaf = Path.GetFileName(trimmed);

        var candidates = folderName is null
            ? []
            : roots.Select(r => Path.Combine(r, folderName)).Where(Directory.Exists).ToList();

        string? destination = null;
        if (candidates.Count == 1 && leaf.Length > 0)
        {
            string path = Path.Combine(candidates[0], leaf);
            if (!Directory.Exists(path) && !File.Exists(path)) destination = path;
        }

        string? suggested = candidates.Count > 0
            ? candidates[0]
            : roots.Select(r => Path.Combine(r, ProgramFolders.Names[0])).FirstOrDefault(Directory.Exists);

        return new DestinationPlan(destination, suggested, folderName is not null, candidates);
    }

    /// <summary>"Program Files" or "Program Files (x86)" when <paramref name="source"/> is directly inside the matching Windows folder, otherwise null.</summary>
    internal static string? StandardFolderName(string source, string programFiles, string programFilesX86)
    {
        string? parent = Path.GetDirectoryName(source.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(parent)) return null;
        if (Same(parent, programFilesX86)) return ProgramFolders.Names[1];
        if (Same(parent, programFiles)) return ProgramFolders.Names[0];
        return null;
    }

    private static bool Same(string a, string b)
        => !string.IsNullOrEmpty(b) && string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
