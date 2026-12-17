using System.Runtime.InteropServices;

namespace AppRelo.UI;

/// <summary>Extracts program icons with ExtractIconEx (handles .exe, .dll and .ico, by index or resource ID).</summary>
internal static class AppIcons
{
    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint icons);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>Returns copies of the large and small icon, or nulls. Icon handles are always released.</summary>
    public static (Bitmap? Large, Bitmap? Small) Extract(string file, int index)
    {
        if (file.Length == 0) return (null, null);
        var large = new IntPtr[1];
        var small = new IntPtr[1];
        try
        {
            if (ExtractIconEx(file, index, large, small, 1) == 0) return (null, null);
            return (ToBitmap(large[0]), ToBitmap(small[0]));
        }
        catch (Exception) { return (null, null); }
        finally
        {
            if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
            if (small[0] != IntPtr.Zero) DestroyIcon(small[0]);
        }
    }

    private static Bitmap? ToBitmap(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        using var icon = Icon.FromHandle(handle);
        return icon.ToBitmap();
    }
}
