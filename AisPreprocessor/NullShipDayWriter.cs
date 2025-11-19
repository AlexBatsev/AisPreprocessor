namespace AisPreprocessor;

public sealed class NullShipDayWriter : IShipDayWriter
{
    private long _rows;
    private readonly HashSet<long> _seenTimes = new();

    public NullShipDayWriter(string mmsi, DateOnly date)
    {
    }

    public Task WriteRowAsync(ShipDataOut row)
    {
        if (row?.Time.HasValue == true)
        {
            lock (_seenTimes)
            {
                if (_seenTimes.Contains(row.Time.Value)) return Task.CompletedTask;
                _seenTimes.Add(row.Time.Value);
            }
        }
        System.Threading.Interlocked.Increment(ref _rows);
        return Task.CompletedTask;
    }

    public Task FinalizeAsync()
    {
        Console.WriteLine($"NullShipDayWriter rows={System.Threading.Interlocked.Read(ref _rows)} (deduped unique times={_seenTimes.Count})");
        return Task.CompletedTask;
    }

    public void Dispose() { }
}
