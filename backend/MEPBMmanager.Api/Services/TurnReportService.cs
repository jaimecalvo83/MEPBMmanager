using System.Text.Json;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

// Informe de TURNO por nación (no repite otras pestañas):
// economía del turno (libro), miscelánea, mercado, avisos, batallas,
// especiales y órdenes por personaje (con sus mensajes).
public class TurnReportService
{
    private readonly MepbmDbContext _db;

    public TurnReportService(MepbmDbContext db)
    {
        _db = db;
    }

    internal static readonly HashSet<int> CombatCodes = new() { 210, 230, 235, 240, 250, 255, 260, 270 };

    // Mensajes de "no pasó nada": no son reportes de batalla (siguen en órdenes).
    private static readonly string[] NoBattleMarkers =
    {
        "no enemy army found", "no resistance", "not in the same hex",
        "no population centre", "no army to", "no navy to",
        "no amount specified", "refused"
    };

    private static bool IsRealBattle(Domain.Entities.Order order) =>
        IsRealBattleResult(order.Code, order.Result);

    internal static bool IsRealBattleResult(int code, string? result)
    {
        if (!CombatCodes.Contains(code) || string.IsNullOrWhiteSpace(result))
            return false;
        var lower = result.ToLowerInvariant();
        return !NoBattleMarkers.Any(m => lower.Contains(m));
    }

    // Resumen de una línea: el informe completo (ronda por ronda del duelo,
    // bajas de la batalla) ya vive en la sección de batallas; en la orden
    // solo va el titular para no duplicarlo entero.
    internal static string BattleSummary(string? result)
    {
        if (string.IsNullOrWhiteSpace(result)) return "";
        var first = result.Split('\n')[0].Trim();
        if (first.Length > 240) first = first[..240].TrimEnd() + "…";
        return first;
    }

