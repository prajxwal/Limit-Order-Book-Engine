using MatchingEngine.Events;

namespace MatchingEngine.Analytics;

/// <summary>
/// Aggregates all microstructure analytics into a single feed that processes
/// engine events and maintains real-time signal state.
/// 
/// <para>Signals computed:
/// <list type="bullet">
///   <item>OFI — Order Flow Imbalance (Cont-Kukanov-Stoikov)</item>
///   <item>Kyle's λ — Price impact per unit signed flow (Kyle 1985)</item>
///   <item>VPIN — Volume-synchronized probability of informed trading (Easley et al. 2012)</item>
/// </list>
/// </para>
/// </summary>
public sealed class MicrostructureAnalytics
{
    public OrderFlowImbalance OFI { get; }
    public KylesLambda KylesLambda { get; }
    public VPIN VPIN { get; }

    /// <summary>
    /// Snapshot of all current signal values.
    /// </summary>
    public AnalyticsSnapshot CurrentSnapshot => new(
        OFI: OFI.CurrentOFI,
        KylesLambda: KylesLambda.Lambda,
        KylesLambdaRSquared: KylesLambda.RSquared,
        VPIN: VPIN.CurrentVPIN,
        IsToxicFlow: VPIN.IsToxic,
        KylesLambdaObservations: KylesLambda.ObservationCount,
        VPINCompletedBuckets: VPIN.CompletedBuckets
    );

    public MicrostructureAnalytics(
        int ofiWindow = 50,
        int kyleLambdaWindow = 100,
        long vpinBucketSize = 1000,
        int vpinNumBuckets = 50)
    {
        OFI = new OrderFlowImbalance(ofiWindow);
        KylesLambda = new KylesLambda(kyleLambdaWindow);
        VPIN = new VPIN(vpinBucketSize, vpinNumBuckets);
    }

    /// <summary>
    /// Processes a book update event — updates OFI.
    /// </summary>
    public void OnBookUpdate(BookUpdated evt)
    {
        var snap = evt.Snapshot;
        if (snap.Bids.Length > 0 && snap.Asks.Length > 0)
        {
            OFI.OnBookUpdate(
                snap.Bids[0].Price, snap.Bids[0].Quantity,
                snap.Asks[0].Price, snap.Asks[0].Quantity
            );
        }
    }

    /// <summary>
    /// Processes a trade event — updates Kyle's λ and VPIN.
    /// </summary>
    /// <param name="evt">The trade event.</param>
    /// <param name="aggressorSide">Side of the aggressor (determines sign).</param>
    public void OnTrade(TradeExecuted evt, Core.Side aggressorSide)
    {
        bool isBuyAggressor = aggressorSide == Core.Side.Buy;
        KylesLambda.OnTrade(evt.Price, evt.Quantity, isBuyAggressor);
        VPIN.OnTrade(evt.Quantity, isBuyAggressor);
    }

    /// <summary>
    /// Resets all analytics state.
    /// </summary>
    public void Reset()
    {
        OFI.Reset();
        KylesLambda.Reset();
        VPIN.Reset();
    }
}

/// <summary>
/// Point-in-time snapshot of all microstructure signals.
/// </summary>
public readonly record struct AnalyticsSnapshot(
    double OFI,
    double KylesLambda,
    double KylesLambdaRSquared,
    double VPIN,
    bool IsToxicFlow,
    int KylesLambdaObservations,
    int VPINCompletedBuckets
);
