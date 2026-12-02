using System.Text.Json;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

/// <summary>Turn economy: taxes, upkeep, food consumption and growth.</summary>
public sealed partial class TurnProcessor
{

    // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
    //  FASE ECONÃ“MICA
    // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
    // Libro del turno (informe): apertura, lineas economicas y mercado por
    // nacion. Se vuelca en TurnResult.Content como "nationLedger".
    private readonly Dictionary<string, int[]> _openingStocks = new();
    private readonly Dictionary<string, (int Income, int Upkeep, string? Forced, int TaxRate,
        int FoodUsed, int ProdTimber, int ProdLeather, int ProdBronze, int ProdSteel)> _econLines = new();
    private readonly Dictionary<string, List<object>> _marketBought = new();
    private readonly Dictionary<string, List<object>> _marketSold = new();

    private static int[] StockSnapshot(Nation nation) => new[]
    {
        nation.Gold, nation.Food, nation.Timber, nation.Leather,
        nation.Bronze, nation.Steel, nation.Mithril, nation.Mounts
    };

    private void LedgerBought(string nationId, string product, int amount, int spent)
    {
        if (!_marketBought.TryGetValue(nationId, out var list))
            _marketBought[nationId] = list = new List<object>();
        list.Add(new { product, amount, spent });
    }

    private void LedgerSold(string nationId, string product, int amount, int earned)
    {
        if (!_marketSold.TryGetValue(nationId, out var list))
            _marketSold[nationId] = list = new List<object>();
        list.Add(new { product, amount, earned });
    }

    private static object StocksObject(int[] stocks) => new
    {
        gold = stocks[0], food = stocks[1], timber = stocks[2], leather = stocks[3],
        bronze = stocks[4], steel = stocks[5], mithril = stocks[6], mounts = stocks[7]
    };

    private List<object> BuildNationLedger(Game game)
    {
        var ledger = new List<object>();
        foreach (var nation in game.Nations)
        {
            if (!_openingStocks.TryGetValue(nation.Id, out var opening))
                opening = StockSnapshot(nation);
            _econLines.TryGetValue(nation.Id, out var lines);
            ledger.Add(new
            {
                nationId = nation.Id,
                nation = nation.Name,
                opening = StocksObject(opening),
                closing = StocksObject(StockSnapshot(nation)),
                income = lines.Income,
                upkeep = lines.Upkeep,
                forced = lines.Forced,
                taxRate = lines.TaxRate,
                foodUsed = lines.FoodUsed,
                prodTimber = lines.ProdTimber,
                prodLeather = lines.ProdLeather,
                prodBronze = lines.ProdBronze,
                prodSteel = lines.ProdSteel,
                marketBought = _marketBought.TryGetValue(nation.Id, out var bought) ? bought : new List<object>(),
                marketSold = _marketSold.TryGetValue(nation.Id, out var sold) ? sold : new List<object>()
            });
        }
        return ledger;
    }

