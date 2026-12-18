using System.Text.Json;

namespace AppRelo.Core;

/// <summary>
/// Window and list preferences, stored next to the journal in %ProgramData%\AppRelo\settings.json
/// (AppRelo always runs elevated, so the signed-in user's AppData may not be the right account).
/// Loading and saving never throw: a broken settings file only means the defaults are used.
/// </summary>
internal sealed class UserSettings
{
    public int? Left { get; set; }
    public int? Top { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public bool Maximized { get; set; }

    /// <summary>Compare file contents (SHA-256) after copying. On by default because it is the only check that proves the copy is identical.</summary>
    public bool VerifyContent { get; set; } = true;

    /// <summary>Display language: "auto" (follow Windows), "zh-TW" or "en". Applied at the next start.</summary>
    public string Language { get; set; } = Loc.Auto;

    public bool OnlyMovable { get; set; }
    public int AppSortColumn { get; set; }
    public bool AppSortAscending { get; set; } = true;
    /// <summary>0 = detail list, 1 = large icons.</summary>
    public int AppView { get; set; }

    /// <summary>Look for a newer release when the program starts (at most once a day).</summary>
    public bool CheckUpdatesOnStart { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string FilePath { get; } = Path.Combine(Journal.DataDirectory, "settings.json");

    public static UserSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(FilePath), Json) ?? new UserSettings();
        }
        catch (Exception) { /* unreadable settings: start from defaults */ }
        return new UserSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Journal.DataDirectory);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception) { /* losing a preference must never get in the way of closing */ }
    }
}
