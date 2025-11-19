namespace AisPreprocessor;

public sealed class Runner : IDisposable
{
    private readonly IEnumerable<string> _inputFiles;
    private readonly int _maxWorkers;
    private readonly string _outputRoot;
    private readonly bool _dryRun;
    private readonly CancellationTokenSource _cts = new();

    public Runner(IEnumerable<string> inputFiles, int maxWorkers, string outputRoot, bool dryRun)
    {
        _inputFiles = inputFiles ?? throw new ArgumentNullException(nameof(inputFiles));
        _maxWorkers = Math.Max(1, maxWorkers);
        _outputRoot = outputRoot ?? throw new ArgumentNullException(nameof(outputRoot));
        _dryRun = dryRun;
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
                var tasks = new List<Task>();
                using var sem = new SemaphoreSlim(_maxWorkers);
                foreach (var file in _inputFiles)
                {
                    if (_cts.Token.IsCancellationRequested) break;

                    await sem.WaitAsync(_cts.Token);
                    var worker = new Worker(file, _cts.Token, _outputRoot, _dryRun);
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
}