    public async Task<object?> GetReportAsync(string gameId, string turnId, string? nationId = null, string lang = "en")
    {
        if (nationId == null) return null;
        string L(string en, string es) => lang == "es" ? es : en;

        var turn = await _db.Turns
            .Include(t => t.Game).ThenInclude(g => g.Nations)
            .FirstOrDefaultAsync(t => t.Id == turnId && t.GameId == gameId);
        if (turn == null) return null;

        var nation = await _db.Nations.AsSplitQuery()
            .Include(n => n.Characters).ThenInclude(c => c.Spells)
            .Include(n => n.Characters).ThenInclude(c => c.Artifacts)
            .Include(n => n.Armies)
            .Include(n => n.Navies)
            .Include(n => n.PopulationCentres)
            .Include(n => n.Relations)
            .Include(n => n.Companies).ThenInclude(co => co.Characters)
            .FirstOrDefaultAsync(n => n.Id == nationId && n.GameId == gameId);
        if (nation == null) return null;

        var game = turn.Game;

        // Precios de mercado del juego.
        var market = await _db.MarketPrices
            .Where(m => m.GameId == gameId).OrderBy(m => m.Good).ToListAsync();

        // Órdenes dadas por esta nación en este turno (fuente de verdad: tabla Orders).
        var orders = await _db.Orders
            .Include(o => o.Character)
            .Where(o => o.GameId == gameId && o.TurnId == turnId && o.NationId == nationId)
            .OrderBy(o => o.Character!.Name).ThenBy(o => o.Code)
            .ToListAsync();

        // Resultado serializado del turno + libro económico por nación.
        var turnResult = await _db.TurnResults.AsNoTracking()
            .FirstOrDefaultAsync(r => r.TurnId == turnId);
        var parsed = turnResult != null ? ParseResults(turnResult.Content) : new();
        var mine = parsed.Where(r => IsMine(r, nation)).ToList();
        var ledger = turnResult != null ? FindLedger(turnResult.Content, nation) : null;

        // Eventos y encuentros del turno que mencionan a la nación.
        var events = await _db.GameEvents.AsNoTracking()
            .Where(e => e.GameId == gameId && (e.TurnId == null || e.TurnId == turnId))
            .OrderBy(e => e.Id).Take(200).ToListAsync();
        var myEvents = events.Where(e => EventMentionsNation(e.Data, nation)).ToList();
        var charIds = nation.Characters.Select(c => c.Id).ToHashSet();
        var armyIds = nation.Armies.Select(a => a.Id).ToHashSet();
        var encounters = await _db.Encounters.AsNoTracking()
            .Where(e => e.GameId == gameId
                && ((e.CharacterId != null && charIds.Contains(e.CharacterId))
                    || (e.ArmyId != null && armyIds.Contains(e.ArmyId))))
            .OrderBy(e => e.Id).Take(50).ToListAsync();

        var upkeep = TurnProcessor.NationUpkeep(nation);
        var expectedRevenue = nation.PopulationCentres.Sum(p => TurnProcessor.GetPCTax(p.Size, nation.TaxRate));

        var sections = new List<object>();

        // 1. Economía del turno (libro; arcas iniciales y finales).
        sections.Add(new
        {
            key = "economy",
            title = L("Turn Economy", "Economía del turno"),
            entries = new object[] { BuildEconomy(ledger) }
        });

        // 2. Miscelánea (datos generales, sin repetir pestañas).
        sections.Add(new
        {
            key = "misc",
            title = L("Miscellaneous", "Miscelánea"),
            entries = new object[]
            {
                new
                {
                    taxRate = nation.TaxRate,
                    victoryPoints = nation.VictoryPoints,
                    warshipStrength = nation.WarshipStrength,
                    upkeep,
                    expectedRevenue
                }
            }
        });

        // 3. Mercado actual.
        sections.Add(new
        {
            key = "market",
            title = L("Market Prices", "Precios de mercado"),
            entries = market.Select(m => new
            {
                product = m.Good, available = m.Supply,
                price = m.SellPrice
            }).ToList()
        });

        // 4. Avisos (asedios, lealtades bajas, hambre, medidas forzosas...).
        sections.Add(new
        {
            key = "warnings",
            title = L("Warnings", "Avisos"),
            entries = BuildWarnings(nation, mine, ledger)
        });

        // 5. Batallas: combates reales propios + aquellos donde esta nación
        // fue el defensor (el informe antes solo listaba órdenes propias y el
        // defensor no veía la batalla). Los eventos battle/duel guardan el
        // orderId atacante para rescatar su informe completo.
        var ownIds = orders.Select(o => o.Id).ToHashSet();
        var foeBattleOrderIds = new List<string>();
        foreach (var e in myEvents)
        {
            if (e.Type != "battle" && e.Type != "duel") continue;
            try
            {
                using var doc = JsonDocument.Parse(e.Data);
                var root = doc.RootElement;
                var def = root.TryGetProperty("defenderNationId", out var d) ? d.GetString() : null;
                var oid = root.TryGetProperty("orderId", out var o) ? o.GetString() : null;
                if (def == nation.Id && oid != null && !ownIds.Contains(oid) && !foeBattleOrderIds.Contains(oid))
                    foeBattleOrderIds.Add(oid);
            }
            catch { }
        }
        var foeOrders = foeBattleOrderIds.Count == 0
            ? new List<Domain.Entities.Order>()
            : await _db.Orders.Include(o => o.Character)
                .Where(o => foeBattleOrderIds.Contains(o.Id)).ToListAsync();
        var ownBattleIds = orders.Where(o => IsRealBattle(o)).Select(o => o.Id).ToHashSet();
        sections.Add(new
        {
            key = "battles",
            title = L("Battle Reports", "Reportes de batallas"),
            entries = orders
                .Where(o => IsRealBattle(o))
                .Select(o => new
                {
                    character = o.Character?.Name,
                    code = o.Code,
                    result = o.Result,
                    side = "attack"
                })
                .Concat(foeOrders.Select(o => new
                {
                    character = o.Character?.Name,
                    code = o.Code,
                    result = o.Result,
                    side = "defense"
                })).ToList()
        });

        // 6. Especiales (eventos, encuentros, mandos; SIN mensajes de órdenes).
        sections.Add(new
        {
            key = "specials",
            title = L("Special Messages", "Mensajes especiales"),
            entries = BuildSpecials(mine, myEvents, encounters, armyIds).Cast<object>().ToList()
        });

        // 7. Órdenes por personaje: el combate real (duelo incluido) ya sale
        // entero en batallas, aquí va resumido para no duplicarlo.
        var orderNum = 0;
        var byCharacter = orders
            .Select(o =>
            {
                orderNum++;
                var inBattles = ownBattleIds.Contains(o.Id);
                return new
                {
                    character = o.Character?.Name ?? "?",
                    orderNum,
                    code = o.Code,
                    parameters = o.Parameters,
                    status = o.Status,
                    result = inBattles ? BattleSummary(o.Result) : o.Result,
                    summarized = inBattles,
                    success = o.Status == "resolved"
                };
            })
            .GroupBy(o => o.character)
            .OrderBy(g => g.Key)
            .Select(g => new { character = g.Key, orders = g.ToList() })
            .ToList();
        sections.Add(new
        {
            key = "orders",
            title = L("Orders Given", "Órdenes dadas"),
            entries = byCharacter.Cast<object>().ToList()
        });

        return new
        {
            turn = new { turn.Id, turn.Number, turn.Season, turn.Status, turn.Deadline, turn.ProcessedAt },
            game = new { game.Id, game.Name },
            nation = new { nation.Id, nation.Name, nation.Allegiance },
            sections
        };
    }

