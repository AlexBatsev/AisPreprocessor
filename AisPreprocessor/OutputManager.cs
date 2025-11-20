using System.Collections.Concurrent;

namespace AisPreprocessor;

public sealed class OutputManager
{
    private static readonly Lazy<OutputManager> _lazy = new(() => new OutputManager());
    public static OutputManager Instance => _lazy.Value;

    private readonly ConcurrentDictionary<string, IShipDayWriter> _writerRegistry = new();
    private readonly ConcurrentDictionary<string, ShipStatic> _staticCache = new();
    private readonly object _lock = new();

    private OutputManager()
    {
    }

    // Ensures output folder exists for given MMSI and returns the folder path
    public string EnsureFolder(string outputRoot, string mmsi)
    {
        if (string.IsNullOrWhiteSpace(outputRoot)) throw new ArgumentNullException(nameof(outputRoot));
        if (string.IsNullOrWhiteSpace(mmsi)) throw new ArgumentNullException(nameof(mmsi));
        var clean = mmsi.Trim();
        var folder = Path.Combine(outputRoot, clean);
        Directory.CreateDirectory(folder);
        return folder;
    }

    // Create or return canonical IShipDayWriter for (mmsi,dateKey)
    public IShipDayWriter GetOrCreateWriter(string outputRoot, string mmsi, DateOnly date, bool dryRun = false)
    {
        var cleanMmsi = (mmsi ?? string.Empty).Trim().ToUpperInvariant();
        var key = MakeWriterKey(cleanMmsi, date);
        if (_writerRegistry.TryGetValue(key, out var existing)) return existing;

        lock (_lock)
        {
            if (_writerRegistry.TryGetValue(key, out existing)) return existing;

            IShipDayWriter writer;
            if (dryRun)
            {
                writer = new NullShipDayWriter(cleanMmsi, date);
            }
            else
            {
                var folder = EnsureFolder(outputRoot, cleanMmsi);
                // New naming: per-ship-per-day file is <yyyy-MM-dd>.csv within ship folder (MMSI folder provides ship identity)
                var final = Path.Combine(folder, $"{date:yyyy-MM-dd}.csv");
                if (File.Exists(final))
                    throw new InvalidOperationException($"Final target already exists: {final}");
                var filename = Path.Combine(folder, $"{date:yyyy-MM-dd}.csv.tmp");
                writer = new FileShipDayWriter(filename);
            }

            _writerRegistry[key] = writer;
            return writer;
        }
    }

    public ShipStatic GetOrCreateStatic(string outputRoot, string mmsi, bool dryRun = false, bool silenceConflicts = false)
    {
        var cleanMmsi = (mmsi ?? string.Empty).Trim();
        if (_staticCache.TryGetValue(cleanMmsi, out var existing)) return existing;
        lock (_lock)
        {
            if (_staticCache.TryGetValue(cleanMmsi, out existing)) return existing;
            var folder = EnsureFolder(outputRoot, cleanMmsi);
            var s = new ShipStatic(cleanMmsi, folder, dryRun, silenceConflicts);
            _staticCache[cleanMmsi] = s;
            return s;
        }
    }

    public async Task FinalizeAllAsync()
    {
        var writers = _writerRegistry.Values.ToList();
        foreach (var w in writers)
        {
            try
            {
                await w.FinalizeAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error finalizing writer: {ex.Message}");
            }
        }

        // clear registry after finalize
        _writerRegistry.Clear();
    }

    public void CheckForOrphanTmpFiles(string outputRoot)
    {
        if (string.IsNullOrWhiteSpace(outputRoot)) return;
        if (!Directory.Exists(outputRoot)) return;

        var orphans = Directory.GetFiles(outputRoot, "*.tmp", SearchOption.AllDirectories);
        if (orphans.Length > 0)
        {
            var msg = $"Found {orphans.Length} orphan .tmp files under {outputRoot}. Aborting startup.";
            throw new InvalidOperationException(msg);
        }
    }

    private static string MakeWriterKey(string mmsi, DateOnly date) => $"{mmsi}_{date:yyyy-MM-dd}";
}
