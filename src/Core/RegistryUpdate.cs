using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AppRelo.Core;

public enum RegistryCategory { Uninstall, AppPath, Startup, Association, Service, Other }

/// <summary>One registry value that mentions the old folder, with the text it would get. Also the record kept for restoring it.</summary>
internal sealed class RegistryChange
{
    /// <summary>"HKLM" or "HKCU".</summary>
    public string Hive { get; set; } = "";
    /// <summary>The key below the hive, e.g. <c>SOFTWARE\Vendor\App</c>.</summary>
    public string SubKey { get; set; } = "";
    /// <summary>The value name; empty for the key's (Default) value.</summary>
    public string ValueName { get; set; } = "";
    /// <summary>String, ExpandString or MultiString: other value types are never changed.</summary>
    public string Kind { get; set; } = "String";
    public List<string> Old { get; set; } = [];
    public List<string> New { get; set; } = [];
    public RegistryCategory Category { get; set; }
    public bool Applied { get; set; }
    public bool Restored { get; set; }

    [JsonIgnore] public string FullKey => Hive + "\\" + SubKey;
    [JsonIgnore] public string OldText => string.Join("  |  ", Old);
    [JsonIgnore] public string NewText => string.Join("  |  ", New);
}

/// <summary>A registry area to search.</summary>
internal sealed record RegistryRoot(string Hive, string SubKey);

internal sealed record RegistryScanResult(List<RegistryChange> Changes, int KeysScanned, int Unreadable, int BinaryValues);

internal sealed class RegistryChangeSet
{
    public Guid OperationId { get; set; }
    public string OldPath { get; set; } = "";
    public string NewPath { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
    public List<RegistryChange> Changes { get; set; } = [];
    [JsonIgnore] public int ActiveCount => Changes.Count(c => c.Applied && !c.Restored);
}

internal sealed record RegistryApplyResult(int Applied, List<string> Skipped, string BackupFile);
internal sealed record RegistryRestoreResult(int Restored, List<string> Skipped);

/// <summary>
/// Finds the folder in a string the way a person would: the whole old path (also as an environment-variable, short 8.3 or
/// forward-slash spelling), starting at the beginning of a path and ending at its end or at a separator. So
/// <c>C:\Program Files\App</c> matches <c>"C:\Program Files\App\run.exe" /x</c> but never <c>C:\Program Files\App2</c>.
/// Nothing else in the string is touched.
/// </summary>
internal sealed class PathMatcher
{
    private readonly record struct Needle(string Text, string Replacement);
    private readonly List<Needle> needles = [];

    public PathMatcher(string oldPath, string newPath)
    {
        oldPath = oldPath.TrimEnd('\\', '/');
        newPath = newPath.TrimEnd('\\', '/');
        Add(oldPath, newPath);
        Add(oldPath.Replace('\\', '/'), newPath.Replace('\\', '/'));

        foreach (string name in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "ProgramData", "LOCALAPPDATA", "APPDATA" })
        {
            string? value = Environment.GetEnvironmentVariable(name)?.TrimEnd('\\');
            if (string.IsNullOrEmpty(value)) continue;
            if (oldPath.StartsWith(value + "\\", StringComparison.OrdinalIgnoreCase))
                Add("%" + name + "%" + oldPath[value.Length..], newPath);
        }

        string? shortPath = Native.GetShortPath(oldPath);
        if (shortPath is not null && !shortPath.Equals(oldPath, StringComparison.OrdinalIgnoreCase)) Add(shortPath, newPath);
    }

    private void Add(string text, string replacement)
    {
        if (text.Length > 0 && !needles.Any(n => string.Equals(n.Text, text, StringComparison.OrdinalIgnoreCase)))
            needles.Add(new Needle(text, replacement));
    }

