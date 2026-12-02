using System.Text.Json;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

/// <summary>Caravans, market pools and nation logistics.</summary>
public sealed partial class TurnProcessor
{

    // ── MARKET ──

    private static readonly string[] MarketProducts = { "timber", "leather", "bronze", "steel", "mithril", "mounts", "food" };

    private static readonly Dictionary<string, (int Buy, int Sell)> MarketPrice = new()
    {
        ["timber"] = (12, 8),
        ["leather"] = (8, 5),
        ["bronze"] = (12, 8),
        ["steel"] = (14, 9),
        ["mithril"] = (95, 63),
        ["mounts"] = (22, 15),
        ["food"] = (3, 2)
    };

    public static (int Buy, int Sell) MarketRate(string product) =>
        MarketPrice.TryGetValue((product ?? "").ToLower(), out var p) ? p : (0, 0);

    /// <summary>Precio efectivo: base ± mods 960/965. Misma fórmula en resolve
    /// y estimate (la base sale de la fila MarketPrice o de la estática).</summary>
    public static int AdjustedBuyPrice(int baseBuy, int modPct) =>
        modPct != 0 ? baseBuy * (100 + modPct) / 100 : baseBuy;

    public static int AdjustedSellPrice(int baseSell, int modPct) =>
        modPct != 0 ? baseSell * (100 - modPct) / 100 : baseSell;


    public static readonly Dictionary<int, int> RecruitCostPerUnit = new()
    {
        [400] = 200, [404] = 120, [408] = 150, [412] = 80, [416] = 100, [420] = 60
    };


    public static int MarketBuyPoolFor(string product) =>
        MarketBuyPool.TryGetValue((product ?? "").ToLower(), out var v) ? v : 0;


    public static int MarketSellCapGold() => MarketSellCap;


    public static IReadOnlyList<string> MarketProductList() => MarketProducts;


    public static bool IsMarketProductName(string? p, out string canon) => IsMarketProduct(p, out canon);


    private const int MarketSellCap = 20000;

    private static readonly Dictionary<string, int> MarketBuyPool = new()
    {
        ["timber"] = 5000,
        ["leather"] = 6000,
        ["bronze"] = 4000,
        ["steel"] = 3000,
        ["mithril"] = 500,
        ["food"] = 24293,
        ["mounts"] = 2000
    };

    private Dictionary<string, int> _nationSellValue = new();

    private Dictionary<string, int> _marketBuyLeft = new();

    /// <summary>Current supply level per product (POI at start, POP before resolution, POR after). Used for price calculation.</summary>
    private Dictionary<string, int> _productSupply = new();

    /// <summary>Per-product price modification percentage for the current turn
    /// (960/965 del turno ANTERIOR: aplican al siguiente, como dice su texto).
    /// Positive = buy price goes up, sell price goes down. Negative = opposite.</summary>
    private Dictionary<string, int> _productPriceModPct = new();

    /// <summary>Filas MarketPrice del juego (base vigente: semilla o PUR
    /// anterior). Se aseguran al procesar para partidas ya empezadas.</summary>
    private Dictionary<string, MarketPrice> _marketRows = new();

    /// <summary>Demanda/oferta no resuelta por producto (para POR/PUR).</summary>
    private Dictionary<string, int> _unresolvedBuys = new();

    private Dictionary<string, int> _unresolvedSells = new();

    /// <summary>Crea las filas que falten (con SaveChanges: la semilla debe
    /// ser visible para las consultas siguientes) y cachea la base vigente.</summary>
    private void EnsureMarketRows(string gameId)
    {
        var existing = _db.MarketPrices.Where(mp => mp.GameId == gameId).Select(mp => mp.Good).ToHashSet();
        var missing = false;
        foreach (var p in MarketProducts)
        {
            if (existing.Contains(p)) continue;
            var (buy, sell) = MarketRate(p);
            _db.MarketPrices.Add(new MarketPrice
            {
                Id = Guid.NewGuid().ToString(),
                GameId = gameId,
                Good = p,
                BuyPrice = buy,
                SellPrice = sell,
                Supply = MarketBuyPoolFor(p),
                OriginalUnitPrice = buy,
                OriginalSupply = MarketBuyPoolFor(p)
            });
            missing = true;
        }
        if (missing) _db.SaveChanges();
        _marketRows = _db.MarketPrices.Where(mp => mp.GameId == gameId).ToList()
            .GroupBy(mp => mp.Good).ToDictionary(g => g.Key, g => g.First());
    }

