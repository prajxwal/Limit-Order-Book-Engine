using MatchingEngine.Core;

namespace MatchingEngine.Events;

/// <summary>
/// Emitted when an order passes pre-trade risk checks and is accepted into the book.
/// </summary>
public readonly record struct OrderAccepted(
    long OrderId,
    Side Side,
    OrderType Type,
    decimal Price,
    long Quantity,
    long Timestamp
) : IOrderBookEvent;
