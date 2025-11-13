namespace AisPreprocessor;

internal class Program
{
    private static void Main(string[] args)
    {
        if (args == null || args.Length == 0)
        {
            Console.WriteLine("No CSV file path provided as a command-line argument.");
            Console.WriteLine("If you're debugging from VS Code press F5, make sure you have a launch configuration that passes the file path as an argument.");
            Console.WriteLine("Example: add the CSV path to the 'args' array in .vscode/launch.json, or run: dotnet run --project AisPreprocessor -- <path-to-csv>");
            Console.WriteLine("Press Enter to exit...");
            Console.ReadLine();
            return;
        }

        var filePath = args[0]; // Path to your CSV file
        var ships = CsvParser.ProcessLargeCsvAsync(filePath);

        ships.GetAwaiter().GetResult();
    }
}
