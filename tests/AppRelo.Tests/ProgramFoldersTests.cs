using AppRelo.Core;

namespace AppRelo.Tests;

public class ProgramFoldersTests
{
    [Fact]
    public void The_two_conventional_folder_names_are_used()
        => Assert.Equal(new[] { "Program Files", "Program Files (x86)" }, ProgramFolders.Names);

    [Fact]
    public void The_Windows_drive_is_refused()
    {
        string system = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.True(ProgramFolders.IsSystemDrive(system.TrimEnd('\\')));
        Assert.Throws<InvalidOperationException>(() => ProgramFolders.Create(system.TrimEnd('\\')));
    }

    [Fact]
    public void RootOf_accepts_a_drive_name_with_or_without_a_slash()
    {
        Assert.Equal(@"D:\", ProgramFolders.RootOf("D:"));
        Assert.Equal(@"D:\", ProgramFolders.RootOf(@"D:\"));
    }

    [Fact]
    public void A_missing_folder_is_created_and_an_existing_one_is_left_alone()
    {
        // The real code works on a drive root; a scratch root is simulated through the internal overload.
        using var sandbox = new Sandbox();
        string root = sandbox.Root;
        Directory.CreateDirectory(Path.Combine(root, "Program Files"));
        File.WriteAllText(Path.Combine(root, "Program Files", "keep.txt"), "x");

        var result = ProgramFolders.CreateIn(root);

        Assert.Single(result.Created);
        Assert.EndsWith("Program Files (x86)", result.Created[0]);
        Assert.Single(result.Existing);
        Assert.Empty(result.Failed);
        Assert.True(File.Exists(Path.Combine(root, "Program Files", "keep.txt")));
        Assert.True(Directory.Exists(Path.Combine(root, "Program Files (x86)")));
    }

    [Fact]
    public void A_file_in_the_way_is_reported_not_overwritten()
    {
        using var sandbox = new Sandbox();
        string blocker = Path.Combine(sandbox.Root, "Program Files");
        File.WriteAllText(blocker, "I am a file");

        var result = ProgramFolders.CreateIn(sandbox.Root);

        Assert.Single(result.Failed);
        Assert.Equal(blocker, result.Failed[0].Path);
        Assert.Equal("I am a file", File.ReadAllText(blocker));
        Assert.Single(result.Created);
    }

    [Fact]
    public void Running_twice_creates_nothing_the_second_time()
    {
        using var sandbox = new Sandbox();
        ProgramFolders.CreateIn(sandbox.Root);
        var again = ProgramFolders.CreateIn(sandbox.Root);
        Assert.Empty(again.Created);
        Assert.Equal(2, again.Existing.Count);
        Assert.True(ProgramFolders.AllExistIn(sandbox.Root));
    }
}
