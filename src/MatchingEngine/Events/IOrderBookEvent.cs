namespace MatchingEngine.Events;

/// <summary>
/// Marker interface for all order book events.
/// All events are published to a single Channel&lt;IOrderBookEvent&gt; for downstream consumption.
/// </summary>
public interface IOrderBookEvent
{
    /// <summary>
    /// Monotonic timestamp when the event was produced (Stopwatch.GetTimestamp()).
    /// </summary>
    long Timestamp { get; }
}
