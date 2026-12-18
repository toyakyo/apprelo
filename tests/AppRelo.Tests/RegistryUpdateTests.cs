using AppRelo.Core;
using Microsoft.Win32;

namespace AppRelo.Tests;

public class PathMatcherTests
{
    private const string Old = @"C:\Program Files\App";
    private const string New = @"D:\Program Files\App";
    private static readonly PathMatcher Matcher = new(Old, New);

    [Theory]
    [InlineData(@"C:\Program Files\App", @"D:\Program Files\App")]
    [InlineData(@"c:\program files\app", @"D:\Program Files\App")]
    [InlineData(@"C:\Program Files\App\", @"D:\Program Files\App\")]
    [InlineData(@"C:\Program Files\App\bin\run.exe", @"D:\Program Files\App\bin\run.exe")]
    [InlineData("\"C:\\Program Files\\App\\run.exe\" /silent", "\"D:\\Program Files\\App\\run.exe\" /silent")]
    [InlineData(@"C:\Program Files\App\app.exe,0", @"D:\Program Files\App\app.exe,0")]
    [InlineData(@"C:/Program Files/App/app.exe", "D:/Program Files/App/app.exe")]
    [InlineData(@"\??\C:\Program Files\App\drv.sys", @"\??\D:\Program Files\App\drv.sys")]
    [InlineData(@"\\?\C:\Program Files\App\x", @"\\?\D:\Program Files\App\x")]
    [InlineData(@"-p=C:\Program Files\App;C:\Other", @"-p=D:\Program Files\App;C:\Other")]
    [InlineData(@"C:\Program Files\App\a;C:\Program Files\App\b", @"D:\Program Files\App\a;D:\Program Files\App\b")]
    public void The_whole_path_is_replaced_at_path_boundaries(string input, string expected)
        => Assert.Equal(expected, Matcher.Replace(input));

    [Theory]
    [InlineData(@"C:\Program Files\App2")]
    [InlineData(@"C:\Program Files\App Suite\run.exe")]
    [InlineData(@"C:\Program Files\Apple")]
    [InlineData(@"D:\C:\Program Files\App")]
    [InlineData(@"XC:\Program Files\App")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files (x86)\App")]
    [InlineData("")]
    [InlineData("no path at all")]
    public void Similar_looking_text_is_left_alone(string input)
        => Assert.Null(Matcher.Replace(input));

    [Fact]
    public void An_environment_variable_spelling_is_matched_and_becomes_the_literal_new_path()
    {
        string pf = Environment.GetEnvironmentVariable("ProgramFiles")!;
        var matcher = new PathMatcher(Path.Combine(pf, "Vendor App"), @"D:\Program Files\Vendor App");
        Assert.Equal(@"""D:\Program Files\Vendor App\x.exe""", matcher.Replace(@"""%ProgramFiles%\Vendor App\x.exe"""));
        Assert.Equal(@"D:\Program Files\Vendor App", matcher.Replace(Path.Combine(pf, "Vendor App")));
    }
}

/// <summary>Uses a scratch key under HKCU\Software\AppRelo.Tests that is deleted afterwards; nothing else in the registry is touched.</summary>
public sealed class RegistryUpdateTests : IDisposable
{
    private const string Old = @"C:\AppReloRegTest\App";
    private const string New = @"D:\Moved\App";
    private readonly string subKey = @"Software\AppRelo.Tests\" + Guid.NewGuid().ToString("N");
    private readonly Sandbox sandbox = new();
    private readonly Guid operation = Guid.NewGuid();
    

    private RegistryKey Create(string relative = "")
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        return hive.CreateSubKey(relative.Length > 0 ? subKey + "\\" + relative : subKey, true);
    }

    private object? Value(string relative, string name)
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = hive.OpenSubKey(relative.Length > 0 ? subKey + "\\" + relative : subKey);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    private RegistryScanResult Scan() => RegistryScanner.Scan(Old, New, [new RegistryRoot("HKCU", subKey)], null, CancellationToken.None);

    private RegistryUpdateService Service => new(Path.Combine(sandbox.Root, "registry"));

    public void Dispose()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        hive.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        using var parent = hive.OpenSubKey(@"Software\AppRelo.Tests", true);
        if (parent is not null && parent.GetSubKeyNames().Length == 0) hive.DeleteSubKey(@"Software\AppRelo.Tests", false);
        sandbox.Dispose();
    }

    private void Populate()
    {
        using (var key = Create(@"Vendor\App"))
        {
            key.SetValue("InstallDir", Old + @"\", RegistryValueKind.String);
            key.SetValue("Exe", $"\"{Old}\\run.exe\" /x", RegistryValueKind.ExpandString);
            key.SetValue("Paths", new[] { Old + @"\a", @"C:\Other", Old }, RegistryValueKind.MultiString);
            key.SetValue("", Old, RegistryValueKind.String); // (Default)
            key.SetValue("Number", 5, RegistryValueKind.DWord);
            key.SetValue("Blob", System.Text.Encoding.Unicode.GetBytes(Old), RegistryValueKind.Binary);
            key.SetValue("Lookalike", @"C:\AppReloRegTest\App2\x", RegistryValueKind.String);
            key.SetValue("Unrelated", @"C:\Windows", RegistryValueKind.String);
        }
        using (var key = Create(@"Microsoft\Windows\CurrentVersion\Installer\UserData")) key.SetValue("Path", Old, RegistryValueKind.String);
        using (var key = Create(@"Microsoft\Windows\CurrentVersion\Uninstall\MyApp")) key.SetValue("InstallLocation", Old, RegistryValueKind.String);
    }

    [Fact]
    public void The_scan_finds_only_text_values_that_mention_the_folder()
    {
        Populate();
        var result = Scan();

        var found = result.Changes.Select(c => (c.SubKey.Replace(subKey, "").TrimStart('\\'), c.ValueName)).ToHashSet();
        Assert.Contains((@"Vendor\App", "InstallDir"), found);
        Assert.Contains((@"Vendor\App", "Exe"), found);
        Assert.Contains((@"Vendor\App", "Paths"), found);
        Assert.Contains((@"Vendor\App", ""), found);
        Assert.Contains((@"Microsoft\Windows\CurrentVersion\Uninstall\MyApp", "InstallLocation"), found);
        Assert.Equal(5, result.Changes.Count);                       // not DWORD, not binary, not App2, not C:\Windows, not Installer\UserData
        Assert.Equal(1, result.BinaryValues);                        // reported, never changed
        Assert.DoesNotContain(result.Changes, c => c.SubKey.Contains("Installer"));
        Assert.Equal(RegistryCategory.Uninstall, result.Changes.Single(c => c.ValueName == "InstallLocation").Category);
    }

    [Fact]
    public void The_changes_keep_the_value_type_and_only_replace_the_folder_part()
    {
        Populate();
        var result = Scan();
        var exe = result.Changes.Single(c => c.ValueName == "Exe");
        Assert.Equal("ExpandString", exe.Kind);
        Assert.Equal("\"D:\\Moved\\App\\run.exe\" /x", exe.New.Single());
        var paths = result.Changes.Single(c => c.ValueName == "Paths");
        Assert.Equal(new[] { @"D:\Moved\App\a", @"C:\Other", @"D:\Moved\App" }, paths.New);
    }

    [Fact]
    public void Apply_writes_the_new_text_keeps_a_reg_backup_and_Restore_puts_everything_back()
    {
        Populate();
        var changes = Scan().Changes;
        var service = Service;

        var result = service.Apply(operation, Old, New, changes);

        Assert.Equal(5, result.Applied);
        Assert.Empty(result.Skipped);
        Assert.Equal(@"D:\Moved\App\", Value(@"Vendor\App", "InstallDir"));
        Assert.Equal("\"D:\\Moved\\App\\run.exe\" /x", Value(@"Vendor\App", "Exe"));
        Assert.Equal(RegistryValueKind.ExpandString, GetKind(@"Vendor\App", "Exe"));
        Assert.Equal(new[] { @"D:\Moved\App\a", @"C:\Other", @"D:\Moved\App" }, (string[])Value(@"Vendor\App", "Paths")!);
        Assert.Equal(5, Convert.ToInt32(Value(@"Vendor\App", "Number")));                 // untouched
        Assert.Equal(@"C:\AppReloRegTest\App2\x", Value(@"Vendor\App", "Lookalike"));     // untouched
        Assert.Equal(5, service.ActiveCount(operation));

        string reg = File.ReadAllText(service.BackupPath(operation));
        Assert.StartsWith("Windows Registry Editor Version 5.00", reg);
        Assert.Contains(@"[HKEY_CURRENT_USER\" + subKey + @"\Vendor\App]", reg);
        Assert.Contains("\"InstallDir\"=\"C:\\\\AppReloRegTest\\\\App\\\\\"", reg);
        Assert.Contains("@=\"C:\\\\AppReloRegTest\\\\App\"", reg);
        Assert.Contains("hex(2):", reg);
        Assert.Contains("hex(7):", reg);

        var restore = service.Restore(operation);

        Assert.Equal(5, restore.Restored);
        Assert.Empty(restore.Skipped);
        Assert.Equal(Old + @"\", Value(@"Vendor\App", "InstallDir"));
        Assert.Equal($"\"{Old}\\run.exe\" /x", Value(@"Vendor\App", "Exe"));
        Assert.Equal(new[] { Old + @"\a", @"C:\Other", Old }, (string[])Value(@"Vendor\App", "Paths")!);
        Assert.Equal(Old, Value(@"Vendor\App", ""));
        Assert.Equal(0, service.ActiveCount(operation));
    }

    [Fact]
    public void A_value_changed_after_the_scan_is_skipped_not_overwritten()
    {
        Populate();
        var changes = Scan().Changes;
        using (var key = Create(@"Vendor\App")) key.SetValue("InstallDir", @"E:\Someone\Else", RegistryValueKind.String);

        var result = Service.Apply(operation, Old, New, changes);

        Assert.Equal(4, result.Applied);
        Assert.Single(result.Skipped);
        Assert.Equal(@"E:\Someone\Else", Value(@"Vendor\App", "InstallDir"));
    }

    [Fact]
    public void Restore_leaves_a_value_alone_that_was_changed_again_after_the_update()
    {
        Populate();
        var service = Service;
        service.Apply(operation, Old, New, Scan().Changes);
        using (var key = Create(@"Vendor\App")) key.SetValue("InstallDir", @"F:\Newer", RegistryValueKind.String);

        var restore = service.Restore(operation);

        Assert.Equal(4, restore.Restored);
        Assert.Single(restore.Skipped);
        Assert.Equal(@"F:\Newer", Value(@"Vendor\App", "InstallDir"));
    }

    [Fact]
    public void Applying_nothing_writes_nothing()
    {
        var result = Service.Apply(operation, Old, New, []);
        Assert.Equal(0, result.Applied);
        Assert.False(File.Exists(Service.ChangesPath(operation)));
    }

    [Fact]
    public void Restoring_an_unknown_operation_is_an_error()
        => Assert.Throws<InvalidOperationException>(() => Service.Restore(Guid.NewGuid()));

    [Theory]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\X", RegistryCategory.Uninstall)]
    [InlineData("HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\X", RegistryCategory.Uninstall)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\x.exe", RegistryCategory.AppPath)]
    [InlineData("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", RegistryCategory.Startup)]
    [InlineData("HKLM", @"SOFTWARE\Classes\Applications\x.exe\shell\open\command", RegistryCategory.Association)]
    [InlineData("HKLM", @"SYSTEM\CurrentControlSet\Services\MySvc", RegistryCategory.Service)]
    [InlineData("HKLM", @"SOFTWARE\Vendor\App", RegistryCategory.Other)]
    public void Values_are_grouped_by_what_they_are_for(string hive, string key, RegistryCategory expected)
        => Assert.Equal(expected, RegistryScanner.CategoryOf(hive, key));

    [Theory]
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData\S-1-5-18", true)]
    [InlineData(@"SOFTWARE\Classes\Installer\Products\abc", true)]
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\SideBySide\x", true)]
    [InlineData(@"SOFTWARE\Vendor\InstallerHelper", false)]
    [InlineData(@"SOFTWARE\Vendor\App", false)]
    public void Windows_Installer_data_is_never_scanned(string key, bool excluded)
        => Assert.Equal(excluded, RegistryScanner.IsExcluded(key));

    [Fact]
    public void The_scan_can_be_cancelled()
    {
        Populate();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => RegistryScanner.Scan(Old, New, [new RegistryRoot("HKCU", subKey)], null, cts.Token));
    }

    private RegistryValueKind GetKind(string relative, string name)
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = hive.OpenSubKey(subKey + "\\" + relative)!;
        return key.GetValueKind(name);
    }
}
