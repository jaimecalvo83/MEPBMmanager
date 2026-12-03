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

    private static void ValidateResearch(int code, EstimateScope scope)
    {
        if (code == 705)
        {
            if (scope.OwnPopulationAt(scope.EffectiveLocation) == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-at-one-of-your-population-centres-to-res"));
            if (scope.Character.Spells.Count(s => s.IsKnown && !s.IsLost) >= 15)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.already-knows-15-spells"));
            if (scope.Parameters.TryGetValue("spellId", out var spellEl) && spellEl.ValueKind == JsonValueKind.Number)
            {
                var spell = SpellCatalog.Get(spellEl.GetInt32());
                if (spell == null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.unknown-spell"));
                else if (spell.IsLost && !NationAbilities.CanLearnLostSpell(scope.Nation.Name, spell.Id))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.lost-spell-sd-name-is-not-available-to-your-nati", spell.Name));
            }
        }
        if (code == 710 && scope.OwnPopulationAt(scope.EffectiveLocation) == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-at-one-of-your-population-centres-to-tra"));
    }

    private static void ValidateNaming(int code, EstimateScope scope)
    {
        if (code is 725 or 728 or 731 or 734 or 737)
        {
            var name = (scope.Text("name") ?? "").Trim();
            if (name.Length < 5 || name.Length > 17)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.name-must-be-5-17-letters"));
            if (!scope.AtCapital)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-your-own-capital"));
        }
        if (code == 740 && scope.Character.IsKidnapped)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-retire-a-hostage"));
    }

    private static void ValidateCompanies(int code, EstimateScope scope)
    {
        if (code == 745)
        {
            if (scope.CommandsForce(scope.Character))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.character-already-commands-a-force"));
            if (!IsLandOrMissing(scope, scope.EffectiveLocation))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-on-land"));
        }
        if (code == 755)
        {
            var commanderId = scope.Text("commanderId");
            var commander = scope.FindCharacter(commanderId);
            if (commanderId != null && (commander == null || commander.CompanyId == null))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.commander-has-no-company"));
            else if (commander?.CompanyId != null)
            {
                var company = scope.FindCompany(commander.CompanyId);
                if (company == null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.company-not-found"));
                else
                {
                    if (scope.CountCompanyMembers(company.Id) >= 9)
                        scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.company-comp-name-is-full-9-members", company.Name));
                    if (company.NationId != scope.Nation.Id && !scope.IsSameOrFriendlyNation(scope.Nation.Id, company.NationId))
                        scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.company-must-be-of-the-same-or-a-friendly-nation"));
                }
            }
        }
        if (code == 755 && scope.Text("companyId") != null && !scope.OwnCompanyExists(scope.Text("companyId")))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.company-not-found"));
    }

    private static void ValidateCommand(int code, EstimateScope scope)
    {
        if (code == 765)
        {
            var army = scope.SourceArmy();
            if (army == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-army-to-split"));
            else if (TroopCodes.Sum(p => EstimateScope.CountTroopsOfType(army, p.Full)) < 200)
                scope.Warnings.Add(OrderTexts.Get(scope.Lang, "warn.split-disbands-under-100"));
            var commanderId = scope.Text("commanderId");
            var commander = scope.FindCharacter(commanderId);
            if (commanderId != null && (commander == null || commander.IsDead))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-commander-not-found"));
            else if (commander != null)
            {
                if (commander.NationId != scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-commander-must-be-of-the-same-nation"));
                if (commander.CommandSkill <= 0)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-commander-needs-command-skill"));
                if (commander.ArmyId != null || commander.CompanyId != null
                    || scope.Game.Nations.SelectMany(x => x.Navies).Any(v => v.CommanderId == commander.Id))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.c-name-already-commands-a-force", commander.Name));
                if (army != null && commander.LocationHex != army.LocationHex)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-commander-must-be-at-the-same-hex"));
            }
        }
        if (code == 770)
        {
            if (scope.CommandsForce(scope.Character))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.character-already-commands-a-force"));
            var pc = scope.OwnPopulationAt(scope.EffectiveLocation);
            if (pc == null || pc.IsSieged)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-at-one-of-your-non-sieged-population-cen"));
            var troopType = scope.Text("troopType") ?? "MenAtArms";
            var shorts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                { { "hc", "HeavyCavalry" }, { "lc", "LightCavalry" }, { "hi", "HeavyInfantry" }, { "li", "LightInfantry" }, { "ar", "Archers" }, { "ma", "MenAtArms" } };
            if (shorts.TryGetValue(troopType, out var full)) troopType = full;
            if (troopType != "HeavyCavalry" && troopType != "LightCavalry" && troopType != "HeavyInfantry" && troopType != "LightInfantry" && troopType != "Archers" && troopType != "MenAtArms")
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.troop-type-must-be-hc-lc-hi-li-ar-or-ma"));
            var weapons = (scope.Text("weapons") ?? "bronze").ToLower();
            if (weapons != "bronze" && weapons != "steel" && weapons != "mithril")
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.weapon-material-must-be-bronze-steel-or-mithril"));
            var armour = (scope.Text("armour") ?? "leather").ToLower();
            if (armour != "leather" && armour != "bronze" && armour != "steel" && armour != "mithril")
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.armour-material-must-be-leather-bronze-steel-or"));
        }
        if (code == 775)
        {
            var army = scope.Text("armyId") != null
                ? scope.Nation.Armies.FirstOrDefault(a => a.Id == scope.Text("armyId"))
                : scope.Nation.Armies.FirstOrDefault(a => a.Id == scope.Character.ArmyId);
            if (army == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-army-to-disband"));
            else
            {
                var tile = scope.TileAt(army.LocationHex);
                if (tile != null && (tile.Terrain == "water" || tile.Terrain == "ocean"))
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-disband-while-at-sea"));
            }
        }
        if (code == 780)
        {
            var army = scope.Text("armyId") != null
                ? scope.Nation.Armies.FirstOrDefault(a => a.Id == scope.Text("armyId"))
                : scope.Nation.Armies.FirstOrDefault(a => a.Id == scope.Character.ArmyId);
            if (army == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-army-to-transfer-command-of"));
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && target == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-commander-not-found"));
            else if (target != null)
            {
                if (target.NationId != scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-commander-must-be-of-the-same-nation"));
                if (target.CommandSkill <= 0)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-commander-needs-command-skill"));
            }
        }
        if (code == 785)
        {
            if (scope.CommandsForce(scope.Character))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.character-already-commands-a-force"));
            var commanderId = scope.Text("commanderId");
            var boss = scope.FindCharacter(commanderId);
            if (commanderId != null && (boss == null || boss.IsDead))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.commander-not-found"));
            else if (boss != null)
            {
                if (boss.NationId != scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.can-only-join-a-force-of-your-own-nation"));
                var forceArmy = scope.Game.Nations.SelectMany(x => x.Armies).FirstOrDefault(a => a.CommanderId == boss.Id);
                var forceNavy = forceArmy == null ? scope.Game.Nations.SelectMany(x => x.Navies).FirstOrDefault(v => v.CommanderId == boss.Id) : null;
                if (forceArmy == null && forceNavy == null)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.boss-name-commands-no-force", boss.Name));
                else if ((forceArmy?.LocationHex ?? forceNavy!.LocationHex) != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.force-to-join-must-be-at-the-same-hex"));
            }
        }
        if (code == 905)
        {
            var commanderId = scope.Text("commanderId");
            var boss = scope.FindCharacter(commanderId);
            if (commanderId != null && (boss == null || boss.IsDead))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.commander-not-found"));
            else if (boss != null)
            {
                var commandsArmy = scope.Game.Nations.SelectMany(x => x.Armies).Any(a => a.CommanderId == boss.Id);
                var commandsNavy = scope.Game.Nations.SelectMany(x => x.Navies).Any(v => v.CommanderId == boss.Id);
                if (!commandsArmy && !commandsNavy)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.boss-name-commands-no-force", boss.Name));
            }
        }
    }

    private static void ValidateScouting(int code, EstimateScope scope)
    {
        // Tile ausente = agua para el resolve (falla "Must be on land").
        if (code is 910 or 915 or 925 or 930 && !IsLandOrMissing(scope, scope.EffectiveLocation))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-on-land"));
    }

    // Hex con formato válido pero sin tile: tierra para EstimateScope,
    // agua para el resolve. Se espeja el resolve (sin duplicar el error
    // de formato).
    private static bool IsLandOrMissing(EstimateScope scope, string? hex)
    {
        if (hex == null) return true;
        var parts = hex.Trim().Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), out _) || !int.TryParse(parts[1].Trim(), out _))
            return true;
        return scope.IsLandHex(hex);
    }

    private static void ValidateLore(int code, EstimateScope scope)
    {
        if (code != 940) return;
        if (scope.Text("targetId") is { } targetId && scope.FindCharacter(targetId) == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-character-not-found"));
        if (scope.Text("nationId") is { } nationId && !scope.Game.Nations.Any(x => x.Id == nationId))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.nation-not-found"));
        if (scope.Text("artifactId") is { } artifactId && !scope.ArtifactExists(artifactId))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.artifact-not-found"));
        if (scope.Text("commanderId") is { } commanderId)
        {
            var boss = scope.FindCharacter(commanderId);
            if (boss == null || boss.IsDead)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.commander-not-found"));
            else if (!scope.Game.Nations.SelectMany(x => x.Armies).Any(a => a.CommanderId == boss.Id)
                && !scope.Game.Nations.SelectMany(x => x.Navies).Any(v => v.CommanderId == boss.Id))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.boss-name-commands-no-force", boss.Name));
        }
        if (scope.Text("allegiance") is { } allegiance && allegiance != "free_peoples" && allegiance != "dark_servants" && allegiance != "neutral")
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.allegiance-must-be-free-peoples-dark-servants-or"));
        // 413/415 exigen diana a 12 hexes (el resolve falla); 413 además un centro.
        var loreSpell = scope.Number("spellId", -1);
        if (loreSpell is 413 or 415 && scope.EffectiveLocation != null)
        {
            var targetHex = scope.Text("hex") ?? scope.EffectiveLocation;
            var distance = TurnProcessor.HexDistance(scope.EffectiveLocation, targetHex);
            if (distance is { } d && d > 12)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.target-hex-too-far", d));
            else if (loreSpell == 413 && scope.Game.Nations
                .SelectMany(n => n.PopulationCentres).All(p => p.LocationHex != targetHex))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.no-pc-at-hex", targetHex));
        }
    }

    private static void ValidateOwnership(int code, EstimateScope scope)
    {
        if (code == 949)
        {
            if (scope.Character.EmissarySkill <= 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.needs-emissary-skill"));
            // Igual que el resolve (ResolvePC): el centro puede ser ajeno.
            var pc = scope.ResolveTargetPc();
            if (pc == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre"));
            else if (pc.NationId != scope.Nation.Id)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.can-only-transfer-your-own-pcs"));
            else
            {
                if (pc.IsHidden)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.population-centre-is-hidden"));
                if (pc.IsCapital)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-transfer-the-capital"));
                if (pc.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-at-location-of-centre"));
            }
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && (target == null || target.IsDead))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-not-found"));
            else if (target != null)
            {
                if (target.IsKidnapped)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-is-a-hostage"));
                if (target.EmissarySkill <= 0)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-needs-emissary-skill"));
                if (target.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-at-the-same-location"));
                if (target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-of-another-nation"));
                var fwd = scope.Nation.Relations.FirstOrDefault(r => r.TargetNationId == target.NationId);
                if ((fwd?.Level ?? 0) <= -1)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.nations-are-enemies"));
            }
        }
        if (code == 950)
        {
            if (scope.EffectiveLocation != scope.CapitalHex)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-your-current-capital"));
            PopulationCentre? pc = scope.Text("pcId") != null
                ? scope.Game.Nations.SelectMany(x => x.PopulationCentres).FirstOrDefault(p => p.Id == scope.Text("pcId"))
                : scope.PopulationAt(scope.Text("hex") ?? scope.EffectiveLocation);
            if (pc == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre-found"));
            else
            {
                if (pc.NationId != scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-capital-must-be-owned"));
                if (pc.IsSieged)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.capitals-must-not-be-sieged"));
                var current = scope.Nation.PopulationCentres.FirstOrDefault(x => x.IsCapital);
                if (current != null && current.IsSieged)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.capitals-must-not-be-sieged"));
                if (pc.Size != "major town" && pc.Size != "city")
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.new-capital-must-be-a-major-town-or-city"));
            }
        }
    }

    private static void ValidateRing(int code, EstimateScope scope)
    {
        if (code != 990) return;
        if (scope.Nation.Allegiance == "neutral")
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.neutral-nations-cannot-wield-the-one-ring"));
        if (scope.CommandsForce(scope.Character))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.bearer-must-travel-alone-no-army-company-or-navy"));
        if ((scope.EffectiveLocation ?? "") != "34,23")
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.the-bearer-must-be-at-mount-doom-34-23"));
        var ring = scope.FindArtifact(scope.Character.Artifacts
            .FirstOrDefault(a => a.Id == "14" || (a.Name ?? "").Contains("One Ring", StringComparison.OrdinalIgnoreCase))?.Id);
        if (ring == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.bearer-must-possess-artifact-14-the-one-ring"));
    }

    private static void ValidateAllegiance(int code, EstimateScope scope)
    {
        if (code is 180 or 185 && !scope.Game.Nations.Any(x => x.Id == scope.Text("nationId")))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.nation-not-found"));
        if (code is 180 or 185 && scope.Text("nationId") == scope.Nation.Id)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-target-your-own-nation"));
        if (code == 175)
        {
            var allegiance = (scope.Text("allegiance") ?? "").ToLower();
            if (allegiance != "free_peoples" && allegiance != "dark_servants" && allegiance != "neutral")
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.allegiance-must-be-free-peoples-dark-servants-or"));
        }
        if (code is 690 && !scope.Game.Nations.Any(x => x.Id == scope.Text("nationId")))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.victim-nation-not-found"));
    }


}
