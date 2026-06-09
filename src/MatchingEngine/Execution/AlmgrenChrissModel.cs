namespace MatchingEngine.Execution;

/// <summary>
/// Almgren-Chriss optimal execution model.
/// 
/// <para>Computes the optimal trade schedule that minimizes the sum of:
/// <list type="bullet">
///   <item><b>Market impact cost</b>: temporary + permanent impact from trading.</item>
///   <item><b>Timing risk</b>: variance of execution cost due to price volatility.</item>
/// </list>
/// </para>
/// 
/// <para>The model trades off between executing quickly (lower timing risk, higher impact)
/// and executing slowly (lower impact, higher timing risk), controlled by the risk
/// aversion parameter λ.</para>
/// 
/// <para>Reference: Almgren, R. and Chriss, N. (2001) — "Optimal Execution of Portfolio
/// Transactions", Journal of Risk.</para>
/// </summary>
public sealed class AlmgrenChrissModel
{
    /// <summary>
    /// Computes the optimal execution schedule.
    /// </summary>
    /// <param name="config">Model parameters.</param>
    /// <returns>The optimal schedule with per-period trade sizes and expected costs.</returns>
    public ExecutionSchedule ComputeSchedule(AlmgrenChrissConfig config)
    {
        int N = config.NumPeriods;
        double X = config.TotalShares;
        double sigma = config.Volatility;
        double tau = config.TradingHorizon / N; // time per period
        double eta = config.TemporaryImpact;    // temporary impact coefficient
        double gamma = config.PermanentImpact;  // permanent impact coefficient
        double lambda = config.RiskAversion;

        // κ̃² = (λ · σ²) / (η · (1/τ))
        // κ = sqrt(kappaTildeSq)
        // The optimal trajectory trades off between fast execution (low risk)
        // and slow execution (low impact)
        double kappaTildeSq = (lambda * sigma * sigma) / (eta / tau);
        double kappa = Math.Sqrt(kappaTildeSq);

        // Sinh/Cosh terms for the optimal trajectory
        double sinhKappaT = Math.Sinh(kappa * config.TradingHorizon);

        // Optimal trajectory: x_j = X · sinh(κ(T - t_j)) / sinh(κT)
        // where t_j = j · τ, j = 0, 1, ..., N
        var trajectory = new double[N + 1]; // holdings at each time step
        var tradeList = new double[N];       // trades in each period
        var times = new double[N + 1];

        for (int j = 0; j <= N; j++)
        {
            double t_j = j * tau;
            times[j] = t_j;
            trajectory[j] = X * Math.Sinh(kappa * (config.TradingHorizon - t_j)) / sinhKappaT;
        }

        // Trade sizes: n_j = x_{j-1} - x_j
        for (int j = 0; j < N; j++)
        {
            tradeList[j] = trajectory[j] - trajectory[j + 1];
        }

        // Expected costs
        double expectedTemporaryImpact = ComputeTemporaryImpactCost(tradeList, eta, tau);
        double expectedPermanentImpact = ComputePermanentImpactCost(tradeList, trajectory, gamma);
        double timingRisk = ComputeTimingRisk(trajectory, sigma, tau, N);
        double totalExpectedCost = expectedTemporaryImpact + expectedPermanentImpact;
        double totalVariance = timingRisk;

        // Build per-period details
        var periods = new ExecutionPeriod[N];
        double cumulativeShares = 0;

        for (int j = 0; j < N; j++)
        {
            cumulativeShares += tradeList[j];
            double periodImpactCost = eta * (tradeList[j] / tau) * tradeList[j]; // temporary
            double periodRisk = sigma * sigma * tau * trajectory[j + 1] * trajectory[j + 1];

            periods[j] = new ExecutionPeriod(
                PeriodIndex: j,
                StartTime: times[j],
                EndTime: times[j + 1],
                TradeSize: tradeList[j],
                HoldingsAfter: trajectory[j + 1],
                CumulativeTraded: cumulativeShares,
                PercentComplete: cumulativeShares / X * 100.0,
                EstimatedImpactCost: periodImpactCost,
                EstimatedRisk: Math.Sqrt(periodRisk)
            );
        }

        return new ExecutionSchedule(
            Config: config,
            Periods: periods,
            ExpectedTemporaryImpactCost: expectedTemporaryImpact,
            ExpectedPermanentImpactCost: expectedPermanentImpact,
            ExpectedTotalCost: totalExpectedCost,
            ExecutionRisk: Math.Sqrt(totalVariance),
            EfficientFrontierLambda: lambda,
            Kappa: kappa
        );
    }

