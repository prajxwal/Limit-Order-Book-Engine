namespace MatchingEngine.Core;

/// <summary>
/// Central limit order book holding bid and ask sides as sorted price-level maps.
/// 
/// <para><b>Why SortedDictionary, not SortedList:</b>
/// SortedDictionary gives O(log n) insert/delete via red-black tree.
/// SortedList has O(n) insert/delete due to array shifting. Price levels are sparse;
/// SortedDictionary degrades gracefully.</para>
/// </summary>
public sealed class OrderBook
{
    /// <summary>
    /// Bid levels sorted in descending order (highest price = best bid = first).
    /// </summary>
    public SortedDictionary<decimal, PriceLevel> Bids { get; }
        = new(Comparer<decimal>.Create((x, y) => y.CompareTo(x)));

    /// <summary>
    /// Ask levels sorted in ascending order (lowest price = best ask = first).
    /// </summary>
    public SortedDictionary<decimal, PriceLevel> Asks { get; } = new();

    /// <summary>
    /// O(1) lookup of any active (resting or partially filled) order by OrderId.
    /// </summary>
    public Dictionary<long, Order> ActiveOrders { get; } = new();

    /// <summary>
    /// Returns the opposing side for a given order side (bids for sell, asks for buy).
    /// </summary>
    public SortedDictionary<decimal, PriceLevel> GetOpposingSide(Side side)
        => side == Side.Buy ? Asks : Bids;

    /// <summary>
    /// Returns the same side for a given order side (bids for buy, asks for sell).
    /// </summary>
    public SortedDictionary<decimal, PriceLevel> GetSameSide(Side side)
        => side == Side.Buy ? Bids : Asks;

    /// <summary>
    /// Gets an existing price level or creates a new one. O(log n).
    /// </summary>
    public PriceLevel GetOrCreateLevel(SortedDictionary<decimal, PriceLevel> side, decimal price)
    {
        if (!side.TryGetValue(price, out var level))
        {
            level = new PriceLevel(price);
            side[price] = level;
        }
        return level;
    }

    /// <summary>
    /// Removes a price level if it has no remaining orders. O(log n).
    /// </summary>
    public void RemoveLevelIfEmpty(SortedDictionary<decimal, PriceLevel> side, decimal price)
    {
        if (side.TryGetValue(price, out var level) && level.IsEmpty)
        {
            side.Remove(price);
        }
    }

    /// <summary>
    /// Rests an order on its own side of the book at its price.
    /// </summary>
    public void RestOrder(Order order)
    {
        var side = GetSameSide(order.Side);
        var level = GetOrCreateLevel(side, order.Price);
        level.AddOrder(order);
        ActiveOrders[order.OrderId] = order;
    }

    /// <summary>
    /// Removes an order from the book entirely. Returns true if found and removed.
    /// </summary>
    public bool TryRemoveOrder(long orderId, out Order? order)
    {
        if (!ActiveOrders.TryGetValue(orderId, out order))
            return false;

        ActiveOrders.Remove(orderId);

        var side = GetSameSide(order.Side);
        if (side.TryGetValue(order.Price, out var level))
        {
            level.RemoveOrder(order);
            RemoveLevelIfEmpty(side, order.Price);
        }

        return true;
    }

    /// <summary>
    /// Returns the best bid price, or null if no bids exist.
    /// </summary>
    public decimal? BestBidPrice
    {
        get
        {
            using var enumerator = Bids.GetEnumerator();
            return enumerator.MoveNext() ? enumerator.Current.Key : null;
        }
    }

    /// <summary>
    /// Returns the best ask price, or null if no asks exist.
    /// </summary>
    public decimal? BestAskPrice
    {
        get
        {
            using var enumerator = Asks.GetEnumerator();
            return enumerator.MoveNext() ? enumerator.Current.Key : null;
        }
    }
}
