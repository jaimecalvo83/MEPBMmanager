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

}