    private (int Buy, int Sell) CurrentBasePrices(string product) =>
        _marketRows.TryGetValue((product ?? "").ToLower(), out var row)
            ? (row.BuyPrice, row.SellPrice)
            : MarketRate(product);


    private static bool IsMarketProduct(string? p, out string canon)
    {
        canon = (p ?? "").ToLower() switch
        {
            "wood" or "timber" => "timber",
            "leather" => "leather",
            "bronze" => "bronze",
            "steel" => "steel",
            "mithril" => "mithril",
            "mount" or "mounts" or "horse" => "mounts",
            "food" => "food",
            _ => ""
        };
        return !string.IsNullOrEmpty(canon) && MarketPrice.ContainsKey(canon);
    }


    private int GetStock(Nation n, string p) => p switch
    {
        "timber" => n.Timber, "leather" => n.Leather, "bronze" => n.Bronze,
        "steel" => n.Steel, "mithril" => n.Mithril, "mounts" => n.Mounts, "food" => n.Food, _ => 0
    };

    private void AddStock(Nation n, string p, int a) { switch (p) { case "timber": n.Timber += a; break; case "leather": n.Leather += a; break; case "bronze": n.Bronze += a; break; case "steel": n.Steel += a; break; case "mithril": n.Mithril += a; break; case "mounts": n.Mounts += a; break; case "food": n.Food += a; break; } }

    private void RemoveStock(Nation n, string p, int a) { switch (p) { case "timber": n.Timber = Math.Max(0, n.Timber - a); break; case "leather": n.Leather = Math.Max(0, n.Leather - a); break; case "bronze": n.Bronze = Math.Max(0, n.Bronze - a); break; case "steel": n.Steel = Math.Max(0, n.Steel - a); break; case "mithril": n.Mithril = Math.Max(0, n.Mithril - a); break; case "mounts": n.Mounts = Math.Max(0, n.Mounts - a); break; case "food": n.Food = Math.Max(0, n.Food - a); break; } }


    /// <summary>Calculate net price modification per product from all 960/965 orders.
    /// Aggregates increases and decreases across all nations. Each nation can only
    /// submit one direction per product.</summary>
    /// <summary>Net price mod % for a product from 960/965 orders.
    /// Shared by resolve and estimate validation so both forecast the same
    /// sell price (a 310 bid below it warns at estimate and fails at resolve).</summary>
    public static int PriceModPctFor(string product, IEnumerable<(int Code, string? Product, int Pct)> orders)
    {
        var totalIncrease = 0;
        var totalDecrease = 0;
        foreach (var (code, prod, pct) in orders)
        {
            if (!string.Equals(prod, product, StringComparison.OrdinalIgnoreCase)) continue;
            var clamped = Math.Clamp(pct, 1, 10);
            if (code == 960) totalIncrease += clamped;
            else if (code == 965) totalDecrease += clamped;
        }
        return totalIncrease - totalDecrease;
    }

