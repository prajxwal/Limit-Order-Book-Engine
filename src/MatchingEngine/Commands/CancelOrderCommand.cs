namespace MatchingEngine.Commands;

/// <summary>
/// Command to cancel a resting order by its OrderId.
/// </summary>
public sealed class CancelOrderCommand : IOrderCommand
{
    public long OrderId { get; init; }
}
