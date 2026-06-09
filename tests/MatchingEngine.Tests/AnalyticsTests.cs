using MatchingEngine.Analytics;

namespace MatchingEngine.Tests;

public class AnalyticsTests
{
    // ── OFI Tests ───────────────────────────────────────────────────────────

    [Fact]
    public void OFI_BuyingPressure_PositiveSignal()
    {
        var ofi = new OrderFlowImbalance(windowSize: 10);

        // Initial state
        ofi.OnBookUpdate(100m, 100, 101m, 100);

        // Bid volume increases, ask unchanged → buying pressure
        ofi.OnBookUpdate(100m, 200, 101m, 100);

        Assert.True(ofi.CurrentOFI > 0, $"OFI should be positive for buying pressure, got {ofi.CurrentOFI}");
    }

    [Fact]
    public void OFI_SellingPressure_NegativeSignal()
    {
        var ofi = new OrderFlowImbalance(windowSize: 10);

        ofi.OnBookUpdate(100m, 100, 101m, 100);

        // Ask volume increases, bid unchanged → selling pressure
        ofi.OnBookUpdate(100m, 100, 101m, 200);

        Assert.True(ofi.CurrentOFI < 0, $"OFI should be negative for selling pressure, got {ofi.CurrentOFI}");
    }

    [Fact]
    public void OFI_PriceImprovement_DetectedCorrectly()
    {
        var ofi = new OrderFlowImbalance(windowSize: 10);

        ofi.OnBookUpdate(100m, 100, 102m, 100);

        // Bid price improves (new level) → strong buying signal
        ofi.OnBookUpdate(101m, 50, 102m, 100);

        Assert.True(ofi.CurrentOFI > 0);
    }

    [Fact]
    public void OFI_Reset_ClearsState()
    {
        var ofi = new OrderFlowImbalance(windowSize: 10);
        ofi.OnBookUpdate(100m, 100, 101m, 100);
        ofi.OnBookUpdate(100m, 200, 101m, 100);

        ofi.Reset();

        Assert.Equal(0, ofi.CurrentOFI);
        Assert.Equal(0, ofi.RawBidDelta);
        Assert.Equal(0, ofi.RawAskDelta);
    }

    // ── Kyle's Lambda Tests ─────────────────────────────────────────────────

    [Fact]
    public void KylesLambda_PositiveImpact_WhenBuyingMovesPrice()
    {
        var kyle = new KylesLambda(windowSize: 20);

        // Simulate trades where buying pushes price up
        decimal price = 100m;
        for (int i = 0; i < 20; i++)
        {
            bool isBuy = i % 2 == 0;
            if (isBuy) price += 0.01m;
            else price -= 0.005m;
            kyle.OnTrade(price, 100, isBuy);
        }

        // Lambda should be positive (buying causes positive price impact)
        Assert.True(kyle.Lambda > 0, $"Lambda should be positive, got {kyle.Lambda}");
        Assert.True(kyle.ObservationCount > 0);
    }

    [Fact]
    public void KylesLambda_EstimateImpact_ScalesWithQuantity()
    {
        var kyle = new KylesLambda(windowSize: 50);

        // Alternating buy/sell trades with correlated price moves
        // This produces a non-degenerate regression with nonzero lambda
        decimal price = 100m;
        for (int i = 0; i < 50; i++)
        {
            bool isBuy = i % 2 == 0;
            price += isBuy ? 0.02m : -0.01m; // buys push price up more
            kyle.OnTrade(price, 100, isBuy);
        }

        // With nonzero lambda, impact should scale linearly
        double impact100 = kyle.EstimateImpact(100);
        double impact200 = kyle.EstimateImpact(200);

        Assert.True(impact200 > impact100, $"Impact should scale: impact200={impact200}, impact100={impact100}");
        Assert.Equal(impact100 * 2, impact200, 5); // linear scaling
    }

    [Fact]
    public void KylesLambda_Reset_ClearsState()
    {
        var kyle = new KylesLambda(windowSize: 10);
        kyle.OnTrade(100m, 100, true);
        kyle.OnTrade(100.01m, 100, true);

        kyle.Reset();

        Assert.Equal(0, kyle.Lambda);
        Assert.Equal(0, kyle.RSquared);
        Assert.Equal(0, kyle.ObservationCount);
    }

    // ── VPIN Tests ──────────────────────────────────────────────────────────

    [Fact]
    public void VPIN_AllBuys_MaxToxicity()
    {
        var vpin = new VPIN(bucketSize: 100, numBuckets: 5);

        // All buy-initiated trades → maximum order flow imbalance
        for (int i = 0; i < 10; i++)
        {
            vpin.OnTrade(100, isBuyAggressor: true);
        }

        // All one-sided → VPIN should be close to 1.0
        Assert.True(vpin.CurrentVPIN > 0.9, $"VPIN should be near 1.0 for all-buy flow, got {vpin.CurrentVPIN}");
    }

    [Fact]
    public void VPIN_BalancedFlow_LowToxicity()
    {
        var vpin = new VPIN(bucketSize: 100, numBuckets: 5);

        // Alternating buy/sell → balanced flow
        for (int i = 0; i < 20; i++)
        {
            vpin.OnTrade(50, isBuyAggressor: i % 2 == 0);
        }

        Assert.True(vpin.CurrentVPIN < 0.3, $"VPIN should be low for balanced flow, got {vpin.CurrentVPIN}");
    }

    [Fact]
    public void VPIN_ToxicityThreshold_Detection()
    {
        var vpin = new VPIN(bucketSize: 100, numBuckets: 5);
        vpin.ToxicityThreshold = 0.5;

        // Balanced flow initially
        for (int i = 0; i < 10; i++)
        {
            vpin.OnTrade(50, i % 2 == 0);
        }
        Assert.False(vpin.IsToxic);

        // Shift to all-buy (toxic)
        for (int i = 0; i < 20; i++)
        {
            vpin.OnTrade(100, isBuyAggressor: true);
        }
        Assert.True(vpin.IsToxic, $"Should be toxic after one-sided flow, VPIN={vpin.CurrentVPIN}");
    }

    [Fact]
    public void VPIN_BucketSplitting_LargeTradeSpansBuckets()
    {
        var vpin = new VPIN(bucketSize: 100, numBuckets: 5);

        // Single large trade that fills 2.5 buckets
        vpin.OnTrade(250, isBuyAggressor: true);

        Assert.Equal(2, vpin.CompletedBuckets); // 2 full buckets, 50 remaining
    }

    [Fact]
    public void VPIN_Reset_ClearsState()
    {
        var vpin = new VPIN(bucketSize: 100, numBuckets: 5);
        for (int i = 0; i < 10; i++) vpin.OnTrade(100, true);

        vpin.Reset();

        Assert.Equal(0, vpin.CurrentVPIN);
        Assert.Equal(0, vpin.CompletedBuckets);
        Assert.False(vpin.IsToxic);
    }

    // ── MicrostructureAnalytics Integration ─────────────────────────────────

    [Fact]
    public void MicrostructureAnalytics_Snapshot_AllSignalsAvailable()
    {
        var analytics = new MicrostructureAnalytics(
            ofiWindow: 10,
            kyleLambdaWindow: 10,
            vpinBucketSize: 100,
            vpinNumBuckets: 5
        );

        var snapshot = analytics.CurrentSnapshot;

        Assert.Equal(0, snapshot.OFI);
        Assert.Equal(0, snapshot.KylesLambda);
        Assert.Equal(0, snapshot.VPIN);
        Assert.False(snapshot.IsToxicFlow);
    }
}
