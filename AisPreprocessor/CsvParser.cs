using CsvHelper;
using CsvHelper.Configuration;
using System.Globalization;
using System.IO.Compression;
using System.Threading;
using System.Collections.Generic;
using System.Collections.Concurrent;

namespace AisPreprocessor;

public class CsvParser
{
    public static async Task ProcessLargeCsvAsync(string filePath, Func<ShipData, Task>? perRecord = null, CancellationToken cancellationToken = default)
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

        while (await csv.ReadAsync())
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            try
            {
                var record = csv.GetRecord<ShipData>();
                if (perRecord is not null)
                {
                    if (cancellationToken.IsCancellationRequested)
                        return;
                    await perRecord(record);
                }
            }
            catch (Exception ex)
            {
                // If cancellation triggered, exit quietly without flooding logs.
                if (ex is OperationCanceledException || cancellationToken.IsCancellationRequested)
                    return;

                Console.WriteLine($"Warning: failed to parse row {csv.Parser.Row}: {ex.Message}");
                // continue processing next rows
            }
        }
    }

    
}