    private List<object> ProcessEconomy(Game game, int seasonBonus)
    {
        var results = new List<object>();

        foreach (var nation in game.Nations.Where(n => !n.IsEliminated))
        {
            // Ingreso por PC no asediada: impuesto oficial (tamaño×tasa; camp 0)
            // + oro minado (Production).
            var earners = nation.PopulationCentres.Where(pc => !pc.IsSieged).ToList();
            var pcIncome = earners.Sum(pc => GetPCTax(pc.Size, nation.TaxRate) + Math.Max(0, pc.Production));
            nation.Gold += pcIncome;

            // Mantenimiento oficial (oro): tropas, puertos, barcos, fuertes, pjs.
            var upkeep = NationUpkeep(nation);
            nation.Gold -= upkeep;

            // Sin fondos: subida forzosa de impuestos para cubrir el déficit;
            // por encima de 100 la nación queda eliminada.
            string? forcedNote = null;
            if (nation.Gold < 0)
            {
                int rateBase = earners.Sum(pc => pc.Size.ToLower() switch
                {
                    "city" => 100,
                    "major town" => 75,
                    "town" => 50,
                    "village" => 25,
                    _ => 0
                });
                if (rateBase <= 0)
                {
                    nation.IsEliminated = true;
                    forcedNote = "eliminated (no tax base)";
                }
                else
                {
                    int bump = (int)Math.Ceiling(-nation.Gold / (double)rateBase);
                    int newRate = nation.TaxRate + bump;
                    if (newRate > 100)
                    {
                        nation.IsEliminated = true;
                        forcedNote = $"eliminated (tax rate forced to {newRate}%)";
                    }
                    else
                    {
                        nation.TaxRate = newRate;
                        nation.Gold += rateBase * bump;
                        foreach (var pc in nation.PopulationCentres)
                            pc.Loyalty = Math.Max(1, pc.Loyalty - Math.Max(1, bump / 10));
                        forcedNote = $"forced tax hike to {newRate}%";
                    }
                }
            }

            // Deriva de lealtad por tasa (simplificación documentada): >=50 -2,
            // 30-40 -1, <=20 +1 (tope 100).
            int drift = nation.TaxRate >= 50 ? -2 : nation.TaxRate >= 30 ? -1 : nation.TaxRate <= 20 ? 1 : 0;
            if (drift != 0 && !nation.IsEliminated)
                foreach (var pc in nation.PopulationCentres)
                    pc.Loyalty = Math.Clamp(pc.Loyalty + drift, 1, 100);

            // Consumo de ejércitos
            var foodUsed = 0;
            foreach (var army in nation.Armies)
            {
                // Orden: almacenes de la PC (propia o amiga) en el hex,
                // luego tren, luego reserva nacional.
                var foodCost = GetArmyFoodCost(army);
                foodUsed += foodCost;
                var remaining = foodCost;
                var own = game.Nations.SelectMany(n => n.PopulationCentres)
                    .FirstOrDefault(p => p.LocationHex == army.LocationHex && p.NationId == nation.Id);
                if (own != null)
                {
                    var take = Math.Min(own.Stores, remaining);
                    own.Stores -= take;
                    remaining -= take;
                }
                if (remaining > 0)
                {
                    var ally = game.Nations.SelectMany(n => n.PopulationCentres)
                        .FirstOrDefault(p => p.LocationHex == army.LocationHex
                            && p.NationId != nation.Id && !p.IsHidden
                            && SameOrFriendly(game, nation.Id, p.NationId));
                    if (ally != null)
                    {
                        var take = Math.Min(ally.Stores, remaining);
                        ally.Stores -= take;
                        remaining -= take;
                    }
                }
                var fromTrain = Math.Min(army.Food, remaining);
                army.Food -= fromTrain;
                nation.Food -= remaining - fromTrain;

                if (nation.Food < 0)
                {
                    // PenalizaciÃ³n por hambre: pierde moral
                    army.Morale = Math.Max(0, army.Morale - 10);
                    nation.Food = 0;
                    results.Add(new
                    {
                        type = "hunger",
                        nation = nation.Name,
                        army = army.Name,
                        message = $"{army.Name} suffers hunger - morale drops"
                    });
                }
            }

            // Producción de recursos básica
            var prodTimber = 50 + seasonBonus;
            var prodLeather = 30 + seasonBonus;
            const int prodBronze = 20;
            const int prodSteel = 10;
            nation.Timber += prodTimber;
            nation.Leather += prodLeather;
            nation.Bronze += prodBronze;
            nation.Steel += prodSteel;

            _econLines[nation.Id] = (pcIncome, upkeep, forcedNote, nation.TaxRate,
                foodUsed, prodTimber, prodLeather, prodBronze, prodSteel);

            results.Add(new
            {
                type = "economy",
                nation = nation.Name,
                gold = nation.Gold,
                food = nation.Food,
                tax = nation.TaxRate,
                message = $"Economy processed: +{pcIncome} income, -{upkeep} upkeep" + (forcedNote != null ? $" ({forcedNote})" : "")
            });
        }

        return results;
    }


