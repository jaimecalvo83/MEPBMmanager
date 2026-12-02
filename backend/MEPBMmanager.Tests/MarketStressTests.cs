namespace MEPBMmanager.Tests;

/// <summary>
/// Market simulation tests. Formulas (relative to turn start):
///   POP = POI - buys(310+315) + sells(320+325), clamped to >= 0
///   PUP = PUI * (1 - (POP - POI) / POI), rounded floor(x + 0.45), floored at ceil(PUO * 0.3)
///   POR = POP + unresolved_buys(310) - unresolved_sells(320), clamped to >= 0
///   PUR = PUI * (1 - (POR - POI) / POI), rounded, floored at ceil(PUO * 0.3)
/// Buy distribution: highest bid first, ties split equally.
/// </summary>
public class MarketStressTests
{
    private static int RoundHalfDown(double v) => (int)Math.Floor(v + 0.45);
    private static int Floor30(int puo) => (int)Math.Ceiling(puo * 0.3);

    private static (int pup, int pur) CalcPrices(int pui, int poi, int puo, int pop, int por)
    {
        var floor = Floor30(puo);
        var pupRaw = poi > 0 ? pui * (1.0 - (double)(pop - poi) / poi) : pui;
        var pup = RoundHalfDown(pupRaw);
        if (pup < floor) pup = floor;

        var purRaw = poi > 0 ? pui * (1.0 - (double)(por - poi) / poi) : pui;
        var pur = RoundHalfDown(purRaw);
        if (pur < floor) pur = floor;

        return (pup, pur);
    }

    private record Order(string Player, int Code, int Amount, int? Price);

    private static (int pop, int pup) CalcForecast(int pui, int poi, int puo, int poo, IEnumerable<Order> orders)
    {
        var buys = orders.Where(o => o.Code is 310 or 315).Sum(o => o.Amount);
        var sells = orders.Where(o => o.Code is 320 or 325).Sum(o => o.Amount);
        var pop = poi - buys + sells;
        if (pop < 0) pop = 0;
        var pupRaw = poi > 0 ? pui * (1.0 - (double)(pop - poi) / poi) : pui;
        var pup = RoundHalfDown(pupRaw);
        var floor = Floor30(puo);
        if (pup < floor) pup = floor;
        return (pop, pup);
    }

    private static (int por, int pur, int[] buyResolved, int[] sellResolved) Resolve(
        int pui, int poi, int puo, int poo, int pop, IEnumerable<Order> orders, int pup, out int[] buyResolved, out int[] sellResolved)
    {
        var orderList = orders.ToList();
        buyResolved = new int[orderList.Count];
        sellResolved = new int[orderList.Count];
        int unresolvedBuysTotal = 0;
        int unresolvedSellsTotal = 0;

        // Paso 1: filtrar por precio (310 < PUP no resuelve, 320 > PUP no resuelve)
        var eligibleBuys = new List<(int idx, int amount, int price)>();
        for (int i = 0; i < orderList.Count; i++)
        {
            var o = orderList[i];
            if (o.Code == 310)
            {
                if (o.Price.HasValue && o.Price.Value < pup)
                {
                    unresolvedBuysTotal += o.Amount;
                    buyResolved[i] = 0;
                }
                else
                {
                    eligibleBuys.Add((i, o.Amount, o.Price ?? pup));
                }
            }
            else if (o.Code == 315)
            {
                eligibleBuys.Add((i, o.Amount, pup));
            }
            else if (o.Code == 320)
            {
                if (o.Price.HasValue && o.Price.Value > pup)
                {
                    unresolvedSellsTotal += o.Amount;
                    sellResolved[i] = 0;
                }
                else
                {
                    sellResolved[i] = o.Amount;
                }
            }
            else if (o.Code == 325)
            {
                sellResolved[i] = o.Amount;
            }
        }

        // Paso 2: reparto por prioridad si la demanda supera el stock disponible
        int stockAvailable = pop;
        var sortedBuys = eligibleBuys.OrderByDescending(b => b.price).ToList();
        int pos = 0;
        while (pos < sortedBuys.Count && stockAvailable > 0)
        {
            int currentPrice = sortedBuys[pos].price;
            var tied = new List<(int idx, int amount, int price)>();
            while (pos < sortedBuys.Count && sortedBuys[pos].price == currentPrice)
            {
                tied.Add(sortedBuys[pos]);
                pos++;
            }
            int tiedTotal = tied.Sum(t => t.amount);
            if (tiedTotal <= stockAvailable)
            {
                foreach (var t in tied)
                {
                    buyResolved[t.idx] = t.amount;
                    stockAvailable -= t.amount;
                }
            }
            else
            {
                var ordered = tied.OrderBy(t => t.amount).ToList();
                int remaining = stockAvailable;
                int nLeft = ordered.Count;
                var granted = new Dictionary<int, int>();
                foreach (var t in ordered)
                {
                    int give = Math.Min(t.amount, remaining / nLeft);
                    granted[t.idx] = give;
                    remaining -= give;
                    nLeft--;
                }
                foreach (var t in ordered)
                {
                    if (remaining <= 0) break;
                    if (granted[t.idx] < t.amount)
                    {
                        granted[t.idx]++;
                        remaining--;
                    }
                }
                foreach (var t in tied)
                {
                    buyResolved[t.idx] = granted[t.idx];
                    unresolvedBuysTotal += t.amount - granted[t.idx];
                }
                stockAvailable = remaining;
            }
        }
        while (pos < sortedBuys.Count)
        {
            buyResolved[sortedBuys[pos].idx] = 0;
            unresolvedBuysTotal += sortedBuys[pos].amount;
            pos++;
        }

        var por = pop + unresolvedBuysTotal - unresolvedSellsTotal;
        if (por < 0) por = 0;
        var purRaw = poi > 0 ? pui * (1.0 - (double)(por - poi) / poi) : pui;
        var pur = RoundHalfDown(purRaw);
        var floor = Floor30(puo);
        if (pur < floor) pur = floor;

        return (por, pur, buyResolved, sellResolved);
    }

