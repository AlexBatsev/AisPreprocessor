namespace AisPreprocessor;

public class ShipDataOut
{
    public long? Time { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public int? NavigationalStatusIndex { get; set; }
    public double? ROT { get; set; }
    public double? SOG { get; set; }
    public double? COG { get; set; }
    public int? Heading { get; set; }
    public double? Draught { get; set; }
    public int? DestinationIndex { get; set; }
    public long? EtaSecondsUntil { get; set; }
}
