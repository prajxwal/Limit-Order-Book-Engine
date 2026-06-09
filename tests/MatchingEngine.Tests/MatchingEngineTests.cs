using MatchingEngine.Core;
using MatchingEngine.Commands;
using MatchingEngine.Events;
using System.Threading.Channels;

namespace MatchingEngine.Tests;

public class MatchingEngineTests
{
    private readonly Core.MatchingEngine _engine;
    private readonly List<IOrderBookEvent> _events;

    public MatchingEngineTests()
    {
        _engine = new Core.MatchingEngine(new Risk.RiskConfig
        {
            MaxOrderSize = 100_000,
            PriceCollarPercent = 0.10m,
            SelfTradePreventionEnabled = true
        });
        _events = new List<IOrderBookEvent>();
    }

    private void DrainEvents()
    {
        while (_engine.Events.TryRead(out var evt))
        {
            _events.Add(evt);
        }
    }

    private List<T> GetEvents<T>() where T : IOrderBookEvent
        => _events.OfType<T>().ToList();

    // ── Limit Order Tests ───────────────────────────────────────────────────

    [Fact]
    public void LimitBuyCrossesRestingAsk_FillsAtAskPrice_RemovesLevel()
    {
        // Arrange: rest an ask at 100.00
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 10, ParticipantId = "A"
        });

        _events.Clear();

        // Act: submit a crossing buy at 100.00
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 10, ParticipantId = "B"
        });
        DrainEvents();

        // Assert
        var trades = GetEvents<TradeExecuted>();
        Assert.Single(trades);
        Assert.Equal(100.00m, trades[0].Price);
        Assert.Equal(10, trades[0].Quantity);
        Assert.Equal(2, trades[0].AggressorOrderId);
        Assert.Equal(1, trades[0].PassiveOrderId);

        // Passive order filled
        var fills = GetEvents<OrderFilled>();
        Assert.Equal(2, fills.Count); // both orders fully filled

        // Book should be empty
        Assert.Empty(_engine.Book.Asks);
        Assert.Empty(_engine.Book.Bids);
        Assert.Empty(_engine.Book.ActiveOrders);
    }

    [Fact]
    public void PartialFill_BothOrdersUpdated_LevelQuantityDecremented()
    {
        // Rest ask of 20 at 100.00
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 20, ParticipantId = "A"
        });

        _events.Clear();

        // Buy 10 at 100.00 (partial fill of the ask)
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 10, ParticipantId = "B"
        });
        DrainEvents();

        // Trade of 10
        var trades = GetEvents<TradeExecuted>();
        Assert.Single(trades);
        Assert.Equal(10, trades[0].Quantity);

        // Aggressive order fully filled
        var filled = GetEvents<OrderFilled>();
        Assert.Single(filled);
        Assert.Equal(2, filled[0].OrderId);

        // Passive order partially filled (10 remaining)
        var partials = GetEvents<OrderPartiallyFilled>();
        Assert.Single(partials);
        Assert.Equal(1, partials[0].OrderId);
        Assert.Equal(10, partials[0].RemainingQty);

        // Ask level should still exist with qty 10
        Assert.Single(_engine.Book.Asks);
        Assert.Equal(10, _engine.Book.Asks.First().Value.TotalQuantity);
    }

    [Fact]
    public void MultipleLevels_MatchesBestPriceFirst()
    {
        // Rest asks at 101, 102, 103
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 103.00m, Quantity = 5, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Sell, Type = OrderType.Limit,
            Price = 101.00m, Quantity = 5, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 3, Side = Side.Sell, Type = OrderType.Limit,
            Price = 102.00m, Quantity = 5, ParticipantId = "A"
        });

        _events.Clear();

        // Buy 12 at 103 — should sweep 101 (5) + 102 (5) + 103 (2)
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 4, Side = Side.Buy, Type = OrderType.Limit,
            Price = 103.00m, Quantity = 12, ParticipantId = "B"
        });
        DrainEvents();

        var trades = GetEvents<TradeExecuted>();
        Assert.Equal(3, trades.Count);
        Assert.Equal(101.00m, trades[0].Price); // best ask first
        Assert.Equal(102.00m, trades[1].Price);
        Assert.Equal(103.00m, trades[2].Price);
        Assert.Equal(5, trades[0].Quantity);
        Assert.Equal(5, trades[1].Quantity);
        Assert.Equal(2, trades[2].Quantity);

        // Only 3 remaining at 103
        Assert.Single(_engine.Book.Asks);
        Assert.Equal(103.00m, _engine.Book.Asks.First().Key);
        Assert.Equal(3, _engine.Book.Asks.First().Value.TotalQuantity);
    }

    [Fact]
    public void LimitOrder_NoMatch_RestsInBook()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "A"
        });
        DrainEvents();

        Assert.Single(_engine.Book.Bids);
        Assert.True(_engine.Book.ActiveOrders.ContainsKey(1));

        var accepted = GetEvents<OrderAccepted>();
        Assert.Single(accepted);
        Assert.Equal(1, accepted[0].OrderId);
    }

    // ── FOK Tests ───────────────────────────────────────────────────────────

    [Fact]
    public void FOKInsufficientLiquidity_Rejected_BookUnchanged()
    {
        // Rest 5 at 100
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "A"
        });

        _events.Clear();

        // FOK buy 10 at 100 — only 5 available
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.FOK,
            Price = 100.00m, Quantity = 10, ParticipantId = "B"
        });
        DrainEvents();

        // Should be rejected
        var rejected = GetEvents<OrderRejected>();
        Assert.Single(rejected);
        Assert.Contains("insufficient liquidity", rejected[0].Reason);

        // Book unchanged
        Assert.Single(_engine.Book.Asks);
        Assert.Equal(5, _engine.Book.Asks.First().Value.TotalQuantity);
    }

    [Fact]
    public void FOKSufficientLiquidity_FillsCompletely()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 10, ParticipantId = "A"
        });

        _events.Clear();

        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.FOK,
            Price = 100.00m, Quantity = 10, ParticipantId = "B"
        });
        DrainEvents();

        var trades = GetEvents<TradeExecuted>();
        Assert.Single(trades);
        Assert.Equal(10, trades[0].Quantity);
        Assert.Empty(_engine.Book.ActiveOrders);
    }

    // ── IOC Tests ───────────────────────────────────────────────────────────

    [Fact]
    public void IOCPartialFill_ExecutesThenCancelsResidual()
    {
        // Rest 5 at 100
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "A"
        });

        _events.Clear();

        // IOC buy 10 at 100 — fills 5, cancels 5
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.IOC,
            Price = 100.00m, Quantity = 10, ParticipantId = "B"
        });
        DrainEvents();

        var trades = GetEvents<TradeExecuted>();
        Assert.Single(trades);
        Assert.Equal(5, trades[0].Quantity);

        var cancels = GetEvents<OrderCancelled>();
        Assert.Single(cancels);
        Assert.Equal(2, cancels[0].OrderId);
        Assert.Contains("IOC", cancels[0].Reason);
    }

    // ── Market Order Tests ──────────────────────────────────────────────────

    [Fact]
    public void MarketOrderEmptyBook_CancelledEntirely()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Market,
            Price = 0, Quantity = 10, ParticipantId = "A"
        });
        DrainEvents();

        var cancels = GetEvents<OrderCancelled>();
        Assert.Single(cancels);
        Assert.Equal(1, cancels[0].OrderId);
        Assert.Contains("residual", cancels[0].Reason);
    }

    [Fact]
    public void MarketOrder_SweepsMultipleLevels()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Sell, Type = OrderType.Limit,
            Price = 101.00m, Quantity = 5, ParticipantId = "A"
        });

        _events.Clear();

        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 3, Side = Side.Buy, Type = OrderType.Market,
            Price = 0, Quantity = 8, ParticipantId = "B"
        });
        DrainEvents();

        var trades = GetEvents<TradeExecuted>();
        Assert.Equal(2, trades.Count);
        Assert.Equal(100.00m, trades[0].Price);
        Assert.Equal(5, trades[0].Quantity);
        Assert.Equal(101.00m, trades[1].Price);
        Assert.Equal(3, trades[1].Quantity);
    }

    // ── Cancel Tests ────────────────────────────────────────────────────────

    [Fact]
    public void CancelRestingOrder_RemovedFromBook_EventEmitted()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "A"
        });

        _events.Clear();

        _engine.ProcessCancel(new CancelOrderCommand { OrderId = 1 });
        DrainEvents();

        var cancels = GetEvents<OrderCancelled>();
        Assert.Single(cancels);
        Assert.Equal(1, cancels[0].OrderId);

        Assert.Empty(_engine.Book.ActiveOrders);
        Assert.Empty(_engine.Book.Bids);
    }

    [Fact]
    public void CancelNonexistentOrder_NoEffect()
    {
        _engine.ProcessCancel(new CancelOrderCommand { OrderId = 999 });
        DrainEvents();

        // No crash, no events beyond BookUpdated
        var cancels = GetEvents<OrderCancelled>();
        Assert.Empty(cancels);
    }

    // ── Self-Trade Prevention ───────────────────────────────────────────────

    [Fact]
    public void SelfTradePrevention_AggressorCancelled_PassiveUntouched()
    {
        // Rest ask from participant "A"
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 10, ParticipantId = "TraderA"
        });

        _events.Clear();

        // Buy from same participant "A" — should trigger self-trade prevention
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "TraderA"
        });
        DrainEvents();

        // Aggressive order cancelled
        var cancels = GetEvents<OrderCancelled>();
        Assert.Single(cancels);
        Assert.Equal(2, cancels[0].OrderId);
        Assert.Contains("Self-trade", cancels[0].Reason);

        // No trades
        Assert.Empty(GetEvents<TradeExecuted>());

        // Passive still resting
        Assert.True(_engine.Book.ActiveOrders.ContainsKey(1));
        Assert.Single(_engine.Book.Asks);
    }

    // ── Price Collar Tests ──────────────────────────────────────────────────

    [Fact]
    public void PriceCollarBreach_OrderRejected()
    {
        // Establish a last trade price
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "B"
        });

        _events.Clear();

        // Try to submit a limit order > 10% away from last trade (100)
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 3, Side = Side.Buy, Type = OrderType.Limit,
            Price = 115.00m, Quantity = 5, ParticipantId = "C"
        });
        DrainEvents();

        var rejected = GetEvents<OrderRejected>();
        Assert.Single(rejected);
        Assert.Contains("collar", rejected[0].Reason);
        Assert.DoesNotContain(3L, _engine.Book.ActiveOrders.Keys);
    }

    // ── Duplicate Order ID ──────────────────────────────────────────────────

    [Fact]
    public void DuplicateOrderId_Rejected()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "A"
        });

        _events.Clear();

        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 101.00m, Quantity = 10, ParticipantId = "B"
        });
        DrainEvents();

        var rejected = GetEvents<OrderRejected>();
        Assert.Single(rejected);
        Assert.Contains("Duplicate", rejected[0].Reason);
    }

    // ── Modify (Cancel/Replace) Tests ───────────────────────────────────────

    [Fact]
    public void ModifyPriceChange_OrderRequeued_LosesTimePriority()
    {
        // Rest two orders at same price
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "B"
        });

        _events.Clear();

        // Modify order 1 price to 100 — should lose time priority
        _engine.ProcessModify(new ModifyOrderCommand
        {
            OrderId = 1, NewPrice = 100.00m
        });
        DrainEvents();

        // Order 1 should be at price 100, order 2 still at 99
        Assert.True(_engine.Book.ActiveOrders.ContainsKey(1));
        Assert.True(_engine.Book.Bids.ContainsKey(100.00m));
        Assert.True(_engine.Book.Bids.ContainsKey(99.00m));
    }

    [Fact]
    public void ModifyQtyDecrease_PreservesTimePriority()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 20, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "B"
        });

        _events.Clear();

        // Reduce order 1 quantity from 20 to 10
        _engine.ProcessModify(new ModifyOrderCommand
        {
            OrderId = 1, NewQuantity = 10
        });
        DrainEvents();

        // Order 1 should still be first in queue at 99
        var level = _engine.Book.Bids[99.00m];
        Assert.Equal(1, level.Queue.First!.Value.OrderId);
        Assert.Equal(20, level.TotalQuantity); // 10 + 10
    }

    // ── FIFO Priority Tests ────────────────────────────────────────────────

    [Fact]
    public void FIFOPriority_EarlierOrderMatchedFirst()
    {
        // Rest two asks at same price
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "B"
        });

        _events.Clear();

        // Buy 5 — should match order 1 first (FIFO)
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 3, Side = Side.Buy, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5, ParticipantId = "C"
        });
        DrainEvents();

        var trades = GetEvents<TradeExecuted>();
        Assert.Single(trades);
        Assert.Equal(1, trades[0].PassiveOrderId); // order 1 matched first

        // Order 2 still resting
        Assert.True(_engine.Book.ActiveOrders.ContainsKey(2));
    }

    // ── L2 Snapshot Tests ──────────────────────────────────────────────────

    [Fact]
    public void L2Snapshot_ReflectsBookState()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 98.00m, Quantity = 20, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 3, Side = Side.Sell, Type = OrderType.Limit,
            Price = 101.00m, Quantity = 15, ParticipantId = "B"
        });

        var snapshot = _engine.GetL2Snapshot();

        Assert.Equal(2, snapshot.Bids.Length);
        Assert.Equal(99.00m, snapshot.Bids[0].Price);  // best bid
        Assert.Equal(10, snapshot.Bids[0].Quantity);
        Assert.Equal(98.00m, snapshot.Bids[1].Price);
        Assert.Equal(20, snapshot.Bids[1].Quantity);

        Assert.Single(snapshot.Asks);
        Assert.Equal(101.00m, snapshot.Asks[0].Price);  // best ask
        Assert.Equal(15, snapshot.Asks[0].Quantity);

        Assert.Equal(2.00m, snapshot.Spread);    // 101 - 99
        Assert.Equal(100.00m, snapshot.MidPrice); // (99 + 101) / 2
    }

    // ── Max Order Size ─────────────────────────────────────────────────────

    [Fact]
    public void MaxOrderSize_Exceeded_Rejected()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 200_000, ParticipantId = "A"
        });
        DrainEvents();

        var rejected = GetEvents<OrderRejected>();
        Assert.Single(rejected);
        Assert.Contains("exceeds max", rejected[0].Reason);
    }

    // ── Deterministic Replay ────────────────────────────────────────────────

    [Fact]
    public void DeterministicReplay_IdenticalInputProducesConsistentOutput()
    {
        // Run the same sequence twice and verify structural consistency
        var results1 = RunSequence();
        var results2 = RunSequence();

        // Same number of events
        Assert.Equal(results1.Count, results2.Count);

        // Same event types in same order
        for (int i = 0; i < results1.Count; i++)
        {
            Assert.Equal(results1[i].GetType(), results2[i].GetType());
        }
    }

    private List<IOrderBookEvent> RunSequence()
    {
        var engine = new Core.MatchingEngine(new Risk.RiskConfig
        {
            MaxOrderSize = 100_000,
            PriceCollarPercent = 0,
            SelfTradePreventionEnabled = false
        });

        // Deterministic sequence
        engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 10, ParticipantId = "A"
        });
        engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Sell, Type = OrderType.Limit,
            Price = 101.00m, Quantity = 5, ParticipantId = "A"
        });
        engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 3, Side = Side.Buy, Type = OrderType.Limit,
            Price = 101.00m, Quantity = 12, ParticipantId = "B"
        });
        engine.ProcessCancel(new CancelOrderCommand { OrderId = 2 }); // cancel any remaining

        var events = new List<IOrderBookEvent>();
        while (engine.Events.TryRead(out var evt))
        {
            events.Add(evt);
        }
        return events;
    }

    // ── Invariant: Spread ≥ 0 ──────────────────────────────────────────────

    [Fact]
    public void Invariant_SpreadNeverNegative()
    {
        // Submit interleaving orders
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Sell, Type = OrderType.Limit,
            Price = 101.00m, Quantity = 10, ParticipantId = "B"
        });

        var snapshot = _engine.GetL2Snapshot();
        Assert.True(snapshot.Spread >= 0, $"Spread was {snapshot.Spread}");

        if (_engine.Book.BestBidPrice.HasValue && _engine.Book.BestAskPrice.HasValue)
        {
            Assert.True(_engine.Book.BestBidPrice.Value < _engine.Book.BestAskPrice.Value);
        }
    }

    // ── Invariant: Level TotalQuantity consistency ──────────────────────────

    [Fact]
    public void Invariant_LevelTotalQuantityConsistent()
    {
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 10, ParticipantId = "A"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 20, ParticipantId = "B"
        });
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 3, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.00m, Quantity = 15, ParticipantId = "C"
        });

        // Cancel one
        _engine.ProcessCancel(new CancelOrderCommand { OrderId = 2 });

        var level = _engine.Book.Bids[99.00m];
        long sumFromOrders = level.Queue.Sum(o => o.RemainingQuantity);
        Assert.Equal(sumFromOrders, level.TotalQuantity);
        Assert.Equal(25, level.TotalQuantity); // 10 + 15
    }
}
