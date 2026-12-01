using System.Text.Json;

namespace ClaudeUsageWidgetProvider;

internal sealed class HistoryRecord
{
    public string Timestamp { get; set; } = "";
    public Dictionary<string, double> Limits { get; set; } = new();
}

internal sealed class UsageHistoryStore
{
    public static readonly UsageHistoryStore Instance = new();

    private readonly Dictionary<string, List<HistoryRecord>> _cache = new();

    private static readonly JsonSerializerOptions SerializerOptions =
        new() { WriteIndented = false };

    private UsageHistoryStore() { }

    public void Append(string? accountKey, UsageData usage)
    {
        if (string.IsNullOrEmpty(accountKey)) return;
        try
        {
            var records = GetOrLoad(accountKey);

            var ts = DateTimeOffset.UtcNow;
            var bucket = new DateTimeOffset(ts.Year, ts.Month, ts.Day, ts.Hour, ts.Minute / 10 * 10, 0, TimeSpan.Zero)
                .ToString("yyyy-MM-ddTHH:mm:ssZ");

            var limits = new Dictionary<string, double>();
            foreach (var l in usage.Limits)
                limits[l.Label] = l.Utilization;

            var record = new HistoryRecord
            {
                Timestamp = bucket,
                Limits = limits
            };

            var idx = records.FindIndex(r => r.Timestamp == bucket);
            if (idx >= 0)
                records[idx] = record;
            else
                records.Add(record);

            var json = JsonSerializer.Serialize(records, SerializerOptions);
            AtomicWrite(GetHistoryPath(accountKey), json);
        }
        catch
        {
            // Failure-silent — widget pokračuje bez persistence
        }
    }

    public IReadOnlyList<HistoryRecord> GetHistory(string accountKey)
    {
        return GetOrLoad(accountKey).AsReadOnly();
    }

    public IReadOnlyList<double> GetUtilizationHistory(string accountKey, string label)
    {
        return GetOrLoad(accountKey)
            .Where(r => r.Limits.ContainsKey(label))
            .Select(r => r.Limits[label])
            .ToList()
            .AsReadOnly();
    }

    public IReadOnlyList<(string Label, string Display)> GetKnownLabelsFromDisk()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var historyDir = GetHistoryDir();
            if (!Directory.Exists(historyDir)) return [];
            foreach (var file in Directory.GetFiles(historyDir, "*.json"))
            {
                var fileName = Path.GetFileNameWithoutExtension(file);
                if (fileName.StartsWith("toggl", StringComparison.OrdinalIgnoreCase) ||
                    fileName.StartsWith("jira", StringComparison.OrdinalIgnoreCase))
                    continue;
                var prefix = fileName.StartsWith("antigravity", StringComparison.OrdinalIgnoreCase)
                    ? "Antigravity"
                    : fileName.StartsWith("codex", StringComparison.OrdinalIgnoreCase)
                        ? "Codex" : "Claude";
                var records = TryReadFromDisk(file);
                if (records == null || records.Count == 0) continue;
                foreach (var label in records[^1].Limits.Keys)
                    result.TryAdd(label, $"{prefix} / {label}");
            }
        }
        catch { }
        return result.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Value).ToList();
    }

    private List<HistoryRecord> GetOrLoad(string accountKey)
    {
        if (_cache.TryGetValue(accountKey, out var cached))
            return cached;

        var path = GetHistoryPath(accountKey);
        var loaded = TryReadFromDisk(path) ?? new List<HistoryRecord>();
        _cache[accountKey] = loaded;
        return loaded;
    }

    private static List<HistoryRecord>? TryReadFromDisk(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<HistoryRecord>>(json);
        }
        catch
        {
            return null;
        }
    }

    private static void AtomicWrite(string targetPath, string json)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        var tmp = Path.Combine(dir, Path.GetFileNameWithoutExtension(targetPath) + ".tmp");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(tmp, json);
            File.Move(tmp, targetPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static string GetHistoryPath(string accountKey)
    {
        // Sanitizace: nahradí všechny znaky neplatné v Windows filename (`<>:"/\|?*`)
        // plus všechny non-printable. Codex JWT `sub` má tvar "google-oauth2|<id>" — pipe by jinak hodil IOException.
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new System.Text.StringBuilder(accountKey.Length);
        foreach (var c in accountKey)
            sb.Append(invalid.Contains(c) ? '_' : c);
        return Path.Combine(GetHistoryDir(), sb + ".json");
    }

    private static string GetHistoryDir() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "ClaudeUsageWidget", "history");

    private static string GetLegacyHistoryDir() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ClaudeUsageWidget", "history");

    public void MigrateFromAppData()
    {
        try
        {
            var oldDir = GetLegacyHistoryDir();
            if (!Directory.Exists(oldDir)) return;

            foreach (var oldPath in Directory.GetFiles(oldDir, "*.json"))
            {
                if (oldPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                var filename = Path.GetFileName(oldPath);
                var newPath = Path.Combine(GetHistoryDir(), filename);

                var oldRecords = TryReadFromDisk(oldPath) ?? new List<HistoryRecord>();
                var newRecords = TryReadFromDisk(newPath) ?? new List<HistoryRecord>();

                var merged = oldRecords
                    .Concat(newRecords)
                    .GroupBy(r => r.Timestamp)
                    .Select(g => g.Last())
                    .OrderBy(r => r.Timestamp)
                    .ToList();

                var json = JsonSerializer.Serialize(merged, SerializerOptions);
                AtomicWrite(newPath, json);

                var accountKey = Path.GetFileNameWithoutExtension(filename);
                _cache[accountKey] = merged;
            }
        }
        catch { }
    }

    // When the account key changes (e.g. token format changed from JWT to opaque),
    // copy data from the single orphaned history file to the new key's file.
    // The original file is intentionally kept — data is never deleted.
    public void MigrateOrphanedHistory(string targetKey, IReadOnlyList<string> allActiveKeys)
    {
        try
        {
            var targetPath = GetHistoryPath(targetKey);
            if (File.Exists(targetPath)) return;

            var dir = GetHistoryDir();
            if (!Directory.Exists(dir)) return;

            var activeFiles = allActiveKeys
                .Select(k => Path.GetFullPath(GetHistoryPath(k)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var prefix = targetKey.Split(':')[0] + "_";
            var orphans = Directory.GetFiles(dir, "*.json")
                .Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Where(f => !activeFiles.Contains(Path.GetFullPath(f)))
                .ToList();

            if (orphans.Count != 1) return;

            var orphanData = TryReadFromDisk(orphans[0]);
            if (orphanData == null || orphanData.Count == 0) return;

            var json = JsonSerializer.Serialize(orphanData, SerializerOptions);
            AtomicWrite(targetPath, json);
            _cache[targetKey] = orphanData;
        }
        catch { }
    }
}