    [Theory]
    [InlineData(10, 500, 10, 500, 10)]
    [InlineData(10, 500, 10, 600, 8)]
    [InlineData(10, 500, 10, 400, 12)]
    [InlineData(80, 100, 80, 150, 40)]
    [InlineData(12, 400, 10, 300, 15)]
    [InlineData(11, 600, 10, 700, 9)]
    [InlineData(19, 200, 19, 100, 28)]
    public void Pup_CalculatedCorrectly(int pui, int poi, int puo, int pop, int expectedPup)
    {
        var (_, pup) = CalcPrices(pui, poi, puo, pop, pop);
        Assert.Equal(expectedPup, pup);
    }

    [Theory]
    [InlineData(10, 500, 10, 500, 10)]
    [InlineData(10, 500, 10, 600, 8)]
    [InlineData(10, 500, 10, 400, 12)]
    [InlineData(10, 500, 10, 900, 3)]
    [InlineData(80, 100, 80, 250, 24)]
    [InlineData(3, 1000, 3, 2000, 1)]
    [InlineData(13, 400, 13, 800, 4)]
    [InlineData(19, 200, 19, 500, 6)]
    public void Pur_CalculatedWithFloor(int pui, int poi, int puo, int por, int expectedPur)
    {
        var (_, pur) = CalcPrices(pui, poi, puo, por, por);
        Assert.Equal(expectedPur, pur);
    }

    [Theory]
    [InlineData(10.4, 10)]
    [InlineData(10.45, 10)]
    [InlineData(10.5, 10)]
    [InlineData(10.55, 11)]
    [InlineData(10.6, 11)]
    [InlineData(10.9, 11)]
    [InlineData(10.0, 10)]
    [InlineData(9.5, 9)]
    public void RoundHalfDown_Works(double raw, int expected)
    {
        Assert.Equal(expected, RoundHalfDown(raw));
    }

    [Theory]
    [InlineData(10, 3)]
    [InlineData(80, 24)]
    [InlineData(7, 3)]
    [InlineData(13, 4)]
    [InlineData(3, 1)]
    [InlineData(19, 6)]
    [InlineData(100, 30)]
    public void Floor30_Correct(int puo, int expectedFloor)
    {
        Assert.Equal(expectedFloor, Floor30(puo));
    }

    [Theory]
    [InlineData(10, 500, 10, 5000)]
    [InlineData(10, 500, 10, 10000)]
    [InlineData(80, 100, 80, 5000)]
    [InlineData(3, 1000, 3, 50000)]
    public void Pur_NeverBelow30PercentFloor(int pui, int poi, int puo, int por)
    {
        var (_, pur) = CalcPrices(pui, poi, puo, por, por);
        var floor = Floor30(puo);
        Assert.True(pur >= floor, $"PUR={pur} < floor={floor} for PUO={puo}, POR={por}");
    }

