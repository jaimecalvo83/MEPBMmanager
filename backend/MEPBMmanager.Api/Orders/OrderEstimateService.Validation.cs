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
    public void ValidateEstimateParams(int code, EstimateScope scope, IReadOnlyList<OrderFieldSpecDto> required)
    {
        ValidateRequiredFields(required, scope);
        ValidateNumericRanges(required, scope);
        ValidateHexFormats(scope);
        ValidateShipbuilding(code, scope);
        ValidateForceMembership(code, scope);
        ValidateCharacterTargets(code, scope);
        ValidateNavyAndCapital(code, scope);
        ValidateHeldArtifacts(code, scope);
        ValidateArmyTransfers(code, scope);
        ValidateArtifactTransfers(code, scope);
        ValidateUpgrades(code, scope);
        ValidateInfluence(code, scope);
        ValidateConstruction(code, scope);
        ValidateRansomAndSabotage(code, scope);
        ValidateTheft(code, scope);
        ValidateArtifactCounts(code, scope);
        ValidateResearch(code, scope);
        ValidateNaming(code, scope);
        ValidateCompanies(code, scope);
        ValidateCommand(code, scope);
        ValidateScouting(code, scope);
        ValidateLore(code, scope);
        ValidateOwnership(code, scope);
        ValidateRing(code, scope);
        ValidateAllegiance(code, scope);
        ValidateSpellCasting(code, scope);
        ValidateDiplomacy(code, scope);
        ValidateMarket(code, scope);
        ValidateTerrainWorks(code, scope);
        ValidateAffordability(code, scope);
        ValidateFoodTransfers(code, scope);
        ValidateCivicWorks(code, scope);
        ValidateThreaten(code, scope);
        ValidateEncounters(code, scope);
        ValidateMovement(code, scope);
        ValidateWarProduction(code, scope);
        ValidateForgeMix(code, scope);
    }

    private static void ValidateRequiredFields(IReadOnlyList<OrderFieldSpecDto> required, EstimateScope scope)
    {
        foreach (var field in required.Where(f => f.Required))
        {
            if (!scope.Parameters.TryGetValue(field.Key, out var el) || el.ValueKind == JsonValueKind.Null
                || (el.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(el.GetString()))
                || (el.ValueKind == JsonValueKind.Array && !el.EnumerateArray().Any()))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.missing-info") + field.Label);
        }
    }

    // Red genérica: los Min/Max del formulario mandan en servidor para
    // todas las órdenes (impuestos, cantidades, porcentajes, skills 0-30).
    private static void ValidateNumericRanges(IReadOnlyList<OrderFieldSpecDto> required, EstimateScope scope)
    {
        foreach (var field in required.Where(f => f.Kind == "number"))
        {
            if (!scope.Parameters.TryGetValue(field.Key, out var el))
                continue;
            // Basura no numérica en campo numérico: el resolve reventaría
            // con GetInt32 (mata el turno entero al no haber catch por orden).
            if (!scope.HasNumeric(field.Key))
            {
                if (el.ValueKind != JsonValueKind.Null)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.invalid-number", field.Label));
                continue;
            }
            var value = scope.Number(field.Key);
            if ((field.Min.HasValue && value < field.Min.Value) || (field.Max.HasValue && value > field.Max.Value))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.number-out-of-range", field.Label,
                    field.Min?.ToString() ?? "…", field.Max?.ToString() ?? "…"));
        }
    }

    // Red genérica: destination/hex con basura ("zzz", "1;DROP") se rechaza
    // en submit/validar, no en el informe. Mismo mensaje que el resolve.
    private static void ValidateHexFormats(EstimateScope scope)
    {
        foreach (var key in new[] { "destination", "hex" })
        {
            var raw = scope.Text(key);
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var parts = raw.Trim().Split(',');
            if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), out _) || !int.TryParse(parts[1].Trim(), out _))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.invalid-hex-format"));
        }
    }

    // 452/456 tierra adentro pasaban el submit y fallaban en el resolve.
    // El resolve construye donde esté el ejército (con fallback a la
    // primera armada): mismo ancla aquí.
    // OJO: sin ejército indicado ni propio se usa el personaje (como el
    // resolve), nunca una armada aleatoria de la nación.
    private static void ValidateShipbuilding(int code, EstimateScope scope)
    {
        if (code is not (452 or 456)) return;
        var hex = scope.SourceArmy()?.LocationHex ?? scope.EffectiveLocation;
        var pc = hex == null ? null : scope.OwnPopulationAt(hex);
        if (pc == null || (!pc.HasPort && !pc.HasHarbour))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-at-a-coastal-population-centre-you-own"));
    }

    private static void ValidateForceMembership(int code, EstimateScope scope)
    {
        if (code is 750 or 760 && scope.Character.CompanyId == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.not-in-a-company"));
        if (code == 790 && scope.Character.ArmyId == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.not-in-an-army"));
        // 870 es para personajes sueltos: ya en ejército/compañía/armada falla.
        if (code == 870 && (scope.Character.ArmyId != null || scope.Character.CompanyId != null
            || scope.Game.Nations.SelectMany(x => x.Navies).Any(v => v.CommanderId == scope.Character.Id)))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.character-already-in-an-army"));
    }

    private static void ValidateCharacterTargets(int code, EstimateScope scope)
    {
        if (code is 210 or 615 or 620)
        {
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (target == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-character-not-found"));
            else
            {
                if (target.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.target-not-in-the-same-hex-at-t-locationhex", target.LocationHex));
                if (code == 210 && target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-of-a-different-nation"));
                if (code == 210 && target.IsDead)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.character-is-dead"));
                if (code == 210 && target.IsKidnapped)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-is-a-hostage"));
                if (code == 615 && target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-of-a-different-nation"));
                if (code == 615 && target.IsKidnapped)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-is-a-hostage"));
                if (code == 620 && (target.IsDead || target.IsKidnapped))
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-cannot-be-kidnapped"));
                if (code == 620 && target.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-of-a-different-nation"));
            }
        }
        if (code is 625 or 630 or 635 or 640 or 645 or 650 or 655)
        {
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (target == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-not-found"));
            else
            {
                if (!target.IsKidnapped)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-is-not-a-hostage"));
                if (target.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-at-the-same-location"));
                // 635 interroga retenidos propios (canon): el resolve falla igual.
                if (code == 635 && target.HeldByNationId != scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-held-by-your-nation"));
            }
        }
        if (code == 363)
        {
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && target == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-not-found"));
            else if (target != null)
            {
                if (!target.IsKidnapped)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-is-not-a-hostage"));
                if (target.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-at-the-same-location"));
            }
        }
        if (code == 610)
        {
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && (target == null || target.IsDead))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-not-found"));
            else if (target != null)
            {
                if (target.Id == scope.Character.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-guard-yourself"));
                if (target.LocationHex != scope.EffectiveLocation)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.target-not-in-the-same-hex-at-t-locationhex", target.LocationHex));
            }
        }
    }

    private static void ValidateNavyAndCapital(int code, EstimateScope scope)
    {
        if (code == 275 && !scope.Nation.Navies.Any())
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-navy"));
        if (code == 280)
        {
            if (!scope.AtCapital)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-your-own-capital"));
            if (!scope.Nation.Navies.Any())
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-navy"));
        }
        if (code is 300 or 325 && !scope.AtCapital)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-your-own-capital"));
        // 798: tomar el mando de una armada propia sin comandante en el hex.
        if (code == 798)
        {
            var hex = scope.Character.LocationHex;
            var navy = scope.Text("navyId") == null ? null : scope.Game.Nations
                .SelectMany(x => x.Navies).FirstOrDefault(v =>
                    v.Id == scope.Text("navyId") && v.NationId == scope.Nation.Id);
            if (navy == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-navy-not-found"));
            else
            {
                if (navy.LocationHex != hex)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-navy-must-be-at-the-same-hex"));
                if (navy.CommanderId != null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.navy-already-commanded"));
            }
            if (scope.Character.ArmyId != null || scope.Character.CompanyId != null
                || scope.Game.Nations.SelectMany(x => x.Navies).Any(v => v.CommanderId == scope.Character.Id))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.c-name-already-commands-a-force", scope.Character.Name));
        }
        // 357: destino propio en el mismo hex y algún buque que mover.
        if (code == 357)
        {
            var hex = scope.Character.LocationHex;
            var ownHere = scope.Game.Nations.SelectMany(x => x.Navies)
                .Where(v => v.NationId == scope.Nation.Id && v.LocationHex == hex).ToList();
            var source = ownHere.FirstOrDefault(v => v.CommanderId == scope.Character.Id) ?? ownHere.FirstOrDefault();
            if (source == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-navy-to-transfer-from"));
            var targetId = scope.Text("navyId");
            var target = targetId == null ? null : scope.Game.Nations.SelectMany(x => x.Navies)
                .FirstOrDefault(v => v.Id == targetId && v.NationId == scope.Nation.Id);
            if (target == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-navy-not-found"));
            else
            {
                if (source != null && target.Id == source.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.same-navy"));
                if (target.LocationHex != hex)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-navy-must-be-at-the-same-hex"));
            }
            if (scope.Number("warships", 0) + scope.Number("transports", 0) <= 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-ships-to-transfer"));
        }
        // 794: armada propia en el hex y puerto/fondeadero propio.
        if (code == 794)
        {
            var hex = scope.Character.LocationHex;
            if (!scope.Nation.Navies.Any(v => v.LocationHex == hex))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-navy-to-anchor"));
            var pc = scope.OwnPopulationAt(hex);
            if (pc == null || (!pc.HasPort && !pc.HasHarbour))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.must-be-at-own-port-to-anchor"));
        }
    }

    private static void ValidateHeldArtifacts(int code, EstimateScope scope)
    {
        if (code is not (205 or 805 or 935 or 945)) return;
        var wantedTypes = code switch
        {
            205 => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Sword", "Weapon", "Bow", "Mace", "Scimitar", "Hammer", "Lance", "Club", "Flail", "Axe", "Bola", "Spear" },
            805 => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Boots" },
            935 => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Mirror", "Orb", "Sphere" },
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Cloak", "Robes" },
        };
        var kind = code == 205 ? "combat" : code == 805 ? "movement" : code == 935 ? "scrying" : "hiding";
        var artifactId = scope.Text("artifactId");
        var artifact = scope.FindArtifact(artifactId);
        if (artifactId != null && artifact == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.artifact-not-found"));
        else if (artifact != null)
        {
            if (artifact.HeldByCharacterId != scope.Character.Id)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.artifact-not-held-by-character"));
            if (!wantedTypes.Contains(artifact.Type ?? ""))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.a-name-is-not-a-kind-artifact", artifact.Name, kind));
            if (!scope.ArtifactUsableByNation(artifact))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.a-name-alignment-does-not-match-your-allegiance", artifact.Name));
        }
    }

    private static void ValidateArmyTransfers(int code, EstimateScope scope)
    {
        if (code is not (347 or 349 or 351 or 353 or 355)) return;
        var source = scope.SourceArmy();
        if (source == null)
        {
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-source-army"));
            return;
        }
        var destId = scope.Text("targetArmyId") ?? scope.Text("destArmyId");
        var dest = scope.Game.Nations.SelectMany(x => x.Armies).FirstOrDefault(a => a.Id == destId);
        // 347 dice "Target army...", 349-355 "Dest army...": mismo mensaje que el resolve.
        var notFoundKey = code == 347 ? "err.target-army-not-found" : "err.dest-army-not-found";
        var friendlyKey = code == 347 ? "err.target-army-must-be-friendly" : "err.dest-army-must-be-of-the-same-or-a-friendly-nati";
        if (dest == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, notFoundKey));
        else
        {
            if (dest.LocationHex != source.LocationHex)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.both-armies-must-be-in-the-same-hex"));
            if (!scope.IsSameOrFriendlyNation(scope.Nation.Id, dest.NationId))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, friendlyKey));
        }
    }

    private static void ValidateArtifactTransfers(int code, EstimateScope scope)
    {
        if (code == 360)
        {
            var ids = scope.IdList("artifactId");
            if (ids.Count == 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.missing-artifactid-s"));
            else if (!ids.Any(id => scope.ArtifactExists(id)))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-artifacts-transferred"));
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && (target == null || target.IsKidnapped))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-not-found-or-is-a-hostage"));
            else if (target != null && target.LocationHex != scope.EffectiveLocation)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.both-characters-must-be-at-the-same-location"));
        }
    }

    private static void ValidateArtifactCounts(int code, EstimateScope scope)
    {
        if (code is 792 or 796)
        {
            var ids = scope.IdList("artifactId");
            if (ids.Count < 1 || ids.Count > 6)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.give-1-6-artifactid-s"));
            else if (!ids.Any(id => scope.ArtifactExists(id)))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, code == 792
                    ? "err.no-artifacts-dropped" : "err.no-artifacts-picked-up"));
        }
        if (code == 700)
        {
            var count = scope.IdList("spellId").Count;
            if (count < 1 || count > 6)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.give-1-6-spellid-s-to-forget"));
        }
    }

    private static void ValidateUpgrades(int code, EstimateScope scope)
    {
        if (code is 370 or 375)
        {
            var army = scope.SourceArmy();
            if (army == null)
            {
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-army-specified"));
                return;
            }
            var material = (scope.Text("material") ?? "").ToLower();
            if (material != "leather" && material != "bronze" && material != "steel" && material != "mithril")
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.material-must-be-leather-bronze-steel-or-mithril"));
            if (code == 370 && scope.Number("ar", 0) > 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.archers-cannot-upgrade-weapons"));
            var wanted = TroopCodes.Where(p => scope.Number(p.Short) > 0).Select(p => p.Full).ToList();
            if (wanted.Count == 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.specify-troops-per-type-hc-lc-hi-li-ar-ma"));
            var missing = wanted.Where(t => EstimateScope.CountTroopsOfType(army, t) <= 0).ToList();
            if (missing.Count > 0)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.no-troops-in-army", string.Join(", ", missing), army.Name));
        }
        if (code is 400 or 404 or 408 or 412)
        {
            var weapons = (scope.Text("weapons") ?? "").ToLower();
            if (weapons != "bronze" && weapons != "steel" && weapons != "mithril")
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.weapon-material-must-be-bronze-steel-or-mithril"));
        }
        if (code == 425)
        {
            var retireArmy = scope.SourceArmy();
            if (retireArmy == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-army"));
            else if (TroopCodes.Sum(p => scope.Number(p.Short)) <= 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-troops-retired-amounts-per-type-hc-lc-hi-li-a"));
            // El resolve recorta por tipo: si de lo pedido no hay nada, falla.
            else if (TroopCodes.Where(p => scope.Number(p.Short) > 0)
                .All(p => EstimateScope.CountTroopsOfType(retireArmy, p.Full) <= 0))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-troops-retired-amounts-per-type-hc-lc-hi-li-a"));
        }
        // El resolve compara case-sensitive: "Steel" falla allí.
        if (code == 444 && (scope.Text("material") == null
            || scope.Text("material") != scope.Text("material")!.ToLower()
            || new[] { "leather", "bronze", "steel", "mithril" }.All(m => m != scope.Text("material")!.ToLower())))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.material-must-be-leather-bronze-steel-or-mithril"));
        if (code == 448 && (scope.Text("material") == null
            || scope.Text("material") != scope.Text("material")!.ToLower()
            || new[] { "bronze", "steel", "mithril" }.All(m => m != scope.Text("material")!.ToLower())))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.material-must-be-bronze-steel-or-mithril"));
    }

    private static void ValidateInfluence(int code, EstimateScope scope)
    {
        if (code == 520)
        {
            if (scope.OwnPopulationAt(scope.EffectiveLocation) == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-one-of-your-population-centres"));
            if (scope.Character.EmissarySkill <= 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.needs-emissary-skill"));
        }
        // 580/585 exigen rango de emisario como 520/525 (el resolve falla igual).
        if (code is 580 or 585 && scope.Character.EmissarySkill <= 0)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.needs-emissary-skill"));
        if (code == 525)
        {
            if (scope.Character.EmissarySkill <= 0)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.needs-emissary-skill"));
            var pc = scope.PopulationAt(scope.EffectiveLocation);
            if (pc == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre-here"));
            else
            {
                if (pc.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.use-520-on-your-own-centres"));
                if (pc.IsHidden)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-visible-population-centre-here"));
                var back = scope.Game.Nations.FirstOrDefault(x => x.Id == pc.NationId)?.Relations
                    .FirstOrDefault(r => r.TargetNationId == scope.Nation.Id)?.Level <= -1;
                if (back) scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.enemy-forces-present"));
            }
        }
    }

    private static void ValidateConstruction(int code, EstimateScope scope)
    {
        if (code is 530 or 535 or 550)
        {
            var pc = scope.OwnPopulationAt(scope.EffectiveLocation);
            if (pc == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-one-of-your-population-centres"));
            else
            {
                if (code == 530 && (!pc.HasHarbour || pc.HasPort))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-needs-a-harbour-not-yet-a-port", pc.Name));
                if (code == 530 && pc.Size != "major town" && pc.Size != "city")
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.only-major-towns-and-cities-can-have-ports"));
                if (code == 535 && (pc.HasHarbour || pc.HasPort))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-already-has-a-harbour-or-port", pc.Name));
                if (code == 535 && pc.Size != "town" && pc.Size != "major town" && pc.Size != "city")
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.only-towns-and-larger-can-have-harbours"));
                if (code == 550 && (pc.Size == "city" || pc.Size == "citadel"))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-cannot-be-improved-further", pc.Name));
            }
            if (scope.HasEnemyForces(scope.EffectiveLocation))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.enemy-forces-present"));
        }
        if (code is 552 or 555)
        {
            if (!IsLandOrMissing(scope, scope.EffectiveLocation))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.camps-need-a-land-hex"));
            if (scope.OwnPopulationAt(scope.EffectiveLocation) != null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.already-have-a-population-centre-at-this-hex"));
            if (scope.HasEnemyForces(scope.EffectiveLocation))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.enemy-forces-present"));
        }
        if (code == 565)
        {
            var pc = scope.PopulationAt(scope.Text("hex") ?? scope.EffectiveLocation);
            if (pc == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre-at-location"));
            else
            {
                if (pc.NationId != scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.can-only-reduce-your-own-population-centres"));
                if (pc.Size.ToLower() == "camp")
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.camps-cannot-be-reduced-further-abandon-them"));
            }
        }
        if (code == 605)
        {
            var pc = scope.PopulationAt(scope.Text("hex") ?? scope.EffectiveLocation);
            if (pc != null && pc.NationId != scope.Nation.Id && pc.IsHidden)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-visible-population-centre-here"));
        }
        if (code == 494)
        {
            var pc = scope.ResolveTargetPc();
            if (pc == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre"));
            else if (pc.NationId != scope.Nation.Id)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.can-only-fortify-your-own-pcs"));
            else if ((pc.Fortification ?? "").Contains("itadel", StringComparison.OrdinalIgnoreCase))
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-already-citadel-class", pc.Name));
            else
            {
                var next = FortNextLevel(scope, pc);
                if (next == null)
                {
                    var ladder = new[] { "Tower", "Fort", "Castle", "Keep", "Citadel" };
                    var cur = TurnProcessor.FortLadderIndex(pc.Fortification);
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.must-build-exactly-one-level",
                        cur + 1 <= 4 ? ladder[cur + 1] : "none"));
                }
            }
        }
        if (code == 560 && !scope.Nation.PopulationCentres.Any(p => p.LocationHex == scope.EffectiveLocation && p.Size == "camp"))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-camp-of-yours-here"));
    }

    private static void ValidateRansomAndSabotage(int code, EstimateScope scope)
    {
        if (code == 660)
        {
            if (!scope.AtCapital)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "reason.must-be-at-your-own-capital"));
            var target = scope.FindCharacter(scope.Text("targetId"));
            if (scope.Text("targetId") != null && (target == null || !target.IsKidnapped))
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-not-found-or-not-kidnapped"));
        }
        if (code is 670 or 675 or 680)
        {
            // Igual que el resolve (ResolvePC): pcId, hex o ejército/personaje.
            var pc = scope.ResolveTargetPc();
            if (pc == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre"));
            else
            {
                if (pc.NationId == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-of-a-different-nation"));
                if (pc.IsHidden)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-visible-population-centre-here"));
                if (code == 670 && string.IsNullOrEmpty(pc.Fortification))
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-has-no-fortifications", pc.Name));
                if (code == 675 && !pc.HasHarbour && !pc.HasPort)
                    scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-has-no-harbour-or-port", pc.Name));
                if (code == 680)
                {
                    var store = (scope.Text("store") ?? "timber").ToLower();
                    if (store != "timber" && store != "food" && store != "mounts" && store != "leather" && store != "bronze" && store != "steel" && store != "mithril")
                        scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.store-must-be-timber-food-mounts-leather-bronze"));
                }
            }
        }
    }

    private static void ValidateTheft(int code, EstimateScope scope)
    {
        if (code == 685)
        {
            var artifactId = scope.Text("artifactId");
            var artifact = scope.FindArtifact(artifactId);
            if (artifact == null)
            {
                if (artifactId != null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.artifact-not-found"));
                return;
            }
            if (artifact.HeldByCharacterId == scope.Character.Id)
            {
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.you-already-hold-it"));
                return;
            }
            if (artifact.HeldByCharacterId != null)
            {
                var holder = scope.FindCharacter(artifact.HeldByCharacterId);
                if (holder == null)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.holder-not-found"));
                else
                {
                    if (holder.NationId == scope.Nation.Id)
                        scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-belong-to-another-nation"));
                    if (holder.LocationHex != scope.EffectiveLocation)
                        scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.artifact-must-be-at-the-same-hex"));
                }
                return;
            }
            if (artifact.LocationHex != scope.EffectiveLocation)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.artifact-must-be-at-the-same-hex"));
            else
            {
                var pc = scope.PopulationAt(artifact.LocationHex);
                if (pc != null && (pc.IsHidden || pc.NationId == scope.Nation.Id))
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.artifact-must-lie-in-a-visible-foreign-populatio"));
            }
        }
        if (code == 690)
        {
            var victim = scope.Game.Nations.FirstOrDefault(x => x.Id == scope.Text("nationId"));
            if (victim == null)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.victim-nation-not-found"));
            else
            {
                if (victim.Id == scope.Nation.Id)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.target-must-be-of-a-different-nation"));
                var pc = scope.Game.Nations.SelectMany(x => x.PopulationCentres)
                    .FirstOrDefault(x => x.LocationHex == scope.EffectiveLocation && x.NationId == victim.Id);
                if (pc == null || pc.IsHidden)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.need-a-visible-foreign-population-centre-at-your"));
            }
        }
    }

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

    // 440/444/448 exigen PC propia o amiga visible en el hex, no asediada.
    private static void ValidateWarProduction(int code, EstimateScope scope)
    {
        if (code is not (440 or 444 or 448)) return;
        var army = scope.SourceArmy();
        if (army == null)
        {
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-army"));
            return;
        }
        var pc = scope.ForgePopulationAt(army.LocationHex);
        if (pc == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, code == 440
                ? "err.must-be-at-own-pc-to-build-war-machines"
                : code == 444 ? "err.must-be-at-own-pc-to-forge-armour" : "err.must-be-at-own-pc-to-forge-weapons"));
        else if (pc.IsSieged)
            scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-is-under-siege", pc.Name));
    }

    // 444/448 no mezclan materiales en el train (el resolve falla).
    private static void ValidateForgeMix(int code, EstimateScope scope)
    {
        var army = scope.SourceArmy();
        if (army == null) return;
        if (code == 444 && army.SpareArmour > 0)
        {
            var material = (scope.Text("material") ?? "steel").ToLower();
            if (army.SpareArmourMaterial != material && army.SpareArmourMaterial != "none")
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.train-mix-armour", army.SpareArmour, army.SpareArmourMaterial));
        }
        if (code == 448 && army.SpareWeapons > 0)
        {
            var material = (scope.Text("material") ?? "bronze").ToLower();
            if (army.SpareWeaponsMaterial != material && army.SpareWeaponsMaterial != "none")
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.train-mix-weapons", army.SpareWeapons, army.SpareWeaponsMaterial));
        }
    }

    // 340/345: el resolve exige PC visible, no asediada, propia o amiga en el hex.
    private static void ValidateFoodTransfers(int code, EstimateScope scope)
    {
        if (code is not (340 or 345)) return;
        var army = scope.SourceArmy();
        if (army == null)
        {
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-army-specified"));
            return;
        }
        var pc = scope.Game.Nations.SelectMany(n => n.PopulationCentres)
            .FirstOrDefault(p => p.LocationHex == army.LocationHex);
        if (pc == null || pc.IsHidden || pc.IsSieged
            || !(pc.NationId == scope.Nation.Id || scope.IsSameOrFriendlyNation(scope.Nation.Id, pc.NationId ?? "")))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.need-friendly-pc-in-hex"));
    }

    // 460/465/470/480 sin validación: el submit decía OK y el resolve fallaba.
    private static void ValidateCivicWorks(int code, EstimateScope scope)
    {
        if (code is not (460 or 465 or 470 or 480)) return;
        var pc = scope.ResolveTargetPc();
        if (pc == null)
        {
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre"));
            return;
        }
        if (code == 460)
        {
            if (pc.NationId != scope.Nation.Id)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.can-only-remove-your-own-harbour"));
            else if (!pc.HasHarbour)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-has-no-harbour", pc.Name));
        }
        if (code == 465)
        {
            if (pc.NationId != scope.Nation.Id)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.can-only-remove-your-own-port"));
            else if (!pc.HasPort)
                scope.Errors.Add(OrderTexts.Format(scope.Lang, "err.pc-name-has-no-port", pc.Name));
        }
    }

    // 498 sin validación: espejo exacto del resolve (relación solo ida).
    private static void ValidateThreaten(int code, EstimateScope scope)
    {
        if (code != 498) return;
        var pc = scope.ResolveTargetPc();
        if (pc == null)
        {
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-population-centre"));
            return;
        }
        if (pc.NationId == scope.Nation.Id)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.cannot-threaten-your-own-centre"));
        else if (pc.IsHidden)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.no-visible-population-centre-here"));
        else
        {
            var relation = scope.Nation.Relations.FirstOrDefault(r => r.TargetNationId == pc.NationId);
            if (relation == null || relation.Level > -1)
                scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.can-only-threaten-disliked-nations"));
            else
            {
                var commands = scope.SourceArmy() != null
                    || scope.Game.Nations.SelectMany(n => n.Navies).Any(v => v.CommanderId == scope.Character.Id);
                if (!commands)
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.only-army-or-navy-commander-can-threaten"));
                else if (ThreatenedByEnemy(scope, pc.LocationHex))
                    scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.enemy-forces-present"));
            }
        }
    }

    // Solo cuenta la dirección del resolve: que ELLOS nos odien a nosotros.
    private static bool ThreatenedByEnemy(EstimateScope scope, string? hex)
    {
        if (hex == null) return false;
        return scope.Game.Nations
            .SelectMany(n => n.Armies.Select(a => new { a.LocationHex, NationId = n.Id })
                .Concat(n.Navies.Select(v => new { v.LocationHex, NationId = n.Id })))
            .Any(u => u.LocationHex == hex && u.NationId != scope.Nation.Id
                && scope.Game.Nations.FirstOrDefault(n => n.Id == u.NationId)?.Relations
                    .FirstOrDefault(r => r.TargetNationId == scope.Nation.Id)?.Level <= -1);
    }

    // 285/290 fallaban en el informe sin encuentro. Si el personaje mueve
    // primero (encuentro aún no creado), no se exige: llegará al resolver.
    private static void ValidateEncounters(int code, EstimateScope scope)
    {
        if (code is not (285 or 290)) return;
        if (scope.HasPendingMove(scope.Character.Id)) return;
        if (!scope.HasOpenEncounter(scope.Character.Id, scope.EffectiveLocation))
            scope.Errors.Add(OrderTexts.Get(scope.Lang, code == 285
                ? "err.no-encounter-to-react-here" : "err.no-encounter-to-investigate-here"));
    }

    // Destino a hex inexistente: el resolve falla o teletransporta al vacío.
    private static void ValidateMovement(int code, EstimateScope scope)
    {
        if (code is not (810 or 820 or 830 or 850 or 860 or 870 or 825 or 805)) return;
        var raw = scope.Text("destination");
        if (string.IsNullOrWhiteSpace(raw)) return;
        if (scope.TileAt(raw.Trim()) == null)
            scope.Errors.Add(OrderTexts.Get(scope.Lang, "err.invalid-start-or-destination-hex"));
    }

    private static bool IsSameOrAdjacentHex(string hexA, string hexB)
    {
        if (hexA == hexB) return true;
        var a = hexA.Split(',');
        var b = hexB.Split(',');
        if (a.Length != 2 || b.Length != 2) return false;
        if (!int.TryParse(a[0], out var aq) || !int.TryParse(a[1], out var ar)) return false;
        if (!int.TryParse(b[0], out var bq) || !int.TryParse(b[1], out var br)) return false;
        var dq = Math.Abs(aq - bq);
        var dr = Math.Abs(ar - br);
        var ds = Math.Abs((-aq - ar) - (-bq - br));
        return Math.Max(dq, Math.Max(dr, ds)) == 1;
    }
}
