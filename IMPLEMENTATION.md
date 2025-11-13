# Implementation Overview

This document briefly explains how the DataProcessing solution parses and processes large AIS CSV files.

## Entry point
- `DataProcessing/Program.cs` is the application entry point.
- The program expects a single command-line argument: the path to the CSV file to process. If no argument is provided it prints usage tips and exits.
- The main method calls `CsvParser.ProcessLargeCsvAsync(filePath)` and waits for completion.

## CSV parsing
- `DataProcessing/CsvParser.cs` uses CsvHelper to stream records from the CSV file without loading the entire file into memory.
- A custom `CsvConfiguration` is used with:
  - `HasHeaderRecord = true`
  - `MissingFieldFound` and `BadDataFound` set to `null` to tolerate malformed rows
  - `TrimOptions.Trim` to remove extra whitespace
  - `BufferSize = 1MB` for efficient reading of large files
- The parser registers `ShipDataMap` so CsvHelper maps CSV columns to the `ShipData` class correctly.
- Records are iterated using `await foreach (var record in csv.GetRecordsAsync<ShipData>())`, allowing asynchronous, low-memory processing of arbitrarily large CSV files.

## Data model and mapping
- `DataProcessing/ShipData.cs` defines the `ShipData` POCO with properties for timestamp, position, identifiers (MMSI, IMO), navigation data (SOG/COG/Heading), vessel characteristics (length, width, draught), and other AIS fields.
- `DataProcessing/ShipDataMap.cs` is a CsvHelper `ClassMap<ShipData>` that maps CSV column names to `ShipData` properties and configures type conversion for the `Timestamp` and `ETA` fields using the `dd/MM/yyyy HH:mm:ss` format.

## Processing flow
- Each `ShipData` record is processed inline in the `await foreach` loop in `CsvParser.ProcessLargeCsvAsync`. The current sample prints select fields to the console every 100,000 records (and only when `record.Length > 100`).
- The code is intentionally minimal and designed so you can replace the placeholder processing with:
  - Writing to a database (bulk or streaming inserts)
  - Filtering and aggregation (grouping by MMSI, detecting routes, etc.)
  - Writing to another file or message queue

## Performance and reliability notes
- Streaming parsing avoids high memory usage and is suitable for very large CSV files.
- Buffer size is increased to 1 MB to reduce I/O overhead, but you can tune this based on available memory and I/O characteristics.
- `MissingFieldFound = null` and `BadDataFound = null` make the parser tolerant to data issues; consider adding logging or counters to track malformed rows for diagnostics.
- Consider using parallel processing or batching if downstream operations (database inserts, network calls) become a bottleneck. Keep in mind thread-safety when introducing parallelism.

## Extensibility
- Add your processing logic inside `CsvParser.ProcessLargeCsvAsync` where indicated. Keep the async streaming approach to retain low memory usage.
- If you need schema evolution or optional columns, update `ShipDataMap` and use `.Default(...)` or `.Optional()` patterns to handle missing values.
- For long-running jobs, consider adding checkpointing (e.g., record offsets) and resumable processing.

## How to run
- From the repo root:

```powershell
# build
dotnet build DataProcessing/DataProcessing.csproj -c Debug

# run
dotnet run --project DataProcessing -- <path-to-csv>
```

Replace `<path-to-csv>` with the path to your AIS CSV file.

## Contact / Author notes
- Initial implementation focuses on memory-efficient streaming and is a solid base for adding storage, analytics, or routing logic.
- If you want I can add examples for batching to a database, a GitHub Actions workflow, or a small sample that writes processed records to a parquet/ndjson file.
