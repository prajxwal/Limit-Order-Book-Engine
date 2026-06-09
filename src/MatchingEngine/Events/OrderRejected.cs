namespace MatchingEngine.Events;

/// <summary>
/// Emitted when an order is rejected during pre-trade risk checks.
/// </summary>
public readonly record struct OrderRejected(
    long OrderId,
    string Reason,
    long Timestamp
) : IOrderBookEvent;
