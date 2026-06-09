using MatchingEngine.MarketData;

namespace MatchingEngine.Events;

/// <summary>
/// Emitted after any state change to signal downstream consumers that the book has been updated.
/// Contains a full L2 snapshot of the current book state.
/// </summary>
public readonly record struct BookUpdated(
    L2Snapshot Snapshot,
    long Timestamp
) : IOrderBookEvent;
