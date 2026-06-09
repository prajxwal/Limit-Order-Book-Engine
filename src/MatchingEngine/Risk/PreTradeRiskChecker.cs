using MatchingEngine.Core;

namespace MatchingEngine.Risk;

/// <summary>
/// Synchronous pre-trade risk checker. All checks are O(1) and evaluated
/// before any order enters the book.
/// </summary>
public sealed class PreTradeRiskChecker
{
    private readonly RiskConfig _config;

    public PreTradeRiskChecker(RiskConfig config)
    {
        _config = config;
    }

    /// <summary>
    /// Evaluates all pre-trade risk checks for the given order.
    /// Returns (true, null) if all checks pass, or (false, reason) on first failure.
    /// </summary>
    public (bool Passed, string? Reason) Check(
        Order order,
        Dictionary<long, Order> activeOrders,
        decimal lastTradePrice)
    {
        // 1. Duplicate order ID
        if (activeOrders.ContainsKey(order.OrderId))
            return (false, $"Duplicate OrderId: {order.OrderId}");

        // 2. Max order size
        if (order.Quantity <= 0)
            return (false, "Order quantity must be positive");

        if (order.Quantity > _config.MaxOrderSize)
            return (false, $"Order quantity {order.Quantity} exceeds max {_config.MaxOrderSize}");

        // 3. Price collar (only for limit orders, and only when we have a reference price)
        if (order.Type == OrderType.Limit && _config.PriceCollarPercent > 0 && lastTradePrice > 0)
        {
            var deviation = Math.Abs(order.Price - lastTradePrice) / lastTradePrice;
            if (deviation > _config.PriceCollarPercent)
            {
                return (false,
                    $"Price {order.Price} deviates {deviation:P1} from last trade {lastTradePrice}, " +
                    $"exceeding collar of {_config.PriceCollarPercent:P0}");
            }
        }

        // 4. Price validation for limit orders
        if (order.Type == OrderType.Limit && order.Price <= 0)
            return (false, "Limit order price must be positive");

        return (true, null);
    }
}
