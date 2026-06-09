namespace MatchingEngine.Agents;

/// <summary>
/// Configuration for the market making agent.
/// </summary>
public sealed class MarketMakerConfig
{
    /// <summary>
    /// Half-spread to quote around mid-price (in price units). Default: 0.05.
    /// </summary>
    public decimal HalfSpread { get; init; } = 0.05m;

    /// <summary>
    /// Quantity to quote on each side. Default: 100.
    /// </summary>
    public long QuoteSize { get; init; } = 100;

    /// <summary>
    /// Maximum inventory (long or short) before the agent skews quotes. Default: 500.
    /// </summary>
    public long MaxInventory { get; init; } = 500;

    /// <summary>
    /// Inventory at which the agent stops quoting on the side that would increase exposure. Default: 1000.
    /// </summary>
    public long HardInventoryLimit { get; init; } = 1000;

    /// <summary>
    /// Inventory skew factor: how much to shift quotes per unit of inventory.
    /// Positive inventory → lower bid/ask (push toward selling). Default: 0.0001.
    /// </summary>
    public decimal InventorySkewFactor { get; init; } = 0.0001m;

    /// <summary>
    /// OFI threshold at which the agent pulls quotes on the adverse side.
    /// |OFI| > this → adverse selection risk too high. Default: 0.6.
    /// </summary>
    public double OFIQuotePullThreshold { get; init; } = 0.6;

    /// <summary>
    /// VPIN threshold at which the agent widens spreads or pulls quotes entirely. Default: 0.7.
    /// </summary>
    public double VPINQuotePullThreshold { get; init; } = 0.7;

    /// <summary>
    /// Participant ID for this market maker's orders. Default: "MM".
    /// </summary>
    public string ParticipantId { get; init; } = "MM";

    /// <summary>
    /// Minimum spread to maintain even under inventory pressure. Default: 0.01.
    /// </summary>
    public decimal MinSpread { get; init; } = 0.01m;
}
