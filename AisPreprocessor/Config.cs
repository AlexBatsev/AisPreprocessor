using System.Collections.Concurrent;
using System.Text.Json;

namespace AisPreprocessor;

public sealed class Config
{
    private static readonly Lazy<Config> _lazy = new(() => new Config());
    public static Config Instance => _lazy.Value;

    private readonly object _saveLock = new();

    private Config()
    {
        DynamicDictionaries = new ConcurrentDictionary<string, ConcurrentDictionary<string, int>>();
    }

    public DateOnly T0 { get; set; }

    public ConcurrentDictionary<string, ConcurrentDictionary<string, int>> DynamicDictionaries { get; }

    // (removed) NextIndex: compute max index on demand under lock

    // Per-field locks to avoid gaps under concurrent GetOrAddIndex
    private readonly ConcurrentDictionary<string, object> _fieldLocks = new();

    public int GetOrAddIndex(string fieldName, string value)
    {
        if (fieldName is null) throw new ArgumentNullException(nameof(fieldName));
        if (value is null) throw new ArgumentNullException(nameof(value));

        var inner = DynamicDictionaries.GetOrAdd(fieldName, _ => new ConcurrentDictionary<string, int>());

        // Fast path: if already present, return it without locking
        if (inner.TryGetValue(value, out var existing))
            return existing;

        // Use a per-field lock to ensure we increment NextIndex exactly once per stored value
        var locker = _fieldLocks.GetOrAdd(fieldName, _ => new object());
        lock (locker)
        {
            if (inner.TryGetValue(value, out existing))
                return existing;

            // compute next = max(existing indices)+1
            var next = 0;
            if (!inner.IsEmpty)
            {
                next = inner.Values.Max() + 1;
            }
            inner[value] = next;
            return next;
        }
    }

    public bool TryGetIndex(string fieldName, string value, out int index)
    {
        index = -1;
        if (fieldName is null || value is null) return false;
        if (DynamicDictionaries.TryGetValue(fieldName, out var inner))
        {
            return inner.TryGetValue(value, out index);
        }
        return false;
    }

    public object BuildSerializableModel()
    {
        // Build a snapshot model where each dynamic dictionary is serialized as an array index->value
        var dyn = DynamicDictionaries.ToDictionary(
            kv => kv.Key,
            kv =>
            {
                var map = kv.Value;
                if (map.IsEmpty) return Array.Empty<string>();
                var arr = new string[map.Count];
                for (int i = 0; i < arr.Length; i++) arr[i] = string.Empty;
                foreach (var pair in map)
                {
                    var idx = pair.Value;
                    if (idx < 0 || idx >= arr.Length)
                        throw new InvalidOperationException($"Invalid index {idx} for field '{kv.Key}'.");
                    if (!string.IsNullOrEmpty(arr[idx]))
                        throw new InvalidOperationException($"Duplicate index {idx} for field '{kv.Key}'.");
                    arr[idx] = pair.Key;
                }
                return arr;
            }
        );

        var model = new Dictionary<string, object?>
        {
            ["version"] = 1,
            ["t0"] = T0.ToString("yyyy-MM-dd"),
            ["lastUpdated"] = DateTime.UtcNow.ToString("o"),
            ["dynamicDictionaries"] = dyn,
            ["software"] = new Dictionary<string, string>
            {
                ["name"] = "ais-preprocessor",
                ["version"] = "0.1.0"
            }
        };

        return model;
    }

    public async Task SaveAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));

        var dir = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Invalid path");
        Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";

        lock (_saveLock)
        {
            var model = BuildSerializableModel();
            var opts = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            };

            var json = JsonSerializer.Serialize(model, opts);
            File.WriteAllText(tmp, json);
            // Replace final file atomically by moving tmp -> path. If target exists, overwrite is not allowed per spec; use File.Replace if available, otherwise move with overwrite.
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        await Task.CompletedTask;
    }

    // Load config from disk; if config file doesn't contain t0 and a fallbackT0 is provided,
    // fallbackT0 will be used. If neither is available, an exception is thrown to force callers
    // (Program) to compute/set T0 before processing.
    public async Task LoadAsync(string path, DateOnly? fallbackT0 = null)
    {
        DynamicDictionaries.Clear();

        if (!File.Exists(path))
        {
            if (fallbackT0.HasValue)
            {
                T0 = fallbackT0.Value;
                return;
            }
            throw new InvalidOperationException("config.json not found and no fallback T0 provided; Program must compute T0 before calling LoadAsync.");
        }

        using var fs = File.OpenRead(path);
        using var doc = await JsonDocument.ParseAsync(fs);

        var root = doc.RootElement;

        // Determine T0: prefer file value, otherwise use provided fallback, otherwise fail

        if (root.TryGetProperty("dynamicDictionaries", out var dynElem) && dynElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var fieldProp in dynElem.EnumerateObject())
            {
                var field = fieldProp.Name;
                var arr = fieldProp.Value;
                if (arr.ValueKind != JsonValueKind.Array) continue;

                var inner = new ConcurrentDictionary<string, int>();
                int maxIndex = -1;
                int idx = 0;
                foreach (var v in arr.EnumerateArray())
                {
                    var s = v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
                    inner[s] = idx;
                    maxIndex = idx;
                    idx++;
                }

                DynamicDictionaries[field] = inner;
            }
        }

        if (root.TryGetProperty("t0", out var t0Elem) && t0Elem.ValueKind == JsonValueKind.String
            && DateOnly.TryParseExact(t0Elem.GetString(), "yyyy-MM-dd", out var parsed))
        {
            T0 = parsed;
        }
        else if (fallbackT0.HasValue)
        {
            T0 = fallbackT0.Value;
        }
        else
        {
            throw new InvalidOperationException("config.json missing valid t0 and no fallback provided; Program must compute T0 before calling LoadAsync.");
        }
    }
}
