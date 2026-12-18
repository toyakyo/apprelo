namespace AppRelo.Core;

/// <summary>What moving the parent of a version-named folder would also take along.</summary>
internal sealed record ParentSuggestion(string Parent, IReadOnlyList<string> OtherApps, IReadOnlyList<string> UnlistedFolders, int OtherAppsMore = 0, int UnlistedMore = 0);

/// <summary>
/// A program installed in a version-named folder (<c>...\IntelliJ IDEA 2025.3.3</c>, <c>...\CUDA\v12.0</c>) is usually updated by
/// creating a new folder next to it. A link only covers the folder that was moved, so the new version would be written back to the
/// original drive. Moving the parent folder instead covers every future version, as long as the parent holds nothing but this
/// product's own versions. This decides when that parent is a sensible suggestion.
/// </summary>
internal static class ParentFolderAdvisor
{
    private const int MaxListed = 8;

    public static ParentSuggestion? Suggest(InstalledApp app, IReadOnlyList<InstalledApp> all)
    {
        if (app.Location.Length == 0 || PathGuard.VersionedFolderWarning(app.Location, app.Version) is null) return null;

        string location = LinkPaths.Normalize(Path.GetFullPath(app.Location));
        string? parent = Path.GetDirectoryName(location);
        if (string.IsNullOrEmpty(parent)) return null;
        parent = LinkPaths.Normalize(parent);
        string? root = Path.GetPathRoot(parent);
        if (root is null || LinkPaths.SamePath(parent, root) || IsStandardProgramFolder(parent)) return null;
        if (PathGuard.VersionedFolderWarning(parent) is not null) return null; // the parent is a version folder itself: no stable level found
        try { if (PathGuard.CheckSource(parent) is not null || !Directory.Exists(parent)) return null; }
        catch (Exception) { return null; }

        var others = all.Where(o => !ReferenceEquals(o, app) && o.Location.Length > 0).ToList();
        // Never suggest a folder that sits inside another program, or that holds a program from another publisher.
        if (others.Any(o => LinkPaths.IsUnder(parent, o.Location) || LinkPaths.SamePath(parent, o.Location))) return null;
        var inside = others.Where(o => LinkPaths.IsUnder(o.Location, parent)).ToList();
        if (inside.Any(o => !SamePublisher(app, o))) return null;

        var unlisted = new List<string>();
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(parent))
            {
                bool owned = LinkPaths.SamePath(dir, location) || LinkPaths.IsUnder(dir, location) || LinkPaths.IsUnder(location, dir)
                    || inside.Any(o => LinkPaths.SamePath(o.Location, dir) || LinkPaths.IsUnder(o.Location, dir) || LinkPaths.IsUnder(dir, o.Location));
                if (!owned) unlisted.Add(Path.GetFileName(dir));
            }
        }
        catch (Exception) { return null; }
        try
        {
            // Loose files in the parent move along too (shared settings, license files, ...).
            foreach (string file in Directory.EnumerateFiles(parent)) unlisted.Add(Path.GetFileName(file));
        }
        catch (Exception) { return null; }

        var otherNames = inside.Select(o => o.Name).Distinct().ToList();
        return new ParentSuggestion(parent, otherNames.Take(MaxListed).ToList(), unlisted.Take(MaxListed).ToList(),
            Math.Max(0, otherNames.Count - MaxListed), Math.Max(0, unlisted.Count - MaxListed));
    }

    /// <summary>Same non-empty publisher, ignoring case, spacing and company suffixes such as "JetBrains s.r.o." vs "JetBrains". Whole names only, no substring match.</summary>
    internal static bool SamePublisher(InstalledApp a, InstalledApp b)
    {
        string x = Key(a.Publisher), y = Key(b.Publisher);
        return x.Length > 0 && x == y;
    }

    private static readonly HashSet<string> CompanySuffixes = new(StringComparer.Ordinal)
    {
        "inc", "incorporated", "ltd", "limited", "llc", "corp", "corporation", "co", "company", "gmbh", "sro", "sa", "ag", "bv", "kk", "plc", "pty", "srl", "oy", "ab",
    };

    private static string Key(string s)
    {
        var words = System.Text.RegularExpressions.Regex.Split(s.Replace(".", "").ToLowerInvariant(), @"[^\p{L}\p{N}]+")
            .Where(w => w.Length > 0 && !CompanySuffixes.Contains(w));
        return string.Concat(words);
    }

    private static bool IsStandardProgramFolder(string path)
    {
        // A "Program Files" folder anywhere (also on other drives) holds unrelated programs.
        string leaf = Path.GetFileName(path);
        return leaf.Equals("Program Files", StringComparison.OrdinalIgnoreCase) || leaf.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase);
    }
}