    [Fact]
    public void Turn_BuysExceedStock_HighestBidFirst()
    {
        var orders = new Order[]
        {
            new("P1", 310, 30, 15),
            new("P2", 310, 25, 16),
            new("P3", 310, 20, 14),
            new("P4", 315, 40, null),
            new("P5", 315, 50, null),
            new("P6", 320, 20, 13),
            new("P7", 320, 30, 12),
            new("P8", 320, 25, 10),
            new("P9", 325, 15, null),
            new("P10", 960, 0, null),
        };
        var (pop, pup) = CalcForecast(pui: 10, poi: 480, puo: 10, poo: 500, orders);
        Assert.Equal(405, pop);
        Assert.Equal(12, pup);
        var buyResolved = new int[orders.Length];
        var sellResolved = new int[orders.Length];
        var (por, pur, _, _) = Resolve(10, 480, 10, 500, pop, orders, pup, out buyResolved, out sellResolved);
        Assert.Equal(385, por);
        Assert.Equal(12, pur);
    }

    [Fact]
    public void Turn_ExcessSupply_PriceDrops()
    {
        var orders = new Order[]
        {
            new("P1", 315, 10, null),
            new("P2", 315, 15, null),
            new("P3", 310, 20, 6),
            new("P4", 310, 15, 7),
            new("P5", 320, 50, 10),
            new("P6", 320, 60, 9),
            new("P7", 325, 30, null),
            new("P8", 320, 40, 8),
            new("P9", 320, 20, 7),
            new("P10", 315, 10, null),
        };
        var (pop, pup) = CalcForecast(pui: 10, poi: 600, puo: 10, poo: 500, orders);
        Assert.Equal(730, pop);
        Assert.Equal(8, pup);
        var buyResolved = new int[orders.Length];
        var sellResolved = new int[orders.Length];
        var (por, pur, _, _) = Resolve(10, 600, 10, 500, pop, orders, pup, out buyResolved, out sellResolved);
        Assert.Equal(655, por);
        Assert.Equal(9, pur);
    }

    [Fact]
    public void Turn_StockShortage_ProportionalSplit()
    {
        var orders = new Order[]
        {
            new("P1", 310, 100, 20),
            new("P2", 310, 100, 20),
            new("P3", 315, 50, null),
        };
        var (pop, pup) = CalcForecast(pui: 10, poi: 100, puo: 10, poo: 500, orders);
        Assert.Equal(0, pop);
        var buyResolved = new int[orders.Length];
        var sellResolved = new int[orders.Length];
        var (por, pur, br, _) = Resolve(10, 100, 10, 500, pop, orders, pup, out buyResolved, out sellResolved);
        int totalResolved = br[0] + br[1] + br[2];
        Assert.True(totalResolved <= 100, $"Total resuelto {totalResolved} supera el stock 100");
        Assert.Equal(br[0], br[1]);
    }

    [Fact]
    public void Turn_HighestBidGetsPriority()
    {
        var orders = new Order[]
        {
            new("P1", 310, 30, 15),
            new("P2", 310, 30, 20),
            new("P3", 315, 20, null),
        };
        var (pop, pup) = CalcForecast(pui: 10, poi: 100, puo: 10, poo: 500, orders);
        var buyResolved = new int[orders.Length];
        var sellResolved = new int[orders.Length];
        var (por, pur, br, _) = Resolve(10, 100, 10, 500, pop, orders, pup, out buyResolved, out sellResolved);
        Assert.Equal(20, br[1]);
        Assert.True(br[0] + br[2] <= 50, $"P1+P3 resueltos {br[0] + br[2]} superan el resto 20");
    }

