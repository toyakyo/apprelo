namespace AppRelo.Core;

/// <summary>
/// Which kinds of drive can hold a moved program. After a move the program must keep working, and a CD-ROM or a removable
/// disk can be empty, read-only or unplugged, so only local fixed drives are accepted as destinations.
/// </summary>
internal static class DriveRules
{
    public static bool CanHostPrograms(DriveType type) => type == DriveType.Fixed;

    private const uint BusIeee1394 = 4, BusUsb = 7, BusSd = 0xC, BusMmc = 0xD;

    /// <summary>True for storage that is normally unplugged again: USB, IEEE 1394 and memory-card buses.</summary>
    public static bool IsExternalBus(uint? busType) => busType is BusUsb or BusIeee1394 or BusSd or BusMmc;

    /// <summary>True when the drive sits on an external bus even though Windows may call it a fixed drive. False when unknown.</summary>
    public static bool IsExternal(string drive)
    {
        try { return IsExternalBus(Native.GetBusType(drive)); }
        catch (Exception) { return false; }
    }
}
