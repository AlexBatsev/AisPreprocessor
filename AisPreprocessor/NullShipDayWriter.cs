namespace AisPreprocessor;

public class NullShipDayWriter : IAsyncDisposable
{
    private long _rows;

    public void Write(ShipDataOut row)
    {
        System.Threading.Interlocked.Increment(ref _rows);
    }

    public long Rows => System.Threading.Interlocked.Read(ref _rows);

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