    [Fact]
    public void Stress_1000RandomSimulations_MarketNeverBreaks()
    {
        var rng = new Random(42);
        var products = new[]
        {
            (puo: 10, poo: 500),
            (puo: 80, poo: 100),
            (puo: 3, poo: 1000),
            (puo: 7, poo: 600),
            (puo: 13, poo: 400),
            (puo: 19, poo: 200),
            (puo: 10, poo: 800),
        };
        var failures = new List<string>();
        foreach (var (puo, poo) in products)
        {
            int poi = poo;
            int pui = puo;
            for (int turn = 1; turn <= 20; turn++)
            {
                var orders = new List<Order>();
                for (int p = 1; p <= 10; p++)
                {
                    var codeRoll = rng.Next(0, 100);
                    int code = codeRoll switch
                    {
                        < 20 => 310,
                        < 40 => 315,
                        < 70 => 320,
                        < 90 => 325,
                        _ => 960
                    };
                    var amount = rng.Next(0, poo / 5 + 1);
                    int? price = code is 310 or 320
                        ? rng.Next(1, puo * 3 + 1)
                        : null;
                    orders.Add(new($"P{p}", code, amount, price));
                }
                var (pop, pup) = CalcForecast(pui, poi, puo, poo, orders);
                Assert.True(pop >= 0, $"POP negativo: {pop}");
                Assert.True(pup >= Floor30(puo), $"PUP bajo suelo: {pup}");
                var buyResolved = new int[orders.Count];
                var sellResolved = new int[orders.Count];
                var (por, pur, _, _) = Resolve(pui, poi, puo, poo, pop, orders, pup, out buyResolved, out sellResolved);
                var floor = Floor30(puo);
                if (pur < floor)
                {
                    failures.Add($"{puo}/{poo} turn {turn}: PUR={pur} < floor={floor} (POP={pop}, POR={por})");
                    break;
                }
                if (pur > puo * 10)
                {
                    failures.Add($"{puo}/{poo} turn {turn}: PUR={pur} > {puo * 10} (10x PUO)");
                    break;
                }
                if (por < 0)
                {
                    failures.Add($"{puo}/{poo} turn {turn}: POR negativo {por}");
                    break;
                }
                poi = por;
                pui = pur;
            }
        }
        if (failures.Count > 0)
        {
            Assert.Fail(string.Join("\n", failures));
        }
    }

    [Fact]
    public void Stress_10000RandomSimulations_MarketNeverBreaks()
    {
        var rng = new Random(123);
        var products = new[]
        {
            (puo: 10, poo: 500),
            (puo: 80, poo: 100),
            (puo: 3, poo: 1000),
            (puo: 7, poo: 600),
            (puo: 13, poo: 400),
            (puo: 19, poo: 200),
            (puo: 10, poo: 800),
        };
        int failureCount = 0;
        string? firstFailure = null;
        foreach (var (puo, poo) in products)
        {
            int poi = poo;
            int pui = puo;
            for (int turn = 1; turn <= 20; turn++)
            {
                var orders = new List<Order>();
                for (int p = 1; p <= 10; p++)
                {
                    var codeRoll = rng.Next(0, 100);
                    int code = codeRoll switch
                    {
                        < 20 => 310,
                        < 40 => 315,
                        < 70 => 320,
                        < 90 => 325,
                        _ => 960
                    };
                    var amount = rng.Next(0, poo * 3 / 10 + 1);
                    int? price = code is 310 or 320
                        ? rng.Next(1, puo * 3 + 1)
                        : null;
                    orders.Add(new($"P{p}", code, amount, price));
                }
                var (pop, pup) = CalcForecast(pui, poi, puo, poo, orders);
                var buyResolved = new int[orders.Count];
                var sellResolved = new int[orders.Count];
                var (por, pur, _, _) = Resolve(pui, poi, puo, poo, pop, orders, pup, out buyResolved, out sellResolved);
                var floor = Floor30(puo);
                if (pur < floor || pur > puo * 10 || por < 0 || pop < 0)
                {
                    failureCount++;
                    firstFailure ??= $"turn {turn}: POP={pop}, POR={por}, PUR={pur}, floor={floor}";
                }
                poi = por;
                pui = pur;
            }
        }
        Assert.True(failureCount == 0, $"{failureCount} failures. First: {firstFailure}");
    }

    [Fact]
    public void EdgeCase_AllSellsNoBuys_PriceHitsFloor()
    {
        var orders = new Order[]
        {
            new("P1", 320, 100, 5),
            new("P2", 320, 100, 5),
            new("P3", 325, 100, null),
            new("P4", 320, 100, 5),
            new("P5", 320, 100, 5),
            new("P6", 325, 100, null),
            new("P7", 320, 100, 5),
            new("P8", 320, 100, 5),
            new("P9", 325, 100, null),
            new("P10", 320, 100, 5),
        };
        var (pop, pup) = CalcForecast(pui: 10, poi: 500, puo: 10, poo: 500, orders);
        Assert.Equal(1500, pop);
        Assert.Equal(3, pup);
    }

    [Fact]
    public void EdgeCase_AllBuysNoSells_PriceSpikes()
    {
        var orders = new Order[]
        {
            new("P1", 310, 100, 50),
            new("P2", 310, 100, 50),
            new("P3", 315, 100, null),
            new("P4", 310, 100, 50),
            new("P5", 315, 100, null),
            new("P6", 310, 100, 50),
            new("P7", 315, 100, null),
            new("P8", 310, 100, 50),
            new("P9", 315, 100, null),
            new("P10", 310, 100, 50),
        };
        var (pop, pup) = CalcForecast(pui: 10, poi: 100, puo: 10, poo: 500, orders);
        Assert.Equal(0, pop);
    }

