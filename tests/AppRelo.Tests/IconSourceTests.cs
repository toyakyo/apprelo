using AppRelo.Core;

namespace AppRelo.Tests;

public sealed class IconSourceTests : IDisposable
{
    private readonly Sandbox sandbox = new();
    public void Dispose() => sandbox.Dispose();

    private static string Msiexec => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");

    private string Exe(string folder, string name, int size)
    {
        string dir = sandbox.Dir(folder);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private static InstalledApp App(string name, string location, string iconFile = "") => new() { Name = name, Location = location, IconFile = iconFile };

    [Fact]
    public void A_generic_Windows_icon_is_only_the_last_resort()
    {
        string real = Exe("Office", "soffice.exe", 10);
        var app = App("LibreOffice", Path.GetDirectoryName(real)!, Msiexec);

        var list = InstalledApps.IconCandidates(app, deep: false).ToList();

        Assert.Equal(real, list[0].File);
        Assert.Equal(Msiexec, list[^1].File);
    }

    [Fact]
    public void Installer_and_helper_executables_are_not_used_as_the_program_icon()
    {
        string folder = Path.GetDirectoryName(Exe("App", "unins000.exe", 500))!;
        Exe("App", "crashreporter.exe", 400);
        string main = Exe("App", "tool.exe", 100);

        var deep = InstalledApps.IconCandidates(App("Tool", folder), deep: true).Select(c => c.File).ToList();

        Assert.Equal([main], deep);
    }

    [Fact]
    public void The_deep_search_prefers_an_executable_named_like_the_program_and_looks_one_folder_down()
    {
        string folder = sandbox.Dir("Vendor");
        Exe("Vendor", "bigunrelated.exe", 9000);
        string named = Exe(@"Vendor\bin", "MyEditor.exe", 100);

        var shallow = InstalledApps.IconCandidates(App("My Editor", folder), deep: false).Select(c => c.File).ToList();
        var deep = InstalledApps.IconCandidates(App("My Editor", folder), deep: true).Select(c => c.File).ToList();

        Assert.DoesNotContain(named, shallow);
        Assert.Equal(named, deep[0]);
        Assert.Contains(deep, f => f.EndsWith("bigunrelated.exe"));
    }

    [Fact]
    public void A_working_DisplayIcon_comes_first_and_a_missing_one_is_ignored()
    {
        string icon = Exe("Icons", "app.exe", 10);
        string folder = Path.GetDirectoryName(Exe("Prog", "prog.exe", 10))!;

        Assert.Equal(icon, InstalledApps.IconCandidates(App("P", folder, icon), deep: false).First().File);
        Assert.Equal(Path.Combine(folder, "prog.exe"), InstalledApps.IconCandidates(App("P", folder, Path.Combine(sandbox.Root, "gone.exe")), deep: false).First().File);
    }

    [Fact]
    public void An_app_without_any_source_has_no_candidates()
        => Assert.Empty(InstalledApps.IconCandidates(App("Ghost", Path.Combine(sandbox.Root, "nope")), deep: true));
}
