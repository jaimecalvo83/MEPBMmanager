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


}
