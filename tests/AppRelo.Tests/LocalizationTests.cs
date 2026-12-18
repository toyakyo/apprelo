using System.Text.RegularExpressions;
using AppRelo.Core;

namespace AppRelo.Tests;

public class LocalizationTests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)(?::[^}]*)?\}", RegexOptions.Compiled);
    private static readonly Regex Cjk = new("[\u3000-\u303f\u4e00-\u9fff\uff00-\uffef]", RegexOptions.Compiled);

    private static IEnumerable<(string Name, Dictionary<string, string> Table)> Tables => [("English", Strings.En), ("Japanese", Strings.Ja)];

    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AppRelo.csproj"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("AppRelo.csproj not found."), "src");
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains("Strings.") && !f.EndsWith("Loc.cs"));

    private static string Unescape(string literal) =>
        Regex.Unescape(literal.Replace(@"\r\n", "\r\n")); // only escapes used in the sources: \r \n \" \\ \u...

    /// <summary>The Chinese text of every string passed to Loc.T / Loc.F in the sources.</summary>
    private static IEnumerable<(string File, string Text)> UsedKeys()
    {
        var regular = new Regex(@"Loc\.[TF]\(\s*""((?:[^""\\]|\\.)*)""");
        var verbatim = new Regex(@"Loc\.[TF]\(\s*@""((?:[^""]|"""")*)""");
        foreach (string file in SourceFiles())
        {
            string text = File.ReadAllText(file);
            foreach (Match m in regular.Matches(text)) yield return (file, Unescape(m.Groups[1].Value));
            foreach (Match m in verbatim.Matches(text)) yield return (file, m.Groups[1].Value.Replace("\"\"", "\""));
        }
    }

    [Fact]
    public void Every_string_passed_to_Loc_has_an_English_and_a_Japanese_translation()
    {
        var keys = UsedKeys().ToList();
        Assert.True(keys.Count > 200, "the scan found suspiciously few Loc.T/Loc.F strings");
        foreach (var (name, table) in Tables)
        {
            var missing = keys.Where(k => !table.ContainsKey(k.Text)).Select(k => $"{Path.GetFileName(k.File)}: {k.Text}").Distinct().ToList();
            Assert.True(missing.Count == 0, $"No {name} text for:\n" + string.Join("\n", missing));
        }
    }

    [Fact]
    public void Every_translation_is_used_and_keeps_the_same_placeholders()
    {
        var used = UsedKeys().Select(k => k.Text).ToHashSet();
        foreach (var (name, table) in Tables)
        foreach (var (zh, en) in table)
        {
            Assert.Contains(zh, used);
            if (name == "English") Assert.False(Cjk.IsMatch(en), $"English text still contains Chinese: {en}");
            var expected = Placeholder.Matches(zh).Select(m => m.Groups[1].Value).ToHashSet();
            var actual = Placeholder.Matches(en).Select(m => m.Groups[1].Value).ToHashSet();
            Assert.True(expected.SetEquals(actual), $"Placeholders differ:\n  {zh}\n  {en}");
            Assert.Equal(zh.StartsWith("\r\n"), en.StartsWith("\r\n"));
            Assert.Equal(zh.EndsWith("\r\n"), en.EndsWith("\r\n"));
        }
    }

    [Fact]
    public void No_Chinese_text_is_left_outside_Loc_calls()
    {
        var offenders = new List<string>();
        foreach (string file in SourceFiles())
        {
            int number = 0;
            foreach (string raw in File.ReadAllLines(file))
            {
                number++;
                string line = raw.TrimStart();
                if (line.StartsWith("//") || line.StartsWith("*") || line.StartsWith("/*")) continue;
                int comment = raw.IndexOf("//", StringComparison.Ordinal);
                string code = comment >= 0 && !raw[..comment].Contains('"') ? raw[..comment] : raw;
                if (Cjk.IsMatch(code) && !code.Contains("Loc.")) offenders.Add($"{Path.GetFileName(file)}:{number}: {line}");
            }
        }
        Assert.True(offenders.Count == 0, "Chinese text outside Loc.T/Loc.F:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void T_and_F_switch_language_per_execution_flow()
    {
        try
        {
            Loc.Use(Language.TraditionalChinese);
            Assert.Equal("已搬移", Journal.StatusName(OperationStatus.Completed));
            Loc.Use(Language.English);
            Assert.Equal("Moved", Journal.StatusName(OperationStatus.Completed));
            Assert.Equal("Cannot roll back: ", Loc.T("無法還原："));
            Assert.Equal("Roll back", Loc.T("還原"));
            Assert.Equal("Verification passed: 1,234 file(s), 5 folder(s), 6 link(s).", Loc.F("驗證通過：{0:N0} 個檔案、{1:N0} 個資料夾、{2:N0} 個連結。", 1234, 5, 6));
        }
        finally { Loc.Use(null); }
    }

    [Fact]
    public void Japanese_text_is_used_when_Japanese_is_selected()
    {
        try
        {
            Loc.Use(Language.Japanese);
            Assert.Equal("移動済み", Journal.StatusName(OperationStatus.Completed));
            Assert.Equal("検証に成功：ファイル 1,234 個、フォルダー 5 個、リンク 6 個。", Loc.F("驗證通過：{0:N0} 個檔案、{1:N0} 個資料夾、{2:N0} 個連結。", 1234, 5, 6));
            Assert.Equal("ドライブのルートは使用できません。", PathGuard.ProtectedReason(Path.GetPathRoot(Environment.SystemDirectory)!));
        }
        finally { Loc.Use(null); }
    }

    [Fact]
    public void Japanese_text_keeps_line_breaks_where_the_source_has_them()
    {
        foreach (var (zh, ja) in Strings.Ja)
        {
            Assert.Equal(zh.StartsWith("\r\n"), ja.StartsWith("\r\n"));
            Assert.Equal(zh.EndsWith("\r\n"), ja.EndsWith("\r\n"));
            Assert.Equal(zh.Split("\r\n").Length, ja.Split("\r\n").Length);
        }
    }

    [Fact]
    public void Text_without_a_translation_falls_back_to_the_source_text()
    {
        try
        {
            Loc.Use(Language.English);
            Assert.Equal("沒有翻譯的文字", Loc.T("沒有翻譯的文字"));
        }
        finally { Loc.Use(null); }
    }

    [Fact]
    public void Core_messages_come_out_in_English_when_English_is_selected()
    {
        try
        {
            Loc.Use(Language.English);
            string drive = Path.GetPathRoot(Environment.SystemDirectory)!;
            Assert.Equal("The drive root cannot be used.", PathGuard.ProtectedReason(drive));
            Assert.Equal("The link is healthy: the original path points to the new folder, and the new folder exists.", RecoveryService.Describe(LinkHealth.Ok));
            Assert.Equal("Can move", new InstalledApp().StatusText);
        }
        finally { Loc.Use(null); }
        Assert.Equal("不能使用磁碟根目錄。", PathGuard.ProtectedReason(Path.GetPathRoot(Environment.SystemDirectory)!));
    }

    [Theory]
    [InlineData("en", "zh-TW", Language.English)]
    [InlineData("ja", "en-US", Language.Japanese)]
    [InlineData("zh-TW", "en-US", Language.TraditionalChinese)]
    [InlineData("auto", "zh-TW", Language.TraditionalChinese)]
    [InlineData("auto", "zh-Hant-HK", Language.TraditionalChinese)]
    [InlineData("auto", "ja-JP", Language.Japanese)]
    [InlineData("auto", "en-US", Language.English)]
    [InlineData("auto", "fr-FR", Language.English)]
    [InlineData(null, "zh-TW", Language.TraditionalChinese)]
    [InlineData("garbage", "en-GB", Language.English)]
    public void The_language_setting_is_resolved_against_the_system_language(string? setting, string systemCulture, Language expected)
        => Assert.Equal(expected, Loc.Resolve(setting, systemCulture));

    [Fact]
    public void The_language_box_lists_the_three_choices_in_the_order_of_their_codes()
    {
        Assert.Equal(4, Loc.LanguageNames.Length);
        Assert.Equal(new[] { "auto", "zh-TW", "en", "ja" }, Loc.LanguageCodes);
        Assert.Equal("auto", new UserSettings().Language);
    }
}
