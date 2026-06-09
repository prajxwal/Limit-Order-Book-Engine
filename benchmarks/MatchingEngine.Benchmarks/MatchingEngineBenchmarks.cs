using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using MatchingEngine.Commands;
using MatchingEngine.Core;
using MatchingEngine.Risk;

namespace MatchingEngine.Benchmarks;

/// <summary>
/// BenchmarkDotNet benchmarks for the matching engine.
/// Measures throughput and allocation for core hot-path operations.
/// 
/// Run with: dotnet run -c Release --project benchmarks/MatchingEngine.Benchmarks/
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net10_0)]
public class MatchingEngineBenchmarks
{
    private Core.MatchingEngine _engine = null!;
    private long _orderId;

    [GlobalSetup]
    public void Setup()
    {
        _engine = new Core.MatchingEngine(new RiskConfig
        {
            MaxOrderSize = long.MaxValue,
            PriceCollarPercent = 0, // disable for benchmarks
            SelfTradePreventionEnabled = false
        });
        _orderId = 0;

        // Pre-populate book with resting orders at various price levels
        for (int i = 0; i < 100; i++)
        {
            decimal askPrice = 100.00m + (i * 0.01m);
            decimal bidPrice = 99.99m - (i * 0.01m);

            _engine.ProcessSubmit(new SubmitOrderCommand
            {
                OrderId = ++_orderId,
                Side = Side.Sell,
                Type = OrderType.Limit,
                Price = askPrice,
                Quantity = 100,
                ParticipantId = "MM"
            });

            _engine.ProcessSubmit(new SubmitOrderCommand
            {
                OrderId = ++_orderId,
                Side = Side.Buy,
                Type = OrderType.Limit,
                Price = bidPrice,
                Quantity = 100,
                ParticipantId = "MM"
            });
        }

        // Drain events from setup
        while (_engine.Events.TryRead(out _)) { }
    }

    /// <summary>
    /// Submit a limit order that rests in the book (no match).
    /// Measures the overhead of risk checks + book insertion.
    /// </summary>
    [Benchmark]
    public void SubmitLimitOrder_NoMatch()
    {
        long id = ++_orderId;
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = id,
            Side = Side.Buy,
            Type = OrderType.Limit,
            Price = 90.00m, // well below asks, won't match
            Quantity = 10,
            ParticipantId = "BM"
        });

        // Clean up: cancel the resting order to keep book stable
        _engine.ProcessCancel(new CancelOrderCommand { OrderId = id });

        // Drain events
        while (_engine.Events.TryRead(out _)) { }
    }

    /// <summary>
    /// Submit a crossing limit order that fills immediately against the best resting level.
    /// Measures the full match hot path.
    /// </summary>
    [Benchmark]
    public void SubmitLimitOrder_WithMatch()
    {
        long id = ++_orderId;

        // First rest an order to match against
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = id,
            Side = Side.Sell,
            Type = OrderType.Limit,
            Price = 50.00m,
            Quantity = 10,
            ParticipantId = "MM2"
        });

        long crossingId = ++_orderId;
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = crossingId,
            Side = Side.Buy,
            Type = OrderType.Limit,
            Price = 50.00m,
            Quantity = 10,
            ParticipantId = "AGG"
        });

        // Drain events
        while (_engine.Events.TryRead(out _)) { }
    }

    /// <summary>
    /// Cancel a resting order by ID.
    /// Measures O(1) hash map lookup + O(1) linked list removal.
    /// </summary>
    [Benchmark]
    public void CancelOrder()
    {
        long id = ++_orderId;

        // Rest an order
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = id,
            Side = Side.Buy,
            Type = OrderType.Limit,
            Price = 85.00m,
            Quantity = 10,
            ParticipantId = "BM"
        });

        // Cancel it
        _engine.ProcessCancel(new CancelOrderCommand { OrderId = id });

        // Drain events
        while (_engine.Events.TryRead(out _)) { }
    }

    /// <summary>
    /// Generate an L2 market data snapshot.
    /// This is a read path — some allocation is acceptable.
    /// </summary>
    [Benchmark]
    public MarketData.L2Snapshot L2SnapshotGeneration()
    {
        return _engine.GetL2Snapshot(10);
    }
}
