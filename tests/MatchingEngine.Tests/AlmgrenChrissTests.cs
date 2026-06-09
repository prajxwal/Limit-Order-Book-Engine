using MatchingEngine.Execution;

namespace MatchingEngine.Tests;

public class AlmgrenChrissTests
{
    private AlmgrenChrissConfig DefaultConfig => new()
    {
        TotalShares = 50_000,
        TradingHorizon = 1.0,
        NumPeriods = 10,
        Volatility = 0.3,
        TemporaryImpact = 0.001,
        PermanentImpact = 0.0001,
        RiskAversion = 0.001,
        InitialPrice = 100.0
    };

    [Fact]
    public void Schedule_HasCorrectNumberOfPeriods()
    {
        var model = new AlmgrenChrissModel();
        var schedule = model.ComputeSchedule(DefaultConfig);

        Assert.Equal(10, schedule.Periods.Length);
    }

    [Fact]
    public void Schedule_TotalTradesSumToTotalShares()
    {
        var model = new AlmgrenChrissModel();
        var schedule = model.ComputeSchedule(DefaultConfig);

        double totalTraded = schedule.Periods.Sum(p => p.TradeSize);

        Assert.Equal(50_000, totalTraded, 0.1); // within rounding tolerance
    }

    [Fact]
    public void Schedule_HoldingsDecrease_ToZero()
    {
        var model = new AlmgrenChrissModel();
        var schedule = model.ComputeSchedule(DefaultConfig);

        // Holdings should decrease monotonically
        for (int i = 1; i < schedule.Periods.Length; i++)
        {
            Assert.True(schedule.Periods[i].HoldingsAfter <= schedule.Periods[i - 1].HoldingsAfter,
                $"Holdings should decrease: period {i} has {schedule.Periods[i].HoldingsAfter} > {schedule.Periods[i - 1].HoldingsAfter}");
        }

        // Final holdings should be approximately zero
        Assert.True(schedule.Periods[^1].HoldingsAfter < 1.0,
            $"Final holdings should be ~0, got {schedule.Periods[^1].HoldingsAfter}");
    }

    [Fact]
    public void Schedule_HighRiskAversion_FrontLoaded()
    {
        var model = new AlmgrenChrissModel();

        var aggressive = model.ComputeSchedule(DefaultConfig with { RiskAversion = 10.0 });
        var patient = model.ComputeSchedule(DefaultConfig with { RiskAversion = 0.00001 });

        // High risk aversion → trade more in early periods (front-loaded)
        double aggressiveFirstHalf = aggressive.Periods.Take(5).Sum(p => p.TradeSize);
        double patientFirstHalf = patient.Periods.Take(5).Sum(p => p.TradeSize);

        Assert.True(aggressiveFirstHalf > patientFirstHalf,
            $"Aggressive should trade more upfront: {aggressiveFirstHalf:F0} vs {patientFirstHalf:F0}");
    }

    [Fact]
    public void Schedule_LowRiskAversion_ApproachesTWAP()
    {
        var model = new AlmgrenChrissModel();

        // Very low risk aversion → approaches TWAP (equal-size trades)
        var schedule = model.ComputeSchedule(DefaultConfig with { RiskAversion = 1e-10 });

        double expectedPerPeriod = 50_000.0 / 10;
        foreach (var period in schedule.Periods)
        {
            Assert.True(Math.Abs(period.TradeSize - expectedPerPeriod) < expectedPerPeriod * 0.1,
                $"Low λ should approach TWAP: got {period.TradeSize:F1}, expected ~{expectedPerPeriod:F1}");
        }
    }

    [Fact]
    public void Schedule_Costs_ArePositive()
    {
        var model = new AlmgrenChrissModel();
        var schedule = model.ComputeSchedule(DefaultConfig);

        Assert.True(schedule.ExpectedTemporaryImpactCost > 0);
        Assert.True(schedule.ExpectedTotalCost > 0);
        Assert.True(schedule.ExecutionRisk > 0);
    }

    [Fact]
    public void Schedule_HigherImpact_IncreasesExpectedCost()
    {
        var model = new AlmgrenChrissModel();

        var lowImpact = model.ComputeSchedule(DefaultConfig with { TemporaryImpact = 0.0001 });
        var highImpact = model.ComputeSchedule(DefaultConfig with { TemporaryImpact = 0.01 });

        Assert.True(highImpact.ExpectedTotalCost > lowImpact.ExpectedTotalCost,
            $"Higher impact should mean higher cost: {highImpact.ExpectedTotalCost:F2} vs {lowImpact.ExpectedTotalCost:F2}");
    }

    [Fact]
    public void EfficientFrontier_ProducesMultiplePoints()
    {
        var model = new AlmgrenChrissModel();
        var frontier = model.ComputeEfficientFrontier(DefaultConfig, numPoints: 10);

        Assert.Equal(10, frontier.Count);

        // Costs should generally increase as risk decreases (more aggressive)
        // Not strictly monotone due to optimization landscape, but frontier should have range
        var costs = frontier.Select(p => p.ExpectedCost).ToList();
        var risks = frontier.Select(p => p.Risk).ToList();

        Assert.True(costs.Max() > costs.Min(), "Frontier should span a range of costs");
        Assert.True(risks.Max() > risks.Min(), "Frontier should span a range of risks");
    }

    [Fact]
    public void Schedule_LastPeriod_FullyComplete()
    {
        var model = new AlmgrenChrissModel();
        var schedule = model.ComputeSchedule(DefaultConfig);

        var lastPeriod = schedule.Periods[^1];
        Assert.True(lastPeriod.PercentComplete > 99.0,
            $"Last period should be ~100% complete, got {lastPeriod.PercentComplete:F1}%");
    }

    [Fact]
    public void Schedule_ToSummary_FormatsCorrectly()
    {
        var model = new AlmgrenChrissModel();
        var schedule = model.ComputeSchedule(DefaultConfig);

        string summary = schedule.ToSummary();

        Assert.Contains("Almgren-Chriss", summary);
        Assert.Contains("50,000", summary);
        Assert.Contains("Temporary Impact", summary);
    }
}