    [Fact]
    public void EdgeCase_StockZero_PriceFrozen_MarketSelfHeals()
    {
        // POI = 0: no hay stock inicial. El precio se congela en PUI
        // porque la fórmula dividiría por cero.
        var orders = new Order[]
        {
            new("P1", 315, 20, null),
            new("P2", 310, 30, 15),
            new("P3", 325, 40, null),
            new("P4", 320, 10, 8),
        };
        var (pop, pup) = CalcForecast(pui: 10, poi: 0, puo: 10, poo: 500, orders);
        // POP = max(0, 0 - 50 + 50) = 0
        Assert.Equal(0, pop);
        // PUP = PUI (congelado, sin división por cero)
        Assert.Equal(10, pup);

        var (por, pur, br, sr) = ResolveMods(10, 0, 10, 500, pop,
            orders.Select(o => new ModOrder(o.Player, o.Code, o.Amount, o.Price)).ToList(),
            pup, out var buyR, out var sellR);
        // Compras: stock 0, nadie recibe nada → 50 no resueltas
        Assert.Equal(0, buyR.Sum());
        // Ventas: resuelven (P4 precio 8 > PUP 10? No: 8 <= 10 sí resuelve)
        // POR = 0 + 50 - 0 = 50 → el mercado se reconstruye con las ventas
        Assert.Equal(50, por);
        // PUR congelado en PUI
        Assert.Equal(10, pur);
    }

    [Fact]
    public void MultiTurn_50Turns_NoExplosion()
    {
        var rng = new Random(999);
        int puo = 10, poo = 500;
        int poi = poo, pui = puo;
        for (int turn = 1; turn <= 50; turn++)
        {
            var orders = new List<Order>();
            for (int p = 1; p <= 10; p++)
            {
                var code = rng.Next(0, 100) switch
                {
                    < 25 => 310,
                    < 50 => 315,
                    < 75 => 320,
                    < 95 => 325,
                    _ => 960
                };
                var amount = rng.Next(0, poo / 3);
                int? price = code is 310 or 320 ? rng.Next(1, puo * 2) : null;
                orders.Add(new($"P{p}", code, amount, price));
            }
            var (pop, pup) = CalcForecast(pui, poi, puo, poo, orders);
            var buyResolved = new int[orders.Count];
            var sellResolved = new int[orders.Count];
            var (por, pur, _, _) = Resolve(pui, poi, puo, poo, pop, orders, pup, out buyResolved, out sellResolved);
            var floor = Floor30(puo);
            Assert.True(pur >= floor && pur <= puo * 5,
                $"Turn {turn}: PUR={pur} fuera de rango [{floor}, {puo * 5}]");
            Assert.True(por >= 0 && pop >= 0, $"Turn {turn}: stock negativo POP={pop} POR={por}");
            poi = por;
            pui = pur;
        }
    }

    // ── 11. MASIVO: 25 jugadores, 100 turnos, 6 órdenes, muchas iteraciones ──

    private record ModOrder(string Player, int Code, int Amount, int? Price, int Pct = 0);

    private static (int pop, int pup, int netMod) CalcForecastWithMods(
        int pui, int poi, int puo, int poo, IEnumerable<ModOrder> orders)
    {
        var buys = orders.Where(o => o.Code is 310 or 315).Sum(o => o.Amount);
        var sells = orders.Where(o => o.Code is 320 or 325).Sum(o => o.Amount);
        var pop = poi - buys + sells;
        if (pop < 0) pop = 0;
        var pupRaw = poi > 0 ? pui * (1.0 - (double)(pop - poi) / poi) : pui;
        var pup = RoundHalfDown(pupRaw);
        var netMod = orders.Where(o => o.Code == 960).Sum(o => o.Pct)
                   - orders.Where(o => o.Code == 965).Sum(o => o.Pct);
        if (netMod != 0) pup = pup * (100 + netMod) / 100;
        var floor = Floor30(puo);
        if (pup < floor) pup = floor;
        return (pop, pup, netMod);
    }

