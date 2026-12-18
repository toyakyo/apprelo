using AppRelo.Core;

namespace AppRelo.Tests;

/// <summary>Links that name the volume instead of a drive letter, so they survive a drive-letter change.</summary>
public sealed class VolumeLinkTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Theory]
    [InlineData(@"\??\D:\Apps\X", @"\??\D:\Apps\X")]
    [InlineData(@"\??\D:\Apps\X\", @"\??\D:\Apps\X")]
    [InlineData(@"\\?\D:\Apps\X", @"\??\D:\Apps\X")]
    [InlineData(@"\\?\Volume{12345678-1234-1234-1234-123456789abc}\Apps\X", @"\??\Volume{12345678-1234-1234-1234-123456789abc}\Apps\X")]
    [InlineData(@"Volume{12345678-1234-1234-1234-123456789abc}\Apps\X\", @"\??\Volume{12345678-1234-1234-1234-123456789abc}\Apps\X")]
    [InlineData(@"\??\Volume{12345678-1234-1234-1234-123456789abc}\", @"\??\Volume{12345678-1234-1234-1234-123456789abc}\")]
    public void Junction_substitute_names_are_built_for_every_path_style(string input, string expected)
        => Assert.Equal(expected, Native.ToSubstituteName(input));

    [Fact]
    public void A_volume_path_can_be_made_for_an_existing_folder()
    {
        string target = sandbox.Dir("moved");
        string volumePath = Native.GetVolumeTargetPath(target)!;
        Assert.NotNull(volumePath);
        Assert.StartsWith(@"\\?\Volume{", volumePath);
        Assert.True(Directory.Exists(volumePath));
        Assert.True(LinkPaths.SamePath(target, Native.ToDrivePath(volumePath)!));
    }

    [Fact]
    public void A_junction_made_with_a_volume_path_works_and_matches_the_drive_path_it_was_made_from()
    {
        string target = sandbox.Dir("moved");
        File.WriteAllText(Path.Combine(target, "f.txt"), "hello");
        string link = sandbox.Path_("link");
        string volumePath = Native.GetVolumeTargetPath(target)!;

        Native.CreateJunction(link, volumePath, target);

        Assert.Equal("hello", File.ReadAllText(Path.Combine(link, "f.txt")));
        string stored = LinkPaths.ReadDirectoryLink(link)!;
        Assert.StartsWith("Volume{", stored, StringComparison.OrdinalIgnoreCase);
        Assert.True(LinkPaths.SameLink(stored, target));
        Assert.True(LinkPaths.SameLink(volumePath, target));
        Assert.False(LinkPaths.SameLink(stored, sandbox.Dir("elsewhere")));
    }

    [Fact]
    public void A_junction_to_a_folder_inside_a_volume_is_an_ordinary_link_for_the_scanner()
    {
        string root = sandbox.Dir("root");
        string outside = sandbox.Dir("outside");
        Native.CreateJunction(Path.Combine(root, "jct"), Native.GetVolumeTargetPath(outside)!, outside);

        var manifest = TreeScanner.Scan(root, CancellationToken.None);

        Assert.Equal(EntryKind.Junction, Assert.Single(manifest.Entries).Kind);
    }

    [Theory]
    [InlineData(@"\??\Volume{12345678-1234-1234-1234-123456789abc}\", true)]
    [InlineData(@"Volume{12345678-1234-1234-1234-123456789abc}", true)]
    [InlineData(@"\??\Volume{12345678-1234-1234-1234-123456789abc}\Apps", false)]
    [InlineData(@"\??\D:\Apps", false)]
    public void Only_the_root_of_a_volume_counts_as_a_mount_point(string target, bool expected)
        => Assert.Equal(expected, TreeScanner.IsVolumeTarget(target));
}
