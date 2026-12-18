using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppRelo.Core;

internal enum OperationStatus { InProgress, Completed, Failed, Cancelled, RolledBack, Interrupted }

internal enum LinkKind { Junction, SymbolicLink }

internal sealed class OperationRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    /// <summary>The program's name (from the installed-programs list) when the move was started from there; empty for older records.</summary>
    public string AppName { get; set; } = "";
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    /// <summary>
    /// The target as a volume path (<c>\\?\Volume{guid}\...</c>) that the link points at, so the link keeps working when the
    /// drive letter changes. Empty for records made before 0.4.0, whose links use the drive-letter path.
    /// </summary>
    public string TargetLinkPath { get; set; } = "";
    /// <summary>Where to look for the new folder on disk: the volume path when there is one, otherwise <see cref="Target"/>.</summary>
    [JsonIgnore] public string DiskTarget => TargetLinkPath.Length > 0 ? TargetLinkPath : Target;
    /// <summary>The new folder's current drive path (it follows a drive-letter change); falls back to <see cref="Target"/>.</summary>
    [JsonIgnore] public string CurrentTarget => TargetLinkPath.Length > 0 ? Native.ToDrivePath(TargetLinkPath) ?? Target : Target;
    public string Backup { get; set; } = "";
    public LinkKind Link { get; set; }
    public OperationStatus Status { get; set; }
    /// <summary>Last step reached: Copying, Verifying, Swapping or Done. Used to recover after a crash.</summary>
    public string Phase { get; set; } = "";
    public long TotalBytes { get; set; }
    public int FileCount { get; set; }
    public bool BackupDeleted { get; set; }
    public bool TargetDeleted { get; set; }
    /// <summary>Identity of the folder this operation created at <see cref="Target"/>. Automatic cleanup only deletes a folder that still matches it.</summary>
    public string? TargetId { get; set; }
    /// <summary>During a rollback: the folder being put back at the original path (the backup or a fresh copy).</summary>
    public string? RestoreFrom { get; set; }
    /// <summary>Identity of the temporary folder a rollback created at <see cref="RestoreFrom"/>.</summary>
    public string? RestoreFromId { get; set; }
    public string? LastError { get; set; }
    public string AppVersion { get; set; } = AppInfo.Version;
}

/// <summary>
/// Stores every operation in %ProgramData%\AppRelo\operations.json. ProgramData is used (not the user's AppData)
/// because AppRelo always runs elevated, and the elevated account may differ from the signed-in one.
/// </summary>
internal sealed class Journal
{
    private sealed class FileModel
    {
        public int SchemaVersion { get; set; } = 1;
        public bool LegacyImported { get; set; }
        public List<OperationRecord> Operations { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object gate = new();
    private FileModel model = new();

    /// <summary>%ProgramData%\AppRelo, or the folder named by APPRELO_DATA_DIR (lets a non-elevated test or screenshot run avoid the real, admin-only folder).</summary>
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable("APPRELO_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppRelo");

    private readonly string directory;

    public Journal() : this(DataDirectory) { }

    /// <summary>Uses another folder for the journal file; lets tests run without touching the real ProgramData journal.</summary>
    internal Journal(string directory)
    {
        this.directory = directory;
        FilePath = Path.Combine(directory, "operations.json");
    }

    public string FilePath { get; }

    public IReadOnlyList<OperationRecord> Operations
    {
        get { lock (gate) return model.Operations.OrderByDescending(o => o.CreatedAt).ToList(); }
    }

    /// <summary>Loads the journal, imports 0.1 records once, and marks operations left in progress by a crash as interrupted.</summary>
    public void Load(Action<string> log)
    {
        lock (gate)
        {
            if (File.Exists(FilePath))
            {
                try
                {
                    model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(FilePath), Json) ?? new FileModel();
                }
                catch (JsonException ex)
                {
                    // Keep the unreadable file aside instead of overwriting it with an empty journal.
                    string aside = FilePath + ".unreadable-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    File.Move(FilePath, aside);
                    log(Loc.F("紀錄檔無法讀取（{0}），已另存為「{1}」，改用新的紀錄檔。", ex.Message, aside));
                    model = new FileModel { LegacyImported = true };
                }
            }
            if (!model.LegacyImported)
            {
                int imported = ImportLegacy(log);
                model.LegacyImported = true;
                if (imported > 0) log(Loc.F("已匯入 0.1 版的 {0} 筆搬移紀錄。", imported));
            }
            foreach (var op in model.Operations.Where(o => o.Status == OperationStatus.InProgress))
            {
                op.Status = OperationStatus.Interrupted;
                op.LastError = Loc.F("上次執行在「{0}」階段中斷。", PhaseName(op.Phase));
                op.UpdatedAt = DateTimeOffset.Now;
            }
            SaveLocked();
        }
    }

    public void Add(OperationRecord record)
    {
        lock (gate) { model.Operations.Add(record); SaveLocked(); }
    }

    public void Update(OperationRecord record, Action<OperationRecord> change)
    {
        lock (gate)
        {
            change(record);
            record.UpdatedAt = DateTimeOffset.Now;
            SaveLocked();
        }
    }

    private void SaveLocked()
    {
        Directory.CreateDirectory(directory);
        string temp = FilePath + ".tmp";
        // Write-through and an explicit flush so that, after a power loss, the file is either the old or the new
        // journal and never a recently "saved" one that only existed in the cache.
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(model, Json));
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
        File.Move(temp, FilePath, overwrite: true);
    }

    private int ImportLegacy(Action<string> log)
    {
        string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppRelo", "operations.jsonl");
        if (!File.Exists(legacy)) return 0;
        int count = 0;
        foreach (string line in File.ReadLines(legacy))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                model.Operations.Add(new OperationRecord
                {
                    CreatedAt = root.GetProperty("at").GetDateTimeOffset(),
                    Source = root.GetProperty("source").GetString() ?? "",
                    Target = root.GetProperty("target").GetString() ?? "",
                    Backup = root.GetProperty("backup").GetString() ?? "",
                    Link = (root.GetProperty("link").GetString() ?? "").StartsWith("Junction", StringComparison.OrdinalIgnoreCase) ? LinkKind.Junction : LinkKind.SymbolicLink,
                    Status = OperationStatus.Completed,
                    Phase = "Done",
                    AppVersion = "0.1",
                });
                count++;
            }
            catch (Exception ex) { log(Loc.F("略過一筆無法讀取的 0.1 紀錄：{0}", ex.Message)); }
        }
        return count;
    }

    public static string PhaseName(string phase) => phase switch
    {
        "Copying" => Loc.T("複製"),
        "Verifying" => Loc.T("驗證"),
        "Swapping" => Loc.T("切換連結"),
        "Done" => Loc.T("完成"),
        "Relinking" => Loc.T("重建連結"),
        "RollbackCopying" => Loc.T("還原時複製回原位置"),
        "RollbackSwitching" => Loc.T("還原時切換回原目錄"),
        _ => Loc.T("未知"),
    };

    public static string StatusName(OperationStatus status) => status switch
    {
        OperationStatus.InProgress => Loc.T("進行中"),
        OperationStatus.Completed => Loc.T("已搬移"),
        OperationStatus.Failed => Loc.T("失敗"),
        OperationStatus.Cancelled => Loc.T("已取消"),
        OperationStatus.RolledBack => Loc.T("已還原"),
        OperationStatus.Interrupted => Loc.T("需要處理"),
        _ => status.ToString(),
    };
}
