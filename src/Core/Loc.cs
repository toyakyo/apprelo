using System.Globalization;

namespace AppRelo.Core;

public enum Language { TraditionalChinese, English, Japanese }

/// <summary>
/// Display-language lookup. Source strings are written in Traditional Chinese (the default); <see cref="T"/> and <see cref="F"/>
/// return the English or Japanese text from <see cref="Strings"/> when that language is selected. A missing entry falls back to
/// the Chinese text, and a unit test checks that none is missing.
/// </summary>
internal static class Loc
{
    public const string Auto = "auto";
    public const string TraditionalChinese = "zh-TW";
    public const string English = "en";
    public const string Japanese = "ja";

    /// <summary>Names shown in the language box, each in its own language, in the order of <see cref="LanguageCodes"/>.</summary>
    public static readonly string[] LanguageNames = ["Auto / 自動", "繁體中文", "English", "日本語"];
    public static readonly string[] LanguageCodes = [Auto, TraditionalChinese, English, Japanese];

    private static Language configured = Language.TraditionalChinese;
    private static readonly AsyncLocal<Language?> forced = new();

    public static Language Current => forced.Value ?? configured;
    public static bool IsEnglish => Current == Language.English;

    /// <summary>Sets the language from a saved setting ("auto", "zh-TW", "en" or "ja"). "auto" follows the Windows display language.</summary>
    public static void Initialize(string? setting) => configured = Resolve(setting, CultureInfo.CurrentUICulture.Name);

    /// <summary>The language for <paramref name="setting"/> on a system whose display language is <paramref name="systemCulture"/>.
    /// Auto picks Chinese for zh, Japanese for ja and English for everything else.</summary>
    internal static Language Resolve(string? setting, string systemCulture) => setting switch
    {
        English => Language.English,
        Japanese => Language.Japanese,
        TraditionalChinese => Language.TraditionalChinese,
        _ => systemCulture.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? Language.TraditionalChinese
           : systemCulture.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ? Language.Japanese
           : Language.English,
    };

    /// <summary>Test hook: forces a language for the current execution flow only (null clears it), so parallel tests do not interfere.</summary>
    internal static void Use(Language? language) => forced.Value = language;

    public static string T(string zh)
    {
        var table = Current switch
        {
            Language.English => Strings.En,
            Language.Japanese => Strings.Ja,
            _ => null,
        };
        return table is not null && table.TryGetValue(zh, out string? text) ? text : zh;
    }

    public static string F(string zh, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(zh), args);
}
