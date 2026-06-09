namespace MatchingEngine.Events;

/// <summary>
/// Emitted when an order is partially filled. The order remains active with reduced remaining quantity.
/// </summary>
public readonly record struct OrderPartiallyFilled(
    long OrderId,
    long FilledQty,
    long RemainingQty,
    long TradeId,
    long Timestamp
) : IOrderBookEvent;
