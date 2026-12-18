using AppRelo.Core;

namespace AppRelo.Tests;

public class PathGuardVersionedFolderTests
{
    [Theory]
    [InlineData(@"D:\Apps\Tool\1.2.3")]
    [InlineData(@"D:\Apps\Tool\v2.0")]
    [InlineData(@"D:\Apps\Tool\3.4.5-beta1")]
    [InlineData(@"D:\Apps\Tool\10.0.19041.1")]
    public void Version_like_leaf_is_flagged(string path)
        => Assert.NotNull(PathGuard.VersionedFolderWarning(path));

    [Theory]
    [InlineData(@"D:\Apps\MyApp")]
    [InlineData(@"D:\Apps\7-Zip")]
    [InlineData(@"D:\Apps\Tool2")]
    [InlineData(@"D:\Apps\2024")] // a bare number is not a dotted version
    public void Ordinary_leaf_is_not_flagged(string path)
        => Assert.Null(PathGuard.VersionedFolderWarning(path));

    [Fact]
    public void Leaf_equal_to_the_registry_display_version_is_flagged()
    {
        Assert.NotNull(PathGuard.VersionedFolderWarning(@"D:\Apps\Tool\2024", "2024"));
        Assert.NotNull(PathGuard.VersionedFolderWarning(@"D:\Apps\Tool\v2024", "2024"));
        Assert.Null(PathGuard.VersionedFolderWarning(@"D:\Apps\Tool\2024", "2025"));
    }

    [Fact]
    public void Trailing_separator_is_ignored()
        => Assert.NotNull(PathGuard.VersionedFolderWarning(@"D:\Apps\Tool\1.2.3\"));
}

public class PathGuardProtectedReasonTests
{
    private static string SystemRoot => Path.GetPathRoot(Environment.SystemDirectory)!;

    [Fact]
    public void Drive_root_is_refused()
        => Assert.Contains("磁碟根目錄", PathGuard.ProtectedReason(SystemRoot));

    [Fact]
    public void Windows_directory_and_its_children_are_refused()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Contains("Windows", PathGuard.ProtectedReason(windows));
        Assert.Contains("Windows", PathGuard.ProtectedReason(Path.Combine(windows, "System32", "drivers")));
    }

    [Fact]
    public void ProgramData_is_refused()
    {
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        Assert.Contains("ProgramData", PathGuard.ProtectedReason(Path.Combine(programData, "Vendor")));
    }

    [Fact]
    public void User_profile_is_refused()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Contains("使用者資料夾", PathGuard.ProtectedReason(Path.Combine(profile, "Tools", "App")));
    }

    [Theory]
    [InlineData(@"Z:\$Recycle.Bin\S-1-5")]
    [InlineData(@"Z:\Data\$Extend")]
    public void Dollar_folders_are_refused(string path)
        => Assert.Contains("$", PathGuard.ProtectedReason(path));

    [Theory]
    [InlineData(@"Z:\Program Files\WindowsApps\Vendor.App_1.0")]
    [InlineData(@"Z:\Games\WpSystem\S-1-5")]
    [InlineData(@"Z:\games\windowsapps")]
    public void Store_app_folders_are_refused_on_any_drive(string path)
        => Assert.Contains("WindowsApps", PathGuard.ProtectedReason(path));

    [Theory]
    [InlineData(@"Z:\System Volume Information")]
    [InlineData(@"Z:\Recovery\Logs")]
    [InlineData(@"Z:\PerfLogs")]
    public void System_root_folders_are_refused(string path)
        => Assert.Contains("系統資料夾", PathGuard.ProtectedReason(path));