    /// <summary>Calculate net price modification per product from the PREVIOUS
    /// turn's resolved 960/965 orders (aplican al turno siguiente, como dice
    /// su texto). Aggregates increases and decreases across all nations.</summary>
    public void CalculatePriceModifications(Game game, Turn currentTurn)
    {
        _productPriceModPct.Clear();
        foreach (var p in MarketProducts) _productPriceModPct[p] = 0;

        var prevTurn = game.Turns.FirstOrDefault(t => t.Number == currentTurn.Number - 1 && t.Status != "orders_open");
        if (prevTurn == null) return;

        // Group by product, then aggregate all nations
        var triples = new List<(int Code, string? Product, int Pct)>();
        foreach (var o in prevTurn.Orders.Where(o => o.Code is 960 or 965 && o.Status == "resolved"))
        {
            var parameters = ParseParameters(o.Parameters);
            if (!parameters.TryGetValue("product", out var pEl)) continue;
            var productRaw = pEl.GetString();
            if (!IsMarketProduct(productRaw, out var product)) continue;
            var pct = parameters.TryGetValue("percentage", out var pctEl) && pctEl.TryGetInt32(out var parsed) ? parsed : 1;
            triples.Add((o.Code, product, pct));
        }

        // For each product: sum all increases, sum all decreases, compute net
        foreach (var p in MarketProducts)
            _productPriceModPct[p] = PriceModPctFor(p, triples);
    }


    /// <summary>Calculate POP and PUP for each product based on all market orders.
    /// POP = POI - buys + sells (clamped to 0)
    /// PUP = PUI * (1 - (POP - POI) / POI), rounded with floor at 30% of PUO.
    /// Solo fija POP (_productSupply para POR); el PUP alimenta la fila vía
    /// FinalizeMarketPrices. Los mods 960/965 van por canal aparte
    /// (_productPriceModPct) y aquí NO se tocan.</summary>
    public void CalculateMarketForecast(Game game, Turn currentTurn, Dictionary<string, MarketPrice> marketPrices)
    {
        foreach (var p in MarketProducts)
        {
            var mp = marketPrices[p];
            var poi = mp.Supply;

            var orders = currentTurn.Orders.Where(o => o.Status == "pending").ToList();
            var buys = orders.Where(o => o.Code is 310 or 315).Sum(o => OrderProductAmount(o, p));
            var sells = orders.Where(o => o.Code is 320 or 325).Sum(o => OrderProductAmount(o, p));

            var pop = poi - buys + sells;
            if (pop < 0) pop = 0;

            _productSupply[p] = pop;
        }
    }


    /// <summary>Calculate POR and PUR after all orders are resolved.
    /// POR = POP + unresolved_buys - unresolved_sells (clamped to 0)
    /// PUR = PUI * (1 - (POR - POI) / POI), rounded with floor at 30% of PUO.</summary>
    public void FinalizeMarketPrices(Game game, Turn currentTurn, Dictionary<string, MarketPrice> marketPrices,
        int unresolvedBuysTotal, int unresolvedSellsTotal, string product)
    {
        if (!marketPrices.TryGetValue(product, out var mp) || !IsMarketProduct(product, out var canon)) return;

        var puo = mp.OriginalUnitPrice > 0 ? mp.OriginalUnitPrice : MarketPrice[canon].Buy;
        var poi = mp.Supply;
        var pui = mp.BuyPrice > 0 ? mp.BuyPrice : MarketPrice[canon].Buy;
        var pop = _productSupply.GetValueOrDefault(canon, poi);

        var por = pop + unresolvedBuysTotal - unresolvedSellsTotal;
        if (por < 0) por = 0;
        var purRaw = poi > 0 ? pui * (1.0 - (double)(por - poi) / poi) : pui;
        var pur = RoundPrice(purRaw);
        var floor = PriceFloor(puo);
        if (pur < floor) pur = floor;

        mp.Supply = por;
        mp.BuyPrice = pur;
        mp.SellPrice = RoundPrice(pur * 0.67);
    }


