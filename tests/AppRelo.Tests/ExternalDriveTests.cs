using AppRelo.Core;
using AppRelo.UI;

namespace AppRelo.Tests;

public class ExternalDriveTests
{
    [Theory]
    [InlineData(7u, true)]     // USB
    [InlineData(4u, true)]     // IEEE 1394
    [InlineData(0xCu, true)]   // SD
    [InlineData(0xDu, true)]   // MMC
    [InlineData(0xBu, false)]  // SATA
    [InlineData(0x11u, false)] // NVMe
    [InlineData(3u, false)]    // ATA
    public void Only_unpluggable_buses_count_as_external(uint bus, bool expected)
        => Assert.Equal(expected, DriveRules.IsExternalBus(bus));

    [Fact]
    public void An_unknown_bus_is_not_treated_as_external()
        => Assert.False(DriveRules.IsExternalBus(null));

    [Fact]
    public void Reading_the_bus_type_never_throws_and_a_bad_drive_name_gives_null()
    {
        _ = Native.GetBusType(Path.GetPathRoot(Environment.SystemDirectory)!);
        Assert.Null(Native.GetBusType("not-a-drive"));
        Assert.False(DriveRules.IsExternal(""));
    }

    [Fact]
    public void An_external_fixed_drive_is_amber_unless_it_is_nearly_full()
    {
        Assert.Equal(DriveLevel.Warning, new DriveSnapshot("E:", "", "NTFS", 1000, 900, false, DriveType.Fixed, true, External: true).Level);
        Assert.Equal(DriveLevel.Critical, new DriveSnapshot("E:", "", "NTFS", 1000, 50, false, DriveType.Fixed, true, External: true).Level);
        Assert.True(new DriveSnapshot("E:", "", "NTFS", 1000, 900, false, DriveType.Fixed, true, External: true).CanHost);
    }

    // ---- target drive that is not there

    private static OperationRecord Record(OperationStatus status, string target, string linkPath = "")
        => new() { Status = status, Source = @"C:\x", Target = target, TargetLinkPath = linkPath };

    [Theory]
    [InlineData(@"\\?\Volume{12345678-1234-1234-1234-1234567890ab}\Program Files\App", @"\\?\Volume{12345678-1234-1234-1234-1234567890ab}\")]
    [InlineData("", "D:\\")]
    public void The_volume_root_comes_from_the_link_path_or_the_drive_path(string linkPath, string expected)
        => Assert.Equal(expected, RecoveryService.TargetVolumeRoot(Record(OperationStatus.Completed, @"D:\Program Files\App", linkPath)));

    [Fact]
    public void A_volume_that_does_not_exist_is_reported_as_offline_only_for_finished_moves()
    {
        string gone = @"\\?\Volume{00000000-0000-0000-0000-000000000000}\Apps\X";
        Assert.True(RecoveryService.TargetDriveOffline(Record(OperationStatus.Completed, @"Z:\Apps\X", gone)));
        Assert.False(RecoveryService.TargetDriveOffline(Record(OperationStatus.RolledBack, @"Z:\Apps\X", gone)));
        Assert.False(RecoveryService.TargetDriveOffline(Record(OperationStatus.Failed, @"Z:\Apps\X", gone)));
    }

    [Fact]
    public void A_volume_that_is_present_is_not_offline_even_if_the_folder_is_gone()
    {
        using var sandbox = new Sandbox();
        string target = Path.Combine(sandbox.Root, "never-created");
        string volumePath = Native.GetVolumeTargetPath(sandbox.Root)! + @"\never-created";
        Assert.False(RecoveryService.TargetDriveOffline(Record(OperationStatus.Completed, target, volumePath)));
        Assert.False(RecoveryService.TargetDriveOffline(Record(OperationStatus.Completed, target)));
    }

    [Fact]
    public void An_old_record_without_a_volume_path_is_offline_when_its_drive_letter_is_missing()
    {
        char free = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => (char)c).FirstOrDefault(c => !Directory.Exists(c + @":\"));
        Assert.NotEqual('\0', free);
        Assert.True(RecoveryService.TargetDriveOffline(Record(OperationStatus.Completed, free + @":\Apps\X")));
    }
}