    [Fact]
    public void Whole_Program_Files_is_refused_but_a_single_program_is_allowed()
    {
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string programFiles = Environment.GetFolderPath(special);
            if (programFiles.Length == 0) continue;
            Assert.Contains("Program Files", PathGuard.ProtectedReason(programFiles));
            Assert.Null(PathGuard.ProtectedReason(Path.Combine(programFiles, "SomeVendor App")));
        }
    }

    [Theory]
    [InlineData("Windows Defender")]
    [InlineData("Windows NT")]
    [InlineData("Common Files")]
    [InlineData("dotnet")]
    [InlineData("Internet Explorer")]
    [InlineData("ModifiableWindowsApps")]
    public void Windows_components_in_Program_Files_are_refused(string child)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Assert.NotNull(PathGuard.ProtectedReason(Path.Combine(programFiles, child, "sub")));
    }

    [Theory]
    [InlineData(@"Z:\Tools\App")]
    [InlineData(@"Z:\Games\Steam\steamapps")]
    [InlineData(@"Z:\Apps\Windowsill")] // only a "Windows" prefix directly below Program Files is special
    public void Ordinary_folders_are_allowed(string path)
        => Assert.Null(PathGuard.ProtectedReason(path));

    [Fact]
    public void Matching_is_case_insensitive_and_ignores_trailing_separators()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.NotNull(PathGuard.ProtectedReason(windows.ToUpperInvariant() + @"\"));
        Assert.NotNull(PathGuard.ProtectedReason(windows.ToLowerInvariant()));
    }
}

public sealed class PathGuardCheckSourceTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Fact]
    public void Missing_folder_is_refused()
        => Assert.Contains("不存在", PathGuard.CheckSource(sandbox.Path_("nope")));

    [Fact]
    public void Plain_folder_on_a_local_NTFS_drive_is_allowed()
    {
        string source = sandbox.Dir("App");
        Assert.Null(PathGuard.CheckSource(source));
    }

    [Fact]
    public void Protected_folder_is_refused()
        => Assert.Contains("Windows", PathGuard.CheckSource(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));

    [Theory]
    [InlineData("App.apprelo-backup-20261218000000")]
    [InlineData("App.apprelo-restore-20261218000000")]
    public void AppRelo_backup_and_temp_folders_are_refused(string name)
    {
        string source = sandbox.Dir(name);
        Assert.Contains("備份或暫存", PathGuard.CheckSource(source));
    }

    [Fact]
    public void A_folder_that_is_already_a_link_is_refused()
    {
        string target = sandbox.Dir("real");
        string link = sandbox.Path_("link");
        Native.CreateJunction(link, target);
        Assert.Contains("已經是連結", PathGuard.CheckSource(link));
    }

    [Fact]
    public void A_path_that_goes_through_a_link_is_refused()
    {
        string target = sandbox.Dir("real");
        sandbox.Dir("real", "inner");
        string link = sandbox.Path_("link");
        Native.CreateJunction(link, target);
        Assert.Contains("經過連結", PathGuard.CheckSource(Path.Combine(link, "inner")));
    }
}

public sealed class PathGuardCheckDestinationTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    [Fact]
    public void Existing_destination_is_refused()
    {
        string source = sandbox.Dir("src");
        string destination = sandbox.Dir("dst");
        Assert.Contains("尚不存在", PathGuard.CheckDestination(destination, source));
    }

    [Fact]
    public void Destination_inside_the_source_is_refused()
    {
        string source = sandbox.Dir("src");
        Assert.Contains("裡面", PathGuard.CheckDestination(Path.Combine(source, "copy"), source));
    }

    [Fact]
    public void Protected_destination_is_refused()
    {
        string source = sandbox.Dir("src");
        string destination = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "AppReloTestNew");
        Assert.StartsWith("新目錄位置：", PathGuard.CheckDestination(destination, source));
    }

    [Fact]
    public void Destination_name_with_the_AppRelo_marker_is_refused()
    {
        string source = sandbox.Dir("src");
        Assert.Contains(".apprelo-", PathGuard.CheckDestination(sandbox.Path_("x.apprelo-backup-1"), source));
    }

    [Fact]
    public void Destination_on_the_same_volume_is_refused()
    {
        string source = sandbox.Dir("src");
        string reason = PathGuard.CheckDestination(sandbox.Path_("elsewhere"), source)!;
        Assert.Contains("同一個磁碟區", reason);
    }
}
