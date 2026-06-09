using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.ObjectPool;
using MatchingEngine.Commands;
using MatchingEngine.Events;
using MatchingEngine.MarketData;
using MatchingEngine.Risk;

namespace MatchingEngine.Core;

/// <summary>
/// High-performance, single-threaded limit order book matching engine.
/// 
/// <para>All order operations are dispatched through a <see cref="Channel{T}"/> (bounded, single-reader).
/// External threads enqueue commands; the engine loop processes them serially on a dedicated thread.
/// This gives lock-free ingestion with deterministic serial execution — the same model used by LMAX Disruptor.</para>
/// 
/// <para><b>Threading model:</b></para>
/// <code>
/// External Thread(s)
///     │  Channel&lt;IOrderCommand&gt; (bounded, 65536)
///     ▼
/// Engine Loop Thread (single reader)
///     ├── DequeueCommand()
///     ├── RunPreTradeChecks()
///     ├── Match() / Rest()
///     └── Publish events → Channel&lt;IOrderBookEvent&gt;
///                               │
///                     Subscriber Thread(s)
/// </code>
/// </summary>
public sealed class MatchingEngine : IDisposable
{
    private readonly OrderBook _book;
    private readonly PreTradeRiskChecker _riskChecker;
    private readonly RiskConfig _riskConfig;
    private readonly ObjectPool<Order> _orderPool;
    private readonly MarketDataFeed _marketDataFeed;

    private readonly Channel<IOrderCommand> _commandChannel;
    private readonly Channel<IOrderBookEvent> _eventChannel;

    private long _nextTradeId;
    private decimal _lastTradePrice;
    private long _lastTradeQty;
    private Task? _engineTask;
    private CancellationTokenSource? _cts;

    /// <summary>
    /// Reader for subscribing to order book events.
    /// </summary>
    public ChannelReader<IOrderBookEvent> Events => _eventChannel.Reader;

    /// <summary>
    /// Direct access to the order book for testing/inspection.
    /// </summary>
    public OrderBook Book => _book;

    public MatchingEngine(RiskConfig? riskConfig = null, int commandBufferSize = 65536, int marketDataDepth = 10)
    {
        _riskConfig = riskConfig ?? new RiskConfig();
        _book = new OrderBook();
        _riskChecker = new PreTradeRiskChecker(_riskConfig);
        _marketDataFeed = new MarketDataFeed(marketDataDepth);

        _orderPool = new DefaultObjectPool<Order>(new DefaultPooledObjectPolicy<Order>(), 4096);

        _commandChannel = Channel.CreateBounded<IOrderCommand>(new BoundedChannelOptions(commandBufferSize)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        _eventChannel = Channel.CreateUnbounded<IOrderBookEvent>(new UnboundedChannelOptions
        {
            SingleWriter = true,
            SingleReader = false
        });
    }

    /// <summary>
    /// Starts the engine loop on a dedicated thread.
    /// </summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _engineTask = Task.Factory.StartNew(
            () => EngineLoop(_cts.Token),
            _cts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        ).Unwrap();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops the engine loop and completes the event channel.
    /// </summary>
    public async Task StopAsync()
    {
        _commandChannel.Writer.TryComplete();
        if (_cts is not null)
        {
            await _cts.CancelAsync();
        }
        if (_engineTask is not null)
        {
            try { await _engineTask; } catch (OperationCanceledException) { }
        }
        _eventChannel.Writer.TryComplete();
    }

    // ── Public API ──────────────────────────────────────────────────────────

    /// <summary>
    /// Enqueues a submit order command. Returns when the command is accepted into the buffer.
    /// </summary>
    public ValueTask SubmitAsync(SubmitOrderCommand cmd)
        => _commandChannel.Writer.WriteAsync(cmd);

    /// <summary>
    /// Enqueues a cancel order command.
    /// </summary>
    public ValueTask CancelAsync(CancelOrderCommand cmd)
        => _commandChannel.Writer.WriteAsync(cmd);

    /// <summary>
    /// Enqueues a modify (cancel/replace) order command.
    /// </summary>
    public ValueTask ModifyAsync(ModifyOrderCommand cmd)
        => _commandChannel.Writer.WriteAsync(cmd);

    // ── Synchronous API (for direct single-threaded use / testing) ──────────

