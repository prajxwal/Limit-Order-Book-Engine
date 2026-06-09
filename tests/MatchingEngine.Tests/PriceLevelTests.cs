using MatchingEngine.Core;

namespace MatchingEngine.Tests;

public class PriceLevelTests
{
    [Fact]
    public void AddOrder_IncrementsTotalQuantity()
    {
        var level = new PriceLevel(100.00m);

        var order = new Order { OrderId = 1, Quantity = 10 };
        level.AddOrder(order);

        Assert.Equal(10, level.TotalQuantity);
        Assert.Equal(1, level.OrderCount);
        Assert.NotNull(order.Node);
    }

    [Fact]
    public void AddMultipleOrders_FIFOOrdering()
    {
        var level = new PriceLevel(100.00m);

        var order1 = new Order { OrderId = 1, Quantity = 10 };
        var order2 = new Order { OrderId = 2, Quantity = 20 };
        var order3 = new Order { OrderId = 3, Quantity = 30 };

        level.AddOrder(order1);
        level.AddOrder(order2);
        level.AddOrder(order3);

        // FIFO: first added should be first in queue
        Assert.Equal(1, level.Queue.First!.Value.OrderId);
        Assert.Equal(3, level.Queue.Last!.Value.OrderId);
        Assert.Equal(60, level.TotalQuantity);
        Assert.Equal(3, level.OrderCount);
    }

    [Fact]
    public void RemoveOrder_DecrementsTotalQuantity()
    {
        var level = new PriceLevel(100.00m);

        var order1 = new Order { OrderId = 1, Quantity = 10 };
        var order2 = new Order { OrderId = 2, Quantity = 20 };

        level.AddOrder(order1);
        level.AddOrder(order2);

        level.RemoveOrder(order1);

        Assert.Equal(20, level.TotalQuantity);
        Assert.Equal(1, level.OrderCount);
        Assert.Null(order1.Node);
    }

    [Fact]
    public void RemoveMiddleOrder_MaintainsFIFO()
    {
        var level = new PriceLevel(100.00m);

        var order1 = new Order { OrderId = 1, Quantity = 10 };
        var order2 = new Order { OrderId = 2, Quantity = 20 };
        var order3 = new Order { OrderId = 3, Quantity = 30 };

        level.AddOrder(order1);
        level.AddOrder(order2);
        level.AddOrder(order3);

        // Remove middle order
        level.RemoveOrder(order2);

        Assert.Equal(2, level.OrderCount);
        Assert.Equal(1, level.Queue.First!.Value.OrderId);
        Assert.Equal(3, level.Queue.Last!.Value.OrderId);
        Assert.Equal(40, level.TotalQuantity);
    }

    [Fact]
    public void RemoveAll_LevelIsEmpty()
    {
        var level = new PriceLevel(100.00m);

        var order = new Order { OrderId = 1, Quantity = 10 };
        level.AddOrder(order);
        level.RemoveOrder(order);

        Assert.True(level.IsEmpty);
        Assert.Equal(0, level.TotalQuantity);
    }

    [Fact]
    public void DecrementQuantity_UpdatesTotalQuantity()
    {
        var level = new PriceLevel(100.00m);

        var order = new Order { OrderId = 1, Quantity = 100 };
        level.AddOrder(order);

        level.DecrementQuantity(30);

        Assert.Equal(70, level.TotalQuantity);
    }

    [Fact]
    public void TotalQuantityConsistency_AfterMultipleOperations()
    {
        var level = new PriceLevel(100.00m);

        var o1 = new Order { OrderId = 1, Quantity = 10 };
        var o2 = new Order { OrderId = 2, Quantity = 20 };
        var o3 = new Order { OrderId = 3, Quantity = 30 };

        level.AddOrder(o1);
        level.AddOrder(o2);
        level.AddOrder(o3);

        level.RemoveOrder(o2);

        long expected = level.Queue.Sum(o => o.RemainingQuantity);
        Assert.Equal(expected, level.TotalQuantity);
    }
}
