namespace AisPreprocessor;

public sealed class NullShipDayWriter : IShipDayWriter
{
    private long _rows;

    public NullShipDayWriter(string mmsi, DateOnly date)
    {
    }

    public Task WriteRowAsync(ShipDataOut row)
    {
        System.Threading.Interlocked.Increment(ref _rows);
        return Task.CompletedTask;
    }

    public Task FinalizeAsync()
    {
        Console.WriteLine($"NullShipDayWriter rows={System.Threading.Interlocked.Read(ref _rows)}");
        return Task.CompletedTask;
    }

    public void Dispose() { }
}
