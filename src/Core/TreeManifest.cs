namespace AppRelo.Core;

internal enum EntryKind { Directory, File, Junction, DirectorySymlink, FileSymlink }

/// <summary>One item below a scanned root. Links are recorded as links and never followed.</summary>
/// <param name="LastWriteUtc">Files only; <c>default</c> when not recorded (then it is not compared).</param>
/// <param name="Attributes">Files only: read-only, hidden and system flags; null when not recorded.</param>
internal sealed record TreeEntry(string RelativePath, EntryKind Kind, long Length, string? LinkTarget,
    DateTime LastWriteUtc = default, FileAttributes? Attributes = null)
{
    public bool IsLink => Kind is EntryKind.Junction or EntryKind.DirectorySymlink or EntryKind.FileSymlink;
}

/// <summary>A pre-order listing of a directory tree (parents always come before their children).</summary>
internal sealed class TreeManifest
{
    public required string Root { get; init; }
    public List<TreeEntry> Entries { get; } = [];
    public long TotalBytes { get; private set; }
    public int FileCount { get; private set; }
    public int DirectoryCount { get; private set; }
    public int LinkCount { get; private set; }

    public void Add(TreeEntry entry)
    {
        Entries.Add(entry);
        switch (entry.Kind)
        {
            case EntryKind.File: FileCount++; TotalBytes += entry.Length; break;
            case EntryKind.Directory: DirectoryCount++; break;
            default: LinkCount++; break;
        }
    }

    public IEnumerable<string> FilePaths() =>
        Entries.Where(e => e.Kind == EntryKind.File).Select(e => Path.Combine(Root, e.RelativePath));
}

internal static class TreeScanner
{
    private const uint IO_REPARSE_TAG_DEDUP = 0x80000013;
    private const uint IO_REPARSE_TAG_WOF = 0x80000017;
    /// <summary>Attributes a copy must keep (the archive bit and indexing flags change legitimately).</summary>
    internal const FileAttributes ComparedAttributes = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;

    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// Walks <paramref name="root"/> without following junctions or symbolic links.
    /// Throws <see cref="NotSupportedException"/> for directory reparse points AppRelo cannot recreate
    /// (cloud placeholders, volume mount points and other vendor-specific tags).
    /// </summary>
    public static TreeManifest Scan(string root, CancellationToken token, Action<int>? onCount = null)
    {
        var manifest = new TreeManifest { Root = root };
        var pending = new Stack<string>();
        pending.Push(root);
        int seen = 0;
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string dir = pending.Pop();
            var children = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options)
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var subdirectories = new List<string>();
            foreach (var info in children)
            {
                string relative = Path.GetRelativePath(root, info.FullName);
                bool isDirectory = (info.Attributes & FileAttributes.Directory) != 0;
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    uint tag = Native.GetReparseTag(info.FullName);
                    if (isDirectory)
                    {
                        string? target = info.LinkTarget;
                        if (tag == Native.IO_REPARSE_TAG_MOUNT_POINT && target is not null && !IsVolumeTarget(target))
                            manifest.Add(new TreeEntry(relative, EntryKind.Junction, 0, LinkPaths.Normalize(target)));
                        else if (tag == Native.IO_REPARSE_TAG_SYMLINK && target is not null)
                            manifest.Add(new TreeEntry(relative, EntryKind.DirectorySymlink, 0, target));
                        else
                            throw new NotSupportedException(Loc.F("「{0}」是 AppRelo 無法重建的特殊資料夾（類型 0x{1:X8}，例如雲端同步或磁碟掛載點）。請先處理這個資料夾再搬移。", info.FullName, tag));
                        continue;
                    }
                    if (tag == Native.IO_REPARSE_TAG_SYMLINK && info.LinkTarget is { } fileTarget)
                    {
                        manifest.Add(new TreeEntry(relative, EntryKind.FileSymlink, 0, fileTarget));
                        continue;
                    }
                    // Deduplicated and Windows-compressed (WOF) files read back as ordinary content; anything else
                    // (cloud placeholders, app execution aliases, vendor tags) could download, fail or lose meaning.
                    if (tag != IO_REPARSE_TAG_DEDUP && tag != IO_REPARSE_TAG_WOF)
                        throw new NotSupportedException(Loc.F("「{0}」是 AppRelo 無法安全複製的特殊檔案（類型 0x{1:X8}，例如雲端同步的線上檔案或應用程式別名）。請先處理這個檔案再搬移。", info.FullName, tag));
                }

                if (isDirectory)
                {
                    manifest.Add(new TreeEntry(relative, EntryKind.Directory, 0, null));
                    subdirectories.Add(info.FullName);
                }
                else
                {
                    manifest.Add(new TreeEntry(relative, EntryKind.File, ((FileInfo)info).Length, null,
                        info.LastWriteTimeUtc, info.Attributes & ComparedAttributes));
                }
                if (++seen % 500 == 0) onCount?.Invoke(seen);
            }
            // Push in reverse so the walk stays alphabetical and pre-order.
            for (int i = subdirectories.Count - 1; i >= 0; i--) pending.Push(subdirectories[i]);
        }
        onCount?.Invoke(seen);
        return manifest;
    }

    /// <summary>
    /// True for a volume mount point (a junction to the root of a volume), which cannot be recreated by copying.
    /// A junction to a folder inside a volume (what AppRelo itself creates) is an ordinary link.
    /// </summary>
    internal static bool IsVolumeTarget(string target) =>
        System.Text.RegularExpressions.Regex.IsMatch(LinkPaths.Normalize(target), @"^Volume\{[^}]+\}\\?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}

internal static class LinkPaths
{
    /// <summary>Strips NT and Win32 namespace prefixes and trailing separators so link targets compare reliably.</summary>
    public static string Normalize(string path)
    {
        string p = path;
        if (p.StartsWith(@"\??\", StringComparison.Ordinal) || p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        if (p.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p[4..];
        return p.Length > 3 ? p.TrimEnd('\\') : p;
    }

    /// <summary>
    /// A form of <paramref name="path"/> that compares equal for the same folder however it is written: drive paths are
    /// converted to <c>Volume{guid}\relative</c>, so a link made with a volume path matches the drive path it was made from.
    /// </summary>
    public static string Canonical(string path)
    {
        string n = Normalize(path);
        if (n.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase)) return n.TrimEnd('\\');
        try
        {
            string? volume = Native.GetVolumeTargetPath(n);
            if (volume is not null) return Normalize(volume).TrimEnd('\\');
        }
        catch (Exception) { /* fall back to the plain path */ }
        return Normalize(Path.GetFullPath(n)).TrimEnd('\\');
    }

    /// <summary>True when two paths name the same folder, treating a volume path and its drive path as equal.</summary>
    public static bool SameLink(string a, string b) => string.Equals(Canonical(a), Canonical(b), StringComparison.OrdinalIgnoreCase);

    public static bool SamePath(string a, string b) =>
        string.Equals(Normalize(Path.GetFullPath(a)), Normalize(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static bool IsUnder(string path, string root)
    {
        string p = Normalize(path), r = Normalize(root);
        return p.Equals(r, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(r.EndsWith('\\') ? r : r + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns where the link at <paramref name="path"/> points, or null when it is not a junction or directory symlink.</summary>
    public static string? ReadDirectoryLink(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) == 0) return null;
        return info.LinkTarget is { } target ? Normalize(target) : null;
    }
}