    /// <summary>
    /// Processes a submit command synchronously. For direct single-threaded use, testing, and benchmarks.
    /// </summary>
    public void ProcessSubmit(SubmitOrderCommand cmd)
    {
        var order = _orderPool.Get();
        order.OrderId = cmd.OrderId;
        order.ParticipantId = cmd.ParticipantId;
        order.Side = cmd.Side;
        order.Type = cmd.Type;
        order.Price = cmd.Price;
        order.Quantity = cmd.Quantity;
        order.FilledQuantity = 0;
        order.Status = OrderStatus.Submitted;
        order.Timestamp = Stopwatch.GetTimestamp();

        // Pre-trade risk checks
        var (passed, reason) = _riskChecker.Check(order, _book.ActiveOrders, _lastTradePrice);
        if (!passed)
        {
            order.Status = OrderStatus.Rejected;
            Publish(new OrderRejected(order.OrderId, reason!, Stopwatch.GetTimestamp()));
            _orderPool.Return(order);
            return;
        }

        order.Status = OrderStatus.Accepted;
        Publish(new OrderAccepted(order.OrderId, order.Side, order.Type, order.Price, order.Quantity, Stopwatch.GetTimestamp()));

        switch (order.Type)
        {
            case OrderType.Limit:
                MatchLimitOrder(order);
                break;
            case OrderType.Market:
                MatchMarketOrder(order);
                break;
            case OrderType.IOC:
                MatchIOCOrder(order);
                break;
            case OrderType.FOK:
                MatchFOKOrder(order);
                break;
        }

        PublishBookUpdated();
    }

    /// <summary>
    /// Processes a cancel command synchronously.
    /// </summary>
    public void ProcessCancel(CancelOrderCommand cmd)
    {
        CancelOrder(cmd.OrderId, "User requested cancellation");
        PublishBookUpdated();
    }

    /// <summary>
    /// Processes a modify command synchronously.
    /// </summary>
    public void ProcessModify(ModifyOrderCommand cmd)
    {
        ModifyOrder(cmd);
        PublishBookUpdated();
    }

    // ── Engine Loop ─────────────────────────────────────────────────────────

    private async Task EngineLoop(CancellationToken ct)
    {
        await foreach (var command in _commandChannel.Reader.ReadAllAsync(ct))
        {
            switch (command)
            {
                case SubmitOrderCommand submit:
                    ProcessSubmit(submit);
                    break;
                case CancelOrderCommand cancel:
                    ProcessCancel(cancel);
                    break;
                case ModifyOrderCommand modify:
                    ProcessModify(modify);
                    break;
            }
        }
    }

    // ── Matching Logic ──────────────────────────────────────────────────────

    private void MatchLimitOrder(Order order)
    {
        var opposingSide = _book.GetOpposingSide(order.Side);

        while (order.RemainingQuantity > 0 && opposingSide.Count > 0)
        {
            var bestLevel = GetFirstLevel(opposingSide);
            if (bestLevel is null) break;

            // Price check: can the incoming order trade at this level?
            if (order.Side == Side.Buy && order.Price < bestLevel.Price) break;
            if (order.Side == Side.Sell && order.Price > bestLevel.Price) break;

            MatchAtLevel(order, bestLevel);

            if (bestLevel.IsEmpty)
            {
                opposingSide.Remove(bestLevel.Price);
            }
        }

        // Rest any remaining quantity
        if (order.RemainingQuantity > 0)
        {
            order.Status = order.FilledQuantity > 0 ? OrderStatus.PartiallyFilled : OrderStatus.Accepted;
            _book.RestOrder(order);
        }
    }

    private void MatchMarketOrder(Order order)
    {
        // Market order: use extreme price to match against everything available
        order.Price = order.Side == Side.Buy ? decimal.MaxValue : decimal.MinValue;

        var opposingSide = _book.GetOpposingSide(order.Side);

        while (order.RemainingQuantity > 0 && opposingSide.Count > 0)
        {
            var bestLevel = GetFirstLevel(opposingSide);
            if (bestLevel is null) break;

            MatchAtLevel(order, bestLevel);

            if (bestLevel.IsEmpty)
            {
                opposingSide.Remove(bestLevel.Price);
            }
        }

        // Cancel any residual (market orders never rest)
        if (order.RemainingQuantity > 0)
        {
            order.Status = OrderStatus.Cancelled;
            Publish(new OrderCancelled(order.OrderId, "Market order residual cancelled", Stopwatch.GetTimestamp()));
            _orderPool.Return(order);
        }
    }

