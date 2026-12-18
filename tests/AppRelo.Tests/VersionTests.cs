using System.Text.RegularExpressions;
using AppRelo.Core;

namespace AppRelo.Tests;

public class VersionTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AppRelo.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("AppRelo.csproj not found above the test output folder.");
    }

    [Fact]
    public void The_version_is_written_once_in_the_project_file()
    {
        string csproj = File.ReadAllText(Path.Combine(RepoRoot(), "AppRelo.csproj"));
        Assert.Matches(@"<Version>\d+\.\d+\.\d+</Version>", csproj);
        Assert.DoesNotContain("<AssemblyVersion>", csproj);
        Assert.DoesNotContain("<FileVersion>", csproj);
        Assert.DoesNotContain("<InformationalVersion>", csproj);
    }

    [Fact]
    public void The_running_assembly_and_the_newest_changelog_entry_match_the_project_version()
    {
        string root = RepoRoot();
        string csproj = File.ReadAllText(Path.Combine(root, "AppRelo.csproj"));
        string version = Regex.Match(csproj, @"<Version>(\d+\.\d+\.\d+)</Version>").Groups[1].Value;

        Assert.Equal(version, AppInfo.Version);

        string changelog = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));
        string newest = Regex.Match(changelog, @"^## (\d+\.\d+\.\d+)", RegexOptions.Multiline).Groups[1].Value;
        Assert.Equal(version, newest);
    }
}