    /// <summary>
    /// Computes the efficient frontier by varying risk aversion λ.
    /// Returns (ExpectedCost, Risk) pairs.
    /// </summary>
    public List<(double ExpectedCost, double Risk, double Lambda)> ComputeEfficientFrontier(
        AlmgrenChrissConfig baseConfig, int numPoints = 20)
    {
        var frontier = new List<(double, double, double)>();

        // Vary lambda from very risk-averse (fast) to very risk-tolerant (slow)
        for (int i = 0; i < numPoints; i++)
        {
            double lambda = Math.Pow(10, -6 + (double)i / numPoints * 6); // 1e-6 to 1.0
            var config = baseConfig with { RiskAversion = lambda };
            var schedule = ComputeSchedule(config);
            frontier.Add((schedule.ExpectedTotalCost, schedule.ExecutionRisk, lambda));
        }

        return frontier;
    }

    private static double ComputeTemporaryImpactCost(double[] trades, double eta, double tau)
    {
        double cost = 0;
        foreach (var n in trades)
        {
            cost += eta * (n / tau) * n; // η · (n_j/τ) · n_j
        }
        return cost;
    }

    private static double ComputePermanentImpactCost(double[] trades, double[] trajectory, double gamma)
    {
        double cost = 0;
        for (int j = 0; j < trades.Length; j++)
        {
            cost += gamma * trades[j] * trajectory[j]; // γ · n_j · x_j
        }
        return cost;
    }

    private static double ComputeTimingRisk(double[] trajectory, double sigma, double tau, int N)
    {
        double variance = 0;
        for (int j = 1; j <= N; j++)
        {
            variance += sigma * sigma * tau * trajectory[j] * trajectory[j];
        }
        return variance;
    }
}

/// <summary>
/// Configuration for the Almgren-Chriss optimal execution model.
/// </summary>
public record AlmgrenChrissConfig
{
    /// <summary>
    /// Total shares to execute. Positive = sell, negative = buy.
    /// </summary>
    public required double TotalShares { get; init; }

    /// <summary>
    /// Total trading horizon in time units (e.g., hours or days).
    /// </summary>
    public required double TradingHorizon { get; init; }

    /// <summary>
    /// Number of discrete trading periods.
    /// </summary>
    public required int NumPeriods { get; init; }

    /// <summary>
    /// Annualized volatility of the asset (σ). Converted to per-period internally.
    /// </summary>
    public required double Volatility { get; init; }

    /// <summary>
    /// Temporary impact coefficient (η). Cost = η · (trading rate) · trade_size.
    /// Can be estimated in real-time from Kyle's Lambda.
    /// </summary>
    public required double TemporaryImpact { get; init; }

    /// <summary>
    /// Permanent impact coefficient (γ). Permanent price shift per unit traded.
    /// </summary>
    public required double PermanentImpact { get; init; }

    /// <summary>
    /// Risk aversion parameter (λ). Higher = more aggressive execution.
    /// λ = 0 → TWAP (minimum impact). λ → ∞ → immediate execution.
    /// </summary>
    public required double RiskAversion { get; init; }

    /// <summary>
    /// Initial price of the asset (for cost estimation in currency terms).
    /// </summary>
    public double InitialPrice { get; init; } = 100.0;
}