    private void MatchIOCOrder(Order order)
    {
        // IOC: match as much as possible, cancel residual (never rests)
        var opposingSide = _book.GetOpposingSide(order.Side);

        while (order.RemainingQuantity > 0 && opposingSide.Count > 0)
        {
            var bestLevel = GetFirstLevel(opposingSide);
            if (bestLevel is null) break;

            if (order.Side == Side.Buy && order.Price < bestLevel.Price) break;
            if (order.Side == Side.Sell && order.Price > bestLevel.Price) break;

            MatchAtLevel(order, bestLevel);

            if (bestLevel.IsEmpty)
            {
                opposingSide.Remove(bestLevel.Price);
            }
        }

        // Cancel residual
        if (order.RemainingQuantity > 0)
        {
            order.Status = OrderStatus.Cancelled;
            Publish(new OrderCancelled(order.OrderId, "IOC residual cancelled", Stopwatch.GetTimestamp()));
            _orderPool.Return(order);
        }
    }

    private void MatchFOKOrder(Order order)
    {
        // FOK: pre-scan to verify full fill is possible
        long available = ComputeAvailableLiquidity(order.Side, order.Price);
        if (available < order.Quantity)
        {
            order.Status = OrderStatus.Rejected;
            Publish(new OrderRejected(order.OrderId,
                $"FOK: insufficient liquidity ({available} available, {order.Quantity} required)",
                Stopwatch.GetTimestamp()));
            _orderPool.Return(order);
            return;
        }

        // Full liquidity confirmed — execute as a limit order (guaranteed to fill completely)
        MatchLimitOrder(order);
    }

    /// <summary>
    /// Matches an aggressive order against all passive orders at a given price level (FIFO).
    /// Trade executes at the passive order's price (price improvement for the aggressor).
    /// </summary>
    private void MatchAtLevel(Order aggressor, PriceLevel level)
    {
        var node = level.Queue.First;

        while (node is not null && aggressor.RemainingQuantity > 0)
        {
            var passive = node.Value;
            var nextNode = node.Next; // save reference before potential removal

            // Self-trade prevention: cancel aggressive order
            if (_riskConfig.SelfTradePreventionEnabled &&
                !string.IsNullOrEmpty(aggressor.ParticipantId) &&
                aggressor.ParticipantId == passive.ParticipantId)
            {
                aggressor.Status = OrderStatus.Cancelled;
                Publish(new OrderCancelled(aggressor.OrderId, "Self-trade prevention", Stopwatch.GetTimestamp()));
                _orderPool.Return(aggressor);
                return;
            }

            long fillQty = Math.Min(aggressor.RemainingQuantity, passive.RemainingQuantity);
            decimal tradePrice = passive.Price; // passive price wins

            long tradeId = Interlocked.Increment(ref _nextTradeId);

            // Update fill quantities
            aggressor.FilledQuantity += fillQty;
            passive.FilledQuantity += fillQty;
            level.DecrementQuantity(fillQty);

            // Update last trade price
            _lastTradePrice = tradePrice;
            _lastTradeQty = fillQty;

            // Emit trade event
            Publish(new TradeExecuted(tradeId, tradePrice, fillQty, aggressor.OrderId, passive.OrderId, Stopwatch.GetTimestamp()));

            // Emit fill events for passive order
            if (passive.RemainingQuantity == 0)
            {
                passive.Status = OrderStatus.Filled;
                Publish(new OrderFilled(passive.OrderId, tradeId, Stopwatch.GetTimestamp()));
                level.Queue.Remove(node);
                passive.Node = null;
                _book.ActiveOrders.Remove(passive.OrderId);
                _orderPool.Return(passive);
            }
            else
            {
                passive.Status = OrderStatus.PartiallyFilled;
                Publish(new OrderPartiallyFilled(passive.OrderId, fillQty, passive.RemainingQuantity, tradeId, Stopwatch.GetTimestamp()));
            }

            // Emit fill events for aggressive order
            if (aggressor.RemainingQuantity == 0)
            {
                aggressor.Status = OrderStatus.Filled;
                Publish(new OrderFilled(aggressor.OrderId, tradeId, Stopwatch.GetTimestamp()));
                _orderPool.Return(aggressor);
            }
            else
            {
                aggressor.Status = OrderStatus.PartiallyFilled;
                Publish(new OrderPartiallyFilled(aggressor.OrderId, fillQty, aggressor.RemainingQuantity, tradeId, Stopwatch.GetTimestamp()));
            }

            node = nextNode;
        }
    }

    // ── Cancel / Modify ─────────────────────────────────────────────────────

