namespace AppRelo.Core;

/// <summary>A folder next to a moved version folder that looks like another version of the same product and still sits on the original drive.</summary>
internal sealed record SiblingFolder(string Path, string Name, DateTime LastWrite);

/// <summary>
/// After a version-named folder was moved, an updater may have created the next version beside it on the original drive.
/// This finds such folders for the user to look at. It only lists; nothing is moved or changed.
/// </summary>
internal sealed record SiblingScan(IReadOnlyList<SiblingFolder> Folders, bool Complete);

internal static class SiblingVersions
{
    /// <summary>Folders in the same parent as <paramref name="source"/> that share its product name and are real folders (not links).</summary>
    public static IReadOnlyList<SiblingFolder> Find(string source) => Scan(source).Folders;

    /// <summary>Like <see cref="Find"/>, but also says whether the parent could be read completely, so "nothing found" is not mistaken for "could not look".</summary>
    public static SiblingScan Scan(string source)
    {
        var result = new List<SiblingFolder>();
        bool complete = true;
        try
        {
            string normalized = LinkPaths.Normalize(Path.GetFullPath(source));
            string leaf = Path.GetFileName(normalized);
            string? parent = Path.GetDirectoryName(normalized);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return new SiblingScan(result, false);
            if (PathGuard.VersionedFolderWarning(normalized) is null) return new SiblingScan(result, true);

            string stem = Stem(leaf);
            foreach (string dir in Directory.EnumerateDirectories(parent))
            {
                string name = Path.GetFileName(dir);
                if (LinkPaths.SamePath(dir, normalized) || name.Contains(".apprelo-", StringComparison.OrdinalIgnoreCase)) continue;
                if (PathGuard.VersionedFolderWarning(dir) is null) continue;
                if (!Stem(name).Equals(stem, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var info = new DirectoryInfo(dir);
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; // already a link (for example another AppRelo move)
                    result.Add(new SiblingFolder(LinkPaths.Normalize(dir), name, info.LastWriteTime));
                }
                catch (Exception) { complete = false; }
            }
        }
        catch (Exception) { complete = false; }
        return new SiblingScan(result.OrderByDescending(s => s.LastWrite).ToList(), complete);
    }

    /// <summary>"IntelliJ IDEA 2025.3.3" → "intellij idea"; a name that is only a version → "".</summary>
    internal static string Stem(string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name.Trim(), @"^(.*?)[\s_-]*v?(?:\d+(?:\.\d+){1,4}(?:[-+][0-9A-Za-z.-]+)?|(?:19|20)\d{2})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return (m.Success ? m.Groups[1].Value : name).Trim().ToLowerInvariant();
    }
}
