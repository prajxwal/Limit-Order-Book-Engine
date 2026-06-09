namespace MatchingEngine.Analytics;

/// <summary>
/// Volume-Synchronized Probability of Informed Trading (VPIN).
/// 
/// <para>VPIN estimates the fraction of toxic (informed) order flow in the market.
/// Unlike traditional PIN which requires MLE estimation, VPIN is computed in real-time
/// using volume buckets.</para>
/// 
/// <para>Algorithm:
/// 1. Accumulate trades into fixed-size volume buckets.
/// 2. In each bucket, classify volume as buy-initiated or sell-initiated.
/// 3. VPIN = mean(|V_buy - V_sell| / V_bucket) over the last N buckets.</para>
/// 
/// <para>VPIN ∈ [0, 1]. Higher values signal elevated probability of informed trading,
/// which typically precedes adverse price moves.</para>
/// 
/// <para>Reference: Easley, López de Prado, O'Hara (2012) — "Flow Toxicity and Liquidity
/// in a High-Frequency World"</para>
/// </summary>
public sealed class VPIN
{
    private readonly long _bucketSize;      // volume per bucket
    private readonly int _numBuckets;       // rolling window of buckets
    private readonly Queue<(long BuyVolume, long SellVolume)> _buckets;

    private long _currentBucketBuyVol;
    private long _currentBucketSellVol;
    private long _currentBucketTotalVol;

    // Running sum of |V_buy - V_sell| over the window
    private double _runningImbalanceSum;

    /// <summary>
    /// Current VPIN estimate ∈ [0, 1].
    /// </summary>
    public double CurrentVPIN { get; private set; }

    /// <summary>
    /// Number of completed volume buckets in the current window.
    /// </summary>
    public int CompletedBuckets => _buckets.Count;

    /// <summary>
    /// True when VPIN exceeds the toxicity threshold.
    /// </summary>
    public bool IsToxic => CurrentVPIN >= ToxicityThreshold;

    /// <summary>
    /// Threshold above which VPIN signals toxic flow. Default: 0.7.
    /// </summary>
    public double ToxicityThreshold { get; set; } = 0.7;

    /// <param name="bucketSize">Fixed volume per bucket (e.g., 1000 shares).</param>
    /// <param name="numBuckets">Number of buckets in the rolling window (e.g., 50).</param>
    public VPIN(long bucketSize = 1000, int numBuckets = 50)
    {
        _bucketSize = bucketSize;
        _numBuckets = numBuckets;
        _buckets = new Queue<(long, long)>(numBuckets + 1);
    }

    /// <summary>
    /// Called on each trade execution.
    /// </summary>
    /// <param name="quantity">Executed quantity.</param>
    /// <param name="isBuyAggressor">True if the aggressor was a buyer.</param>
    public void OnTrade(long quantity, bool isBuyAggressor)
    {
        long remaining = quantity;

        while (remaining > 0)
        {
            long spaceInBucket = _bucketSize - _currentBucketTotalVol;
            long fillAmount = Math.Min(remaining, spaceInBucket);

            if (isBuyAggressor)
                _currentBucketBuyVol += fillAmount;
            else
                _currentBucketSellVol += fillAmount;

            _currentBucketTotalVol += fillAmount;
            remaining -= fillAmount;

            // Bucket full — finalize it
            if (_currentBucketTotalVol >= _bucketSize)
            {
                FinalizeBucket();
            }
        }
    }

    private void FinalizeBucket()
    {
        var bucket = (_currentBucketBuyVol, _currentBucketSellVol);
        _buckets.Enqueue(bucket);
        _runningImbalanceSum += Math.Abs(bucket.Item1 - bucket.Item2);

        // Evict oldest if window full
        if (_buckets.Count > _numBuckets)
        {
            var oldest = _buckets.Dequeue();
            _runningImbalanceSum -= Math.Abs(oldest.BuyVolume - oldest.SellVolume);
        }

        // Compute VPIN
        if (_buckets.Count > 0)
        {
            CurrentVPIN = _runningImbalanceSum / (_buckets.Count * _bucketSize);
        }

        // Reset current bucket
        _currentBucketBuyVol = 0;
        _currentBucketSellVol = 0;
        _currentBucketTotalVol = 0;
    }

    /// <summary>
    /// Returns per-bucket breakdown for analysis.
    /// </summary>
    public List<(long BuyVolume, long SellVolume, double Imbalance)> GetBucketBreakdown()
    {
        var result = new List<(long, long, double)>();
        foreach (var (buy, sell) in _buckets)
        {
            double imbalance = (double)Math.Abs(buy - sell) / _bucketSize;
            result.Add((buy, sell, imbalance));
        }
        return result;
    }

    /// <summary>
    /// Resets the VPIN computation state.
    /// </summary>
    public void Reset()
    {
        _buckets.Clear();
        _currentBucketBuyVol = 0;
        _currentBucketSellVol = 0;
        _currentBucketTotalVol = 0;
        _runningImbalanceSum = 0;
        CurrentVPIN = 0;
    }
}
