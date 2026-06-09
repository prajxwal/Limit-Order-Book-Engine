using System.Collections.Concurrent;

namespace MatchingEngine.Analytics;

/// <summary>
/// Computes Order Flow Imbalance (OFI) — a short-term price direction signal.
/// 
/// <para>OFI = (ΔBidVolume - ΔAskVolume) / (ΔBidVolume + ΔAskVolume)</para>
/// 
/// <para>Positive OFI → buying pressure (bid volume increasing faster than ask volume).
/// Negative OFI → selling pressure. Normalized to [-1, +1].</para>
/// 
/// <para>Reference: Cont, Kukanov, Stoikov (2014) — "The Price Impact of Order Book Events"</para>
/// </summary>
public sealed class OrderFlowImbalance
{
    private readonly int _windowSize;
    private readonly Queue<(long BidDelta, long AskDelta)> _window;

    private long _prevBestBidQty;
    private long _prevBestAskQty;
    private decimal _prevBestBidPrice;
    private decimal _prevBestAskPrice;

    private long _runningBidDelta;
    private long _runningAskDelta;
    private bool _initialized;

    /// <summary>
    /// Current OFI value, normalized to [-1, +1].
    /// </summary>
    public double CurrentOFI { get; private set; }

    /// <summary>
    /// Raw (unnormalized) bid volume delta in the current window.
    /// </summary>
    public long RawBidDelta => _runningBidDelta;

    /// <summary>
    /// Raw (unnormalized) ask volume delta in the current window.
    /// </summary>
    public long RawAskDelta => _runningAskDelta;

    /// <param name="windowSize">Number of updates to average over (rolling window).</param>
    public OrderFlowImbalance(int windowSize = 50)
    {
        _windowSize = windowSize;
        _window = new Queue<(long, long)>(windowSize + 1);
    }

    /// <summary>
    /// Called after each book update with the current best bid/ask price and quantity.
    /// Computes the incremental change in top-of-book volume and updates OFI.
    /// </summary>
    public void OnBookUpdate(decimal bestBidPrice, long bestBidQty, decimal bestAskPrice, long bestAskQty)
    {
        if (!_initialized)
        {
            _prevBestBidPrice = bestBidPrice;
            _prevBestBidQty = bestBidQty;
            _prevBestAskPrice = bestAskPrice;
            _prevBestAskQty = bestAskQty;
            _initialized = true;
            return;
        }

        // Compute bid-side delta using Cont-Kukanov-Stoikov formulation:
        // If bid price increases → new level, count full qty as addition
        // If bid price decreases → level lost, count prev qty as removal
        // If bid price unchanged → delta is change in quantity
        long bidDelta;
        if (bestBidPrice > _prevBestBidPrice)
            bidDelta = bestBidQty;
        else if (bestBidPrice < _prevBestBidPrice)
            bidDelta = -_prevBestBidQty;
        else
            bidDelta = bestBidQty - _prevBestBidQty;

        long askDelta;
        if (bestAskPrice < _prevBestAskPrice)
            askDelta = bestAskQty;
        else if (bestAskPrice > _prevBestAskPrice)
            askDelta = -_prevBestAskQty;
        else
            askDelta = bestAskQty - _prevBestAskQty;

        // Add to rolling window
        _window.Enqueue((bidDelta, askDelta));
        _runningBidDelta += bidDelta;
        _runningAskDelta += askDelta;

        // Evict oldest if window full
        if (_window.Count > _windowSize)
        {
            var oldest = _window.Dequeue();
            _runningBidDelta -= oldest.BidDelta;
            _runningAskDelta -= oldest.AskDelta;
        }

        // Compute normalized OFI
        long totalDelta = Math.Abs(_runningBidDelta) + Math.Abs(_runningAskDelta);
        CurrentOFI = totalDelta == 0 ? 0.0 : (double)(_runningBidDelta - _runningAskDelta) / totalDelta;

        // Update previous state
        _prevBestBidPrice = bestBidPrice;
        _prevBestBidQty = bestBidQty;
        _prevBestAskPrice = bestAskPrice;
        _prevBestAskQty = bestAskQty;
    }

    /// <summary>
    /// Resets the OFI computation state.
    /// </summary>
    public void Reset()
    {
        _window.Clear();
        _runningBidDelta = 0;
        _runningAskDelta = 0;
        _prevBestBidPrice = 0;
        _prevBestBidQty = 0;
        _prevBestAskPrice = 0;
        _prevBestAskQty = 0;
        _initialized = false;
        CurrentOFI = 0;
    }
}
