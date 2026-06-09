namespace MatchingEngine.Execution;

/// <summary>
/// Optimal execution schedule produced by the Almgren-Chriss model.
/// Contains per-period trade sizes, expected costs, and risk metrics.
/// </summary>
public readonly record struct ExecutionSchedule(
    AlmgrenChrissConfig Config,
    ExecutionPeriod[] Periods,
    double ExpectedTemporaryImpactCost,
    double ExpectedPermanentImpactCost,
    double ExpectedTotalCost,
    double ExecutionRisk,
    double EfficientFrontierLambda,
    double Kappa
)
{
    /// <summary>
    /// Returns a formatted summary of the execution schedule.
    /// </summary>
    public string ToSummary()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"═══ Almgren-Chriss Execution Schedule ═══");
        sb.AppendLine($"  Total Shares:      {Config.TotalShares:N0}");
        sb.AppendLine($"  Trading Horizon:   {Config.TradingHorizon:F2} time units");
        sb.AppendLine($"  Num Periods:       {Config.NumPeriods}");
        sb.AppendLine($"  Risk Aversion (λ): {Config.RiskAversion:E2}");
        sb.AppendLine($"  κ (urgency):       {Kappa:F4}");
        sb.AppendLine();
        sb.AppendLine($"  Expected Costs:");
        sb.AppendLine($"    Temporary Impact: {ExpectedTemporaryImpactCost:F2}");
        sb.AppendLine($"    Permanent Impact: {ExpectedPermanentImpactCost:F2}");
        sb.AppendLine($"    Total Cost:       {ExpectedTotalCost:F2}");
        sb.AppendLine($"    Execution Risk:   {ExecutionRisk:F2}");
        sb.AppendLine();
        sb.AppendLine($"  ┌────────┬───────────┬───────────┬──────────┬─────────┐");
        sb.AppendLine($"  │ Period │ TradeSize │ Holdings  │ Complete │  Impact │");
        sb.AppendLine($"  ├────────┼───────────┼───────────┼──────────┼─────────┤");

        foreach (var p in Periods)
        {
            sb.AppendLine($"  │ {p.PeriodIndex,6} │ {p.TradeSize,9:F1} │ {p.HoldingsAfter,9:F1} │ {p.PercentComplete,7:F1}% │ {p.EstimatedImpactCost,7:F2} │");
        }

        sb.AppendLine($"  └────────┴───────────┴───────────┴──────────┴─────────┘");
        return sb.ToString();
    }
}

/// <summary>
/// Details for a single execution period in the schedule.
/// </summary>
public readonly record struct ExecutionPeriod(
    int PeriodIndex,
    double StartTime,
    double EndTime,
    double TradeSize,
    double HoldingsAfter,
    double CumulativeTraded,
    double PercentComplete,
    double EstimatedImpactCost,
    double EstimatedRisk
);
