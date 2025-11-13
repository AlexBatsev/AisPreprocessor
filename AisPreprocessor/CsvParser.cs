using CsvHelper;
using CsvHelper.Configuration;
using System.Globalization;

namespace AisPreprocessor;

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

        while (await csv.ReadAsync())
        {
            try
            {
                var record = csv.GetRecord<ShipData>();
                count++;
                if (count % 100000 == 0 || count == 1)
                {
                    Console.WriteLine($"Record {count}: {record.Timestamp} | {record.MMSI} | {record.Latitude},{record.Longitude} | {record.TypeOfMobile} | {record.NavigationalStatus} | Length={record.Length}");
                }

                if (count >= 1000000)
                {
                    Console.WriteLine("Processed 1,000,000 records, stopping for demo purposes.");
                    break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning: failed to parse row {csv.Parser.Row}: {ex.Message}");
                // continue processing next rows
            }
        }
    }
}
