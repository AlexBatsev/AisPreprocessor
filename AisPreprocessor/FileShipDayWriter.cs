namespace AisPreprocessor;

public sealed class FileShipDayWriter : IShipDayWriter
{
    private readonly string _tmpPath;
    private readonly FileStream _stream;
    private readonly StreamWriter _writer;
    private readonly object _writeLock = new();
    private readonly HashSet<long> _seenTimes = new();

    public FileShipDayWriter(string tmpPath)
    {
        _tmpPath = tmpPath ?? throw new ArgumentNullException(nameof(tmpPath));
        var dir = Path.GetDirectoryName(_tmpPath) ?? throw new InvalidOperationException("Invalid path");
        Directory.CreateDirectory(dir);

        // Open file for append, allow readers, exclusive write
        _stream = new FileStream(_tmpPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(_stream) { NewLine = "\n" };
    }

    public Task WriteRowAsync(ShipDataOut row)
    {
        if (row is null) throw new ArgumentNullException(nameof(row));

        // If Time present, dedupe same-Time rows (keep first observed)
        if (row.Time.HasValue)
        {
            lock (_writeLock)
            {
                if (_seenTimes.Contains(row.Time.Value))
                    return Task.CompletedTask;
                _seenTimes.Add(row.Time.Value);
            }
        }

        // Serialize row to CSV line
        var parts = new string?[]
        {
            row.Time?.ToString(),
            row.Latitude?.ToString() ?? string.Empty,
            row.Longitude?.ToString() ?? string.Empty,
            row.NavigationalStatusIndex?.ToString() ?? string.Empty,
            row.ROT?.ToString() ?? string.Empty,
            row.SOG?.ToString() ?? string.Empty,
            row.COG?.ToString() ?? string.Empty,
            row.Heading?.ToString() ?? string.Empty,
            row.Draught?.ToString() ?? string.Empty,
            row.DestinationIndex?.ToString() ?? string.Empty,
            row.EtaSecondsUntil?.ToString() ?? string.Empty
        };

        var line = string.Join(',', parts);

        lock (_writeLock)
        {
            _writer.WriteLine(line);
            _writer.Flush();
            // ensure data is on disk
            _stream.Flush(true);
        }

        return Task.CompletedTask;
    }

    public Task FinalizeAsync()
    {
        lock (_writeLock)
        {
            _writer.Flush();
            _stream.Flush(true);
            _writer.Dispose();
            _stream.Dispose();
        }

        var final = _tmpPath.EndsWith(".tmp") ? _tmpPath.Substring(0, _tmpPath.Length - 4) : _tmpPath + ".final";

        // Do not overwrite existing final files; if exists, throw to force operator attention
        if (File.Exists(final))
            throw new InvalidOperationException($"Final target already exists: {final}");

        File.Move(_tmpPath, final);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        try { _writer?.Dispose(); } catch { }
        try { _stream?.Dispose(); } catch { }
    }
}