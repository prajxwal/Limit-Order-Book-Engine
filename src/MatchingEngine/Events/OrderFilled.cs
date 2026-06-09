namespace MatchingEngine.Events;

/// <summary>
/// Emitted when an order is completely filled. The order is removed from active orders.
/// </summary>
public readonly record struct OrderFilled(
    long OrderId,
    long TradeId,
    long Timestamp
) : IOrderBookEvent;
