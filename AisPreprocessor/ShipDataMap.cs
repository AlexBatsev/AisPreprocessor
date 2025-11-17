using CsvHelper.Configuration;

namespace AisPreprocessor;
public sealed class ShipDataMap : ClassMap<ShipData>
{
    public ShipDataMap()
    {
        Map(m => m.Timestamp).Name("# Timestamp")
            .TypeConverterOption.Format("dd/MM/yyyy HH:mm:ss")
            .TypeConverterOption.NullValues(string.Empty); ;
        Map(m => m.TypeOfMobile).Name("Type of mobile");
        Map(m => m.MMSI).Name("MMSI");
        Map(m => m.Latitude).Name("Latitude");
        Map(m => m.Longitude).Name("Longitude");
        Map(m => m.NavigationalStatus).Name("Navigational status");
        Map(m => m.ROT).Name("ROT");
        Map(m => m.SOG).Name("SOG");
        Map(m => m.COG).Name("COG");
        Map(m => m.Heading).Name("Heading");
        Map(m => m.IMO).Name("IMO");
        Map(m => m.Callsign).Name("Callsign");
        Map(m => m.Name).Name("Name");
        Map(m => m.ShipType).Name("Ship type");
        Map(m => m.CargoType).Name("Cargo type");
        Map(m => m.Width).Name("Width");
        Map(m => m.Length).Name("Length");
        Map(m => m.PositionFixingDevice).Name("Type of position fixing device");
        Map(m => m.Draught).Name("Draught");
        Map(m => m.Destination).Name("Destination");
        Map(m => m.ETA).Name("ETA")
            .TypeConverterOption.Format("dd/MM/yyyy HH:mm:ss")
            .TypeConverterOption.NullValues(string.Empty, "Unknown", "Undefined", "N/A");
        Map(m => m.DataSourceType).Name("Data source type");
        Map(m => m.A).Name("A");
        Map(m => m.B).Name("B");
        Map(m => m.C).Name("C");
        Map(m => m.D).Name("D");
    }
}
