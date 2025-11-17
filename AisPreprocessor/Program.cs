namespace AisPreprocessor;

internal class Program
{
    private static async Task<int> Main(string[] args)
    {
        var testCsv = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "test-data", "aisdk-2025-03-16.csv");
        testCsv = Path.GetFullPath(testCsv);

        if (!File.Exists(testCsv))
        {
            Console.WriteLine($"Test CSV not found: {testCsv}");
            return 1;
        }

        long rowCount = 0;
        var mmsiSet = new HashSet<string>();
        var navSamples = new HashSet<string?>();

        await CsvParser.ProcessLargeCsvAsync(testCsv, record =>
        {
            Interlocked.Increment(ref rowCount);
            if (!string.IsNullOrWhiteSpace(record.MMSI))
                mmsiSet.Add(record.MMSI!.Trim());
            if (!string.IsNullOrWhiteSpace(record.NavigationalStatus))
                navSamples.Add(record.NavigationalStatus?.Trim());
            return Task.CompletedTask;
        });

        Console.WriteLine($"Rows parsed: {rowCount}");
        Console.WriteLine($"Unique MMSI: {mmsiSet.Count}");
        Console.WriteLine($"Sample navigationalStatus values (up to 10):");
        foreach (var v in navSamples.Take(10)) Console.WriteLine($" - {v}");

        return 0;
    }
}
