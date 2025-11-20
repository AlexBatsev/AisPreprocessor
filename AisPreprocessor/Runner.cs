namespace AisPreprocessor;

public sealed class Runner : IDisposable
{
    private readonly IEnumerable<string> _inputFiles;
    private readonly int _maxWorkers;
    private readonly string _outputRoot;
    private readonly bool _dryRun;
    private readonly bool _silenceConflicts;
    private readonly CancellationTokenSource _cts = new();

    public Runner(IEnumerable<string> inputFiles, int maxWorkers, string outputRoot, bool dryRun, bool silenceConflicts)
    {
        _inputFiles = inputFiles ?? throw new ArgumentNullException(nameof(inputFiles));
        _maxWorkers = Math.Max(1, maxWorkers);
        _outputRoot = outputRoot ?? throw new ArgumentNullException(nameof(outputRoot));
        _dryRun = dryRun;
        _silenceConflicts = silenceConflicts;
    }

    public async Task<int> RunAsync()
    {
        Console.CancelKeyPress += (s, e) =>
        {
            e.Cancel = true;
            Console.WriteLine("Cancellation requested...");
            _cts.Cancel();
        };

            try
            {
                // Pre-scan existing final per-ship CSV filenames to collect unique dates (fast idempotency check)
                var existingDates = new HashSet<DateOnly>();
                if (Directory.Exists(_outputRoot))
                {
                    var files = Directory.GetFiles(_outputRoot, "*.csv", SearchOption.AllDirectories);
                    foreach (var f in files)
                    {
                        var name = Path.GetFileName(f);
                        if (name is null) continue;
                        // match pattern <mmsi>-YYYY-MM-DD.csv
                        var dash = name.LastIndexOf('-');
                        if (dash <= 0) continue;
                        var datePart = name.Substring(dash + 1);
                        if (datePart.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) datePart = datePart.Substring(0, datePart.Length - 4);
                        if (DateOnly.TryParseExact(datePart, "yyyy-MM-dd", out var d)) existingDates.Add(d);
                    }
                }

                var tasks = new List<Task>();
                using var sem = new SemaphoreSlim(_maxWorkers);
                foreach (var file in _inputFiles)
                {
                    if (_cts.Token.IsCancellationRequested) break;

                    // Extract date from filename and skip if it exists in existingDates
                    var fileName = Path.GetFileName(file) ?? string.Empty;
                    var idx = fileName.IndexOf("aisdk-", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0 && fileName.Length >= idx + "aisdk-".Length + 10)
                    {
                        var cand = fileName.Substring(idx + "aisdk-".Length, 10);
                        if (DateOnly.TryParseExact(cand, "yyyy-MM-dd", out var parsed) && existingDates.Contains(parsed))
                        {
                            Console.WriteLine($"Skipping input (outputs already exist for date): {file}");
                            continue;
                        }
                    }

                    await sem.WaitAsync(_cts.Token);
                    var worker = new Worker(file, _cts.Token, _outputRoot, _dryRun, _silenceConflicts);
                    var t = Task.Run(async () =>
                    {
                        try
                        {
                            await worker.ProcessAsync();
                        }
                        finally
                        {
                            sem.Release();
                        }
                    }, _cts.Token);
                    tasks.Add(t);
                }

                await Task.WhenAll(tasks);

                Console.WriteLine("All inputs processed successfully.");
                return 0;
            }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Processing cancelled by user.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error during processing: {ex.Message}");
            return 1;
        }
    }

    public void Dispose()
    {
        _cts?.Dispose();
    }

    // (old helpers removed — using fast date-level pre-scan instead)
}
