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

    public async Task ProcessAsync()
    {
        Console.WriteLine($"Worker processing: {_inputFile}");

        long rowCount = 0;
        var mmsiSet = new HashSet<string>();
        var navSamples = new HashSet<string?>();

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

                    // Obtain ShipStatic for this MMSI (cached by OutputManager)
                    if (!staticCache.TryGetValue(mmsi, out var staticData))
                    {
                        staticData = OutputManager.Instance.GetOrCreateStatic(_outputRoot, mmsi, _dryRun, _silenceConflicts);
                        staticCache[mmsi] = staticData;
                    }
                    // Update static fields; contradictions throw per requirements
                    staticData.UpdateFromShipData(record);

                    // Map record to output row
                    var outRow = new ShipDataOut
                    {
                        Time = new DateTimeOffset(record.Timestamp).ToUnixTimeSeconds(),
                        Latitude = record.Latitude,
                        Longitude = record.Longitude,
                        ROT = record.ROT,
                        SOG = record.SOG,
                        COG = record.COG,
                        Heading = record.Heading,
                        Draught = record.Draught,
                        EtaSecondsUntil = record.ETA.HasValue ? (long?)(record.ETA.Value - record.Timestamp).TotalSeconds : null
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