    private void CancelOrder(long orderId, string reason)
    {
        if (_book.TryRemoveOrder(orderId, out var order))
        {
            order!.Status = OrderStatus.Cancelled;
            Publish(new OrderCancelled(orderId, reason, Stopwatch.GetTimestamp()));
            _orderPool.Return(order);
        }
    }

    private void ModifyOrder(ModifyOrderCommand cmd)
    {
        if (!_book.ActiveOrders.TryGetValue(cmd.OrderId, out var existingOrder))
        {
            Publish(new OrderRejected(cmd.OrderId, "Order not found for modification", Stopwatch.GetTimestamp()));
            return;
        }

        bool priceChanged = cmd.NewPrice.HasValue && cmd.NewPrice.Value != existingOrder.Price;
        bool quantityDecreased = cmd.NewQuantity.HasValue && cmd.NewQuantity.Value < existingOrder.Quantity
                                  && !priceChanged;

        if (quantityDecreased)
        {
            // Quantity decrease only: preserve time priority (update in-place)
            long newQty = cmd.NewQuantity!.Value;
            if (newQty <= existingOrder.FilledQuantity)
            {
                // New quantity already filled — cancel the order
                CancelOrder(cmd.OrderId, "Modified quantity already filled");
                return;
            }

            long qtyDelta = existingOrder.Quantity - newQty;
            existingOrder.Quantity = newQty;

            // Update the price level's aggregate quantity
            var side = _book.GetSameSide(existingOrder.Side);
            if (side.TryGetValue(existingOrder.Price, out var level))
            {
                level.DecrementQuantity(qtyDelta);
            }

            Publish(new OrderCancelled(cmd.OrderId, $"Modified: quantity reduced to {newQty}", Stopwatch.GetTimestamp()));
        }
        else
        {
            // Price change or quantity increase: cancel and resubmit (loses time priority)
            _book.TryRemoveOrder(cmd.OrderId, out _);
            Publish(new OrderCancelled(cmd.OrderId, "Modified: re-queued with new parameters", Stopwatch.GetTimestamp()));

            var newCmd = new SubmitOrderCommand
            {
                OrderId = cmd.OrderId,
                ParticipantId = existingOrder.ParticipantId,
                Side = existingOrder.Side,
                Type = existingOrder.Type,
                Price = cmd.NewPrice ?? existingOrder.Price,
                Quantity = cmd.NewQuantity ?? existingOrder.Quantity
            };

            _orderPool.Return(existingOrder);
            ProcessSubmit(newCmd);
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Computes total available liquidity on the opposing side up to the specified price limit.
    /// Used by FOK orders to pre-validate that a complete fill is possible.
    /// </summary>
    private long ComputeAvailableLiquidity(Side side, decimal priceLimit)
    {
        var opposingSide = _book.GetOpposingSide(side);
        long total = 0;

        foreach (var kvp in opposingSide)
        {
            // Check if we've exceeded the price limit
            if (side == Side.Buy && kvp.Key > priceLimit) break;
            if (side == Side.Sell && kvp.Key < priceLimit) break;

            total += kvp.Value.TotalQuantity;
        }

        return total;
    }

    private static PriceLevel? GetFirstLevel(SortedDictionary<decimal, PriceLevel> side)
    {
        using var enumerator = side.GetEnumerator();
        return enumerator.MoveNext() ? enumerator.Current.Value : null;
    }

    private void Publish(IOrderBookEvent evt)
    {
        _eventChannel.Writer.TryWrite(evt);
    }

    private void PublishBookUpdated()
    {
        var snapshot = _marketDataFeed.GenerateL2Snapshot(_book, _lastTradePrice, _lastTradeQty);
        Publish(new BookUpdated(snapshot, Stopwatch.GetTimestamp()));
    }

    /// <summary>
    /// Generates an L2 market data snapshot on demand.
    /// </summary>
    public L2Snapshot GetL2Snapshot(int? depth = null)
        => _marketDataFeed.GenerateL2Snapshot(_book, _lastTradePrice, _lastTradeQty, depth);

    /// <summary>
    /// Generates an L3 snapshot for the specified side on demand.
    /// </summary>
    public List<(decimal Price, List<L3OrderInfo> Orders)> GetL3Snapshot(Side side)
        => _marketDataFeed.GenerateL3Snapshot(_book.GetSameSide(side));

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _commandChannel.Writer.TryComplete();
        _eventChannel.Writer.TryComplete();
    }
}
