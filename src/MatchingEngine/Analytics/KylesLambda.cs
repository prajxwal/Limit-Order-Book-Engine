namespace MatchingEngine.Analytics;

/// <summary>
/// Estimates Kyle's Lambda (λ) — the price impact per unit of signed order flow.
/// 
/// <para>From Kyle (1985): ΔP = λ · Q, where Q is signed trade volume.
/// λ is estimated via rolling OLS regression of price changes on signed volume.</para>
/// 
/// <para>Higher λ → more illiquid market (each unit of flow moves price more).
/// Can be used for real-time toxicity detection and execution cost estimation.</para>
/// 
/// <para>Reference: Kyle, A.S. (1985) — "Continuous Auctions and Insider Trading"</para>
/// </summary>
public sealed class KylesLambda
{
    private readonly int _windowSize;
    private readonly Queue<(double PriceChange, double SignedVolume)> _window;

    // Running sums for OLS regression: ΔP = λ · Q + ε
    private double _sumXY;  // Σ(Q · ΔP)
    private double _sumX2;  // Σ(Q²)
    private double _sumX;   // Σ(Q)
    private double _sumY;   // Σ(ΔP)
    private int _count;

    private decimal _prevPrice;
    private bool _initialized;

    /// <summary>
    /// Current estimate of Kyle's lambda (price impact per unit signed volume).
    /// </summary>
    public double Lambda { get; private set; }

    /// <summary>
    /// R² of the regression fit — how much of price change is explained by order flow.
    /// </summary>
    public double RSquared { get; private set; }

    /// <summary>
    /// Number of observations currently in the estimation window.
    /// </summary>
    public int ObservationCount => _count;

    /// <param name="windowSize">Number of trade observations for the rolling regression.</param>
    public KylesLambda(int windowSize = 100)
    {
        _windowSize = windowSize;
        _window = new Queue<(double, double)>(windowSize + 1);
    }

    /// <summary>
    /// Called on each trade execution.
    /// </summary>
    /// <param name="tradePrice">Execution price of the trade.</param>
    /// <param name="tradeQty">Executed quantity.</param>
    /// <param name="isBuyAggressor">True if the aggressor was a buyer (positive signed volume).</param>
    public void OnTrade(decimal tradePrice, long tradeQty, bool isBuyAggressor)
    {
        if (!_initialized)
        {
            _prevPrice = tradePrice;
            _initialized = true;
            return;
        }

        double priceChange = (double)(tradePrice - _prevPrice);
        double signedVolume = isBuyAggressor ? tradeQty : -tradeQty;

        // Add observation
        _window.Enqueue((priceChange, signedVolume));
        _sumXY += signedVolume * priceChange;
        _sumX2 += signedVolume * signedVolume;
        _sumX += signedVolume;
        _sumY += priceChange;
        _count++;

        // Evict oldest if window full
        if (_count > _windowSize)
        {
            var oldest = _window.Dequeue();
            _sumXY -= oldest.SignedVolume * oldest.PriceChange;
            _sumX2 -= oldest.SignedVolume * oldest.SignedVolume;
            _sumX -= oldest.SignedVolume;
            _sumY -= oldest.PriceChange;
            _count--;
        }

        // Compute λ via OLS: λ = (n·Σxy - Σx·Σy) / (n·Σx² - (Σx)²)
        double denominator = _count * _sumX2 - _sumX * _sumX;
        if (Math.Abs(denominator) > 1e-15 && _count >= 5)
        {
            Lambda = (_count * _sumXY - _sumX * _sumY) / denominator;

            // R² computation
            double meanY = _sumY / _count;
            double ssTot = 0, ssRes = 0;
            double intercept = (_sumY - Lambda * _sumX) / _count;

            foreach (var (pc, sv) in _window)
            {
                double predicted = Lambda * sv + intercept;
                ssRes += (pc - predicted) * (pc - predicted);
                ssTot += (pc - meanY) * (pc - meanY);
            }

            RSquared = ssTot > 1e-15 ? 1.0 - ssRes / ssTot : 0.0;
        }
        else
        {
            Lambda = 0;
            RSquared = 0;
        }

        _prevPrice = tradePrice;
    }

    /// <summary>
    /// Estimates the market impact cost of executing a given quantity.
    /// Cost = λ · |Q| (in price units).
    /// </summary>
    public double EstimateImpact(long quantity)
        => Math.Abs(Lambda * quantity);

    /// <summary>
    /// Resets the estimator state.
    /// </summary>
    public void Reset()
    {
        _window.Clear();
        _sumXY = _sumX2 = _sumX = _sumY = 0;
        _count = 0;
        _prevPrice = 0;
        _initialized = false;
        Lambda = 0;
        RSquared = 0;
    }
}
