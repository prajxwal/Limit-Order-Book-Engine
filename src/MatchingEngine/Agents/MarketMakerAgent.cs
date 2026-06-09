using MatchingEngine.Analytics;
using MatchingEngine.Commands;
using MatchingEngine.Core;
using MatchingEngine.Events;

namespace MatchingEngine.Agents;

/// <summary>
/// A market making agent that quotes bid/ask around mid-price,
/// manages inventory risk via quote skewing, and pulls quotes when
/// microstructure signals (OFI, VPIN) indicate adverse selection.
/// 
/// <para><b>Strategy:</b></para>
/// <list type="number">
///   <item>Compute theoretical mid-price from best bid/ask.</item>
///   <item>Skew quotes based on inventory: positive inventory → lower quotes to sell more.</item>
///   <item>If |OFI| exceeds threshold → pull quotes on the adverse side.</item>
///   <item>If VPIN exceeds threshold → widen spread or pull all quotes.</item>
///   <item>Respect hard inventory limits → stop quoting on the side that increases exposure.</item>
/// </list>
/// 
/// <para>The agent uses synchronous engine APIs for simplicity — in production,
/// commands would be dispatched via the async Channel API.</para>
/// </summary>
public sealed class MarketMakerAgent
{
    private readonly Core.MatchingEngine _engine;
    private readonly MicrostructureAnalytics _analytics;
    private readonly MarketMakerConfig _config;
    private long _nextOrderId;

    /// <summary>
    /// Statistics for this market maker.
    /// </summary>
    public MarketMakerStats Stats { get; } = new();

    /// <summary>
    /// Current bid order ID (0 if no bid resting).
    /// </summary>
    public long CurrentBidOrderId { get; private set; }

    /// <summary>
    /// Current ask order ID (0 if no ask resting).
    /// </summary>
    public long CurrentAskOrderId { get; private set; }

    /// <summary>
    /// Whether quotes are currently pulled.
    /// </summary>
    public bool QuotesPulled { get; private set; }

    /// <summary>
    /// Reason quotes were last pulled (if applicable).
    /// </summary>
    public string? PullReason { get; private set; }

    public MarketMakerAgent(
        Core.MatchingEngine engine,
        MicrostructureAnalytics analytics,
        MarketMakerConfig? config = null,
        long startingOrderId = 1_000_000)
    {
        _engine = engine;
        _analytics = analytics;
        _config = config ?? new MarketMakerConfig();
        _nextOrderId = startingOrderId;
    }

