namespace MatchingEngine.Core;

/// <summary>
/// A single price level in the order book. Maintains a FIFO queue of orders via
/// <see cref="LinkedList{T}"/> and an incrementally-updated aggregate quantity.
/// 
/// <para><b>Why LinkedList, not Queue&lt;T&gt;:</b>
/// Queue&lt;T&gt; has no O(1) arbitrary removal — cancelling an order mid-queue requires O(n) scan.
/// LinkedList + stored LinkedListNode gives O(1) enqueue, dequeue, <em>and</em> cancel.</para>
/// </summary>
public sealed class PriceLevel
{
    public decimal Price { get; }
    public long TotalQuantity { get; private set; }
    public LinkedList<Order> Queue { get; } = new();
    public int OrderCount => Queue.Count;
    public bool IsEmpty => Queue.Count == 0;

    public PriceLevel(decimal price)
    {
        Price = price;
    }

    /// <summary>
    /// Appends an order to the back of the FIFO queue. O(1).
    /// Sets the order's <see cref="Order.Node"/> self-reference for future O(1) removal.
    /// </summary>
    public void AddOrder(Order order)
    {
        var node = Queue.AddLast(order);
        order.Node = node;
        TotalQuantity += order.RemainingQuantity;
    }

    /// <summary>
    /// Removes an order from the queue using its stored node reference. O(1).
    /// </summary>
    public void RemoveOrder(Order order)
    {
        if (order.Node is not null && order.Node.List == Queue)
        {
            Queue.Remove(order.Node);
            TotalQuantity -= order.RemainingQuantity;
            order.Node = null;
        }
    }

    /// <summary>
    /// Decrements TotalQuantity by the given fill amount. 
    /// Called during matching to keep the aggregate in sync without a full recomputation.
    /// </summary>
    public void DecrementQuantity(long fillQty)
    {
        TotalQuantity -= fillQty;
    }
}
