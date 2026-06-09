namespace MatchingEngine.Risk;

/// <summary>
/// Configuration for pre-trade risk checks. All checks are evaluated synchronously
/// before an order enters the book. Rejection is O(1).
/// </summary>
public sealed class RiskConfig
{
    /// <summary>
    /// Maximum allowed order quantity. Orders exceeding this are rejected.
    /// </summary>
    public long MaxOrderSize { get; init; } = 1_000_000;

    /// <summary>
    /// Maximum percentage deviation from the last trade price for limit orders.
    /// Orders outside this collar are rejected. Default: 10% (0.10).
    /// Set to 0 to disable price collar checks.
    /// </summary>
    public decimal PriceCollarPercent { get; init; } = 0.10m;

    /// <summary>
    /// When enabled, the aggressive order is cancelled if it would match against
    /// an order from the same participant.
    /// </summary>
    public bool SelfTradePreventionEnabled { get; init; } = true;
}
