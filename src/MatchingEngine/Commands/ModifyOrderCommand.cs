namespace MatchingEngine.Commands;

/// <summary>
/// Command to modify (cancel/replace) a resting order.
/// If price changes, the order loses time priority (re-queued).
/// If only quantity decreases, the order preserves time priority.
/// </summary>
public sealed class ModifyOrderCommand : IOrderCommand
{
    public long OrderId { get; init; }
    public decimal? NewPrice { get; init; }
    public long? NewQuantity { get; init; }
}