    public bool Mentions(string s) => needles.Any(n => s.Contains(n.Text, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns <paramref name="s"/> with every valid occurrence replaced, or null when there is none.</summary>
    public string? Replace(string s)
    {
        var sb = new StringBuilder();
        int pos = 0;
        bool any = false;
        while (pos < s.Length)
        {
            Needle? best = null;
            int bestIndex = int.MaxValue;
            foreach (var needle in needles)
            {
                int from = pos;
                while (from <= s.Length - needle.Text.Length)
                {
                    int i = s.IndexOf(needle.Text, from, StringComparison.OrdinalIgnoreCase);
                    if (i < 0) break;
                    if (BoundaryBefore(s, i) && BoundaryAfter(s, i + needle.Text.Length))
                    {
                        if (i < bestIndex || (i == bestIndex && needle.Text.Length > best!.Value.Text.Length)) { best = needle; bestIndex = i; }
                        break;
                    }
                    from = i + 1;
                }
            }
            if (best is null) break;
            sb.Append(s, pos, bestIndex - pos).Append(best.Value.Replacement);
            pos = bestIndex + best.Value.Text.Length;
            any = true;
        }
        if (!any) return null;
        sb.Append(s, pos, s.Length - pos);
        return sb.ToString();
    }

    private static bool BoundaryBefore(string s, int index)
    {
        if (index == 0) return true;
        char c = s[index - 1];
        if (c is '"' or '\'' or ' ' or '=' or ',' or ';' or '(' or '|' or '@' or '[' or '{' or '<' or '>' or '\t') return true;
        // \\?\C:\...  and  \??\C:\...  (device-path prefixes, for example in a service's ImagePath)
        string before = s[..index];
        return before.EndsWith(@"\\?\", StringComparison.Ordinal) || before.EndsWith(@"\??\", StringComparison.Ordinal);
    }

    private static bool BoundaryAfter(string s, int end)
        => end >= s.Length || s[end] is '\\' or '/' or '"' or '\'' or ',' or ';' or ')' or '|' or '>' or ']' or '}';
}

internal static class RegistryScanner
{
    /// <summary>Where programs keep paths: the machine and user software hives and the service list.</summary>
    public static readonly IReadOnlyList<RegistryRoot> DefaultRoots =
    [
        new("HKLM", "SOFTWARE"),
        new("HKLM", @"SYSTEM\CurrentControlSet\Services"),
        new("HKCU", "Software"),
    ];

    private const int MaxDepth = 48;

    public static RegistryScanResult Scan(string oldPath, string newPath, IEnumerable<RegistryRoot> roots, IProgress<int>? progress, CancellationToken token)
    {
        var matcher = new PathMatcher(oldPath, newPath);
        var changes = new List<RegistryChange>();
        int keys = 0, unreadable = 0, binary = 0;
        byte[] utf16Needle = Encoding.Unicode.GetBytes(oldPath.TrimEnd('\\'));

        foreach (var root in roots)
        {
            using var hive = RegistryKey.OpenBaseKey(HiveOf(root.Hive), RegistryView.Registry64);
            using var start = Open(hive, root.SubKey);
            if (start is null) { unreadable++; continue; }
            Walk(start, root.Hive, root.SubKey, 0);
        }
        return new RegistryScanResult(changes, keys, unreadable, binary);

        void Walk(RegistryKey key, string hiveName, string subKey, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (IsExcluded(subKey)) return;
            if (++keys % 250 == 0) progress?.Report(keys);

            string[] names;
            try { names = key.GetValueNames(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { unreadable++; names = []; }

            foreach (string name in names)
            {
                try
                {
                    var kind = key.GetValueKind(name);
                    switch (kind)
                    {
                        case RegistryValueKind.String or RegistryValueKind.ExpandString:
                            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string text && matcher.Replace(text) is { } replaced && replaced != text)
                                changes.Add(Make(hiveName, subKey, name, kind, [text], [replaced]));
                            break;
                        case RegistryValueKind.MultiString:
                            if (key.GetValue(name) is string[] lines)
                            {
                                var updated = lines.Select(l => matcher.Replace(l) ?? l).ToList();
                                if (!updated.SequenceEqual(lines)) changes.Add(Make(hiveName, subKey, name, kind, lines.ToList(), updated));
                            }
                            break;
                        case RegistryValueKind.Binary:
                            if (key.GetValue(name) is byte[] bytes && bytes.Length is > 0 and < 65536 && Contains(bytes, utf16Needle)) binary++;
                            break;
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidCastException or ArgumentException) { unreadable++; }
            }

            if (depth >= MaxDepth) return;
            string[] children;
            try { children = key.GetSubKeyNames(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { unreadable++; return; }
            foreach (string child in children)
            {
                RegistryKey? sub;
                try { sub = key.OpenSubKey(child, false); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { unreadable++; continue; }
                if (sub is null) { unreadable++; continue; }
                using (sub) Walk(sub, hiveName, subKey + "\\" + child, depth + 1);
            }
        }
    }

    private static RegistryChange Make(string hive, string subKey, string name, RegistryValueKind kind, List<string> old, List<string> updated) => new()
    {
        Hive = hive, SubKey = subKey, ValueName = name, Kind = kind.ToString(), Old = old, New = updated, Category = CategoryOf(hive, subKey),
    };

    internal static RegistryCategory CategoryOf(string hive, string subKey)
    {
        string k = "\\" + subKey.ToLowerInvariant() + "\\";
        if (hive == "HKLM" && subKey.StartsWith(@"SYSTEM\CurrentControlSet\Services", StringComparison.OrdinalIgnoreCase)) return RegistryCategory.Service;
        if (k.Contains(@"\currentversion\uninstall\")) return RegistryCategory.Uninstall;
        if (k.Contains(@"\app paths\")) return RegistryCategory.AppPath;
        if (k.Contains(@"\currentversion\run\") || k.Contains(@"\currentversion\runonce\") || k.Contains(@"\currentversion\runservices\")) return RegistryCategory.Startup;
        if (k.Contains(@"\classes\")) return RegistryCategory.Association;
        return RegistryCategory.Other;
    }

    /// <summary>Windows Installer's own bookkeeping and side-by-side data are never touched: editing them breaks repair and uninstall.</summary>
    internal static bool IsExcluded(string subKey)
    {
        string k = "\\" + subKey.ToLowerInvariant() + "\\";
        return k.Contains(@"\currentversion\installer\") || k.Contains(@"\classes\installer\") || k.Contains(@"\currentversion\sidebyside\");
    }

    internal static RegistryKey? Open(RegistryKey hive, string subKey, bool writable = false)
    {
        try { return hive.OpenSubKey(subKey, writable); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return null; }
    }

    internal static RegistryHive HiveOf(string hive) => hive switch
    {
        "HKLM" => RegistryHive.LocalMachine,
        "HKCU" => RegistryHive.CurrentUser,
        _ => throw new ArgumentException("Unsupported hive: " + hive),
    };

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        // The registry stores UTF-16 text; compare case-insensitively by decoding only when the raw bytes might match.
        string text = Encoding.Unicode.GetString(haystack, 0, haystack.Length & ~1);
        return text.Contains(Encoding.Unicode.GetString(needle), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Writes the reviewed changes, keeps what is needed to undo them, and undoes them. Everything is recorded before the first
/// value is touched: a JSON file for AppRelo's own restore and a <c>.reg</c> file the user can import by hand.
/// A value that no longer holds the text it had when it was scanned is skipped, and a failure part-way restores what was already written.
/// </summary>
internal sealed class RegistryUpdateService(string? directory = null)
{
    private readonly string directory = directory ?? Path.Combine(Journal.DataDirectory, "registry");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public string ChangesPath(Guid operationId) => Path.Combine(directory, operationId + ".json");
    public string BackupPath(Guid operationId) => Path.Combine(directory, operationId + "-before.reg");

    public RegistryChangeSet? Load(Guid operationId)
    {
        string path = ChangesPath(operationId);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<RegistryChangeSet>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    /// <summary>How many values currently hold the new path because of this move.</summary>
    public int ActiveCount(Guid operationId) => Load(operationId)?.ActiveCount ?? 0;

    public RegistryApplyResult Apply(Guid operationId, string oldPath, string newPath, IReadOnlyList<RegistryChange> selected)
    {
        if (selected.Count == 0) return new RegistryApplyResult(0, [], "");
        Directory.CreateDirectory(directory);

        var set = Load(operationId) ?? new RegistryChangeSet { OperationId = operationId };
        set.OldPath = oldPath; set.NewPath = newPath; set.At = DateTimeOffset.Now;
        var work = selected.Select(c => new RegistryChange
        {
            Hive = c.Hive, SubKey = c.SubKey, ValueName = c.ValueName, Kind = c.Kind, Category = c.Category,
            Old = [.. c.Old], New = [.. c.New],
        }).ToList();
        set.Changes.AddRange(work);

        // Record first: the undo information exists before anything is changed.
        string backup = BackupPath(operationId);
        WriteRegFile(backup, work);
        Save(set);

        var skipped = new List<string>();
        int applied = 0;
        try
        {
            foreach (var change in work)
            {
                var current = Read(change, out _);
                if (current is null || !current.SequenceEqual(change.Old, StringComparer.Ordinal))
                {
                    skipped.Add(Loc.F("{0}（值已被改動或不存在）", Describe(change)));
                    change.Restored = true; // never applied, nothing to undo
                    continue;
                }
                Write(change, change.New);
                change.Applied = true;
                applied++;
                Save(set);
            }
        }
        catch (Exception ex)
        {
            int undone = Undo(set, work.Where(c => c.Applied && !c.Restored).ToList(), []);
            Save(set);
            throw new InvalidOperationException(Loc.F("寫入登錄檔時失敗：{0}。已寫入的 {1} 個值已還原成原本的內容。", ex.Message, undone), ex);
        }
        Save(set);
        return new RegistryApplyResult(applied, skipped, backup);
    }

    public RegistryRestoreResult Restore(Guid operationId)
    {
        var set = Load(operationId) ?? throw new InvalidOperationException(Loc.T("找不到這筆搬移的登錄檔變更紀錄。"));
        var skipped = new List<string>();
        int restored = Undo(set, set.Changes.Where(c => c.Applied && !c.Restored).ToList(), skipped);
        Save(set);
        return new RegistryRestoreResult(restored, skipped);
    }

    private int Undo(RegistryChangeSet set, List<RegistryChange> changes, List<string> skipped)
    {
        int done = 0;
        foreach (var change in changes)
        {
            try
            {
                var current = Read(change, out _);
                if (current is null || !current.SequenceEqual(change.New, StringComparer.Ordinal))
                {
                    skipped.Add(Loc.F("{0}（值之後又被改動，沒有動它）", Describe(change)));
                    continue;
                }
                Write(change, change.Old);
                change.Restored = true;
                done++;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                skipped.Add(Loc.F("{0}（{1}）", Describe(change), ex.Message));
            }
        }
        return done;
    }

    private static string Describe(RegistryChange c) => c.FullKey + (c.ValueName.Length > 0 ? " → " + c.ValueName : " → (Default)");

    /// <summary>Reads a value as text lines, or null when the key or value is missing or of another type.</summary>
    private static List<string>? Read(RegistryChange c, out RegistryValueKind kind)
    {
        kind = RegistryValueKind.Unknown;
        using var hive = RegistryKey.OpenBaseKey(RegistryScanner.HiveOf(c.Hive), RegistryView.Registry64);
        using var key = RegistryScanner.Open(hive, c.SubKey);
        if (key is null || !key.GetValueNames().Contains(c.ValueName, StringComparer.OrdinalIgnoreCase)) return null;
        kind = key.GetValueKind(c.ValueName);
        if (kind.ToString() != c.Kind) return null;
        return kind == RegistryValueKind.MultiString
            ? (key.GetValue(c.ValueName) as string[])?.ToList()
            : key.GetValue(c.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s ? [s] : null;
    }

    private static void Write(RegistryChange c, List<string> data)
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryScanner.HiveOf(c.Hive), RegistryView.Registry64);
        using var key = RegistryScanner.Open(hive, c.SubKey, writable: true)
            ?? throw new UnauthorizedAccessException(Loc.F("無法開啟 {0} 來寫入。", c.FullKey));
        var kind = Enum.Parse<RegistryValueKind>(c.Kind);
        key.SetValue(c.ValueName, kind == RegistryValueKind.MultiString ? data.ToArray() : data[0], kind);
    }

    private void Save(RegistryChangeSet set)
    {
        string path = ChangesPath(set.OperationId);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(set, Json));
        File.Move(temp, path, overwrite: true);
    }

    // ------------------------------------------------------------ .reg backup

    /// <summary>Writes a file that puts every value back to its old text when imported (double-click it in Explorer).</summary>
    internal static void WriteRegFile(string path, IEnumerable<RegistryChange> changes)
    {
        var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n");
        foreach (var group in changes.GroupBy(c => c.FullKey, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            string hive = first.Hive == "HKLM" ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER";
            sb.Append("\r\n[").Append(hive).Append('\\').Append(first.SubKey).Append("]\r\n");
            foreach (var c in group) sb.Append(RegLine(c)).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), Encoding.Unicode);
    }

    internal static string RegLine(RegistryChange c)
    {
        string name = c.ValueName.Length == 0 ? "@" : "\"" + Escape(c.ValueName) + "\"";
        switch (c.Kind)
        {
            case "String": return name + "=\"" + Escape(c.Old[0]) + "\"";
            case "ExpandString": return name + "=hex(2):" + Hex(Encoding.Unicode.GetBytes(c.Old[0] + "\0"));
            default:
                var bytes = new List<byte>();
                foreach (string s in c.Old) bytes.AddRange(Encoding.Unicode.GetBytes(s + "\0"));
                bytes.AddRange([0, 0]);
                return name + "=hex(7):" + Hex(bytes.ToArray());
        }
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static string Hex(byte[] bytes) => string.Join(",", bytes.Select(b => b.ToString("x2")));
}
