using System.IO.Compression;
using System.Threading;

namespace AisPreprocessor;

public sealed class Worker
{
    private readonly string _inputFile;
    private readonly CancellationToken _cancellationToken;
    private readonly string _outputRoot;
    private readonly bool _dryRun;
    private readonly bool _silenceConflicts;

    public Worker(string inputFile, CancellationToken cancellationToken, string outputRoot, bool dryRun, bool silenceConflicts)
    {
        _inputFile = inputFile ?? throw new ArgumentNullException(nameof(inputFile));
        _cancellationToken = cancellationToken;
        _outputRoot = outputRoot ?? throw new ArgumentNullException(nameof(outputRoot));
        _dryRun = dryRun;
        _silenceConflicts = silenceConflicts;
    }

    // track last seen relative seconds per MMSI for this worker to enforce monotonic order
    private readonly Dictionary<string, long> _lastSeenT = new();

    public async Task ProcessAsync()
    {
        Console.WriteLine($"Worker processing: {_inputFile}");

        long rowCount = 0;
        var mmsiSet = new HashSet<string>();
        var navSamples = new HashSet<string?>();
        // Determine the target date for this worker from the input filename if possible (aisdk-YYYY-MM-DD)
        DateOnly? workerDate = null;
        try
        {
            var fileName = Path.GetFileName(_inputFile) ?? string.Empty;
            var idx = fileName.IndexOf("aisdk-", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && fileName.Length >= idx + "aisdk-".Length + 10)
            {
                var cand = fileName.Substring(idx + "aisdk-".Length, 10);
                if (DateOnly.TryParseExact(cand, "yyyy-MM-dd", out var parsed)) workerDate = parsed;
            }
        }
        catch { }

        var tempDir = Path.Combine(Path.GetTempPath(), "AisPreprocessor", Path.GetFileNameWithoutExtension(_inputFile) + "_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        // Cache static instances per MMSI for duration of this worker run; do not dispose until end.
        var staticCache = new Dictionary<string, ShipStatic>();
        try
        {
            IEnumerable<string> csvFiles = Enumerable.Empty<string>();
            if (_inputFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                ZipFile.ExtractToDirectory(_inputFile, tempDir);
                csvFiles = Directory.GetFiles(tempDir, "*.csv", SearchOption.AllDirectories);
            }
            else if (_inputFile.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                csvFiles = new[] { _inputFile };
            }
            else
            {
                Console.WriteLine($"Skipping unsupported file type: {_inputFile}");
            }

            foreach (var csv in csvFiles)
            {
                await CsvParser.ProcessLargeCsvAsync(csv, async record =>
                {
                    if (_cancellationToken.IsCancellationRequested)
                        _cancellationToken.ThrowIfCancellationRequested();

                    Interlocked.Increment(ref rowCount);

                    var mmsi = record.MMSI?.Trim();
                    if (string.IsNullOrWhiteSpace(mmsi)) return;

                    // If workerDate is known, only process records that belong to that UTC date
                    if (workerDate.HasValue)
                    {
                        var recDate = DateOnly.FromDateTime(record.Timestamp.ToUniversalTime());
                        if (recDate != workerDate.Value) return;
                    }

                    // Obtain ShipStatic for this MMSI (cached by OutputManager)
                    if (!staticCache.TryGetValue(mmsi, out var staticData))
                    {
                        staticData = OutputManager.Instance.GetOrCreateStatic(_outputRoot, mmsi, _dryRun, _silenceConflicts);
                        staticCache[mmsi] = staticData;
                    }
                    // Compute Time as seconds since T0 (date-only, midnight UTC) per spec and enforce monotonic ordering
                    var baseT0 = Config.Instance.T0.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                    var tsUtc = record.Timestamp.Kind == DateTimeKind.Utc ? record.Timestamp : record.Timestamp.ToUniversalTime();
                    var relSeconds = (long)(tsUtc - baseT0).TotalSeconds;
                    if (!_lastSeenT.TryGetValue(mmsi, out var lastSeen))
                    {
                        _lastSeenT[mmsi] = relSeconds;
                    }
                    else
                    {
                        if (relSeconds < lastSeen)
                        {
                            // Skip out-of-order (older) record
                            return;
                        }
                        _lastSeenT[mmsi] = relSeconds;
                    }

                    // Update static fields; contradictions throw per requirements
                    staticData.UpdateFromShipData(record);
                    var outRow = new ShipDataOut
                    {
                        Time = relSeconds,
                        Latitude = record.Latitude,
                        Longitude = record.Longitude,
                        ROT = record.ROT,
                        SOG = record.SOG,
                        COG = record.COG,
                        Heading = record.Heading,
                        Draught = record.Draught,
                        EtaSecondsUntil = record.ETA.HasValue ? (long?)(record.ETA.Value.ToUniversalTime() - tsUtc).TotalSeconds : null
                    };

                    // Dynamic dictionaries: NavigationalStatus and Destination (treat 'Unknown' as null)
                    if (!string.IsNullOrWhiteSpace(record.NavigationalStatus))
                    {
                        var nav = record.NavigationalStatus!.Trim();
                        if (!(nav.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
                              nav.Equals("Undefined", StringComparison.OrdinalIgnoreCase) ||
                              nav.Equals("Undefinite", StringComparison.OrdinalIgnoreCase)))
                            outRow.NavigationalStatusIndex = Config.Instance.GetOrAddIndex("NavigationalStatus", nav);
                    }
                    if (!string.IsNullOrWhiteSpace(record.Destination))
                    {
                        var dest = record.Destination!.Trim();
                        if (!(dest.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
                              dest.Equals("Undefined", StringComparison.OrdinalIgnoreCase) ||
                              dest.Equals("Undefinite", StringComparison.OrdinalIgnoreCase)))
                            outRow.DestinationIndex = Config.Instance.GetOrAddIndex("Destination", dest);
                    }

                    // Determine date for writer (UTC date of timestamp)
                    var date = DateOnly.FromDateTime(record.Timestamp.ToUniversalTime());
                    var writer = OutputManager.Instance.GetOrCreateWriter(_outputRoot, mmsi, date, _dryRun);
                    await writer.WriteRowAsync(outRow);
                });
            }

            Console.WriteLine($"Worker completed: {_inputFile}");
            Console.WriteLine($"  Rows: {rowCount}, Unique MMSI: {mmsiSet.Count}");
            Console.WriteLine($"  Sample navigationalStatus values (up to 10):");
            foreach (var v in navSamples.Take(10))
                Console.WriteLine($"    - {v}");
        }
        finally
        {
            // Persist and dispose all static instances once
            foreach (var kv in staticCache)
            {
                try { kv.Value.SaveIfDirty(); kv.Value.Dispose(); } catch (Exception ex) { Console.WriteLine($"Warning disposing static for {kv.Key}: {ex.Message}"); }
            }
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
