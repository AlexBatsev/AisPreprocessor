using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AisPreprocessor;

internal class Program
{
    private static async Task<int> Main(string[] args)
    {
        var opts = ParseArgs(args);

        if (opts.ShowHelp)
        {
            PrintHelp();
            return 0;
        }

        // Validate required args
        if (string.IsNullOrWhiteSpace(opts.ConfigPath))
        {
            Console.WriteLine("--config is required");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(opts.OutputRoot))
        {
            Console.WriteLine("--output-root is required");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(opts.InputDir) && (opts.Inputs == null || !opts.Inputs.Any()))
        {
            Console.WriteLine("--input or --input-dir is required");
            return 1;
        }

        var inputFiles = ResolveInputFiles(opts).ToList();
        if (!inputFiles.Any())
        {
            Console.WriteLine("No input files found in provided paths.");
            return 1;
        }

        // Validate output root for orphan tmp files
        OutputManager.Instance.CheckForOrphanTmpFiles(opts.OutputRoot!);

        // Compute fallback T0 from input filenames per spec (oldest date)
        var fallbackT0 = ComputeT0FromInputFiles(inputFiles);

        // Load config (will throw if neither config.json nor fallbackT0 provided)
        await Config.Instance.LoadAsync(opts.ConfigPath!, fallbackT0);

        // Create and run Runner (respecting max-workers if provided)
        var maxWorkers = opts.MaxWorkers ?? 4;
        using var runner = new Runner(inputFiles, maxWorkers, opts.OutputRoot!, opts.DryRun, opts.SilenceConflicts);
        var exitCode = await runner.RunAsync();

        // Finalize writers (move tmp -> final)
        await OutputManager.Instance.FinalizeAllAsync();

        // Save config on shutdown
        await Config.Instance.SaveAsync(opts.ConfigPath!);

        return exitCode;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Usage: ais-preprocessor --config <path> --output-root <path> (--input <file> | --input-dir <dir>) [--max-workers N] [--help]");
    }

    private static (bool ShowHelp, string? ConfigPath, List<string> Inputs, string? InputDir, int? MaxWorkers, string? OutputRoot, bool DryRun, bool SilenceConflicts) ParseArgs(string[] args)
    {
        var inputs = new List<string>();
        string? inputDir = null;
        string? config = null;
        bool help = false;
        bool dryRun = false;
        bool silenceConflicts = false;
        int? maxWorkers = null;
        string? outputRoot = null;
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            switch (a)
            {
                case "--help": case "-h": help = true; break;
                case "--config":
                    if (i + 1 < args.Length) config = args[++i];
                    break;
                case "--input":
                    if (i + 1 < args.Length) inputs.Add(args[++i]);
                    break;
                case "--input-dir":
                    if (i + 1 < args.Length) inputDir = args[++i];
                    break;
                case "--max-workers":
                    if (i + 1 < args.Length && int.TryParse(args[++i], out var n)) maxWorkers = n;
                    break;
                case "--output-root":
                    if (i + 1 < args.Length) outputRoot = args[++i];
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--silence-conflicts":
                    silenceConflicts = true;
                    break;
            }
        }

        return (help, config, inputs, inputDir, maxWorkers, outputRoot, dryRun, silenceConflicts);
    }

    private static IEnumerable<string> ResolveInputFiles((bool ShowHelp, string? ConfigPath, List<string> Inputs, string? InputDir, int? MaxWorkers, string? OutputRoot, bool DryRun, bool SilenceConflicts) opts)
    {
        var results = new List<string>();

        if (opts.Inputs?.Any() == true)
        {
            foreach (var p in opts.Inputs!) if (File.Exists(p)) results.Add(Path.GetFullPath(p));
        }

        if (!string.IsNullOrWhiteSpace(opts.InputDir) && Directory.Exists(opts.InputDir))
        {
            foreach (var f in Directory.GetFiles(opts.InputDir))
            {
                if (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.IndexOf("aisdk-", StringComparison.OrdinalIgnoreCase) >= 0)
                    results.Add(Path.GetFullPath(f));
            }
        }

        return results.Distinct().OrderBy(x => x);
    }

    private static DateOnly ComputeT0FromInputFiles(IEnumerable<string> inputPaths)
    {
        DateOnly? min = null;
        foreach (var path in inputPaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var file = Path.GetFileName(path);
            if (file is null) continue;
            // look for pattern aisdk-YYYY-MM-DD
            var idx = file.IndexOf("aisdk-", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            var datePart = file.Substring(idx + "aisdk-".Length);
            // datePart may include suffix like .zip or .csv; take first 10 chars if available
            if (datePart.Length < 10) continue;
            var cand = datePart.Substring(0, 10);
            if (DateOnly.TryParseExact(cand, "yyyy-MM-dd", out var parsed))
            {
                if (min is null || parsed < min.Value) min = parsed;
            }
        }

        if (min is null)
            throw new InvalidOperationException("Could not compute fallback T0 from input filenames; no matching 'aisdk-YYYY-MM-DD' found.");

        return min.Value;
    }
}
