using MatchingEngine.Core;

namespace MatchingEngine.MarketData;

/// <summary>
/// Generates L2 and L3 market data snapshots from the order book.
/// </summary>
public sealed class MarketDataFeed
{
    private readonly int _defaultDepth;

    public MarketDataFeed(int defaultDepth = 10)
    {
        _defaultDepth = defaultDepth;
    }

    /// <summary>
    /// Generates an L2 (aggregated price/quantity) snapshot of the current book state.
    /// </summary>
    public L2Snapshot GenerateL2Snapshot(
        OrderBook book,
        decimal lastTradePrice,
        long lastTradeQty,
        int? depth = null)
    {
        int d = depth ?? _defaultDepth;

        var bids = TakeLevels(book.Bids, d);
        var asks = TakeLevels(book.Asks, d);

        decimal bestBid = bids.Length > 0 ? bids[0].Price : 0m;
        decimal bestAsk = asks.Length > 0 ? asks[0].Price : 0m;

        decimal spread = (bestBid > 0 && bestAsk > 0) ? bestAsk - bestBid : 0m;
        decimal midPrice = (bestBid > 0 && bestAsk > 0) ? (bestBid + bestAsk) / 2m : 0m;

        return new L2Snapshot(
            Bids: bids,
            Asks: asks,
            Spread: spread,
            MidPrice: midPrice,
            LastTradePrice: lastTradePrice,
            LastTradeQty: lastTradeQty,
            Depth: d
        );
    }

    /// <summary>
    /// Generates an L3 snapshot: full resting order details per price level, ordered by arrival time.
    /// Returns a list of (Price, Orders[]) tuples for the specified side.
    /// </summary>
    public List<(decimal Price, List<L3OrderInfo> Orders)> GenerateL3Snapshot(
        SortedDictionary<decimal, PriceLevel> side)
    {
        var result = new List<(decimal, List<L3OrderInfo>)>();

        foreach (var kvp in side)
        {
            var orders = new List<L3OrderInfo>();
            foreach (var order in kvp.Value.Queue)
            {
                orders.Add(new L3OrderInfo(
                    order.OrderId,
                    order.ParticipantId,
                    order.RemainingQuantity,
                    order.Timestamp
                ));
            }
            result.Add((kvp.Key, orders));
        }

        return result;
    }

    private static PriceLevelInfo[] TakeLevels(SortedDictionary<decimal, PriceLevel> side, int count)
    {
        var result = new PriceLevelInfo[Math.Min(count, side.Count)];
        int i = 0;
        foreach (var kvp in side)
        {
            if (i >= count) break;
            result[i++] = new PriceLevelInfo(kvp.Key, kvp.Value.TotalQuantity);
        }
        return result;
    }
}

/// <summary>
/// Individual order info for L3 (full depth) market data.
/// </summary>
public readonly record struct L3OrderInfo(
    long OrderId,
    string ParticipantId,
    long RemainingQuantity,
    long Timestamp
);