    private static (int por, int pur, int[] buyResolved, int[] sellResolved) ResolveMods(
        int pui, int poi, int puo, int poo, int pop, IEnumerable<ModOrder> orders, int pup,
        out int[] buyResolved, out int[] sellResolved)
    {
        var orderList = orders.ToList();
        buyResolved = new int[orderList.Count];
        sellResolved = new int[orderList.Count];
        int unresolvedBuysTotal = 0;
        int unresolvedSellsTotal = 0;

        var eligibleBuys = new List<(int idx, int amount, int price)>();
        for (int i = 0; i < orderList.Count; i++)
        {
            var o = orderList[i];
            if (o.Code == 310)
            {
                if (o.Price.HasValue && o.Price.Value < pup)
                {
                    unresolvedBuysTotal += o.Amount;
                    buyResolved[i] = 0;
                }
                else eligibleBuys.Add((i, o.Amount, o.Price ?? pup));
            }
            else if (o.Code == 315) eligibleBuys.Add((i, o.Amount, pup));
            else if (o.Code == 320)
            {
                if (o.Price.HasValue && o.Price.Value > pup)
                {
                    unresolvedSellsTotal += o.Amount;
                    sellResolved[i] = 0;
                }
                else sellResolved[i] = o.Amount;
            }
            else if (o.Code == 325) sellResolved[i] = o.Amount;
        }

        int stockAvailable = pop;
        var sortedBuys = eligibleBuys.OrderByDescending(b => b.price).ToList();
        int pos = 0;
        while (pos < sortedBuys.Count && stockAvailable > 0)
        {
            int currentPrice = sortedBuys[pos].price;
            var tied = new List<(int idx, int amount, int price)>();
            while (pos < sortedBuys.Count && sortedBuys[pos].price == currentPrice)
            {
                tied.Add(sortedBuys[pos]);
                pos++;
            }
            int tiedTotal = tied.Sum(t => t.amount);
            if (tiedTotal <= stockAvailable)
            {
                foreach (var t in tied)
                {
                    buyResolved[t.idx] = t.amount;
                    stockAvailable -= t.amount;
                }
            }
            else
            {
                // Reparto justo con tope: nadie recibe más de lo pedido.
                // Se ordena por cantidad ascendente y se da min(pedido, resto/n_restantes).
                var ordered = tied.OrderBy(t => t.amount).ToList();
                int remaining = stockAvailable;
                int nLeft = ordered.Count;
                var granted = new Dictionary<int, int>();
                foreach (var t in ordered)
                {
                    int give = Math.Min(t.amount, remaining / nLeft);
                    granted[t.idx] = give;
                    remaining -= give;
                    nLeft--;
                }
                // Repartir el resto por redondeo entre los que aún quieren más
                foreach (var t in ordered)
                {
                    if (remaining <= 0) break;
                    if (granted[t.idx] < t.amount)
                    {
                        granted[t.idx]++;
                        remaining--;
                    }
                }
                foreach (var t in tied)
                {
                    buyResolved[t.idx] = granted[t.idx];
                    unresolvedBuysTotal += t.amount - granted[t.idx];
                }
                stockAvailable = remaining;
            }
        }
        while (pos < sortedBuys.Count)
        {
            buyResolved[sortedBuys[pos].idx] = 0;
            unresolvedBuysTotal += sortedBuys[pos].amount;
            pos++;
        }

        var por = pop + unresolvedBuysTotal - unresolvedSellsTotal;
        if (por < 0) por = 0;
        var purRaw = poi > 0 ? pui * (1.0 - (double)(por - poi) / poi) : pui;
        var pur = RoundHalfDown(purRaw);
        var floor = Floor30(puo);
        if (pur < floor) pur = floor;

        return (por, pur, buyResolved, sellResolved);
    }

