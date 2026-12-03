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