    /// <summary>
    /// Main tick: evaluate current market state and update quotes.
    /// Call this after each book update.
    /// </summary>
    public QuoteDecision Tick()
    {
        var snapshot = _engine.GetL2Snapshot();
        var signals = _analytics.CurrentSnapshot;

        // Need a valid two-sided market
        if (snapshot.Bids.Length == 0 || snapshot.Asks.Length == 0)
        {
            return new QuoteDecision(QuoteAction.NoMarket, 0, 0, 0, 0, "No two-sided market");
        }

        decimal bestBid = snapshot.Bids[0].Price;
        decimal bestAsk = snapshot.Asks[0].Price;
        decimal mid = (bestBid + bestAsk) / 2m;

        // Mark to market
        Stats.MarkToMarket(mid);

        // Check VPIN toxicity — pull all quotes
        if (signals.VPIN >= _config.VPINQuotePullThreshold && signals.VPINCompletedBuckets >= 5)
        {
            CancelAllQuotes();
            Stats.RecordQuotePull();
            QuotesPulled = true;
            PullReason = $"VPIN={signals.VPIN:F3} ≥ {_config.VPINQuotePullThreshold}";
            return new QuoteDecision(QuoteAction.PulledVPIN, mid, 0, 0, 0, PullReason);
        }

        // Compute inventory skew
        decimal inventorySkew = Stats.Inventory * _config.InventorySkewFactor;

        // Base quotes around mid
        decimal bidPrice = mid - _config.HalfSpread - inventorySkew;
        decimal askPrice = mid + _config.HalfSpread - inventorySkew;

        // Enforce minimum spread
        if (askPrice - bidPrice < _config.MinSpread)
        {
            bidPrice = mid - _config.MinSpread / 2m;
            askPrice = mid + _config.MinSpread / 2m;
        }

        // Round to 2 decimal places
        bidPrice = Math.Round(bidPrice, 2);
        askPrice = Math.Round(askPrice, 2);

        // Check OFI — pull quotes on adverse side
        bool pullBid = false;
        bool pullAsk = false;

        if (Math.Abs(signals.OFI) > _config.OFIQuotePullThreshold)
        {
            if (signals.OFI < -_config.OFIQuotePullThreshold)
            {
                // Strong selling pressure → pull bid (don't buy into a downturn)
                pullBid = true;
                Stats.RecordQuotePull();
            }
            else if (signals.OFI > _config.OFIQuotePullThreshold)
            {
                // Strong buying pressure → pull ask (don't sell into an upturn)
                pullAsk = true;
                Stats.RecordQuotePull();
            }
        }

        // Hard inventory limits
        if (Stats.Inventory >= _config.HardInventoryLimit)
            pullBid = true; // don't buy more
        if (Stats.Inventory <= -_config.HardInventoryLimit)
            pullAsk = true; // don't sell more

        // Soft inventory limits — stop quoting on the increasing side
        if (Stats.Inventory >= _config.MaxInventory)
            pullBid = true;
        if (Stats.Inventory <= -_config.MaxInventory)
            pullAsk = true;

        // Cancel existing quotes
        CancelAllQuotes();

        QuotesPulled = pullBid && pullAsk;
        PullReason = QuotesPulled ? "Both sides pulled" : null;

        // Place new quotes
        long bidQty = 0, askQty = 0;

        if (!pullBid && bidPrice > 0)
        {
            long bidId = ++_nextOrderId;
            _engine.ProcessSubmit(new SubmitOrderCommand
            {
                OrderId = bidId,
                ParticipantId = _config.ParticipantId,
                Side = Side.Buy,
                Type = OrderType.Limit,
                Price = bidPrice,
                Quantity = _config.QuoteSize
            });
            CurrentBidOrderId = bidId;
            bidQty = _config.QuoteSize;
        }

        if (!pullAsk && askPrice > 0)
        {
            long askId = ++_nextOrderId;
            _engine.ProcessSubmit(new SubmitOrderCommand
            {
                OrderId = askId,
                ParticipantId = _config.ParticipantId,
                Side = Side.Sell,
                Type = OrderType.Limit,
                Price = askPrice,
                Quantity = _config.QuoteSize
            });
            CurrentAskOrderId = askId;
            askQty = _config.QuoteSize;
        }

        var action = (pullBid, pullAsk) switch
        {
            (true, true) => QuoteAction.PulledBothSides,
            (true, false) => QuoteAction.PulledBid,
            (false, true) => QuoteAction.PulledAsk,
            _ => QuoteAction.Quoting
        };

        return new QuoteDecision(action, mid, bidPrice, askPrice, bidQty, askQty,
            $"Inv={Stats.Inventory}, OFI={signals.OFI:F3}, VPIN={signals.VPIN:F3}");
    }

    /// <summary>
    /// Called when one of the market maker's orders is filled.
    /// </summary>
    public void OnFill(long orderId, Side side, decimal price, long quantity)
    {
        Stats.RecordFill(side, price, quantity);

        if (orderId == CurrentBidOrderId) CurrentBidOrderId = 0;
        if (orderId == CurrentAskOrderId) CurrentAskOrderId = 0;
    }

    /// <summary>
    /// Cancels all outstanding quotes.
    /// </summary>
    public void CancelAllQuotes()
    {
        if (CurrentBidOrderId != 0)
        {
            _engine.ProcessCancel(new CancelOrderCommand { OrderId = CurrentBidOrderId });
            CurrentBidOrderId = 0;
        }
        if (CurrentAskOrderId != 0)
        {
            _engine.ProcessCancel(new CancelOrderCommand { OrderId = CurrentAskOrderId });
            CurrentAskOrderId = 0;
        }
    }
}

/// <summary>
/// Result of a market maker tick decision.
/// </summary>
public readonly record struct QuoteDecision(
    QuoteAction Action,
    decimal MidPrice,
    decimal BidPrice,
    decimal AskPrice,
    long BidQty,
    long AskQty,
    string? Reason = null
)
{
    // Constructor for no-quote scenarios
    public QuoteDecision(QuoteAction action, decimal mid, decimal bidPrice, decimal askPrice, long bidQty, string? reason)
        : this(action, mid, bidPrice, askPrice, bidQty, 0, reason) { }
}

public enum QuoteAction
{
    Quoting,
    PulledBid,
    PulledAsk,
    PulledBothSides,
    PulledVPIN,
    NoMarket
}
