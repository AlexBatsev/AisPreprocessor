namespace AisPreprocessor;

public interface IShipDayWriter : IDisposable
{
    Task WriteRowAsync(ShipDataOut row);
    Task FinalizeAsync();
}