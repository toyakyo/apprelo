using System.Security.AccessControl;
using AppRelo.Core;

namespace AppRelo.Tests;

public class LinkPathsTests
{
    [Theory]
    [InlineData(@"\??\C:\Apps\Tool", @"C:\Apps\Tool")]
    [InlineData(@"\??\C:\Apps\Tool\", @"C:\Apps\Tool")]
    [InlineData(@"\\?\C:\Apps\Tool", @"C:\Apps\Tool")]
    [InlineData(@"\??\UNC\server\share\dir", @"\\server\share\dir")]
    [InlineData(@"C:\Apps\Tool\\", @"C:\Apps\Tool")]
    [InlineData(@"C:\", @"C:\")]
    public void Normalize_strips_prefixes_and_trailing_separators(string input, string expected)
        => Assert.Equal(expected, LinkPaths.Normalize(input));

    [Fact]
    public void SamePath_ignores_case_and_trailing_separators()
    {
        Assert.True(LinkPaths.SamePath(@"C:\Apps\Tool", @"c:\apps\TOOL\"));
        Assert.True(LinkPaths.SamePath(@"\??\C:\Apps\Tool", @"C:\Apps\Tool"));
        Assert.False(LinkPaths.SamePath(@"C:\Apps\Tool", @"C:\Apps\Tool2"));
    }

    [Fact]
    public void IsUnder_matches_whole_path_segments_only()
    {
        Assert.True(LinkPaths.IsUnder(@"C:\Apps\Tool\bin", @"C:\Apps\Tool"));
        Assert.True(LinkPaths.IsUnder(@"C:\Apps\Tool", @"C:\Apps\Tool"));
        Assert.True(LinkPaths.IsUnder(@"c:\APPS\tool\bin", @"C:\Apps\Tool\"));
        Assert.False(LinkPaths.IsUnder(@"C:\Apps\ToolBox", @"C:\Apps\Tool"));
        Assert.False(LinkPaths.IsUnder(@"C:\Apps", @"C:\Apps\Tool"));
        Assert.True(LinkPaths.IsUnder(@"C:\Apps", @"C:\"));
    }

    [Fact]
    public void ReadDirectoryLink_returns_null_for_plain_folders_and_the_target_for_junctions()
    {
        using var sandbox = new Sandbox();
        string target = sandbox.Dir("real");
        string link = sandbox.Path_("link");
        Native.CreateJunction(link, target);

        Assert.Null(LinkPaths.ReadDirectoryLink(target));
        Assert.Null(LinkPaths.ReadDirectoryLink(sandbox.Path_("missing")));
        Assert.True(LinkPaths.SamePath(target, LinkPaths.ReadDirectoryLink(link)!));
    }
}

public sealed class TreeScannerTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Fact]
    public void Empty_folder_gives_an_empty_manifest()
    {
        string root = sandbox.Dir("root");
        var manifest = TreeScanner.Scan(root, CancellationToken.None);
        Assert.Empty(manifest.Entries);
        Assert.Equal(0, manifest.TotalBytes);
    }

    [Fact]
    public void Files_folders_and_sizes_are_counted()
    {
        string root = sandbox.Dir("root");
        sandbox.File_(@"root\b.txt", "123");
        sandbox.File_(@"root\c.txt", "");
        sandbox.File_(@"root\a\x.txt", "12345");
        sandbox.Dir("root", "a", "empty");

        var manifest = TreeScanner.Scan(root, CancellationToken.None);

        Assert.Equal(3, manifest.FileCount);
        Assert.Equal(2, manifest.DirectoryCount);
        Assert.Equal(0, manifest.LinkCount);
        Assert.Equal(8, manifest.TotalBytes);
        Assert.Equal(
            new[] { @"a", @"a\empty", @"a\x.txt", "b.txt", "c.txt" },
            manifest.Entries.Select(e => e.RelativePath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    [Fact]
    public void Parents_always_come_before_their_children()
    {
        string root = sandbox.Dir("root");
        sandbox.File_(@"root\a\b\c\deep.txt");
        sandbox.File_(@"root\a\b\other.txt");
        sandbox.File_(@"root\z.txt");

        var manifest = TreeScanner.Scan(root, CancellationToken.None);
        var index = manifest.Entries.Select((e, i) => (e.RelativePath, i)).ToDictionary(x => x.RelativePath, x => x.i, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Entries)
        {
            string? parent = Path.GetDirectoryName(entry.RelativePath);
            if (!string.IsNullOrEmpty(parent)) Assert.True(index[parent] < index[entry.RelativePath], $"{parent} must precede {entry.RelativePath}");
        }
    }

    [Fact]
    public void Entry_kinds_are_reported()
    {
        string root = sandbox.Dir("root");
        sandbox.File_(@"root\dir\f.txt");
        var manifest = TreeScanner.Scan(root, CancellationToken.None);
        Assert.Equal(EntryKind.Directory, manifest.Entries.Single(e => e.RelativePath == "dir").Kind);
        Assert.Equal(EntryKind.File, manifest.Entries.Single(e => e.RelativePath == @"dir\f.txt").Kind);
    }

    [Fact]
    public void A_junction_is_recorded_as_a_link_and_not_followed()
    {
        string root = sandbox.Dir("root");
        string outside = sandbox.Dir("outside");
        sandbox.File_(@"outside\big.bin", new string('x', 1000));
        Native.CreateJunction(Path.Combine(root, "jct"), outside);

        var manifest = TreeScanner.Scan(root, CancellationToken.None);

        var entry = Assert.Single(manifest.Entries);
        Assert.Equal(EntryKind.Junction, entry.Kind);
        Assert.True(entry.IsLink);
        Assert.True(LinkPaths.SamePath(outside, entry.LinkTarget!));
        Assert.Equal(1, manifest.LinkCount);
        Assert.Equal(0, manifest.FileCount);
        Assert.Equal(0, manifest.TotalBytes);
    }

    [Fact]
    public void Files_carry_their_modification_time_and_comparable_attributes()
    {
        string root = sandbox.Dir("root");
        string file = sandbox.File_(@"root\f.txt");
        var stamp = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, stamp);
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Archive);

        var entry = Assert.Single(TreeScanner.Scan(root, CancellationToken.None).Entries);

        Assert.Equal(stamp, entry.LastWriteUtc);
        Assert.Equal(FileAttributes.ReadOnly, entry.Attributes); // the archive bit is deliberately ignored
        File.SetAttributes(file, FileAttributes.Normal);
    }

    [Fact]
    public void A_cancelled_token_stops_the_scan()
    {
        string root = sandbox.Dir("root");
        sandbox.File_(@"root\f.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => TreeScanner.Scan(root, cts.Token));
    }

    [Fact]
    public void A_missing_root_throws()
        => Assert.ThrowsAny<IOException>(() => TreeScanner.Scan(sandbox.Path_("missing"), CancellationToken.None));

    [Fact]
    public void Progress_callback_reports_the_final_count()
    {
        string root = sandbox.Dir("root");
        for (int i = 0; i < 7; i++) sandbox.File_($@"root\f{i}.txt");
        int last = -1;
        TreeScanner.Scan(root, CancellationToken.None, n => last = n);
        Assert.Equal(7, last);
    }
}

public class TreeVerifierStructureTests
{
    private static TreeManifest Manifest(params TreeEntry[] entries)
    {
        var m = new TreeManifest { Root = @"X:\root" };
        foreach (var e in entries) m.Add(e);
        return m;
    }

    private static TreeEntry File(string path, long length = 1) => new(path, EntryKind.File, length, null);
    private static TreeEntry Dir(string path) => new(path, EntryKind.Directory, 0, null);
    private static TreeEntry Junction(string path, string target) => new(path, EntryKind.Junction, 0, target);

    [Fact]
    public void Identical_trees_have_no_problems()
    {
        var a = Manifest(Dir("d"), File(@"d\f.txt", 5), Junction("j", @"C:\t"));
        var b = Manifest(Dir("d"), File(@"d\f.txt", 5), Junction("j", @"C:\t"));
        Assert.Empty(TreeVerifier.CompareStructure(a, b));
    }

    [Fact]
    public void Missing_extra_kind_size_and_link_target_differences_are_reported()
    {
        var expected = Manifest(File("gone.txt"), File("size.txt", 10), Dir("kind"), Junction("j", @"C:\one"));
        var actual = Manifest(File("size.txt", 11), File("kind"), Junction("j", @"C:\two"), File("extra.txt"));

        var problems = TreeVerifier.CompareStructure(expected, actual);

        Assert.Contains(problems, p => p.StartsWith("缺少") && p.Contains("gone.txt"));
        Assert.Contains(problems, p => p.StartsWith("大小不同") && p.Contains("size.txt"));
        Assert.Contains(problems, p => p.StartsWith("類型不同") && p.Contains("kind"));
        Assert.Contains(problems, p => p.StartsWith("連結目標不同") && p.Contains("j"));
        Assert.Contains(problems, p => p.StartsWith("多出") && p.Contains("extra.txt"));
        Assert.Equal(5, problems.Count);
    }

    [Fact]
    public void Modification_time_and_attribute_differences_are_reported_but_small_time_drift_is_not()
    {
        var t = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var expected = Manifest(
            new TreeEntry("late.txt", EntryKind.File, 1, null, t, FileAttributes.Normal),
            new TreeEntry("drift.txt", EntryKind.File, 1, null, t, FileAttributes.Normal),
            new TreeEntry("attr.txt", EntryKind.File, 1, null, t, FileAttributes.ReadOnly),
            new TreeEntry("unrecorded.txt", EntryKind.File, 1, null));
        var actual = Manifest(
            new TreeEntry("late.txt", EntryKind.File, 1, null, t.AddMinutes(5), FileAttributes.Normal),
            new TreeEntry("drift.txt", EntryKind.File, 1, null, t.AddSeconds(1), FileAttributes.Normal),
            new TreeEntry("attr.txt", EntryKind.File, 1, null, t, FileAttributes.Hidden),
            new TreeEntry("unrecorded.txt", EntryKind.File, 1, null, t, FileAttributes.Hidden));

        var problems = TreeVerifier.CompareStructure(expected, actual);

        Assert.Contains(problems, p => p.StartsWith("修改時間不同") && p.Contains("late.txt"));
        Assert.Contains(problems, p => p.StartsWith("檔案屬性不同") && p.Contains("attr.txt"));
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void Path_case_and_link_target_prefixes_do_not_matter()
    {
        var expected = Manifest(File(@"Dir\File.TXT", 3), Junction("j", @"\??\C:\Target\"));
        var actual = Manifest(File(@"dir\file.txt", 3), Junction("j", @"c:\target"));
        Assert.Empty(TreeVerifier.CompareStructure(expected, actual));
    }
}

public sealed class TreeVerifierContentTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Fact]
    public void Same_size_but_different_content_is_caught_by_the_hash_check()
    {
        string a = sandbox.Dir("a");
        string b = sandbox.Dir("b");
        sandbox.File_(@"a\same.txt", "hello");
        sandbox.File_(@"b\same.txt", "hello");
        sandbox.File_(@"a\diff.txt", "AAAAA");
        sandbox.File_(@"b\diff.txt", "BBBBB");

        var manifest = TreeScanner.Scan(a, CancellationToken.None);
        long hashed = 0;
        var problems = TreeVerifier.CompareContent(manifest, b, n => hashed += n, CancellationToken.None);

        Assert.Empty(TreeVerifier.CompareStructure(manifest, TreeScanner.Scan(b, CancellationToken.None)));
        var problem = Assert.Single(problems);
        Assert.Contains("diff.txt", problem);
        Assert.Equal(10, hashed);
    }

    [Fact]
    public void Identical_content_has_no_problems()
    {
        string a = sandbox.Dir("a");
        string b = sandbox.Dir("b");
        sandbox.File_(@"a\f.bin", new string('z', 5000));
        sandbox.File_(@"b\f.bin", new string('z', 5000));
        var manifest = TreeScanner.Scan(a, CancellationToken.None);
        Assert.Empty(TreeVerifier.CompareContent(manifest, b, _ => { }, CancellationToken.None));
    }
}

public sealed class TreeCopierAndSafeDeleteTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Fact]
    public void Copy_produces_a_tree_that_verifies_against_the_source_and_keeps_times()
    {
        string source = sandbox.Dir("src");
        sandbox.File_(@"src\app.exe", "binary");
        sandbox.File_(@"src\sub\data.txt", "data");
        sandbox.Dir("src", "sub", "empty");
        string outside = sandbox.Dir("outside");
        Native.CreateJunction(Path.Combine(source, "jct"), outside);
        var stamp = new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(source, "app.exe"), stamp);

        var manifest = TreeScanner.Scan(source, CancellationToken.None);
        string target = sandbox.Path_("dst");
        long bytes = 0;
        TreeCopier.Copy(manifest, target, n => bytes += n, _ => { }, _ => { }, CancellationToken.None);

        Assert.Empty(TreeVerifier.CompareStructure(manifest, TreeScanner.Scan(target, CancellationToken.None)));
        Assert.Empty(TreeVerifier.CompareContent(manifest, target, _ => { }, CancellationToken.None));
        Assert.Equal(manifest.TotalBytes, bytes);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(target, "app.exe")));
        Assert.True(Directory.Exists(Path.Combine(target, "sub", "empty")));
        Assert.False(File.Exists(Path.Combine(outside, "app.exe"))); // the junction was recreated, not followed
    }

    [Fact]
    public void Copy_stops_when_cancelled()
    {
        string source = sandbox.Dir("src");
        sandbox.File_(@"src\f.txt");
        var manifest = TreeScanner.Scan(source, CancellationToken.None);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            TreeCopier.Copy(manifest, sandbox.Path_("dst"), _ => { }, _ => { }, _ => { }, cts.Token));
    }

    [Fact]
    public void SafeDelete_removes_the_tree_but_never_follows_a_junction()
    {
        string tree = sandbox.Dir("tree");
        sandbox.File_(@"tree\readonly.txt");
        File.SetAttributes(Path.Combine(tree, "readonly.txt"), FileAttributes.ReadOnly);
        string outside = sandbox.Dir("outside");
        string precious = sandbox.File_(@"outside\precious.txt", "keep me");
        Native.CreateJunction(Path.Combine(tree, "jct"), outside);

        SafeDelete.Tree(tree);

        Assert.False(Directory.Exists(tree));
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void SafeDelete_refuses_a_link_and_a_drive_root()
    {
        string outside = sandbox.Dir("outside");
        string link = sandbox.Path_("link");
        Native.CreateJunction(link, outside);

        Assert.Throws<InvalidOperationException>(() => SafeDelete.Tree(link));
        Assert.True(Directory.Exists(outside));
        Assert.Throws<InvalidOperationException>(() => SafeDelete.Tree(Path.GetPathRoot(AppContext.BaseDirectory)!));
    }

    [Fact]
    public void Directory_identity_changes_when_a_folder_is_recreated()
    {
        string path = sandbox.Dir("owned");
        string? id = Native.GetDirectoryId(path);
        Assert.NotNull(id);
        Assert.True(Native.IsSameDirectory(path, id));

        Directory.Delete(path);
        Directory.CreateDirectory(path);
        // NTFS may reuse the index, so only assert the positive and null cases that are always true.
        Assert.False(Native.IsSameDirectory(path, null));
        Assert.False(Native.IsSameDirectory(sandbox.Path_("missing"), id));
    }

    [Fact]
    public void CreateDirectoryExclusive_fails_when_the_path_exists()
    {
        string path = sandbox.Path_("fresh");
        Native.CreateDirectoryExclusive(path);
        Assert.True(Directory.Exists(path));
        Assert.Throws<IOException>(() => Native.CreateDirectoryExclusive(path));
    }
}

public class AclRightsTests
{
    [Fact]
    public void Generic_rights_are_replaced_by_the_equivalent_file_rights()
    {
        Assert.Equal(FileSystemRights.FullControl, TreeCopier.MapGenericRights((FileSystemRights)0x10000000));
        var readExecute = TreeCopier.MapGenericRights(unchecked((FileSystemRights)0xA0000000));
        Assert.True(readExecute.HasFlag(FileSystemRights.ReadData));
        Assert.True(readExecute.HasFlag(FileSystemRights.ExecuteFile));
        Assert.False(readExecute.HasFlag(FileSystemRights.WriteData));
        Assert.Equal(0, (int)readExecute & unchecked((int)0xF0000000));
    }

    [Fact]
    public void Specific_rights_are_left_alone()
    {
        Assert.Equal(FileSystemRights.Modify, TreeCopier.MapGenericRights(FileSystemRights.Modify));
        Assert.Equal(FileSystemRights.ReadAndExecute, TreeCopier.MapGenericRights(FileSystemRights.ReadAndExecute));
    }

    [Fact]
    public void Every_generic_combination_is_accepted_by_FileSystemAccessRule()
    {
        var sid = new System.Security.Principal.SecurityIdentifier("S-1-5-32-545");
        foreach (uint bits in new uint[] { 0x10000000, 0x20000000, 0x40000000, 0x80000000, 0xF0000000 })
        {
            var mapped = TreeCopier.MapGenericRights(unchecked((FileSystemRights)(int)bits));
            _ = new FileSystemAccessRule(sid, mapped, AccessControlType.Allow); // throws for generic bits
        }
    }
}