    private static int GetArmyTotalTroops(Army army)
    {
        return army.HeavyCavalry + army.LightCavalry
             + army.HeavyInfantry + army.LightInfantry
             + army.Archers + army.MenAtArms;
    }


    private object ProcessChangeTaxRate(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!AtCapital(order))
            return MakeResult(order, "Must be at your own capital", false);
        if (parameters.TryGetValue("newRate", out var newRateEl))
        {
            var newRate = newRateEl.GetInt32();
            order.Nation.TaxRate = Math.Clamp(newRate, 10, 80);
            order.Status = "resolved";
            order.Result = $"Tax rate changed to {newRate}%";
            return MakeResult(order, $"Tax rate changed to {order.Nation.TaxRate}%");
        }
        return MakeResult(order, "Invalid parameters for tax rate", false);
    }


    private object ProcessTransferFoodToArmy(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        var army = order.Army;
        if (army == null) return MakeResult(order, "No army specified", false);
        if (!parameters.TryGetValue("amount", out var amtEl))
            return MakeResult(order, "No amount specified", false);

        var pc = game.Nations.SelectMany(n => n.PopulationCentres)
            .FirstOrDefault(p => p.LocationHex == army.LocationHex);
        if (pc == null || pc.IsHidden || pc.IsSieged
            || !(pc.NationId == order.NationId || SameOrFriendly(game, order.NationId, pc.NationId)))
            return MakeResult(order, "Need a non-hidden, non-sieged same or friendly population centre in the hex", false);

        var amount = amtEl.GetInt32();
        var actual = Math.Min(amount, order.Nation.Food);
        order.Nation.Food -= actual;
        army.Food += actual;
        order.Status = "resolved";
        order.Result = $"Transferred {actual} food to {army.Name}";
        return MakeResult(order, order.Result);
    }


    private object ProcessTransferFoodToPC(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        var army = order.Army;
        if (army == null) return MakeResult(order, "No army specified", false);
        if (!parameters.TryGetValue("amount", out var amtEl))
            return MakeResult(order, "No amount specified", false);

        var pc = game.Nations.SelectMany(n => n.PopulationCentres)
            .FirstOrDefault(p => p.LocationHex == army.LocationHex);
        if (pc == null || pc.IsHidden || pc.IsSieged
            || !(pc.NationId == order.NationId || SameOrFriendly(game, order.NationId, pc.NationId)))
            return MakeResult(order, "Need a non-hidden, non-sieged same or friendly population centre in the hex", false);

        var amount = amtEl.GetInt32();
        var actual = Math.Min(amount, army.Food);
        army.Food -= actual;
        order.Nation.Food += actual;
        order.Status = "resolved";
        order.Result = $"Transferred {actual} food from {army.Name} to nation reserve";
        return MakeResult(order, order.Result);
    }


    public static int RecruitCapacity(string size) => size.ToLower() switch
    {
        "camp" => 100,
        "village" => 200,
        "town" => 300,
        "major town" => 400,
        "city" => 500,
        "fortress" => 500,
        "citadel" => 800,
        _ => 100
    };


    private static readonly string[] SizeOrder = { "camp", "village", "town", "major town", "city", "fortress", "citadel" };


    private static int GetSeasonBonus(int turnNumber)
    {
        var season = ((turnNumber - 1) % 4) switch
        {
            0 => "spring",
            1 => "summer",
            2 => "autumn",
            _ => "winter"
        };
        return season switch
        {
            "spring" => 20,
            "summer" => 50,
            "autumn" => 10,
            "winter" => -30,
            _ => 0
        };
    }


    private static string GetCurrentSeason(int turnNumber)
    {
        return ((turnNumber - 1) % 4) switch
        {
            0 => "spring",
            1 => "summer",
            2 => "autumn",
            _ => "winter"
        };
    }
}
