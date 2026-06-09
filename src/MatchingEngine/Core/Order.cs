using Microsoft.Extensions.ObjectPool;

namespace MatchingEngine.Core;

/// <summary>
/// Represents a single order in the limit order book.
/// Mutable for in-place fill updates. Pooled via <see cref="ObjectPool{T}"/> to eliminate
/// GC pressure on the hot path.
/// </summary>
public sealed class Order : IResettable
{
    public long OrderId;
    public string ParticipantId = string.Empty;
    public Side Side;
    public OrderType Type;
    public decimal Price;
    public long Quantity;
    public long FilledQuantity;
    public long RemainingQuantity => Quantity - FilledQuantity;
    public OrderStatus Status;
    public long Timestamp; // Stopwatch.GetTimestamp() — monotonic, sub-µs

    /// <summary>
    /// Self-reference into the <see cref="PriceLevel"/> LinkedList for O(1) removal on cancel.
    /// </summary>
    public LinkedListNode<Order>? Node;

    public bool TryReset()
    {
        OrderId = 0;
        ParticipantId = string.Empty;
        Side = default;
        Type = default;
        Price = 0m;
        Quantity = 0;
        FilledQuantity = 0;
        Status = default;
        Timestamp = 0;
        Node = null;
        return true;
    }
}

public enum Side : byte
{
    Buy = 0,
    Sell = 1
}

public enum OrderType : byte
{
    Limit = 0,
    Market = 1,
    IOC = 2,  // Immediate or Cancel
    FOK = 3   // Fill or Kill
}

public enum OrderStatus : byte
{
    Submitted = 0,
    Accepted = 1,
    PartiallyFilled = 2,
    Filled = 3,
    Cancelled = 4,
    Rejected = 5
}
