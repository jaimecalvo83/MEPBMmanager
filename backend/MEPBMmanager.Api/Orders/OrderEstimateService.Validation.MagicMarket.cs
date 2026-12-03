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

    private static void ValidateSpellCasting(int code, EstimateScope scope)
    {
        if (code is 120 or 330 or 940 or 225 or 825)
        {
            var wanted = code == 120 ? SpellType.Heal : code == 330 ? SpellType.Conjuring
                : code == 940 ? SpellType.Lore : code == 825 ? SpellType.Movement : SpellType.Combat;
            var spellId = scope.Number("spellId", -1);
            var spell = SpellCatalog.Get(spellId);
            if (spell == null || spell.Type != wanted
                || !scope.Character.Spells.Any(s => s.SpellId == spellId && s.IsKnown && !s.IsLost)
                || (spell.IsLost && !NationAbilities.CanLearnLostSpell(scope.Nation.Name, spellId)))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.valid-spell", OrderTexts.SpellTypeName(scope.Lang, wanted)));
        }
        if (code is 700 or 705 && scope.HasNumeric("spellId"))
        {
            var spell = SpellCatalog.Get(scope.Number("spellId", -1));
            if (spell == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.unknown-spell"));
            else if (code == 705 && spell.IsLost && !NationAbilities.CanLearnLostSpell(scope.Nation.Name, spell.Id))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.lost-spell-sd-name-is-not-available-to-your-nati", spell.Name));
        }
        if (code == 225 && scope.Character.MageSkill <= 0)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.needs-mage-to-cast-combat"));
        if (code == 330)
        {
            var spellId = scope.Number("spellId", -1);
            var ch = scope.Character;
            if (spellId is 502 or 504)
            {
                var target = scope.FindCharacter(scope.Text("targetId"));
                if (target == null || target.IsDead)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-character-not-found"));
                else if (target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.conjuring-target-must-be-of-a-different-nation"));
                else if (target.LocationHex != ch.LocationHex)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.conjuring-target-must-be-in-the-same-hex-t", ch.LocationHex));
            }
            else if (spellId == 506)
            {
                var target = scope.FindCharacter(scope.Text("targetId"));
                if (target == null || target.IsDead)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-character-not-found"));
                else if (target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.conjuring-target-must-be-of-a-different-nation"));
                else if (!IsSameOrAdjacentHex(ch.LocationHex, target.LocationHex))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.conjuring-target-must-be-in-same-or-adjacent-hex-t", ch.LocationHex));
            }
            else if (spellId == 508)
            {
                var pc = scope.Game.Nations.First(n => n.Id == scope.Nation.Id).PopulationCentres
                    .FirstOrDefault(p => p.LocationHex == ch.LocationHex);
                if (pc == null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.conjuring-mounts-must-be-at-own-population-centre"));
            }
            else if (spellId == 510)
            {
                var atOwnPC = scope.Nation.PopulationCentres.Any(p => p.LocationHex == ch.LocationHex);
                var withArmy = scope.Game.Nations.SelectMany(x => x.Armies).Any(a => a.NationId == scope.Nation.Id && a.LocationHex == ch.LocationHex);
                if (!atOwnPC && !withArmy)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.conjuring-food-must-be-at-own-pc-or-with-army-navy"));
            }
            else if (spellId == 512)
            {
                var withArmy = scope.Game.Nations.SelectMany(x => x.Armies).Any(a => a.NationId == scope.Nation.Id && a.LocationHex == ch.LocationHex);
                if (!withArmy)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.conjuring-hordes-must-be-with-army-or-navy"));
                if (!NationAbilities.CanLearnLostSpell(scope.Nation.Name, 512))
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.conjuring-hordes-dark-servants-only"));
            }
        }
    }

    private static void ValidateDiplomacy(int code, EstimateScope scope)
    {
        if (code == 500)
        {
            if (scope.Character.EmissarySkill <= 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.needs-emissary-skill"));
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && (target == null || target.IsDead))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-character-not-found"));
            else if (target != null)
            {
                if (target.EmissarySkill <= 0 && target.AgentSkill <= 0)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-have-emissary-or-agent-skill"));
                if (target.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.target-not-in-the-same-hex-at-t-locationhex", target.LocationHex));
                if (target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-plant-a-double-agent-in-your-own-nation"));
                // El evento persiste turnos: sin esto el submit decía OK y el
                // resolve fallaba "Already have a double agent in X".
                else if (scope.HasDoubleAgentEvent(target.NationId))
                {
                    var targetNation = scope.Game.Nations.FirstOrDefault(n => n.Id == target.NationId);
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.already-have-double-agent-in",
                        targetNation?.Name ?? target.NationId));
                }
            }
        }
        if (code == 505)
        {
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && target == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-not-found"));
            else if (target != null)
            {
                if (target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-bribe-your-own-character"));
                if (target.IsKidnapped)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-bribe-a-hostage"));
                if (target.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.target-not-in-the-same-hex-at-t-locationhex", target.LocationHex));
            }
            if (scope.Character.EmissarySkill <= 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.needs-emissary-skill"));
        }
    }

    private static void ValidateMarket(int code, EstimateScope scope)
    {
        if (code is 310 or 315 or 320 or 325)
        {
            if (!TurnProcessor.IsMarketProductName(scope.Text("product"), out _))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.product-must-be-timber-leather-bronze-steel-mith"));
        }
        if (code is 960 or 965)
        {
            if (!TurnProcessor.IsMarketProductName(scope.Text("product"), out _))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.product-must-be-timber-leather-bronze-steel-mith"));
            var pct = scope.Number("percentage", 0);
            if (pct < 1 || pct > 10)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.percentage-must-be-1-to-10"));
        }
        if (code is 947 or 948)
        {
            if (!TurnProcessor.IsMarketProductName(scope.Text("resource"), out var resource))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.resource-must-be-timber-leather-bronze-steel-mit"));
            else
            {
                // 947/948 mueven de la reserva al Stores: sin stock no hay nada.
                var stock = EstimateScope.StockLevel(scope.Nation, resource);
                if (stock < scope.Number("amount", 0))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-resource-stock", resource, stock));
            }
            var hex = scope.Character.LocationHex;
            if (code == 947)
            {
                var pc = scope.OwnPopulationAt(hex);
                if (pc == null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-one-of-your-population-centres"));
                else if (pc.IsSieged)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-is-under-siege", pc.Name));
            }
            else
            {
                var pc = scope.Game.Nations.SelectMany(x => x.PopulationCentres).FirstOrDefault(p =>
                    p.LocationHex == hex && !p.IsHidden && !p.IsSieged
                    && (p.NationId == scope.Nation.Id || scope.IsSameOrFriendlyNation(scope.Nation.Id, p.NationId)));
                if (pc == null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.need-friendly-pc-in-hex"));
            }
        }
        // 310/320 con precio: pujar por encima o por debajo siempre se puede;
        // el resolve compara contra el precio final del turno y tumba la orden
        // si no llega. Aquí solo se avisa con el pronóstico, no se bloquea.
        if (code == 310 && scope.HasNumeric("price")
            && TurnProcessor.IsMarketProductName(scope.Text("product"), out var bidProduct))
        {
            var bid = scope.Number("price", 0);
            var forecast = scope.MarketForecastSellPrice(bidProduct);
            if (bid < forecast)
                scope.Warnings.Add(OrderTexts.Format(scope.Lang, "err.bid-below-market-price", bid, forecast));
        }
        if (code == 320 && scope.HasNumeric("price")
            && TurnProcessor.IsMarketProductName(scope.Text("product"), out var askProduct))
        {
            var ask = scope.Number("price", 0);
            var forecast = scope.MarketForecastSellPrice(askProduct);
            if (ask > forecast)
                scope.Warnings.Add(OrderTexts.Format(scope.Lang, "err.ask-above-market-price", ask, forecast));
        }
        // 948 cobra 5 de oro por unidad en el resolve: se avisa en
        // submit/validar con el mismo mensaje, no en el informe.
        if (code == 948)
        {
            var caravanCost = scope.Number("amount", 0) * 5;
            if (scope.Nation.Gold < caravanCost)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.insufficient-gold-need-cost", caravanCost));
        }
    }

    private static void ValidateTerrainWorks(int code, EstimateScope scope)
    {
        if (code is not (475 or 490 or 665)) return;
        var hex = scope.Text("hex") ?? scope.EffectiveLocation ?? "";
        var tile = scope.TileAt(hex);
        if (tile == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-such-hex"));
        else if (code == 475 && !tile.HasBridge)
            scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.no-bridge-at-tile-q-tile-r", tile.Q, tile.R));
        else if (code == 665 && !tile.HasBridge)
            scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.no-bridge-at-tile-q-tile-r", tile.Q, tile.R));
        else if (code == 490 && !tile.HasMajorRiver && !tile.HasMinorRiver)
            scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.no-river-here", hex));
        else if (code == 490 && (tile.HasBridge || tile.HasFord))
            scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.a-ford-or-bridge-already-exists-here", hex));
        if (tile != null && code == 490 && tile.HasMajorRiver && !tile.HasRoad)
            scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.major-river-bridge-requires-road", hex));
        // En solitario exigen PC propia en el hex (el resolve falla).
        if (tile != null && code is 475 or 490 && !CommandsForceOrNavy(scope)
            && !scope.Nation.PopulationCentres.Any(p => p.LocationHex == hex))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, code == 475
                ? "err.destroying-bridge-alone-requires-own-pc" : "err.building-bridge-alone-requires-own-pc"));
    }

    private static bool CommandsForceOrNavy(EstimateScope scope) =>
        scope.Character.ArmyId != null
        || scope.Game.Nations.SelectMany(n => n.Navies).Any(v => v.CommanderId == scope.Character.Id);

    private static Dictionary<string, System.Text.Json.JsonElement> ParseStoredParams(string? json)
    {
        var d = new Dictionary<string, System.Text.Json.JsonElement>();
        if (string.IsNullOrWhiteSpace(json)) return d;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject()) d[p.Name] = p.Value.Clone();
        }
        catch { }
        return d;
    }


}
