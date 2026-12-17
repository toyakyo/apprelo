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
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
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

    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AppRelo");

    public string FilePath { get; } = Path.Combine(DataDirectory, "operations.json");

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
                    log($"紀錄檔無法讀取（{ex.Message}），已另存為「{aside}」，改用新的紀錄檔。");
                    model = new FileModel { LegacyImported = true };
                }
            }
            if (!model.LegacyImported)
            {
                int imported = ImportLegacy(log);
                model.LegacyImported = true;
                if (imported > 0) log($"已匯入 0.1 版的 {imported} 筆搬移紀錄。");
            }
            foreach (var op in model.Operations.Where(o => o.Status == OperationStatus.InProgress))
            {
                op.Status = OperationStatus.Interrupted;
                op.LastError = $"上次執行在「{PhaseName(op.Phase)}」階段中斷。";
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
        Directory.CreateDirectory(DataDirectory);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(model, Json));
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
            catch (Exception ex) { log($"略過一筆無法讀取的 0.1 紀錄：{ex.Message}"); }
        }
        return count;
    }

    public static string PhaseName(string phase) => phase switch
    {
        "Copying" => "複製",
        "Verifying" => "驗證",
        "Swapping" => "切換連結",
        "Done" => "完成",
        "RollbackCopying" => "還原時複製回原位置",
        "RollbackSwitching" => "還原時切換回原目錄",
        _ => "未知",
    };

    public static string StatusName(OperationStatus status) => status switch
    {
        OperationStatus.InProgress => "進行中",
        OperationStatus.Completed => "已搬移",
        OperationStatus.Failed => "失敗",
        OperationStatus.Cancelled => "已取消",
        OperationStatus.RolledBack => "已還原",
        OperationStatus.Interrupted => "需要處理",
        _ => status.ToString(),
    };
}
