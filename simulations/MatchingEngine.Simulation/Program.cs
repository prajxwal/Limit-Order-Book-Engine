using MatchingEngine.Simulation.Simulation;

// ── Argument parsing ─────────────────────────────────────────────────────────

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    PrintUsage();
    return;
}

string filePath      = args[0];
string symbol        = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : string.Empty;
int    bucketSeconds = 300;

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--bucket-seconds" && i + 1 < args.Length)
        int.TryParse(args[i + 1], out bucketSeconds);
}

if (!File.Exists(filePath))
{
    Console.Error.WriteLine($"Error: file not found: {filePath}");
    Environment.Exit(1);
}

// ── Run ──────────────────────────────────────────────────────────────────────

var config = new SimulationConfig
{
    FilePath      = filePath,
    Symbol        = symbol.ToUpperInvariant(),
    BucketSeconds = bucketSeconds
};

var runner = new SimulationRunner(config);

try
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    runner.Run();
    sw.Stop();
    Console.WriteLine($"  Wall-clock time: {sw.Elapsed.TotalSeconds:F1}s");
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Fatal: {ex.Message}");
    Environment.Exit(1);
}

// ── Help ──────────────────────────────────────────────────────────────────────

static void PrintUsage()
{
    Console.WriteLine("""
    Nasdaq ITCH 5.0 Simulation Harness
    
    Usage:
      dotnet run --project simulations/MatchingEngine.Simulation -c Release -- <file> [symbol] [options]
    
    Arguments:
      <file>              Path to ITCH 5.0 file (.gz or raw binary)
      [symbol]            Optional ticker filter, e.g. AAPL (default: all symbols)
    
    Options:
      --bucket-seconds N  Analytics time bucket width in seconds (default: 300 = 5 min)
      -h, --help          Show this help
    
    Examples:
      dotnet run --project simulations/MatchingEngine.Simulation -c Release -- data/12302019.NASDAQ_ITCH50.gz AAPL
      dotnet run --project simulations/MatchingEngine.Simulation -c Release -- data/12302019.NASDAQ_ITCH50.gz AAPL --bucket-seconds 60
      dotnet run --project simulations/MatchingEngine.Simulation -c Release -- data/12302019.NASDAQ_ITCH50.gz
    """);
}