    private static object BuildEconomy(Dictionary<string, JsonElement>? ledger)
    {
        if (ledger == null)
            return new { nodata = true };
        int Num(string key)
        {
            if (ledger.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number
                && el.TryGetInt32(out var v)) return v;
            return 0;
        }
        List<(object Row, int Money)> Moves(string key, string amountKey)
        {
            var list = new List<(object, int)>();
            if (ledger.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var product = item.TryGetProperty("product", out var p) ? p.GetString() ?? "" : "";
                    var amount = item.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Number
                        && a.TryGetInt32(out var av) ? av : 0;
                    var money = item.TryGetProperty(amountKey, out var m) && m.ValueKind == JsonValueKind.Number
                        && m.TryGetInt32(out var mv) ? mv : 0;
                    list.Add((new { product, amount, money }, money));
                }
            }
            return list;
        }
        Dictionary<string, int> Stocks(string key)
        {
            var dict = new Dictionary<string, int>();
            if (ledger.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in el.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var v))
                        dict[prop.Name] = v;
                }
            }
            return dict;
        }
        var opening = Stocks("opening");
        var closing = Stocks("closing");
        var boughtMoves = Moves("marketBought", "spent");
        var soldMoves = Moves("marketSold", "earned");
        var bought = boughtMoves.Select(m => m.Row).ToList();
        var sold = soldMoves.Select(m => m.Row).ToList();
        var earned = soldMoves.Sum(m => m.Money);
        var spent = boughtMoves.Sum(m => m.Money);
        var income = Num("income");
        var upkeep = Num("upkeep");
        var netGold = closing.GetValueOrDefault("gold") - opening.GetValueOrDefault("gold");
        // Cuadre: neto - ingresos + mantenimiento - ventas + compras = otras órdenes.
        var otherOrders = netGold - income + upkeep - earned + spent;
        string? forced = ledger.TryGetValue("forced", out var f) && f.ValueKind == JsonValueKind.String
            ? f.GetString() : null;
        var prod = new
        {
            timber = Num("prodTimber"), leather = Num("prodLeather"),
            bronze = Num("prodBronze"), steel = Num("prodSteel")
        };
        return new
        {
            nodata = false,
            income, upkeep, forced, taxRate = Num("taxRate"), foodUsed = Num("foodUsed"),
            prod, marketBought = bought, marketSold = sold,
            marketEarned = earned, marketSpent = spent, otherOrders,
            opening, closing
        };
    }

    private static List<object> BuildWarnings(Domain.Entities.Nation nation,
        List<Dictionary<string, JsonElement>> mine, Dictionary<string, JsonElement>? ledger)
    {
        var warnings = new List<object>();
        foreach (var pc in nation.PopulationCentres.Where(p => p.IsSieged).OrderBy(p => p.Name))
            warnings.Add(new { kind = "sieged", name = pc.Name });
        // Lealtad crítica (<=35): las aldeas/campamentos sanos están en 39-40/29-30,
        // así que por debajo de 35 algo va mal (amenaza, asedio previo, impuestos...).
        foreach (var pc in nation.PopulationCentres.Where(p => !p.IsSieged && p.Loyalty <= 35).OrderBy(p => p.Name))
            warnings.Add(new { kind = "loyalty", name = pc.Name, size = pc.Size, loyalty = pc.Loyalty });
        foreach (var r in mine.Where(r => r.TryGetValue("type", out var t)
            && t.ValueKind == JsonValueKind.String && t.GetString() == "hunger"))
        {
            var army = r.TryGetValue("army", out var a) ? a.GetString() : null;
            warnings.Add(new { kind = "hunger", name = army });
        }
        if (ledger != null && ledger.TryGetValue("forced", out var f)
            && f.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(f.GetString()))
            warnings.Add(new { kind = "forced", detail = f.GetString() });
        if (nation.IsEliminated)
            warnings.Add(new { kind = "eliminated" });
        return warnings;
    }

    private static List<object> BuildSpecials(List<Dictionary<string, JsonElement>> mine,
        List<Domain.Entities.GameEvent> myEvents,
        List<Domain.Entities.Encounter> encounters,
        HashSet<string> armyIds)
    {
        var list = new List<object>();
        // Batallas y duelos fuera: ya salen enteros en su sección (el evento
        // solo existe para rescatar el informe del defensor).
        foreach (var e in myEvents.Where(e => e.Type != "battle" && e.Type != "duel"))
            list.Add(new { kind = "event", type = e.Type, data = e.Data });
        foreach (var e in encounters)
            list.Add(new { kind = "encounter", locationHex = e.LocationHex, type = e.Type, description = e.Description, result = e.Result });
        foreach (var r in mine.Where(r => r.TryGetValue("type", out var t)
            && t.ValueKind == JsonValueKind.String && t.GetString() == "commander"))
        {
            var army = r.TryGetValue("armyId", out var a) ? a.GetString() : null;
            if (army == null || !armyIds.Contains(army)) continue;
            var message = r.TryGetValue("message", out var m) ? m.GetString() : "";
            list.Add(new { kind = "commander", message });
        }
        return list;
    }

    private static bool IsMine(Dictionary<string, JsonElement> r, Domain.Entities.Nation nation)
    {
        if (r.TryGetValue("nation", out var n) && n.ValueKind == JsonValueKind.String)
            return n.GetString() == nation.Name;
        if (r.TryGetValue("nationId", out var id) && id.ValueKind == JsonValueKind.String)
            return id.GetString() == nation.Id;
        return false;
    }

    private static List<Dictionary<string, JsonElement>> ParseResults(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            if (root.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var list = new List<Dictionary<string, JsonElement>>();
                foreach (var item in arr.EnumerateArray())
                {
                    var dict = new Dictionary<string, JsonElement>();
                    foreach (var prop in item.EnumerateObject())
                        dict[prop.Name] = prop.Value.Clone();
                    list.Add(dict);
                }
                return list;
            }
        }
        catch { }
        return new();
    }

    private static Dictionary<string, JsonElement>? FindLedger(string content, Domain.Entities.Nation nation)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            var root = doc.RootElement;
            if (!root.TryGetProperty("nationLedger", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (item.TryGetProperty("nationId", out var id) && id.GetString() == nation.Id)
                {
                    var dict = new Dictionary<string, JsonElement>();
                    foreach (var prop in item.EnumerateObject())
                        dict[prop.Name] = prop.Value.Clone();
                    return dict;
                }
            }
        }
        catch { }
        return null;
    }

    // Match exacto: el Data es JSON ({"nationId":"..."}) o texto con el nombre.
    // Contains(nation.Name) mezclaba ("Gondor" en "Northern Gondor").
    private static bool EventMentionsNation(string data, Domain.Entities.Nation nation)
    {
        if (string.IsNullOrEmpty(data)) return false;
        if (data.Contains(nation.Id)) return true;
        try
        {
            using var doc = JsonDocument.Parse(data);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.String) continue;
                var value = prop.Value.GetString();
                if (value == nation.Id || value == nation.Name) return true;
            }
            return false;
        }
        catch
        {
            // Data no-JSON: solo match si el nombre aparece como palabra completa.
            return data.Split(' ', ',', ';', ':', '"', '{', '}', '[', ']')
                .Any(token => token == nation.Name);
        }
    }
}
