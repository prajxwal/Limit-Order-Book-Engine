namespace MatchingEngine.MarketData;

/// <summary>
/// A single price/quantity entry in an L2 snapshot.
/// </summary>
public readonly record struct PriceLevelInfo(decimal Price, long Quantity);

/// <summary>
/// Level 2 market data snapshot: aggregated price/quantity per level.
/// Bids are sorted best (highest) first; asks are sorted best (lowest) first.
/// </summary>
public readonly record struct L2Snapshot(
    PriceLevelInfo[] Bids,
    PriceLevelInfo[] Asks,
    decimal Spread,
    decimal MidPrice,
    decimal LastTradePrice,
    long LastTradeQty,
    int Depth
);