    private static List<string> RunMassiveSim(int seed, int players, int turns, int amountScale, bool extremePrices)
    {
        var rng = new Random(seed);
        var products = new[]
        {
            (puo: 10, poo: 500),
            (puo: 80, poo: 100),
            (puo: 3, poo: 1000),
            (puo: 7, poo: 600),
            (puo: 13, poo: 400),
            (puo: 19, poo: 200),
            (puo: 10, poo: 800),
        };
        var failures = new List<string>();

        foreach (var (puo, poo) in products)
        {
            int poi = poo;
            int pui = puo;
            var seenCodes = new HashSet<int>();

            for (int turn = 1; turn <= turns; turn++)
            {
                var orders = new List<ModOrder>();
                for (int p = 1; p <= players; p++)
                {
                    var roll = rng.Next(0, 100);
                    int code = roll switch
                    {
                        < 18 => 310,
                        < 36 => 315,
                        < 54 => 320,
                        < 72 => 325,
                        < 86 => 960,
                        _ => 965
                    };
                    seenCodes.Add(code);
                    int amount = amountScale switch
                    {
                        0 => rng.Next(0, 2),
                        1 => rng.Next(0, poo / 5 + 1),
                        2 => rng.Next(0, poo * 2 + 1),
                        _ => rng.Next(0, poo * 5 + 1),
                    };
                    int? price = null;
                    int pct = 0;
                    if (code is 310 or 320)
                        price = extremePrices ? rng.Next(1, puo * 10 + 1) : rng.Next(1, puo * 3 + 1);
                    if (code is 960 or 965)
                        pct = rng.Next(1, 11);
                    orders.Add(new($"P{p}", code, amount, price, pct));
                }

                var (pop, pup, netMod) = CalcForecastWithMods(pui, poi, puo, poo, orders);

                if (pop < 0) { failures.Add($"[{puo}/{poo}] t{turn}: POP negativo {pop}"); break; }
                if (pup < Floor30(puo)) { failures.Add($"[{puo}/{poo}] t{turn}: PUP {pup} bajo suelo {Floor30(puo)} (mod={netMod})"); break; }
                if (pup > puo * 20) { failures.Add($"[{puo}/{poo}] t{turn}: PUP {pup} > 20xPUO (mod={netMod})"); break; }

                var (por, pur, br, sr) = ResolveMods(pui, poi, puo, poo, pop, orders, pup,
                    out var buyResolved, out var sellResolved);

                for (int i = 0; i < orders.Count; i++)
                {
                    if (orders[i].Code is 310 or 315 && (br[i] < 0 || br[i] > orders[i].Amount))
                    { failures.Add($"[{puo}/{poo}] t{turn}: buyResolved[{i}]={br[i]} fuera de [0,{orders[i].Amount}]"); break; }
                    if (orders[i].Code is 320 or 325 && (sr[i] < 0 || sr[i] > orders[i].Amount))
                    { failures.Add($"[{puo}/{poo}] t{turn}: sellResolved[{i}]={sr[i]} fuera de [0,{orders[i].Amount}]"); break; }
                }
                if (failures.Count > 0) break;

                int totalBuyResolved = 0;
                for (int i = 0; i < orders.Count; i++)
                    if (orders[i].Code is 310 or 315) totalBuyResolved += br[i];
                if (totalBuyResolved > pop && pop >= 0)
                { failures.Add($"[{puo}/{poo}] t{turn}: compras resueltas {totalBuyResolved} > POP {pop}"); break; }

                if (por < 0) { failures.Add($"[{puo}/{poo}] t{turn}: POR negativo {por}"); break; }
                if (pur < Floor30(puo)) { failures.Add($"[{puo}/{poo}] t{turn}: PUR {pur} bajo suelo"); break; }
                if (pur > puo * 20) { failures.Add($"[{puo}/{poo}] t{turn}: PUR {pur} > 20xPUO"); break; }

                poi = por;
                pui = pur;
            }
        }
        return failures;
    }

    [Fact]
    public void Massive_25Players_100Turns_Normal()
    {
        var allFailures = new List<string>();
        for (int seed = 1; seed <= 20; seed++)
        {
            var fails = RunMassiveSim(seed, players: 25, turns: 100, amountScale: 1, extremePrices: false);
            foreach (var f in fails) allFailures.Add($"seed {seed}: {f}");
        }
        Assert.True(allFailures.Count == 0,
            $"{allFailures.Count} fallos en 20 sims x 7 productos x 100 turnos x 25 jugadores:\n" + string.Join("\n", allFailures.Take(20)));
    }

    [Fact]
    public void Massive_25Players_100Turns_ExtremeAmounts()
    {
        var allFailures = new List<string>();
        for (int seed = 101; seed <= 120; seed++)
        {
            var fails = RunMassiveSim(seed, players: 25, turns: 100, amountScale: 3, extremePrices: true);
            foreach (var f in fails) allFailures.Add($"seed {seed}: {f}");
        }
        Assert.True(allFailures.Count == 0,
            $"{allFailures.Count} fallos con cantidades extremas:\n" + string.Join("\n", allFailures.Take(20)));
    }

