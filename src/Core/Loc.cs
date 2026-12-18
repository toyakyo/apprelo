using System.Globalization;

namespace AppRelo.Core;

/// <summary>
/// Display-language lookup. Source strings are written in Traditional Chinese (the default); <see cref="T"/> and <see cref="F"/>
/// return the English text from <see cref="Strings.En"/> when English is selected. A missing English entry falls back to the
/// Chinese text, and a unit test checks that none is missing.
/// </summary>
internal static class Loc
{
    public const string Auto = "auto";
    public const string TraditionalChinese = "zh-TW";
    public const string English = "en";

    /// <summary>Names shown in the language box, in the order auto, Traditional Chinese, English (each in its own language).</summary>
    public static readonly string[] LanguageNames = ["Auto / 自動", "繁體中文", "English"];
    public static readonly string[] LanguageCodes = [Auto, TraditionalChinese, English];

    private static bool configuredEnglish;
    private static readonly AsyncLocal<bool?> forced = new();

    public static bool IsEnglish => forced.Value ?? configuredEnglish;

    /// <summary>Sets the language from a saved setting ("auto", "zh-TW" or "en"). "auto" follows the Windows display language.</summary>
    public static void Initialize(string? setting) => configuredEnglish = ResolveEnglish(setting, CultureInfo.CurrentUICulture.Name);

    /// <summary>True when English should be shown for <paramref name="setting"/> on a system whose display language is <paramref name="systemCulture"/>.</summary>
    internal static bool ResolveEnglish(string? setting, string systemCulture) => setting switch
    {
        English => true,
        TraditionalChinese => false,
        _ => !systemCulture.StartsWith("zh", StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>Test hook: forces a language for the current execution flow only (null clears it), so parallel tests do not interfere.</summary>
    internal static void Use(bool? english) => forced.Value = english;

    public static string T(string zh) => IsEnglish && Strings.En.TryGetValue(zh, out string? en) ? en : zh;

    public static string F(string zh, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(zh), args);
}
