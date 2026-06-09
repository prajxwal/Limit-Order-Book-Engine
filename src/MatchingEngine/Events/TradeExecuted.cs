namespace MatchingEngine.Events;

/// <summary>
/// Emitted for each fill. References both the aggressive (incoming) and passive (resting) order IDs.
/// Trade executes at the passive order's price (price improvement for the aggressor).
/// </summary>
public readonly record struct TradeExecuted(
    long TradeId,
    decimal Price,
    long Quantity,
    long AggressorOrderId,
    long PassiveOrderId,
    long Timestamp
) : IOrderBookEvent;
