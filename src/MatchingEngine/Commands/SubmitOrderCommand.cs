using MatchingEngine.Core;

namespace MatchingEngine.Commands;

/// <summary>
/// Command to submit a new order to the matching engine.
/// </summary>
public sealed class SubmitOrderCommand : IOrderCommand
{
    public long OrderId { get; init; }
    public string ParticipantId { get; init; } = string.Empty;
    public Side Side { get; init; }
    public OrderType Type { get; init; }
    public decimal Price { get; init; }
    public long Quantity { get; init; }
}
