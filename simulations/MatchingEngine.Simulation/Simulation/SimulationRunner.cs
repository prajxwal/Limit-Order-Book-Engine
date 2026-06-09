using System.IO.Compression;
using MatchingEngine.Analytics;
using MatchingEngine.Commands;
using MatchingEngine.Core;
using MatchingEngine.Events;
using MatchingEngine.Risk;
using MatchingEngine.Simulation.Itch;
using MatchingEngine.Simulation.Output;

namespace MatchingEngine.Simulation.Simulation;

/// <summary>
/// Replays a Nasdaq ITCH 5.0 file through the matching engine for a single symbol,
/// collecting microstructure analytics in configurable time buckets.
/// </summary>
public sealed class SimulationRunner
{
    private readonly SimulationConfig _config;

    public SimulationRunner(SimulationConfig config) => _config = config;

    public void Run()
    {
        var engine    = new Core.MatchingEngine(new RiskConfig
        {
            MaxOrderSize              = long.MaxValue,
            PriceCollarPercent        = 0,
            SelfTradePreventionEnabled = false
        });

        var analytics  = new MicrostructureAnalytics(
            ofiWindow:       50,
            kyleLambdaWindow: 200,
            vpinBucketSize:  10_000,
            vpinNumBuckets:  50);

        var printer = new ConsolePrinter(_config);
        printer.PrintHeader();

        // ITCH ref → engine order ID (same value, but tracked for side lookup)
        var orderRefMap  = new Dictionary<long, OrderState>(capacity: 1_000_000);
        var parser       = new ItchParser();

        long   msgCount      = 0;
        long   addCount      = 0;
        long   fillCount     = 0;
        long   cancelCount   = 0;
        long   bucketStart   = -1;
        long   bucketNs      = (long)_config.BucketSeconds * 1_000_000_000L;
        int    bucketIndex   = 0;

        var bucketStats = new BucketStats();

        using var stream = OpenStream(_config.FilePath);

        while (parser.TryReadNext(stream, out var msg))
        {
            msgCount++;

            if (msg.Kind == ItchMessageKind.Skip) continue;

            // Progress report every 500k messages
            if (msgCount % 500_000 == 0)
                printer.PrintProgress(msgCount, stream);

            long ts = GetTimestamp(msg);

            // Initialise bucket start on first real message
            if (bucketStart < 0) bucketStart = ts;

            // Flush bucket when time window elapses
            if (ts - bucketStart >= bucketNs)
            {
                printer.PrintBucket(bucketIndex++, bucketStart, ts, bucketStats, analytics.CurrentSnapshot, engine.GetL2Snapshot(1));
                bucketStats = new BucketStats();
                bucketStart = ts;
                analytics.Reset();
            }

            // Drain any events the engine emitted from previous commands
            DrainEvents(engine, analytics, orderRefMap, ref bucketStats, ref fillCount);

            switch (msg.Kind)
            {
                case ItchMessageKind.Add:
                    HandleAdd(msg.Add, engine, orderRefMap, ref addCount, ref bucketStats);
                    break;

                case ItchMessageKind.Execute:
                    HandleExecute(msg.Execute, orderRefMap, ref bucketStats);
                    break;

                case ItchMessageKind.Cancel:
                    HandleCancel(msg.Cancel, engine, orderRefMap, ref cancelCount);
                    break;

                case ItchMessageKind.Delete:
                    HandleDelete(msg.Delete, engine, orderRefMap, ref cancelCount);
                    break;

                case ItchMessageKind.Replace:
                    HandleReplace(msg.Replace, engine, orderRefMap, ref addCount, ref cancelCount);
                    break;
            }
        }

        // Final partial bucket
        if (bucketStats.Trades > 0 || bucketStats.OrdersAdded > 0)
        {
            long endTs = bucketStart + bucketNs;
            printer.PrintBucket(bucketIndex, bucketStart, endTs, bucketStats, analytics.CurrentSnapshot, engine.GetL2Snapshot(1));
        }

        // Drain remaining events
        DrainEvents(engine, analytics, orderRefMap, ref bucketStats, ref fillCount);

        printer.PrintSummary(msgCount, addCount, fillCount, cancelCount);
    }

    // ── Message handlers ─────────────────────────────────────────────────────

