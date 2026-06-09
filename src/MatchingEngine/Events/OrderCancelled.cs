namespace MatchingEngine.Events;

/// <summary>
/// Emitted when an order is cancelled (by user request, IOC/Market residual, or self-trade prevention).
/// </summary>
public readonly record struct OrderCancelled(
    long OrderId,
    string Reason,
    long Timestamp
) : IOrderBookEvent;
