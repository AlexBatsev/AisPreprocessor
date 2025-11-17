using System.Data;

namespace AisPreprocessor;

public class ShipData
{
    public DateTime Timestamp { get; set; }
    public string? TypeOfMobile { get; set; }
    public string? MMSI { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? NavigationalStatus { get; set; }
    public double? ROT { get; set; }
    public double? SOG { get; set; }
    public double? COG { get; set; }
    public int? Heading { get; set; }
    public string? IMO { get; set; }
    public string? Callsign { get; set; }
    public string? Name { get; set; }
    public string? ShipType { get; set; }
    public string? CargoType { get; set; }
    public double? Width { get; set; }
    public double? Length { get; set; }
    public string? PositionFixingDevice { get; set; }
    public double? Draught { get; set; }
    public string? Destination { get; set; }
    public DateTime? ETA { get; set; }
    public string? DataSourceType { get; set; }
    public string? A { get; set; }
    public string? B { get; set; }
    public string? C { get; set; }
    public string? D { get; set; }
}
