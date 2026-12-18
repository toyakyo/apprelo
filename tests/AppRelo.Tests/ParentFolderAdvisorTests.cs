using AppRelo.Core;

namespace AppRelo.Tests;

public sealed class ParentFolderAdvisorTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    private InstalledApp App(string name, string publisher, string folder, string version = "") => new()
    {
        Name = name, Publisher = publisher, Version = version, Location = sandbox.Dir(folder),
    };

    [Fact]
    public void The_parent_is_suggested_for_a_version_named_folder_of_one_product()
    {
        var idea = App("IntelliJ IDEA 2025.3.3", "JetBrains s.r.o.", @"JetBrains\IntelliJ IDEA 2025.3.3");

        var s = ParentFolderAdvisor.Suggest(idea, [idea]);

        Assert.NotNull(s);
        Assert.Equal(Path.GetDirectoryName(idea.Location), s!.Parent);
        Assert.Empty(s.OtherApps);
        Assert.Empty(s.UnlistedFolders);
    }

    [Fact]
    public void Other_versions_of_the_same_publisher_are_listed_as_moving_along()
    {
        var a = App("PyCharm 2025.1", "JetBrains s.r.o.", @"JetBrains\PyCharm 2025.1");
        var b = App("IntelliJ IDEA 2025.3.3", "JetBrains s.r.o.", @"JetBrains\IntelliJ IDEA 2025.3.3");

        var s = ParentFolderAdvisor.Suggest(b, [a, b]);

        Assert.Equal(["PyCharm 2025.1"], s!.OtherApps);
    }

    [Fact]
    public void A_parent_holding_a_program_from_another_publisher_is_not_suggested()
    {
        var a = App("Other Tool", "Someone Else", @"Shared\Other Tool");
        var b = App("Tool 2.0.1", "Vendor", @"Shared\Tool 2.0.1");
        Assert.Null(ParentFolderAdvisor.Suggest(b, [a, b]));
    }

    [Fact]
    public void Folders_that_are_not_installed_programs_are_reported()
    {
        var app = App("Tool 2.0.1", "Vendor", @"Vendor\Tool 2.0.1");
        sandbox.Dir(@"Vendor\Mystery Data");

        var s = ParentFolderAdvisor.Suggest(app, [app]);

        Assert.Equal(["Mystery Data"], s!.UnlistedFolders);
    }

    [Fact]
    public void A_folder_without_a_version_name_gets_no_suggestion()
    {
        var app = App("Plain Tool", "Vendor", @"Vendor\Plain Tool");
        Assert.Null(ParentFolderAdvisor.Suggest(app, [app]));
    }

    [Fact]
    public void A_parent_that_is_itself_inside_another_program_is_not_suggested()
    {
        var outer = App("Outer", "Vendor", "Outer");
        var inner = new InstalledApp { Name = "Inner 3.0.1", Publisher = "Vendor", Location = sandbox.Dir(@"Outer\plugins\Inner 3.0.1") };
        Assert.Null(ParentFolderAdvisor.Suggest(inner, [outer, inner]));
    }

    [Fact]
    public void The_standard_Program_Files_folder_is_never_suggested()
    {
        var app = App("Tool 2.0.1", "Vendor", @"Program Files\Tool 2.0.1");
        Assert.Null(ParentFolderAdvisor.Suggest(app, [app]));
    }

    [Fact]
    public void A_version_named_parent_means_there_is_no_stable_level()
    {
        var app = App("Tool", "Vendor", @"v1.0.0\v2.0.0");
        Assert.Null(ParentFolderAdvisor.Suggest(app, [app]));
    }

    [Fact]
    public void Loose_files_in_the_parent_are_reported_too()
    {
        var app = App("Tool 2.0.1", "Vendor", @"Vendor\Tool 2.0.1");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(app.Location)!, "shared.ini"), "x");

        var s = ParentFolderAdvisor.Suggest(app, [app]);

        Assert.Equal(["shared.ini"], s!.UnlistedFolders);
    }

    [Fact]
    public void More_than_the_listed_maximum_is_counted_not_hidden()
    {
        var app = App("Tool 2.0.1", "Vendor", @"Vendor\Tool 2.0.1");
        for (int i = 0; i < 11; i++) sandbox.Dir($@"Vendor\Data{i}");

        var s = ParentFolderAdvisor.Suggest(app, [app]);

        Assert.Equal(8, s!.UnlistedFolders.Count);
        Assert.Equal(3, s.UnlistedMore);
    }

    [Theory]
    [InlineData("JetBrains s.r.o.", "JetBrains", true)]
    [InlineData("Adobe Inc.", "ADOBE", true)]
    [InlineData("Micro", "Microsoft Corporation", false)]
    [InlineData("Adobe", "Adobe Systems", false)]
    [InlineData("", "", false)]
    public void Publishers_match_by_whole_name_only(string a, string b, bool same)
    {
        var x = new InstalledApp { Name = "A", Publisher = a };
        var y = new InstalledApp { Name = "B", Publisher = b };
        Assert.Equal(same, ParentFolderAdvisor.SamePublisher(x, y));
    }
}
