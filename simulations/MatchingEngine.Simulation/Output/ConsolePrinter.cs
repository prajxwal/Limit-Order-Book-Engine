using MatchingEngine.Analytics;
using MatchingEngine.MarketData;
using MatchingEngine.Simulation.Simulation;

namespace MatchingEngine.Simulation.Output;

/// <summary>
/// Renders simulation progress and results to the console with ANSI colours.
/// </summary>
public sealed class ConsolePrinter
{
    private readonly SimulationConfig _config;
    private readonly long             _fileSize;

    // ANSI colour codes
    private const string Reset  = "\x1b[0m";
    private const string Bold   = "\x1b[1m";
    private const string Cyan   = "\x1b[96m";
    private const string Green  = "\x1b[92m";
    private const string Yellow = "\x1b[93m";
    private const string Red    = "\x1b[91m";
    private const string Dim    = "\x1b[2m";
    private const string White  = "\x1b[97m";

    public ConsolePrinter(SimulationConfig config)
    {
        _config   = config;
        _fileSize = File.Exists(config.FilePath) ? new FileInfo(config.FilePath).Length : 0;
    }

    public void PrintHeader()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        string symbol = string.IsNullOrEmpty(_config.Symbol) ? "ALL SYMBOLS" : _config.Symbol;
        string file   = Path.GetFileName(_config.FilePath);
        string date   = ParseDate(file);

        Console.WriteLine();
        Console.WriteLine($"{Cyan}{Bold}{'═',0}{"",0}{"══════════════════════════════════════════════════════"}{Reset}");
        Console.WriteLine($"{Cyan}{Bold}  ITCH 5.0 Replay  ·  {White}{symbol}{Cyan}  ·  {date}{Reset}");
        Console.WriteLine($"{Dim}  {file}  ·  bucket={_config.BucketSeconds}s{Reset}");
        Console.WriteLine($"{Cyan}{Bold}{"══════════════════════════════════════════════════════"}{Reset}");
        Console.WriteLine();
    }

    public void PrintProgress(long msgCount, Stream stream)
    {
        // Estimate progress only for GZipStream by checking underlying position
        string bar = BuildProgressBar(stream);
        Console.Write($"\r{Dim}  ⏳  {msgCount:N0} msgs  {bar}{Reset}   ");
    }

    public void PrintBucket(
        int bucketIdx,
        long startNs,
        long endNs,
        BucketStats stats,
        AnalyticsSnapshot snap,
        L2Snapshot l2)
    {
        Console.WriteLine(); // clear progress line
        string startTime = NsToTime(startNs);
        string endTime   = NsToTime(endNs);

        bool isToxic = snap.IsToxicFlow;
        string vpinColor   = isToxic ? Red : Green;
        string toxicLabel  = isToxic ? $" {Red}⚠ TOXIC{Reset}" : "";

        string ofiSign  = snap.OFI >= 0 ? "+" : "";
        string ofiColor = snap.OFI >= 0.3 ? Green : snap.OFI <= -0.3 ? Red : Yellow;

        Console.WriteLine($"  {Cyan}─── Bucket {bucketIdx + 1,3}  {White}{startTime} → {endTime}{Cyan} ───────────────────────{Reset}");
        Console.WriteLine($"  {"Orders added",-14}: {Green}{stats.OrdersAdded,10:N0}{Reset}    {"Cancels",-10}: {Dim}{stats.Cancels,8:N0}{Reset}");
        Console.WriteLine($"  {"Trades",-14}: {White}{stats.Trades,10:N0}{Reset}    {"Volume",-10}: {White}{stats.Volume,10:N0}{Reset}");

        if (snap.KylesLambdaObservations >= 10)
        {
            Console.WriteLine($"  {"Kyle's λ",-14}: {Yellow}{snap.KylesLambda,10:F5}{Reset}    {"R²",-10}: {Dim}{snap.KylesLambdaRSquared,8:F3}{Reset}");
        }
        else
        {
            Console.WriteLine($"  {"Kyle's λ",-14}: {Dim}{"(not enough trades)",10}{Reset}");
        }

        if (snap.VPINCompletedBuckets >= 2)
        {
            Console.WriteLine($"  {"VPIN",-14}: {vpinColor}{snap.VPIN,10:F4}{Reset}{toxicLabel}");
        }
        else
        {
            Console.WriteLine($"  {"VPIN",-14}: {Dim}{"(filling buckets)",10}{Reset}");
        }

        Console.WriteLine($"  {"OFI",-14}: {ofiColor}{ofiSign}{snap.OFI,10:F4}{Reset}");

        if (l2.Bids.Length > 0 && l2.Asks.Length > 0)
        {
            decimal spread = l2.Asks[0].Price - l2.Bids[0].Price;
            Console.WriteLine($"  {"Best Bid/Ask",-14}: {Green}{l2.Bids[0].Price,8:F4}{Reset} / {Red}{l2.Asks[0].Price,7:F4}{Reset}   spread={Yellow}{spread:F4}{Reset}");
        }
    }

    public void PrintSummary(long msgCount, long addCount, long fillCount, long cancelCount)
    {
        Console.WriteLine();
        Console.WriteLine($"{Cyan}{Bold}{"══ Final Summary ═══════════════════════════════════"}{Reset}");
        Console.WriteLine($"  {"Total messages",-28}: {White}{msgCount,12:N0}{Reset}");
        Console.WriteLine($"  {"Orders added",-28}: {Green}{addCount,12:N0}{Reset}");
        Console.WriteLine($"  {"Fills (engine trades)",-28}: {Yellow}{fillCount,12:N0}{Reset}");
        Console.WriteLine($"  {"Cancels/deletes",-28}: {Dim}{cancelCount,12:N0}{Reset}");
        Console.WriteLine($"{Cyan}{Bold}{"════════════════════════════════════════════════════"}{Reset}");
        Console.WriteLine();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static string NsToTime(long ns)
    {
        long totalSeconds = ns / 1_000_000_000L;
        long h  = totalSeconds / 3600;
        long m  = (totalSeconds % 3600) / 60;
        long s  = totalSeconds % 60;
        return $"{h:D2}:{m:D2}:{s:D2}";
    }

    private static string ParseDate(string filename)
    {
        // Filename format: MMDDYYYY.NASDAQ_ITCH50.gz
        if (filename.Length >= 8 &&
            int.TryParse(filename[..2], out int mm) &&
            int.TryParse(filename[2..4], out int dd) &&
            int.TryParse(filename[4..8], out int yy))
        {
            try { return new DateTime(yy, mm, dd).ToString("MMMM d, yyyy"); }
            catch { }
        }
        return filename;
    }

    private string BuildProgressBar(Stream stream)
    {
        if (_fileSize <= 0) return string.Empty;
        try
        {
            // For GZipStream the underlying base stream position gives compressed bytes read
            long pos = stream is System.IO.Compression.GZipStream gz
                ? ((FileStream)gz.BaseStream).Position
                : ((FileStream)stream).Position;

            double pct = (double)pos / _fileSize;
            int filled = (int)(pct * 20);
            string bar = new string('█', filled) + new string('░', 20 - filled);
            return $"[{bar}] {pct:P0}";
        }
        catch
        {
            return string.Empty;
        }
    }
}
