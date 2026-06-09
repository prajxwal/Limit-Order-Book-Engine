# Limit Order Book Engine

A high-performance, in-process Limit Order Book (LOB) matching engine in C# / .NET, featuring market microstructure analytics, an autonomous market maker agent, and Almgren-Chriss optimal execution.

Built to demonstrate production-grade quantitative systems engineering — the same architecture and algorithms used on real exchange matching engines and execution desks.

---

## Architecture

```
┌─────────────────────────────────────────────────────────────────┐
│                     External Threads                            │
│              (Market Maker, Execution Agent, etc.)               │
└────────────────────┬────────────────────────────────────────────┘
                     │ Channel<IOrderCommand> (bounded, 65536)
                     ▼
┌─────────────────────────────────────────────────────────────────┐
│                  Matching Engine (Single Reader)                 │
│                                                                 │
│  ┌──────────┐  ┌─────────────┐  ┌────────────────────────────┐ │
│  │ Pre-Trade│  │  OrderBook   │  │    Price-Time Priority     │ │
│  │   Risk   │──│ Bids │ Asks  │──│      FIFO Matching         │ │
│  │  Checks  │  │(desc)│(asc)  │  │  Limit/Market/IOC/FOK      │ │
│  └──────────┘  └─────────────┘  └────────────────────────────┘ │
│                                                                 │
│  ┌──────────────────────────────────────────────────────────┐   │
│  │                   Event Stream                            │   │
│  │  OrderAccepted │ TradeExecuted │ BookUpdated │ ...        │   │
│  └────────────────┬─────────────────────────────────────────┘   │
└───────────────────┼─────────────────────────────────────────────┘
                    │ Channel<IOrderBookEvent>
        ┌───────────┼───────────────┐
        ▼           ▼               ▼
┌──────────┐ ┌────────────┐ ┌──────────────┐
│Analytics │ │Market Maker│ │  Almgren-    │
│  Layer   │ │   Agent    │ │  Chriss      │
│OFI│λ│VPIN│ │Quote│Inv.  │ │  Execution   │
└──────────┘ └────────────┘ └──────────────┘
```

---

## Features

### 1. Matching Engine Core
- **Price-time priority (FIFO)** matching — identical to major equities exchanges
- **4 order types**: Limit, Market, IOC (Immediate or Cancel), FOK (Fill or Kill)
- **Full order lifecycle**: Submit → Accept → [PartialFill]* → Fill / Cancel / Reject
- **Cancel/Replace**: Atomic modify with correct time priority semantics
- **Pre-trade risk checks**: Max order size, price collar, self-trade prevention, duplicate ID rejection
- **L2/L3 market data**: Aggregated depth snapshots and full resting order visibility
- **Structured event stream**: All state transitions published via `Channel<IOrderBookEvent>`

### 2. Market Microstructure Analytics
Real-time signal generation from the order book event stream:

| Signal | Description | Reference |
|--------|-------------|-----------|
| **OFI** (Order Flow Imbalance) | `(ΔBidVol - ΔAskVol) / Total` — short-term price direction signal | Cont, Kukanov, Stoikov (2014) |
| **Kyle's λ** | Price impact per unit signed order flow, estimated via rolling OLS | Kyle (1985) |
| **VPIN** | Volume-synchronized probability of informed trading — toxicity detector | Easley, López de Prado, O'Hara (2012) |

### 3. Market Maker Agent
Autonomous participant running a market making strategy:
- **Quote management**: Bid/ask around mid-price with configurable half-spread
- **Inventory risk**: Skews quotes based on position (Avellaneda-Stoikov style)
- **Adverse selection**: Pulls quotes when OFI signals directional flow
- **Toxicity detection**: Widens/pulls quotes when VPIN exceeds threshold
- **Full P&L tracking**: Realized/unrealized P&L, VWAP, adverse selection cost

### 4. Almgren-Chriss Optimal Execution
Given a large order, computes the optimal execution schedule minimizing:
- **Market impact cost**: Temporary + permanent price impact from trading
- **Timing risk**: Variance of execution cost due to price volatility
- **Adaptive re-optimization**: Feeds real-time Kyle's λ estimates back into the model
- **Efficient frontier**: Computes the full cost-risk tradeoff curve

---

## Data Structures — Why These Choices

| Structure | Used For | Why Not The Alternative |
|-----------|----------|----------------------|
| `SortedDictionary<decimal, PriceLevel>` | Price levels | O(log n) insert/delete (red-black tree). SortedList has O(n) delete. |
| `LinkedList<Order>` per level | FIFO queue | O(1) arbitrary removal via node reference. Queue\<T\> requires O(n) scan for cancel. |
| `Dictionary<long, Order>` | Active order lookup | O(1) cancel/modify by OrderId. |
| `ObjectPool<Order>` | Order allocation | Zero GC pressure on hot path. Orders are rented and returned on fill/cancel. |
| `readonly record struct` events | Event stream | Value-type semantics — no heap allocation when published through channels. |
| `Channel<T>` (bounded, single-reader) | Command pipeline | Lock-free ingestion, deterministic serial execution. Same model as LMAX Disruptor. |

---

## Project Structure

