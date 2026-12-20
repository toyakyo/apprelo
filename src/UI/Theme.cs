namespace AppRelo.UI;

/// <summary>
/// AppRelo's own colours give way to the Windows high-contrast colours when high contrast is on, so text and
/// controls follow the user's chosen theme. Read once at start-up; turning high contrast on or off takes effect
/// the next time AppRelo is opened.
/// </summary>
internal static class Theme
{
    public static bool HighContrast { get; } = SystemInformation.HighContrast;

    /// <summary>The custom colour normally, the given system colour in high contrast.</summary>
    public static Color Pick(Color custom, Color system) => HighContrast ? system : custom;
}
