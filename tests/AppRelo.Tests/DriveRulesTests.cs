using AppRelo.Core;
using AppRelo.UI;

namespace AppRelo.Tests;

public class DriveRulesTests
{
    [Theory]
    [InlineData(DriveType.Fixed, true)]
    [InlineData(DriveType.CDRom, false)]
    [InlineData(DriveType.Removable, false)]
    [InlineData(DriveType.Network, false)]
    [InlineData(DriveType.Ram, false)]
    [InlineData(DriveType.NoRootDirectory, false)]
    [InlineData(DriveType.Unknown, false)]
    public void Only_fixed_drives_can_host_programs(DriveType type, bool expected)
        => Assert.Equal(expected, DriveRules.CanHostPrograms(type));

    [Theory]
    [InlineData(DriveType.CDRom)]
    [InlineData(DriveType.Removable)]
    public void Optical_and_removable_drives_are_always_amber_even_when_nearly_empty(DriveType type)
    {
        var drive = new DriveSnapshot("E:", "Disc", "UDF", 1000, 990, false, type);
        Assert.False(drive.CanHost);
        Assert.Equal(DriveLevel.Warning, drive.Level);
    }

    [Fact]
    public void A_fixed_drive_keeps_its_space_based_colour()
    {
        Assert.Equal(DriveLevel.Healthy, new DriveSnapshot("D:", "", "NTFS", 1000, 900).Level);
        Assert.Equal(DriveLevel.Critical, new DriveSnapshot("D:", "", "NTFS", 1000, 50).Level);
    }
}
