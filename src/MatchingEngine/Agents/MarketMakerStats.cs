namespace MatchingEngine.Agents;

/// <summary>
/// Tracks P&L, inventory exposure, and adverse selection costs for the market maker.
/// </summary>
public sealed class MarketMakerStats
{
    /// <summary>
    /// Current inventory position. Positive = long, negative = short.
    /// </summary>
    public long Inventory { get; private set; }

    /// <summary>
    /// Realized P&L from completed round-trips.
    /// </summary>
    public decimal RealizedPnL { get; private set; }

    /// <summary>
    /// Unrealized P&L based on current mark-to-market price.
    /// </summary>
    public decimal UnrealizedPnL { get; private set; }

    /// <summary>
    /// Total P&L (realized + unrealized).
    /// </summary>
    public decimal TotalPnL => RealizedPnL + UnrealizedPnL;

    /// <summary>
    /// Average cost basis of the current position.
    /// </summary>
    public decimal AverageCost { get; private set; }

    /// <summary>
    /// Total number of trades executed.
    /// </summary>
    public int TradeCount { get; private set; }

    /// <summary>
    /// Total volume traded (absolute).
    /// </summary>
    public long TotalVolume { get; private set; }

    /// <summary>
    /// Number of times quotes were pulled due to adverse selection signals.
    /// </summary>
    public int QuotePullCount { get; private set; }

    /// <summary>
    /// Estimated adverse selection cost: cumulative unfavorable price moves after fills.
    /// </summary>
    public decimal AdverseSelectionCost { get; private set; }

    /// <summary>
    /// Peak inventory (absolute) reached.
    /// </summary>
    public long PeakInventory { get; private set; }

    private decimal _totalCostBasis;
    private decimal _lastFillPrice;

    /// <summary>
    /// Records a fill for the market maker.
    /// </summary>
    /// <param name="side">Side the MM was on (Buy → accumulates long inventory).</param>
    /// <param name="price">Fill price.</param>
    /// <param name="quantity">Fill quantity.</param>
    public void RecordFill(Core.Side side, decimal price, long quantity)
    {
        TradeCount++;
        TotalVolume += quantity;

        long signedQty = side == Core.Side.Buy ? quantity : -quantity;
        long prevInventory = Inventory;

        // Check for realized P&L (position reduction)
        if (prevInventory != 0 && Math.Sign(signedQty) != Math.Sign(prevInventory))
        {
            // Closing or reducing position
            long closedQty = Math.Min(Math.Abs(signedQty), Math.Abs(prevInventory));
            decimal closePnL = side == Core.Side.Buy
                ? (AverageCost - price) * closedQty  // closing short: sold high, buying low
                : (price - AverageCost) * closedQty; // closing long: bought low, selling high
            RealizedPnL += closePnL;
        }

        // Update inventory
        Inventory += signedQty;

        // Update cost basis
        if (Inventory == 0)
        {
            _totalCostBasis = 0;
            AverageCost = 0;
        }
        else if (Math.Sign(Inventory) == Math.Sign(signedQty) || prevInventory == 0)
        {
            // Adding to position or new position
            _totalCostBasis += price * quantity;
            AverageCost = _totalCostBasis / Math.Abs(Inventory);
        }
        else
        {
            // Position reversed — reset cost basis
            _totalCostBasis = price * Math.Abs(Inventory);
            AverageCost = price;
        }

        PeakInventory = Math.Max(PeakInventory, Math.Abs(Inventory));

        // Track for adverse selection
        if (_lastFillPrice != 0 && prevInventory != 0)
        {
            // Adverse selection: price moved against the position since last fill
            decimal priceMove = price - _lastFillPrice;
            if ((prevInventory > 0 && priceMove < 0) || (prevInventory < 0 && priceMove > 0))
            {
                AdverseSelectionCost += Math.Abs(priceMove) * Math.Abs(prevInventory);
            }
        }

        _lastFillPrice = price;
    }

    /// <summary>
    /// Updates unrealized P&L based on current market price.
    /// </summary>
    public void MarkToMarket(decimal currentPrice)
    {
        if (Inventory == 0)
        {
            UnrealizedPnL = 0;
            return;
        }

        UnrealizedPnL = Inventory > 0
            ? (currentPrice - AverageCost) * Inventory
            : (AverageCost - currentPrice) * Math.Abs(Inventory);
    }

    /// <summary>
    /// Records a quote pull event.
    /// </summary>
    public void RecordQuotePull() => QuotePullCount++;

    /// <summary>
    /// Returns a formatted summary string.
    /// </summary>
    public override string ToString() =>
        $"Inventory={Inventory}, RealizedPnL={RealizedPnL:F2}, UnrealizedPnL={UnrealizedPnL:F2}, " +
        $"TotalPnL={TotalPnL:F2}, Trades={TradeCount}, Volume={TotalVolume}, " +
        $"QuotePulls={QuotePullCount}, AdverseSel={AdverseSelectionCost:F2}, Peak={PeakInventory}";
}