```
├── src/MatchingEngine/
│   ├── Core/
│   │   ├── Order.cs                 # Pooled order with LinkedListNode self-ref
│   │   ├── PriceLevel.cs            # FIFO queue + incremental TotalQuantity
│   │   ├── OrderBook.cs             # SortedDictionary bids (desc) / asks (asc)
│   │   └── MatchingEngine.cs        # Channel-based engine with all matching logic
│   ├── Events/                      # 7 event types as readonly record struct
│   ├── Risk/                        # Pre-trade checks (O(1), synchronous)
│   ├── Commands/                    # Submit, Cancel, Modify command types
│   ├── MarketData/                  # L2/L3 snapshot generation
│   ├── Analytics/
│   │   ├── OrderFlowImbalance.cs    # OFI signal (Cont-Kukanov-Stoikov)
│   │   ├── KylesLambda.cs           # Rolling OLS price impact estimator
│   │   ├── VPIN.cs                  # Volume-synchronized toxicity detector
│   │   └── MicrostructureAnalytics.cs  # Aggregate signal feed
│   ├── Agents/
│   │   ├── MarketMakerAgent.cs      # Autonomous MM with inventory/OFI/VPIN
│   │   ├── MarketMakerConfig.cs     # MM parameters
│   │   └── MarketMakerStats.cs      # P&L, inventory, adverse selection tracking
│   └── Execution/
│       ├── AlmgrenChrissModel.cs    # Optimal execution schedule computation
│       ├── ExecutionSchedule.cs     # Schedule output with formatted display
│       └── ExecutionAgent.cs        # Agent submitting child orders per schedule
├── tests/MatchingEngine.Tests/
│   ├── MatchingEngineTests.cs       # 20 matching engine integration tests
│   ├── PriceLevelTests.cs           # 7 data structure unit tests
│   ├── RiskCheckerTests.cs          # 9 risk check tests
│   ├── AnalyticsTests.cs            # 14 microstructure analytics tests
│   ├── MarketMakerTests.cs          # 6 market maker agent tests
│   └── AlmgrenChrissTests.cs        # 10 execution model tests
└── benchmarks/MatchingEngine.Benchmarks/
    ├── MatchingEngineBenchmarks.cs   # BenchmarkDotNet performance suite
    └── Program.cs
```

---

## Performance Targets

| Metric | Target | How |
|--------|--------|-----|
| Matching throughput | ≥ 500k orders/sec | Single-threaded, zero-alloc hot path |
| Order submission (p99) | < 5 µs | ObjectPool + in-place mutation |
| Cancel latency (p99) | < 1 µs | Hash map + LinkedList node removal |
| Memory allocation | 0 B per submit/cancel | ObjectPool<Order>, readonly record struct events |
| Determinism | Byte-identical replay | Single-reader channel, monotonic timestamps |

---

## Quick Start

```bash
# Build
dotnet build --configuration Release

# Run tests
dotnet test --verbosity normal

# Run benchmarks
dotnet run --project benchmarks/MatchingEngine.Benchmarks/ -c Release
```

### Example: Submit and Match Orders

```csharp
using MatchingEngine.Core;
using MatchingEngine.Commands;

var engine = new MatchingEngine();

// Rest a sell order
engine.ProcessSubmit(new SubmitOrderCommand {
    OrderId = 1, Side = Side.Sell, Type = OrderType.Limit,
    Price = 100.00m, Quantity = 100, ParticipantId = "TraderA"
});

// Submit a crossing buy → fills at 100.00
engine.ProcessSubmit(new SubmitOrderCommand {
    OrderId = 2, Side = Side.Buy, Type = OrderType.Limit,
    Price = 100.00m, Quantity = 50, ParticipantId = "TraderB"
});

// Read events
while (engine.Events.TryRead(out var evt))
    Console.WriteLine(evt);
```

### Example: Almgren-Chriss Execution

```csharp
using MatchingEngine.Execution;

var model = new AlmgrenChrissModel();
var schedule = model.ComputeSchedule(new AlmgrenChrissConfig {
    TotalShares = 50_000,
    TradingHorizon = 1.0,       // 1 trading day
    NumPeriods = 10,             // 10 time slices
    Volatility = 0.30,          // 30% annual vol
    TemporaryImpact = 0.001,    // from Kyle's λ
    PermanentImpact = 0.0001,
    RiskAversion = 0.001        // moderate urgency
});

Console.WriteLine(schedule.ToSummary());
```

---

## Testing

```
Test Run Successful.
Total tests: 66
     Passed: 66
```

| Test Suite | Count | Coverage |
|-----------|-------|----------|
| MatchingEngine | 20 | All order types, matching, cancel, modify, FIFO, self-trade, collar, replay |
| PriceLevel | 7 | FIFO ordering, add/remove, TotalQuantity invariants |
| RiskChecker | 9 | All pre-trade checks in isolation |
| Analytics | 14 | OFI, Kyle's λ, VPIN signals, toxicity detection |
| MarketMaker | 6 | Quoting, inventory skew, P&L, quote management |
| AlmgrenChriss | 10 | Schedule correctness, risk aversion, cost scaling, frontier |

---

## References

1. **Matching Engine**: Price-time priority (FIFO) — standard exchange matching semantics
2. **Threading Model**: LMAX Disruptor pattern — single-reader channel, lock-free ingestion
3. **OFI**: Cont, R., Kukanov, A., Stoikov, S. (2014). *The Price Impact of Order Book Events*
4. **Kyle's Lambda**: Kyle, A.S. (1985). *Continuous Auctions and Insider Trading*
5. **VPIN**: Easley, D., López de Prado, M., O'Hara, M. (2012). *Flow Toxicity and Liquidity in a High-Frequency World*
6. **Market Making**: Avellaneda, M., Stoikov, S. (2008). *High-frequency trading in a limit order book*
7. **Optimal Execution**: Almgren, R., Chriss, N. (2001). *Optimal Execution of Portfolio Transactions*

---

## Tech Stack

`C#` · `.NET` · `BenchmarkDotNet` · `xUnit` · `System.Threading.Channels` · `Microsoft.Extensions.ObjectPool`

---

## License

MIT
