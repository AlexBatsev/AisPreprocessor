using CsvHelper;
using CsvHelper.Configuration;
using System.Globalization;

namespace DataProcessing;

public class CsvParser
{
    public static async Task ProcessLargeCsvAsync(string filePath)
    {
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = null,
            TrimOptions = TrimOptions.Trim,
            HeaderValidated = null,
            BufferSize = 1024 * 1024 // 1 MB buffer for faster reading
        };

        using var reader = new StreamReader(filePath);
        using var csv = new CsvReader(reader, config);
        csv.Context.RegisterClassMap<ShipDataMap>();
        var count = 0;


        await foreach (var record in csv.GetRecordsAsync<ShipData>())
        {
            count++;
            if (count % 100000 == 0)
            if(record.Length > 100)
            {
                // TODO: Add your processing logic here (e.g., write to DB, filter, etc.)
                // Process each record without storing all in memory
                // Example: write to DB or process logic here
                Console.WriteLine($"{record.Timestamp} | {record.MMSI} | {record.Latitude},{record.Longitude} | {record.TypeOfMobile} | {record.NavigationalStatus} | {record.Length}");
            }

        }
    }
}