    [Fact]
    public void Massive_ForcedScenarios()
    {
        var failures = new List<string>();

        // A: todos compran, nadie vende, 25 jugadores, cantidades enormes
        {
            var orders = new List<ModOrder>();
            for (int p = 1; p <= 25; p++)
                orders.Add(new($"P{p}", p % 2 == 0 ? 310 : 315, 500, p % 2 == 0 ? 50 : null));
            var (pop, pup, _) = CalcForecastWithMods(10, 500, 10, 500, orders);
            if (pop < 0) failures.Add($"A: POP {pop} < 0");
            var (por, pur, br, _) = ResolveMods(10, 500, 10, 500, pop, orders, pup,
                out var buyR, out var sellR);
            int total = buyR.Sum();
            if (total > pop) failures.Add($"A: resueltas {total} > POP {pop}");
            if (por < 0 || pur < Floor30(10)) failures.Add($"A: POR={por} PUR={pur}");
        }

        // B: todos venden, nadie compra
        {
            var orders = new List<ModOrder>();
            for (int p = 1; p <= 25; p++)
                orders.Add(new($"P{p}", p % 2 == 0 ? 320 : 325, 500, p % 2 == 0 ? 1 : null));
            var (pop, pup, _) = CalcForecastWithMods(10, 500, 10, 500, orders);
            if (pop < 0) failures.Add($"B: POP {pop} < 0");
            if (pup < Floor30(10)) failures.Add($"B: PUP {pup} bajo suelo");
            var (por, pur, _, _) = ResolveMods(10, 500, 10, 500, pop, orders, pup,
                out var buyR, out var sellR);
            if (por < 0 || pur < Floor30(10)) failures.Add($"B: POR={por} PUR={pur}");
        }

        // C: 25 órdenes 960 en el mismo producto (+1..10 cada una)
        {
            var rng = new Random(7);
            var orders = new List<ModOrder>();
            for (int p = 1; p <= 25; p++)
                orders.Add(new($"P{p}", 960, 0, null, rng.Next(1, 11)));
            var (_, pup, netMod) = CalcForecastWithMods(10, 500, 10, 500, orders);
            if (pup < Floor30(10)) failures.Add($"C: PUP {pup} bajo suelo con mod {netMod}");
        }

        // D: 25 órdenes 965 en el mismo producto
        {
            var rng = new Random(9);
            var orders = new List<ModOrder>();
            for (int p = 1; p <= 25; p++)
                orders.Add(new($"P{p}", 965, 0, null, rng.Next(1, 11)));
            var (_, pup, netMod) = CalcForecastWithMods(10, 500, 10, 500, orders);
            if (pup < Floor30(10)) failures.Add($"D: PUP {pup} bajo suelo con mod {netMod}");
        }

        // E: cantidades cero en todo
        {
            var orders = new List<ModOrder>();
            for (int p = 1; p <= 25; p++)
                orders.Add(new($"P{p}", 310 + (p % 4) * 5, 0, 10));
            var (pop, pup, _) = CalcForecastWithMods(10, 500, 10, 500, orders);
            if (pop != 500) failures.Add($"E: POP {pop} != 500 con cantidades cero");
            if (pup != 10) failures.Add($"E: PUP {pup} != 10 sin movimiento");
        }

        // F: mithril con stock 1 y 25 compradores
        {
            var orders = new List<ModOrder>();
            for (int p = 1; p <= 25; p++)
                orders.Add(new($"P{p}", 310, 10, 100 + p));
            var (pop, pup, _) = CalcForecastWithMods(80, 1, 80, 100, orders);
            if (pop < 0) failures.Add($"F: POP {pop} < 0");
            var (por, pur, br, _) = ResolveMods(80, 1, 80, 100, pop, orders, pup,
                out var buyR, out var sellR);
            int total = buyR.Sum();
            if (total > pop) failures.Add($"F: resueltas {total} > POP {pop}");
            var topBidder = buyR[24];
            for (int i = 0; i < 24; i++)
                if (buyR[i] > topBidder) failures.Add($"F: P{i + 1} con puja menor recibió más que el mejor postor");
        }

        // G: 25 jugadores empatados al mismo precio, reparto equitativo
        {
            var orders = new List<ModOrder>();
            for (int p = 1; p <= 25; p++)
                orders.Add(new($"P{p}", 310, 10, 15));
            var (pop, pup, _) = CalcForecastWithMods(10, 100, 10, 500, orders);
            var (por, pur, br, _) = ResolveMods(10, 100, 10, 500, pop, orders, pup,
                out var buyR, out var sellR);
            int max = buyR.Max(), min = buyR.Min();
            if (max - min > 1) failures.Add($"G: reparto no equitativo max={max} min={min}");
            if (buyR.Sum() > pop) failures.Add($"G: suma {buyR.Sum()} > POP {pop}");
        }

        Assert.True(failures.Count == 0, "Fallos en escenarios forzados:\n" + string.Join("\n", failures));
    }
}



