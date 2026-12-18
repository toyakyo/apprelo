using AppRelo.Core;

namespace AppRelo.Tests;

public sealed class SiblingVersionsTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Theory]
    [InlineData("IntelliJ IDEA 2025.3.3", "intellij idea")]
    [InlineData("Python-3.12", "python")]
    [InlineData("Studio_2024", "studio")]
    [InlineData("v12.0", "")]
    [InlineData("2025.3.3", "")]
    [InlineData("Plain Tool", "plain tool")]
    public void The_product_stem_is_the_name_without_its_version(string name, string stem)
        => Assert.Equal(stem, SiblingVersions.Stem(name));

    [Fact]
    public void Newer_versions_of_the_same_product_next_to_the_moved_folder_are_found()
    {
        string moved = sandbox.Dir(@"JetBrains\IntelliJ IDEA 2025.3.3");
        sandbox.Dir(@"JetBrains\IntelliJ IDEA 2026.2.3");
        sandbox.Dir(@"JetBrains\PyCharm 2026.1");          // another product
        sandbox.Dir(@"JetBrains\Toolbox");                  // not a version name
        sandbox.Dir(@"JetBrains\IntelliJ IDEA 2025.3.3.apprelo-backup-20261218");

        var found = SiblingVersions.Find(moved);

        Assert.Equal(["IntelliJ IDEA 2026.2.3"], found.Select(f => f.Name));
    }

    [Fact]
    public void Version_only_folder_names_match_each_other()
    {
        string moved = sandbox.Dir(@"CUDA\v12.0");
        sandbox.Dir(@"CUDA\v10.2");
        sandbox.Dir(@"CUDA\Samples");

        Assert.Equal(["v10.2"], SiblingVersions.Find(moved).Select(f => f.Name));
    }

    [Fact]
    public void A_moved_folder_that_is_not_version_named_has_no_siblings_to_report()
    {
        string moved = sandbox.Dir(@"Vendor\Plain Tool");
        sandbox.Dir(@"Vendor\Plain Tool 2.0");
        Assert.Empty(SiblingVersions.Find(moved));
    }

    [Fact]
    public void A_sibling_that_is_already_a_link_is_not_reported()
    {
        string moved = sandbox.Dir(@"Vendor\Tool 1.0.0");
        string target = sandbox.Dir(@"Elsewhere\Tool 2.0.0");
        string link = Path.Combine(Path.GetDirectoryName(moved)!, "Tool 2.0.0");
        Native.CreateJunction(link, target);

        Assert.Empty(SiblingVersions.Find(moved));
    }

    [Fact]
    public void A_missing_parent_gives_an_empty_list()
        => Assert.Empty(SiblingVersions.Find(Path.Combine(sandbox.Root, "nope", "Tool 1.0.0")));

    [Fact]
    public void A_missing_parent_is_reported_as_not_completely_checked()
    {
        var scan = SiblingVersions.Scan(Path.Combine(sandbox.Root, "nope", "Tool 1.0.0"));
        Assert.Empty(scan.Folders);
        Assert.False(scan.Complete);
    }

    [Fact]
    public void A_readable_parent_with_nothing_found_is_a_complete_check()
    {
        string moved = sandbox.Dir(@"Vendor\Tool 1.0.0");
        var scan = SiblingVersions.Scan(moved);
        Assert.Empty(scan.Folders);
        Assert.True(scan.Complete);
    }
}
