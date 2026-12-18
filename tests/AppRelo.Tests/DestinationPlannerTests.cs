using AppRelo.Core;

namespace AppRelo.Tests;

public class DestinationPlannerTests
{
    private const string Pf = @"C:\Program Files";
    private const string Pf86 = @"C:\Program Files (x86)";

    [Theory]
    [InlineData(@"C:\Program Files\Foo", "Program Files")]
    [InlineData(@"C:\program files\Foo\", "Program Files")]
    [InlineData(@"C:\Program Files (x86)\Foo", "Program Files (x86)")]
    [InlineData(@"C:\Program Files\Vendor\Foo", null)]
    [InlineData(@"C:\Tools\Foo", null)]
    [InlineData(@"D:\Program Files\Foo", null)]
    public void The_standard_folder_is_recognised_only_directly_below_the_Windows_folders(string source, string? expected)
        => Assert.Equal(expected, DestinationPlanner.StandardFolderName(source, Pf, Pf86));

    [Fact]
    public void A_standard_program_maps_onto_the_same_named_folder_of_the_only_matching_drive()
    {
        using var d = new Sandbox();
        Directory.CreateDirectory(Path.Combine(d.Root, "Program Files"));
        Directory.CreateDirectory(Path.Combine(d.Root, "Program Files (x86)"));

        var plan = DestinationPlanner.Plan(@"C:\Program Files (x86)\Foo", [d.Root], Pf, Pf86);

        Assert.True(plan.Standard);
        Assert.Equal(Path.Combine(d.Root, "Program Files (x86)", "Foo"), plan.Destination);
        var plan64 = DestinationPlanner.Plan(@"C:\Program Files\Bar\", [d.Root], Pf, Pf86);
        Assert.Equal(Path.Combine(d.Root, "Program Files", "Bar"), plan64.Destination);
    }

    [Fact]
    public void A_program_installed_elsewhere_is_left_to_the_user_but_the_picker_starts_in_Program_Files()
    {
        using var d = new Sandbox();
        Directory.CreateDirectory(Path.Combine(d.Root, "Program Files"));

        var plan = DestinationPlanner.Plan(@"C:\Tools\Foo", [d.Root], Pf, Pf86);

        Assert.False(plan.Standard);
        Assert.Null(plan.Destination);
        Assert.Equal(Path.Combine(d.Root, "Program Files"), plan.SuggestedParent);
    }

    [Fact]
    public void Nothing_is_chosen_when_the_matching_folder_is_missing_or_several_drives_match()
    {
        using var a = new Sandbox();
        using var b = new Sandbox();
        var none = DestinationPlanner.Plan(@"C:\Program Files\Foo", [a.Root], Pf, Pf86);
        Assert.True(none.Standard);
        Assert.Null(none.Destination);
        Assert.Null(none.SuggestedParent);

        Directory.CreateDirectory(Path.Combine(a.Root, "Program Files"));
        Directory.CreateDirectory(Path.Combine(b.Root, "Program Files"));
        var many = DestinationPlanner.Plan(@"C:\Program Files\Foo", [a.Root, b.Root], Pf, Pf86);
        Assert.Equal(2, many.Candidates.Count);
        Assert.Null(many.Destination);
    }

    [Fact]
    public void An_existing_destination_is_never_chosen_automatically()
    {
        using var d = new Sandbox();
        Directory.CreateDirectory(Path.Combine(d.Root, "Program Files", "Foo"));
        var plan = DestinationPlanner.Plan(@"C:\Program Files\Foo", [d.Root], Pf, Pf86);
        Assert.Null(plan.Destination);
        Assert.Single(plan.Candidates);
    }

    [Fact]
    public void The_Windows_drive_is_never_an_eligible_target()
    {
        string system = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.DoesNotContain(DestinationPlanner.EligibleRoots(), r => string.Equals(r, system, StringComparison.OrdinalIgnoreCase));
    }
}
