namespace AppRelo.Core;

internal sealed record ProgramFoldersResult(IReadOnlyList<string> Created, IReadOnlyList<string> Existing, IReadOnlyList<(string Path, string Error)> Failed);

/// <summary>
/// The "Program Files" and "Program Files (x86)" folders on a drive other than the Windows drive: a conventional place to
/// move programs to (for example <c>D:\Program Files\SomeApp</c>). Creating them is harmless and never touches existing data.
/// </summary>
internal static class ProgramFolders
{
    public static readonly string[] Names = ["Program Files", "Program Files (x86)"];

    /// <summary>The drive root (for example <c>D:\</c>) of a drive name such as <c>D:</c>.</summary>
    public static string RootOf(string drive) => Path.GetPathRoot(Path.GetFullPath(drive.TrimEnd('\\') + @"\"))!;

    /// <summary>True when the drive is a ready, local fixed drive (not a CD-ROM, removable or network drive).</summary>
    public static bool CanHost(string drive)
    {
        try { return DriveRules.CanHostPrograms(new DriveInfo(RootOf(drive)).DriveType); }
        catch (ArgumentException) { return false; }
    }

    public static bool IsSystemDrive(string drive) =>
        string.Equals(RootOf(drive), Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);

    public static bool AllExist(string drive) => AllExistIn(RootOf(drive));

    internal static bool AllExistIn(string root) => Names.All(name => Directory.Exists(Path.Combine(root, name)));

    /// <summary>Creates the folders that are missing below the root of <paramref name="drive"/>. Refuses the Windows drive.</summary>
    public static ProgramFoldersResult Create(string drive)
    {
        if (IsSystemDrive(drive)) throw new InvalidOperationException("The Windows drive already has its own Program Files folders.");
        if (!CanHost(drive)) throw new InvalidOperationException("Only local fixed drives can hold programs.");
        return CreateIn(RootOf(drive));
    }

    /// <summary>Creates the missing folders below <paramref name="root"/>; existing folders and files are never touched.</summary>
    internal static ProgramFoldersResult CreateIn(string root)
    {
        var created = new List<string>();
        var existing = new List<string>();
        var failed = new List<(string, string)>();
        foreach (string name in Names)
        {
            string path = Path.Combine(root, name);
            try
            {
                if (Directory.Exists(path)) { existing.Add(path); continue; }
                if (File.Exists(path)) { failed.Add((path, "A file with this name already exists.")); continue; }
                Directory.CreateDirectory(path);
                created.Add(path);
            }
            catch (Exception ex) { failed.Add((path, ex.Message)); }
        }
        return new ProgramFoldersResult(created, existing, failed);
    }
}