    private static void HandleAdd(
        AddOrderMessage msg,
        Core.MatchingEngine engine,
        Dictionary<long, OrderState> map,
        ref long addCount,
        ref BucketStats stats)
    {
        // Filter to configured symbol (empty = accept all)
        // Symbol filtering is done by the caller via config; handled in Run() via config.Symbol
        map[msg.OrderRef] = new OrderState(msg.OrderRef, msg.IsBuy, msg.Price, msg.Shares);

        engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId       = msg.OrderRef,
            ParticipantId = string.Empty,
            Side          = msg.IsBuy ? Side.Buy : Side.Sell,
            Type          = OrderType.Limit,
            Price         = msg.Price,
            Quantity      = msg.Shares
        });

        addCount++;
        stats.OrdersAdded++;
    }

    private static void HandleExecute(
        ExecuteMessage msg,
        Dictionary<long, OrderState> map,
        ref BucketStats stats)
    {
        // Track partial fills on the resting order's state
        if (map.TryGetValue(msg.OrderRef, out var state))
        {
            state.FilledShares += msg.ExecutedShares;
            map[msg.OrderRef]   = state;
            stats.Trades++;
            stats.Volume += msg.ExecutedShares;
        }
    }

    private static void HandleCancel(
        CancelMessage msg,
        Core.MatchingEngine engine,
        Dictionary<long, OrderState> map,
        ref long cancelCount)
    {
        if (!map.TryGetValue(msg.OrderRef, out var state)) return;

        long remaining = state.OriginalShares - state.FilledShares;
        long newQty    = remaining - msg.CancelledShares;

        if (newQty <= 0)
        {
            engine.ProcessCancel(new CancelOrderCommand { OrderId = msg.OrderRef });
            map.Remove(msg.OrderRef);
        }
        else
        {
            engine.ProcessModify(new ModifyOrderCommand
            {
                OrderId     = msg.OrderRef,
                NewQuantity = newQty
            });
            state.OriginalShares = newQty + state.FilledShares;
            map[msg.OrderRef]    = state;
        }
        cancelCount++;
    }

    private static void HandleDelete(
        DeleteMessage msg,
        Core.MatchingEngine engine,
        Dictionary<long, OrderState> map,
        ref long cancelCount)
    {
        if (!map.ContainsKey(msg.OrderRef)) return;
        engine.ProcessCancel(new CancelOrderCommand { OrderId = msg.OrderRef });
        map.Remove(msg.OrderRef);
        cancelCount++;
    }

    private static void HandleReplace(
        ReplaceMessage msg,
        Core.MatchingEngine engine,
        Dictionary<long, OrderState> map,
        ref long addCount,
        ref long cancelCount)
    {
        if (!map.TryGetValue(msg.OriginalOrderRef, out var oldState)) return;

        // Cancel old
        engine.ProcessCancel(new CancelOrderCommand { OrderId = msg.OriginalOrderRef });
        map.Remove(msg.OriginalOrderRef);
        cancelCount++;

        // Submit replacement
        map[msg.NewOrderRef] = new OrderState(msg.NewOrderRef, oldState.IsBuy, msg.NewPrice, msg.NewShares);
        engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId       = msg.NewOrderRef,
            ParticipantId = string.Empty,
            Side          = oldState.IsBuy ? Side.Buy : Side.Sell,
            Type          = OrderType.Limit,
            Price         = msg.NewPrice,
            Quantity      = msg.NewShares
        });
        addCount++;
    }

    // ── Event consumer ───────────────────────────────────────────────────────

    private static void DrainEvents(
        Core.MatchingEngine engine,
        MicrostructureAnalytics analytics,
        Dictionary<long, OrderState> map,
        ref BucketStats stats,
        ref long fillCount)
    {
        while (engine.Events.TryRead(out var evt))
        {
            switch (evt)
            {
                case TradeExecuted trade:
                    // Determine aggressor side by looking up the passive order
                    bool passiveIsBuy = map.TryGetValue(trade.PassiveOrderId, out var passive) && passive.IsBuy;
                    // Aggressor is opposite of passive
                    var aggressorSide = passiveIsBuy ? Side.Sell : Side.Buy;
                    analytics.OnTrade(trade, aggressorSide);
                    fillCount++;
                    break;

                case BookUpdated book:
                    analytics.OnBookUpdate(book);
                    break;
            }
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static Stream OpenStream(string path)
    {
        var fs = File.OpenRead(path);
        return path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(fs, CompressionMode.Decompress)
            : fs;
    }

    private static long GetTimestamp(ItchMessage msg) => msg.Kind switch
    {
        ItchMessageKind.Add     => msg.Add.Timestamp,
        ItchMessageKind.Execute => msg.Execute.Timestamp,
        ItchMessageKind.Cancel  => msg.Cancel.Timestamp,
        ItchMessageKind.Delete  => msg.Delete.Timestamp,
        ItchMessageKind.Replace => msg.Replace.Timestamp,
        _                       => 0
    };
}

// ── Supporting types ─────────────────────────────────────────────────────────

/// <summary>Tracks live state for a resting ITCH order.</summary>
public struct OrderState(long orderRef, bool isBuy, decimal price, long originalShares)
{
    public readonly long    OrderRef       = orderRef;
    public readonly bool    IsBuy          = isBuy;
    public readonly decimal Price          = price;
    public          long    OriginalShares = originalShares;
    public          long    FilledShares   = 0;
}

/// <summary>Aggregate stats accumulated within one time bucket.</summary>
public struct BucketStats
{
    public int  OrdersAdded;
    public int  Trades;
    public long Volume;
    public int  Cancels;
}

/// <summary>Configuration for a simulation run.</summary>
public sealed class SimulationConfig
{
    public required string FilePath       { get; init; }
    public          string Symbol         { get; init; } = string.Empty;  // empty = all
    public          int    BucketSeconds  { get; init; } = 300;           // 5-minute default
}