    /// <summary>Fase de mercado tras resolver: cristaliza POR/PUR por producto
    /// en la tabla con la demanda no resuelta (base del turno siguiente).
    /// El POP lo fijó CalculateMarketForecast antes de resolver.</summary>
    private void FinalizeMarketPhase(Game game, Turn currentTurn, List<object> results)
    {
        var rows = _db.MarketPrices.Where(mp => mp.GameId == game.Id).ToList();
        var dict = rows.GroupBy(mp => mp.Good).ToDictionary(g => g.Key, g => g.First());
        if (dict.Count == 0) return;
        foreach (var p in MarketProducts)
        {
            if (!dict.TryGetValue(p, out _)) continue;
            var before = (dict[p].Supply, dict[p].BuyPrice);
            FinalizeMarketPrices(game, currentTurn, dict,
                _unresolvedBuys.GetValueOrDefault(p, 0),
                _unresolvedSells.GetValueOrDefault(p, 0), p);
            if ((dict[p].Supply, dict[p].BuyPrice) != before)
                results.Add(new
                {
                    type = "market",
                    product = p,
                    message = $"Market {p}: supply {before.Supply}->{dict[p].Supply}, buy {before.BuyPrice}->{dict[p].BuyPrice}"
                });
        }
    }


    private static int OrderProductAmount(Order order, string product)
    {
        if (!string.IsNullOrEmpty(order.Parameters))
        {
            try
            {
                using var doc = JsonDocument.Parse(order.Parameters);
                if (doc.RootElement.TryGetProperty("product", out var pEl) && pEl.GetString()?.ToLower() == product)
                {
                    if (doc.RootElement.TryGetProperty("amount", out var aEl) && aEl.TryGetInt32(out var amt))
                        return amt;
                    if (doc.RootElement.TryGetProperty("percentage", out var peEl) && peEl.TryGetInt32(out var pct))
                    {
                        var stock = 0;
                        if (order.Nation != null)
                        {
                            stock = product switch
                            {
                                "timber" => order.Nation.Timber,
                                "leather" => order.Nation.Leather,
                                "bronze" => order.Nation.Bronze,
                                "steel" => order.Nation.Steel,
                                "mithril" => order.Nation.Mithril,
                                "mounts" => order.Nation.Mounts,
                                "food" => order.Nation.Food,
                                _ => 0
                            };
                        }
                        return stock * pct / 100;
                    }
                }
            }
            catch { }
        }
        return 0;
    }


    private object ProcessBidCaravans(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("product", out var pEl) || !IsMarketProduct(pEl.GetString(), out var product))
            return MakeResult(order, "No valid product specified", false);
        if (!parameters.TryGetValue("amount", out var amtEl))
            return MakeResult(order, "No amount specified", false);
        var requested = amtEl.GetInt32();

        // 10% pool cap
        var poolTotal = _marketBuyLeft.GetValueOrDefault(product);
        var maxFromPool = poolTotal / 10;
        if (maxFromPool < 1) maxFromPool = 1;

        var (_, sellPrice) = AdjustedMarketRate(product);
        var bid = parameters.TryGetValue("price", out var prEl) ? prEl.GetInt32() : sellPrice;

        // If bid price is below the adjusted sell price (market forecast), don't buy
        if (bid < sellPrice)
        {
            _unresolvedBuys[product] = _unresolvedBuys.GetValueOrDefault(product) + requested;
            return MakeResult(order, $"Bid {bid} below market price {sellPrice}", false);
        }

        var available = _marketBuyLeft.GetValueOrDefault(product);
        var amount = Math.Min(requested, Math.Min(available, maxFromPool));
        if (order.Nation.Gold < amount * bid) amount = order.Nation.Gold / bid;
        if (amount <= 0)
        {
            _unresolvedBuys[product] = _unresolvedBuys.GetValueOrDefault(product) + requested;
            return MakeResult(order, $"Cannot buy {product}: insufficient gold or sold out", false);
        }
        _unresolvedBuys[product] = _unresolvedBuys.GetValueOrDefault(product) + Math.Max(0, requested - amount);

