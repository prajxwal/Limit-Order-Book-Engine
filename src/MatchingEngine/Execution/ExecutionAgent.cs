using MatchingEngine.Analytics;
using MatchingEngine.Commands;
using MatchingEngine.Core;

namespace MatchingEngine.Execution;

/// <summary>
/// Execution agent that implements the Almgren-Chriss optimal schedule
/// by submitting child orders to the matching engine at each period.
/// 
/// <para>The agent can feed real-time impact estimates from Kyle's Lambda
/// back into the model for adaptive re-optimization.</para>
/// </summary>
public sealed class ExecutionAgent
{
    private readonly Core.MatchingEngine _engine;
    private readonly KylesLambda? _kyleLambda;
    private readonly AlmgrenChrissModel _model;
    private ExecutionSchedule _schedule;
    private readonly string _participantId;
    private long _nextOrderId;

    private int _currentPeriod;
    private double _totalFilled;
    private decimal _totalCost;
    private decimal _vwap;

    /// <summary>
    /// The current execution schedule.
    /// </summary>
    public ExecutionSchedule Schedule => _schedule;

    /// <summary>
    /// Current period index.
    /// </summary>
    public int CurrentPeriod => _currentPeriod;

    /// <summary>
    /// Total shares filled so far.
    /// </summary>
    public double TotalFilled => _totalFilled;

    /// <summary>
    /// Total shares remaining.
    /// </summary>
    public double TotalRemaining => _schedule.Config.TotalShares - _totalFilled;

    /// <summary>
    /// Volume-weighted average price of fills.
    /// </summary>
    public decimal VWAP => _vwap;

    /// <summary>
    /// Whether execution is complete.
    /// </summary>
    public bool IsComplete => _currentPeriod >= _schedule.Config.NumPeriods || _totalFilled >= _schedule.Config.TotalShares;

    public ExecutionAgent(
        Core.MatchingEngine engine,
        AlmgrenChrissConfig config,
        KylesLambda? kyleLambda = null,
        string participantId = "EXEC",
        long startingOrderId = 2_000_000)
    {
        _engine = engine;
        _kyleLambda = kyleLambda;
        _model = new AlmgrenChrissModel();
        _schedule = _model.ComputeSchedule(config);
        _participantId = participantId;
        _nextOrderId = startingOrderId;
    }

    /// <summary>
    /// Executes the next period's trade. Call this once per period.
    /// Returns the child order details.
    /// </summary>
    public ChildOrder? ExecuteNextPeriod(decimal currentPrice)
    {
        if (IsComplete) return null;

        var period = _schedule.Periods[_currentPeriod];
        long tradeSize = (long)Math.Round(period.TradeSize);

        if (tradeSize <= 0)
        {
            _currentPeriod++;
            return null;
        }

        // Determine side based on total shares sign (positive = selling)
        var side = _schedule.Config.TotalShares > 0 ? Side.Sell : Side.Buy;

        long orderId = ++_nextOrderId;

        // Submit as IOC to fill immediately at current market prices
        _engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = orderId,
            ParticipantId = _participantId,
            Side = side,
            Type = OrderType.IOC,
            Price = side == Side.Sell ? 0.01m : decimal.MaxValue / 2, // aggressive pricing
            Quantity = tradeSize
        });

        _currentPeriod++;

        return new ChildOrder(
            OrderId: orderId,
            PeriodIndex: period.PeriodIndex,
            Side: side,
            TargetSize: tradeSize,
            ArrivalPrice: currentPrice
        );
    }

    /// <summary>
    /// Called when a child order is filled (or partially filled).
    /// </summary>
    public void OnFill(decimal fillPrice, long fillQty)
    {
        decimal prevCost = _totalCost;
        _totalCost += fillPrice * fillQty;
        _totalFilled += fillQty;

        _vwap = _totalFilled > 0 ? _totalCost / (decimal)_totalFilled : 0;
    }

    /// <summary>
    /// Re-optimizes the remaining schedule using updated impact estimates from Kyle's Lambda.
    /// Call this periodically if the agent has access to a KylesLambda estimator.
    /// </summary>
    public void ReOptimize()
    {
        if (_kyleLambda is null || _currentPeriod >= _schedule.Config.NumPeriods) return;

        double remaining = TotalRemaining;
        if (remaining <= 0) return;

        int remainingPeriods = _schedule.Config.NumPeriods - _currentPeriod;
        double remainingHorizon = _schedule.Config.TradingHorizon * remainingPeriods / _schedule.Config.NumPeriods;

        // Use Kyle's Lambda as the temporary impact estimate
        double updatedEta = Math.Max(_kyleLambda.Lambda, _schedule.Config.TemporaryImpact * 0.1);

        var newConfig = _schedule.Config with
        {
            TotalShares = remaining,
            TradingHorizon = remainingHorizon,
            NumPeriods = remainingPeriods,
            TemporaryImpact = updatedEta
        };

        _schedule = _model.ComputeSchedule(newConfig);
        _currentPeriod = 0; // reset relative to new schedule
    }

    /// <summary>
    /// Returns a summary of execution progress.
    /// </summary>
    public string GetProgressSummary()
    {
        return $"Period {_currentPeriod}/{_schedule.Config.NumPeriods} | " +
               $"Filled: {_totalFilled:N0}/{_schedule.Config.TotalShares:N0} ({_totalFilled / _schedule.Config.TotalShares * 100:F1}%) | " +
               $"VWAP: {_vwap:F2} | Remaining: {TotalRemaining:N0}";
    }
}

/// <summary>
/// A child order submitted by the execution agent.
/// </summary>
public readonly record struct ChildOrder(
    long OrderId,
    int PeriodIndex,
    Side Side,
    long TargetSize,
    decimal ArrivalPrice
);
