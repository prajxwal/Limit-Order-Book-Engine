using MatchingEngine.Core;
using MatchingEngine.Risk;

namespace MatchingEngine.Tests;

public class RiskCheckerTests
{
    private readonly PreTradeRiskChecker _checker;
    private readonly Dictionary<long, Order> _activeOrders;

    public RiskCheckerTests()
    {
        _checker = new PreTradeRiskChecker(new RiskConfig
        {
            MaxOrderSize = 1000,
            PriceCollarPercent = 0.10m,
            SelfTradePreventionEnabled = true
        });
        _activeOrders = new Dictionary<long, Order>();
    }

    [Fact]
    public void ValidOrder_Passes()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 100
        };

        var (passed, reason) = _checker.Check(order, _activeOrders, 100.00m);

        Assert.True(passed);
        Assert.Null(reason);
    }

    [Fact]
    public void DuplicateOrderId_Fails()
    {
        _activeOrders[1] = new Order { OrderId = 1 };

        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 10
        };

        var (passed, reason) = _checker.Check(order, _activeOrders, 100.00m);

        Assert.False(passed);
        Assert.Contains("Duplicate", reason!);
    }

    [Fact]
    public void MaxOrderSizeExceeded_Fails()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 5000 // exceeds 1000 limit
        };

        var (passed, reason) = _checker.Check(order, _activeOrders, 100.00m);

        Assert.False(passed);
        Assert.Contains("exceeds max", reason!);
    }

    [Fact]
    public void ZeroQuantity_Fails()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = 100.00m, Quantity = 0
        };

        var (passed, reason) = _checker.Check(order, _activeOrders, 100.00m);

        Assert.False(passed);
        Assert.Contains("positive", reason!);
    }

    [Fact]
    public void PriceCollarBreach_Fails()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = 115.00m, Quantity = 10 // 15% above last trade of 100
        };

        var (passed, reason) = _checker.Check(order, _activeOrders, 100.00m);

        Assert.False(passed);
        Assert.Contains("collar", reason!);
    }

    [Fact]
    public void PriceWithinCollar_Passes()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = 108.00m, Quantity = 10 // 8% above last trade of 100 (within 10%)
        };

        var (passed, reason) = _checker.Check(order, _activeOrders, 100.00m);

        Assert.True(passed);
    }

    [Fact]
    public void PriceCollar_NotAppliedToMarketOrders()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Market,
            Price = 0m, Quantity = 10 // market order — no price check
        };

        var (passed, _) = _checker.Check(order, _activeOrders, 100.00m);

        Assert.True(passed);
    }

    [Fact]
    public void PriceCollar_NotApplied_WhenNoLastTradePrice()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = 200.00m, Quantity = 10
        };

        // Last trade price = 0 (no trades yet)
        var (passed, _) = _checker.Check(order, _activeOrders, 0m);

        Assert.True(passed);
    }

    [Fact]
    public void NegativePrice_LimitOrder_Fails()
    {
        var order = new Order
        {
            OrderId = 1, Type = OrderType.Limit,
            Price = -5.00m, Quantity = 10
        };

        var (passed, reason) = _checker.Check(order, _activeOrders, 0m);

        Assert.False(passed);
        Assert.Contains("positive", reason!);
    }
}
