using System.Text.Json;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Orders;

/// <summary>Validation rules, one small method per order family.</summary>
public sealed partial class OrderEstimateService
{

    private async Task<List<Order>> PendingNationOrders(string gameId, string nationId)
    {
        var turn = await _db.Turns
            .Where(t => t.GameId == gameId && t.Status == "orders_open")
            .OrderByDescending(t => t.Number)
            .FirstOrDefaultAsync();
        if (turn == null) return new List<Order>();
        return await _db.Orders
            .Where(o => o.GameId == gameId && o.TurnId == turn.Id && o.NationId == nationId && o.Status == "pending")
            .ToListAsync();
    }

    private PendingUsage SummarizePendingUsage(List<Order> pending, Nation nation, Game game)
    {
        var used = new PendingUsage();
        var chars = game.Nations.SelectMany(n => n.Characters).ToDictionary(c => c.Id);
        foreach (var o in pending)
        {
            var stored = ParseStoredParams(o.Parameters);
            int Amount(string k, int def = 0)
            {
                if (stored.TryGetValue(k, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.Number && el.TryGetInt32(out var n2)) return n2;
                return def;
            }
            string? Text(string k) => stored.TryGetValue(k, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.String ? el.GetString() : null;
            if (o.Code is >= 400 and <= 420)
            {
                var amount = Amount("amount");
                if (amount <= 0) continue;
                chars.TryGetValue(o.CharacterId, out var recruiter);
                var army = PendingOrderArmy(nation, o.ArmyId, recruiter?.ArmyId);
                var pc = army == null ? null : nation.PopulationCentres.FirstOrDefault(x => x.LocationHex == army.LocationHex);
                if (pc != null) used.RecruitsByPc[pc.Id] = used.RecruitsByPc.GetValueOrDefault(pc.Id) + amount;
            }
            else if (o.Code is 310 or 315)
            {
                var prod = (Text("product") ?? "").ToLower();
                if (prod != "") used.BuyByProduct[prod] = used.BuyByProduct.GetValueOrDefault(prod) + Amount("amount");
            }
            else if (o.Code is 320)
            {
                var prod = (Text("product") ?? "").ToLower();
                if (TurnProcessor.IsMarketProductName(prod, out _) && Amount("amount") > 0)
                {
                    var (_, baseSell) = TurnProcessor.MarketRate(prod);
                    used.SellGoldUsed += Amount("amount") * NationAbilities.MarketSellPrice(nation.Name, baseSell);
                }
            }
            else if (o.Code is 325)
            {
                var prod = (Text("product") ?? "").ToLower();
                if (TurnProcessor.IsMarketProductName(prod, out _))
                {
                    var (_, baseSellAll) = TurnProcessor.MarketRate(prod);
                    var sell = NationAbilities.MarketSellPrice(nation.Name, baseSellAll);
                    var pct = Amount("percentage", 100);
                    var stock = EstimateScope.StockLevel(nation, prod);
                    used.SellGoldUsed += stock * pct / 100 * sell;
                }
            }
            else if (o.Code == 960)
            {
                var prod = (Text("product") ?? "").ToLower();
                if (TurnProcessor.IsMarketProductName(prod, out var canon))
                {
                    used.PriceIncreaseProducts.Add(canon);
                    var pct = Amount("percentage", 1);
                    used.PriceModOrders.Add((nation.Id, canon, 960, pct));
                }
            }
            else if (o.Code == 965)
            {
                var prod = (Text("product") ?? "").ToLower();
                if (TurnProcessor.IsMarketProductName(prod, out var canon))
                {
                    used.PriceDecreaseProducts.Add(canon);
                    var pct = Amount("percentage", 1);
                    used.PriceModOrders.Add((nation.Id, canon, 965, pct));
                }
            }
            else if (o.Code == 494)
            {
                var pc = Text("pcId") != null
                    ? nation.PopulationCentres.FirstOrDefault(x => x.Id == Text("pcId"))
                    : nation.PopulationCentres.FirstOrDefault(x => x.LocationHex == (Text("hex") ?? chars.GetValueOrDefault(o.CharacterId)?.LocationHex));
                if (pc != null) used.FortifiedPcs.Add(pc.Id);
            }
            else if (o.Code == 500 && Text("targetId") is { } targetCharId
                && chars.TryGetValue(targetCharId, out var targetChar))
                used.DoubleAgentNations.Add(targetChar.NationId);
            else if (o.Code == 210 && Text("targetId") is { } tg) used.ChallengedTargets.Add(tg);
            else if (o.Code == 505 && Text("targetId") is { } tb) used.BribedTargets.Add(tb);
            else if ((o.Code == 360 || o.Code == 792) && Text("artifactId") is { } ar) used.MovedArtifacts.Add(ar);
        }
        return used;
    }

    private static Army? PendingOrderArmy(Nation nation, string? orderArmyId, string? characterArmyId)
    {
        if (orderArmyId != null) return nation.Armies.FirstOrDefault(a => a.Id == orderArmyId);
        if (characterArmyId != null) return nation.Armies.FirstOrDefault(a => a.Id == characterArmyId);
        return nation.Armies.FirstOrDefault();
    }

    public void CrossOrderConflicts(int code, EstimateScope scope)
    {
        var used = scope.Used ?? new PendingUsage();
        var pending = scope.Pending ?? new List<Order>();
        if (code == 494)
        {
            var pc = scope.Text("pcId") != null
                ? scope.Nation.PopulationCentres.FirstOrDefault(p => p.Id == scope.Text("pcId"))
                : scope.Nation.PopulationCentres.FirstOrDefault(p => p.LocationHex == (scope.Text("hex") ?? scope.EffectiveLocation));
            if (pc != null && used.FortifiedPcs.Contains(pc.Id))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-is-already-fortified-by-another-order-th", pc.Name));
        }
        if (code == 500 && scope.Text("targetId") is { } targetCharId
            && scope.FindCharacter(targetCharId) is { } targetChar
            && used.DoubleAgentNations.Contains(targetChar.NationId))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.another-order-already-recruits-a-double-agent-th"));
        if (code == 210 && scope.Text("targetId") is { } challengedId && used.ChallengedTargets.Contains(challengedId))
        {
            var otherMax = 0;
            foreach (var o in pending.Where(o => o.Code == 210))
            {
                var stored = ParseStoredParams(o.Parameters);
                if (stored.TryGetValue("targetId", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String && t.GetString() == challengedId)
                {
                    var other = scope.FindCharacter(o.CharacterId);
                    if (other != null) otherMax = Math.Max(otherMax, other.ChallengeRank);
                }
            }
            if (scope.Character.ChallengeRank < otherMax)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.target-already-challenged-by-higher-challenge-ra", otherMax, scope.Character.ChallengeRank));
            else
                scope.Warnings.Add(OrderTexts.Get(scope.Lang, "warn.target-already-challenged-by-another-character-o"));
        }
        if (code == 505 && scope.Text("targetId") is { } bribedId && used.BribedTargets.Contains(bribedId))
            scope.Warnings.Add(OrderTexts.Get(scope.Lang, "warn.target-already-bribed-by-another-character-first"));
        if ((code == 360 || code == 792) && scope.Text("artifactId") is { } movedId && used.MovedArtifacts.Contains(movedId))
            scope.Warnings.Add(OrderTexts.Get(scope.Lang, "warn.artifact-already-moved-by-another-pending-order"));
        // Una sola orden de compra/venta por material y turno: la segunda con
        // el mismo material se bloquea (da igual el bando compra/venta).
        if (code is 310 or 315 or 320 or 325)
        {
            var prod = scope.Text("product") ?? "";
            if (TurnProcessor.IsMarketProductName(prod, out var canon))
            {
                foreach (var o in pending.Where(o => o.Code is 310 or 315 or 320 or 325))
                {
                    var stored = ParseStoredParams(o.Parameters);
                    if (stored.TryGetValue("product", out var pel)
                        && pel.ValueKind == System.Text.Json.JsonValueKind.String
                        && TurnProcessor.IsMarketProductName((pel.GetString() ?? "").Trim(), out var other)
                        && other == canon)
                    {
                        scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.market-order-already-placed-for-product",
                            OrderTexts.ProductName(scope.Lang, canon)));
                        break;
                    }
                }
            }
        }
        if ((code is 320 or 325) && used.SellGoldUsed > 0)
            scope.Warnings.Add(OrderTexts.Format(scope.Lang, "warn.used-sellgoldused-gold-of-sell-cap-already-used", used.SellGoldUsed));
        if (code is 400 or 404 or 408 or 412 or 416 or 420)
        {
            var army = scope.SourceArmy();
            var pc = army == null ? null : scope.OwnPopulationAt(army.LocationHex);
            if (pc != null)
            {
                var taken = used.RecruitsByPc.GetValueOrDefault(pc.Id);
                var left = TurnProcessor.RecruitCapacity(pc.Size) - taken;
                var want = scope.Number("amount", left);
                if (want > left)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.only-math-max-0-left-recruits-left-at-pc-name-ot", Math.Max(0, left), pc.Name, taken));
            }
        }
        if (code == 960)
        {
            var prod = scope.Text("product") ?? "";
            if (TurnProcessor.IsMarketProductName(prod, out var canon))
            {
                if (used.PriceIncreaseProducts.Contains(canon))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.price-already-increased-on-product", canon));
                if (used.PriceDecreaseProducts.Contains(canon))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.price-already-decreased-on-product", canon));
            }
        }
        if (code == 965)
        {
            var prod = scope.Text("product") ?? "";
            if (TurnProcessor.IsMarketProductName(prod, out var canon))
            {
                if (used.PriceDecreaseProducts.Contains(canon))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.price-already-decreased-on-product", canon));
                if (used.PriceIncreaseProducts.Contains(canon))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.price-already-increased-on-product", canon));
            }
        }
    }

    // Oro y materiales que el resolve cobra en duro: si no hay, el submit
    // lo dice con el mismo mensaje en vez de OK-ahora-y-fallo-en-el-turno.
    private static void ValidateAffordability(int code, EstimateScope scope)
    {
        var gold = scope.Nation.Gold;
        if (code == 505)
        {
            var amount = Math.Max(500, scope.Number("amount", 500));
            if (gold < amount)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", amount));
        }
        if (code is 725)
        {
            if (gold < 10000)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", 10000));
        }
        if (code is 728 or 731 or 734 or 737)
        {
            if (gold < 5000)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", 5000));
        }
        if (code == 745)
        {
            if (gold < 500)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", 500));
        }
        if (code == 950)
        {
            if (gold < 25000)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", 25000));
        }
        if (code is 552)
        {
            if (gold < 4000)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", 4000));
        }
        if (code is 555)
        {
            if (gold < 2000)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", 2000));
        }
        if (code == 550)
        {
            var pc = scope.OwnPopulationAt(scope.EffectiveLocation);
            if (pc != null)
            {
                var cost = pc.Size.ToLower() switch
                {
                    "camp" => 2000, "village" => 4000, "town" => 6000, "major town" => 8000, _ => 10000
                };
                if (gold < cost)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", cost));
            }
        }
        if (code == 530)
        {
            if (gold < 1500 || scope.Nation.Timber < 2500)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-need-gold-timber", 1500, 2500));
        }
        if (code == 535)
        {
            if (gold < 2500 || scope.Nation.Timber < 5000)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-need-gold-timber", 2500, 5000));
        }
        if (code == 490)
        {
            var tile = scope.TileAt(scope.Text("hex") ?? scope.EffectiveLocation ?? "");
            if (tile != null && (tile.HasMajorRiver || tile.HasMinorRiver))
            {
                var timber = tile.HasMajorRiver ? 10000 : 5000;
                var bridgeGold = tile.HasMajorRiver ? 5000 : 2500;
                if (scope.Nation.Timber < timber || gold < bridgeGold)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-stores-need-timber-gold", timber, bridgeGold));
            }
        }
        if (code == 494)
        {
            var pc = scope.ResolveTargetPc();
            if (pc != null && pc.NationId == scope.Nation.Id)
            {
                var next = FortNextLevel(scope, pc);
                if (next != null)
                {
                    var timber = NationAbilities.FortTimberCost(scope.Nation.Name, next);
                    var fortGold = NationAbilities.FortGoldCost(next);
                    if (pc.Stores < timber || gold < fortGold)
                        scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-stores-need-timber-gold", timber, fortGold));
                }
            }
        }
        if (code == 440)
        {
            var army = scope.SourceArmy();
            if (army != null && scope.ForgePopulationAt(army.LocationHex) != null)
            {
                var amount = scope.Number("amount", 0);
                if (amount > 0 && (gold < amount * 50 || scope.Nation.Timber < amount * 10 || scope.Nation.Steel < amount * 5))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-for-war-machines",
                        amount, amount * 50, amount * 10, amount * 5));
            }
        }
        if (code == 444)
        {
            var army = scope.SourceArmy();
            if (army != null && scope.ForgePopulationAt(army.LocationHex) != null)
            {
                var amount = scope.Number("amount", 0);
                if (amount > 0 && (gold < amount * 5 || scope.Nation.Leather < amount * 5 || scope.Nation.Steel < amount * 2))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-to-forge-armour",
                        amount, (scope.Text("material") ?? "steel").ToLower(), amount * 5, amount * 5, amount * 2));
            }
        }
        if (code == 448)
        {
            var army = scope.SourceArmy();
            if (army != null && scope.ForgePopulationAt(army.LocationHex) != null)
            {
                var amount = scope.Number("amount", 0);
                if (amount > 0 && (gold < amount * 5 || scope.Nation.Bronze < amount * 3 || scope.Nation.Steel < amount))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-to-forge-weapons",
                        amount, (scope.Text("material") ?? "bronze").ToLower(), amount * 5, amount * 3, amount));
            }
        }
    }

    private static string? FortNextLevel(EstimateScope scope, PopulationCentre pc)
    {
        var ladder = new[] { "Tower", "Fort", "Castle", "Keep", "Citadel" };
        var current = TurnProcessor.FortLadderIndex(pc.Fortification);
        var want = current + 1;
        var levelRaw = scope.Text("level");
        if (levelRaw != null && int.TryParse(levelRaw.Trim(), out var levelNum))
            want = Math.Clamp(levelNum, 1, 5) - 1;
        else if (levelRaw != null)
            return null;
        if (want != current + 1 || want < 0 || want > 4) return null;
        return ladder[want];
    }


}
