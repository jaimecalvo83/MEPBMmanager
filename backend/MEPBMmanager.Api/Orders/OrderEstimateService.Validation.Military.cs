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


}