        var cost = amount * bid;
        order.Nation.Gold -= cost;
        LedgerBought(order.NationId, product, amount, cost);
        if (product == "food" && order.Army != null) order.Army.Food += amount;
        else AddStock(order.Nation, product, amount);
        _marketBuyLeft[product] = available - amount;
        order.Status = "resolved";
        order.Result = $"Bid won: bought {amount} {product} for {cost} gold (bid {bid}, max from pool {maxFromPool})";
        return MakeResult(order, order.Result);
    }


    private object ProcessPurchaseCaravans(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("product", out var pEl) || !IsMarketProduct(pEl.GetString(), out var product))
            return MakeResult(order, "No valid product specified", false);
        if (!parameters.TryGetValue("amount", out var amtEl))
            return MakeResult(order, "No amount specified", false);
        var requested = amtEl.GetInt32();
        if (requested <= 0) return MakeResult(order, "Amount must be positive", false);

        var (buyPrice, _) = AdjustedMarketRate(product);
        var effectiveBuy = NationAbilities.MarketBuyPrice(order.Nation?.Name, buyPrice);
        var available = _marketBuyLeft.GetValueOrDefault(product);
        var amount = Math.Min(requested, available);
        if (order.Nation.Gold < amount * effectiveBuy) amount = order.Nation.Gold / effectiveBuy;
        if (amount <= 0)
        {
            _unresolvedBuys[product] = _unresolvedBuys.GetValueOrDefault(product) + requested;
            return MakeResult(order, $"Cannot buy {product}: insufficient gold or sold out", false);
        }
        _unresolvedBuys[product] = _unresolvedBuys.GetValueOrDefault(product) + Math.Max(0, requested - amount);

        var cost = amount * effectiveBuy;
        order.Nation.Gold -= cost;
        LedgerBought(order.NationId, product, amount, cost);
        if (product == "food" && order.Army != null) order.Army.Food += amount;
        else AddStock(order.Nation, product, amount);
        _marketBuyLeft[product] = available - amount;
        order.Status = "resolved";
        order.Result = $"Bought {amount} {product} from market for {cost} gold (price {effectiveBuy})";
        return MakeResult(order, order.Result);
    }


    private object ProcessSellCaravans(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("product", out var pEl) || !IsMarketProduct(pEl.GetString(), out var product))
            return MakeResult(order, "No valid product specified", false);
        if (!parameters.TryGetValue("amount", out var amtEl))
            return MakeResult(order, "No amount specified", false);
        var requested = amtEl.GetInt32();
        if (requested <= 0) return MakeResult(order, "Amount must be positive", false);

        // No longer checking city stock - sell from all cities proportionally
        var (_, sellPrice) = AdjustedMarketRate(product);
        var effectiveSell = NationAbilities.MarketSellPrice(order.Nation?.Name, sellPrice);

        // Check if the requested price is above the market forecast (don't sell if price too high)
        if (parameters.TryGetValue("price", out var prEl))
        {
            var askPrice = prEl.GetInt32();
            if (askPrice > sellPrice)
            {
                _unresolvedSells[product] = _unresolvedSells.GetValueOrDefault(product) + requested;
                return MakeResult(order, $"Ask price {askPrice} above market price {sellPrice}", false);
            }
        }

        // 10% pool cap for sell orders
        var poolTotal = MarketBuyPoolFor(product);
        var maxFromPool = poolTotal / 10;
        if (maxFromPool < 1) maxFromPool = 1;

        var stock = GetStock(order.Nation, product);
        var amount = Math.Min(requested, Math.Min(stock, maxFromPool));
        var value = amount * effectiveSell;
        var spent = _nationSellValue.GetValueOrDefault(order.NationId);
        if (spent + value > MarketSellCap)
        {
            amount = (MarketSellCap - spent) / effectiveSell;
            value = amount * effectiveSell;
        }
        if (amount <= 0)
        {
            _unresolvedSells[product] = _unresolvedSells.GetValueOrDefault(product) + requested;
            return MakeResult(order, $"Sell limit reached this turn ({MarketSellCap} gold)", false);
        }
        _unresolvedSells[product] = _unresolvedSells.GetValueOrDefault(product) + Math.Max(0, requested - amount);

        RemoveStock(order.Nation, product, amount);
        order.Nation.Gold += value;
        _nationSellValue[order.NationId] = spent + value;
        LedgerSold(order.NationId, product, amount, value);
        order.Status = "resolved";
        order.Result = $"Sold {amount} {product} for {value} gold (price {effectiveSell}, max from pool {maxFromPool})";
        return MakeResult(order, order.Result);
    }


    private object ProcessNationSell(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("product", out var pEl) || !IsMarketProduct(pEl.GetString(), out var product))
            return MakeResult(order, "No valid product specified", false);
        var pct = parameters.TryGetValue("percentage", out var pe) ? Math.Clamp(pe.GetInt32(), 0, 100) : 100;

        var (_, sellPrice) = AdjustedMarketRate(product);
        var effectiveSell = NationAbilities.MarketSellPrice(order.Nation?.Name, sellPrice);
        var stock = GetStock(order.Nation, product);
        var wanted = stock * pct / 100;
        var amount = wanted;
        var value = amount * effectiveSell;
        var spent = _nationSellValue.GetValueOrDefault(order.NationId);
        if (spent + value > MarketSellCap)
        {
            amount = (MarketSellCap - spent) / effectiveSell;
            value = amount * effectiveSell;
        }
        if (amount <= 0)
        {
            _unresolvedSells[product] = _unresolvedSells.GetValueOrDefault(product) + wanted;
            return MakeResult(order, $"Sell limit reached this turn ({MarketSellCap} gold)", false);
        }
        _unresolvedSells[product] = _unresolvedSells.GetValueOrDefault(product) + Math.Max(0, wanted - amount);

        RemoveStock(order.Nation, product, amount);
        order.Nation.Gold += value;
        _nationSellValue[order.NationId] = spent + value;
        LedgerSold(order.NationId, product, amount, value);
        order.Status = "resolved";
        order.Result = $"Nation sold {amount} {product} ({pct}%) for {value} gold (price {effectiveSell})";
        return MakeResult(order, order.Result);
    }


    // 947: logística nacional (gratis): de la reserva al Stores de un PC
    // propio no asediado en el hex (avitualla a los ejércitos que pasen).
    private object ProcessNationTransport(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (!parameters.TryGetValue("resource", out var resEl) || !parameters.TryGetValue("amount", out var amtEl))
            return MakeResult(order, "Missing resource or amount", false);

        if (!IsMarketProduct(resEl.GetString(), out var resource))
            return MakeResult(order, "Resource must be timber, leather, bronze, steel, mithril, mounts or food", false);
        var requested = amtEl.GetInt32();
        if (requested <= 0) return MakeResult(order, "Amount must be positive", false);

        var hex = order.Character?.LocationHex;
        var pc = hex == null ? null : order.Nation.PopulationCentres
            .FirstOrDefault(p => p.LocationHex == hex && p.NationId == order.NationId);
        if (pc == null) return MakeResult(order, "Must be at one of your population centres", false);
        if (pc.IsSieged) return MakeResult(order, $"{pc.Name} is under siege", false);

        var moved = Math.Min(requested, GetStock(order.Nation, resource));
        RemoveStock(order.Nation, resource, moved);
        pc.Stores += moved;

        order.Status = "resolved";
        order.Result = $"Stockpiled {moved} {resource} at {pc.Name}";
        return MakeResult(order, order.Result);
    }


    // 948: caravana de pago (5 oro/unidad): de la reserva al Stores de un PC
    // propio o aliado (visible, no asediado) en el hex.
    private object ProcessTransportCaravan(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (!parameters.TryGetValue("resource", out var resEl) || !parameters.TryGetValue("amount", out var amtEl))
            return MakeResult(order, "Missing resource or amount", false);

        if (!IsMarketProduct(resEl.GetString(), out var resource))
            return MakeResult(order, "Resource must be timber, leather, bronze, steel, mithril, mounts or food", false);
        var requested = amtEl.GetInt32();
        if (requested <= 0) return MakeResult(order, "Amount must be positive", false);

        var hex = order.Character?.LocationHex;
        var pc = hex == null ? null : game.Nations.SelectMany(n => n.PopulationCentres)
            .FirstOrDefault(p => p.LocationHex == hex && !p.IsHidden && !p.IsSieged
                && (p.NationId == order.NationId || SameOrFriendly(game, order.NationId, p.NationId)));
        if (pc == null)
            return MakeResult(order, "Need a non-hidden, non-sieged same or friendly population centre in the hex", false);

        var moved = Math.Min(requested, Math.Min(GetStock(order.Nation, resource), order.Nation.Gold / 5));
        var cost = moved * 5;
        order.Nation.Gold -= cost;
        RemoveStock(order.Nation, resource, moved);
        pc.Stores += moved;

        order.Status = "resolved";
        order.Result = $"Caravan transported {moved} {resource} to {pc.Name} for {cost} gold";
        return MakeResult(order, order.Result);
    }


    private object ProcessIncreaseCaravanPrices(Order order, Dictionary<string, JsonElement> parameters)
    {
        var pct = parameters.TryGetValue("percentage", out var pctEl) ? Math.Clamp(pctEl.GetInt32(), 1, 10) : 1;
        var product = parameters.TryGetValue("product", out var pEl) ? pEl.GetString() : "";
        if (!IsMarketProduct(product, out var canon))
            return MakeResult(order, "No valid product specified", false);

        order.Status = "resolved";
        order.Result = $"Requested +{pct}% on {canon} buy price (takes effect next turn)";
        return MakeResult(order, order.Result);
    }


    private object ProcessReduceCaravanPrices(Order order, Dictionary<string, JsonElement> parameters)
    {
        var pct = parameters.TryGetValue("percentage", out var pctEl) ? Math.Clamp(pctEl.GetInt32(), 1, 10) : 1;
        var product = parameters.TryGetValue("product", out var pEl) ? pEl.GetString() : "";
        if (!IsMarketProduct(product, out var canon))
            return MakeResult(order, "No valid product specified", false);

        order.Status = "resolved";
        order.Result = $"Requested -{pct}% on {canon} buy price (takes effect next turn)";
        return MakeResult(order, order.Result);
    }


    /// <summary>Get adjusted market rate for a product: base vigente de la fila
    /// (semilla o PUR anterior) ± mods 960/965 del turno anterior.</summary>
    private (int Buy, int Sell) AdjustedMarketRate(string product)
    {
        var (buy, sell) = CurrentBasePrices(product);
        var modPct = _productPriceModPct.GetValueOrDefault(product, 0);
        return (AdjustedBuyPrice(buy, modPct), AdjustedSellPrice(sell, modPct));
    }


    /// <summary>Round to nearest integer: .5 down, .6 up. Formula: floor(x + 0.45)</summary>
    public static int RoundPrice(double value) => (int)Math.Floor(value + 0.45);


    /// <summary>Price floor: never below 30% of original price. Applies to PUP and PUR.</summary>
    public static int PriceFloor(int puo) => (int)Math.Ceiling(puo * 0.3);


    /// <summary>Calculate price with rounding and floor applied.
    /// PUP/PUR = PUI * (1 - (POP/POR - POI) / POI), floored at 30% of PUO.</summary>
    public static (int raw, int rounded, int floor) CalcPriceWithFloor(int pui, int poi, int puo, int pop)
    {
        var raw = poi > 0 ? pui * (1.0 - (double)(pop - poi) / poi) : pui;
        var rounded = RoundPrice(raw);
        var floor = PriceFloor(puo);
        if (rounded < floor) rounded = floor;
        return ((int)Math.Round(raw, 2), rounded, floor);
    }
}
