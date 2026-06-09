using MatchingEngine.Agents;
using MatchingEngine.Analytics;
using MatchingEngine.Commands;
using MatchingEngine.Core;
using MatchingEngine.Events;

namespace MatchingEngine.Tests;

public class MarketMakerTests
{
    private Core.MatchingEngine CreateEngineWithBook()
    {
        var engine = new Core.MatchingEngine(new Risk.RiskConfig
        {
            MaxOrderSize = 1_000_000,
            PriceCollarPercent = 0,
            SelfTradePreventionEnabled = false
        });

        // Seed a two-sided book
        engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 1, Side = Side.Buy, Type = OrderType.Limit,
            Price = 99.90m, Quantity = 1000, ParticipantId = "SEED"
        });
        engine.ProcessSubmit(new SubmitOrderCommand
        {
            OrderId = 2, Side = Side.Sell, Type = OrderType.Limit,
            Price = 100.10m, Quantity = 1000, ParticipantId = "SEED"
        });

        // Drain setup events
        while (engine.Events.TryRead(out _)) { }

        return engine;
    }

    [Fact]
    public void MarketMaker_QuotesAroundMid()
    {
        var engine = CreateEngineWithBook();
        var analytics = new MicrostructureAnalytics();
        var mm = new MarketMakerAgent(engine, analytics, new MarketMakerConfig
        {
            HalfSpread = 0.05m,
            QuoteSize = 50,
            ParticipantId = "MM"
        });

        var decision = mm.Tick();

        Assert.Equal(QuoteAction.Quoting, decision.Action);
        Assert.True(decision.BidPrice > 0);
        Assert.True(decision.AskPrice > 0);
        Assert.True(decision.AskPrice > decision.BidPrice);
    }

    [Fact]
    public void MarketMaker_InventorySkew_ShiftsQuotes()
    {
        var engine = CreateEngineWithBook();
        var analytics = new MicrostructureAnalytics();
        var mm = new MarketMakerAgent(engine, analytics, new MarketMakerConfig
        {
            HalfSpread = 0.05m,
            QuoteSize = 50,
            InventorySkewFactor = 0.001m,
            ParticipantId = "MM"
        });

        // First tick: neutral inventory
        var neutral = mm.Tick();

        // Simulate long inventory
        mm.OnFill(mm.CurrentBidOrderId, Side.Buy, 99.95m, 50);
        mm.OnFill(0, Side.Buy, 99.95m, 200); // more buys

        mm.CancelAllQuotes();
        var skewed = mm.Tick();

        // With long inventory, quotes should shift down (to sell more)
        Assert.True(skewed.BidPrice < neutral.BidPrice || skewed.AskPrice < neutral.AskPrice,
            "Long inventory should skew quotes down");
    }

    [Fact]
    public void MarketMaker_MaxInventory_StopsQuotingOneSide()
    {
        var engine = CreateEngineWithBook();
        var analytics = new MicrostructureAnalytics();
        var mm = new MarketMakerAgent(engine, analytics, new MarketMakerConfig
        {
            HalfSpread = 0.05m,
            QuoteSize = 50,
            MaxInventory = 100,
            ParticipantId = "MM"
        });

        // Simulate hitting max long inventory
        for (int i = 0; i < 5; i++)
            mm.OnFill(0, Side.Buy, 100m, 30);

        var decision = mm.Tick();

        // Should pull bid (don't buy more when already max long)
        Assert.True(
            decision.Action == QuoteAction.PulledBid || 
            decision.Action == QuoteAction.PulledBothSides,
            $"Expected bid pulled with max inventory, got {decision.Action}");
    }

    [Fact]
    public void MarketMakerStats_PnLTracking()
    {
        var stats = new MarketMakerStats();

        // Buy 100 at 99.00
        stats.RecordFill(Side.Buy, 99.00m, 100);
        Assert.Equal(100, stats.Inventory);
        Assert.Equal(99.00m, stats.AverageCost);

        // Sell 100 at 101.00 → realized P&L = (101 - 99) * 100 = 200
        stats.RecordFill(Side.Sell, 101.00m, 100);
        Assert.Equal(0, stats.Inventory);
        Assert.Equal(200m, stats.RealizedPnL);
    }

    [Fact]
    public void MarketMakerStats_MarkToMarket()
    {
        var stats = new MarketMakerStats();

        stats.RecordFill(Side.Buy, 100.00m, 50);
        stats.MarkToMarket(102.00m);

        // Long 50 @ 100, mark at 102 → unrealized = (102-100)*50 = 100
        Assert.Equal(100m, stats.UnrealizedPnL);
        Assert.Equal(100m, stats.TotalPnL); // realized 0 + unrealized 100
    }

    [Fact]
    public void MarketMaker_CancelsQuotesOnTick()
    {
        var engine = CreateEngineWithBook();
        var analytics = new MicrostructureAnalytics();
        var mm = new MarketMakerAgent(engine, analytics, new MarketMakerConfig
        {
            HalfSpread = 0.05m,
            QuoteSize = 50,
            ParticipantId = "MM"
        });

        // First tick places quotes
        mm.Tick();
        long firstBid = mm.CurrentBidOrderId;
        long firstAsk = mm.CurrentAskOrderId;

        // Second tick should cancel old and place new
        mm.Tick();

        // Old orders should have been cancelled
        Assert.False(engine.Book.ActiveOrders.ContainsKey(firstBid));
        Assert.False(engine.Book.ActiveOrders.ContainsKey(firstAsk));
    }
}
