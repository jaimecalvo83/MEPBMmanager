using System.Text.Json;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Orders;

/// <summary>
/// Validación autoritativa para el submit directo por API y el botón
/// Validar: replica el pipeline del estimate para que un bot no pueda
/// colar basura que solo falle en el informe del turno.
/// </summary>
public sealed partial class OrderEstimateService
{
    public sealed record SubmitCheck(bool Ok, List<string> Errors, List<string> Warnings,
        List<OrderFieldSpecDto> Requires, string? EffectiveLocation);

    // Normaliza parámetros antes de validar/guardar: los selects del front
    // mandan strings ("506") y el resolve hace GetInt32 (revienta el turno
    // entero al no haber catch por orden). armyId efectivo = request ??
    // ejército del personaje, igual que el resolve (775/780 usan el de
    // params solo si el personaje va sin ejército).
    public static JsonElement? NormalizeParams(JsonElement? parameters, string? requestArmyId, string? characterArmyId)
    {
        if (!parameters.HasValue || parameters.Value.ValueKind != JsonValueKind.Object)
            return parameters;
        var dict = new Dictionary<string, JsonElement>();
        foreach (var p in parameters.Value.EnumerateObject()) dict[p.Name] = p.Value.Clone();
        var changed = false;
        if (requestArmyId != null)
        {
            dict["armyId"] = JsonSerializer.SerializeToElement(requestArmyId);
            changed = true;
        }
        else if (characterArmyId != null && dict.Remove("armyId"))
            changed = true;
        foreach (var key in new[] { "spellId", "level" })
        {
            if (dict.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.String
                && int.TryParse((el.GetString() ?? "").Trim(), out var number))
            {
                dict[key] = JsonSerializer.SerializeToElement(number);
                changed = true;
            }
        }
        return changed ? JsonSerializer.SerializeToElement(dict) : parameters;
    }

    public async Task<SubmitCheck> ValidateSubmitAsync(string gameId, string characterId,
        int code, JsonElement? parameters, string lang, string nationId,
        string? excludeOrderId = null, string? requestArmyId = null)
    {
        var ch = await _db.Characters
            .Include(c => c.Spells).Include(c => c.Artifacts)
            .FirstOrDefaultAsync(c => c.Id == characterId && c.NationId == nationId);
        if (ch == null) throw new OrderRequestException(404, OrderTexts.Get(lang, "err.character-not-found"));
        parameters = NormalizeParams(parameters, requestArmyId, ch.ArmyId);

        var game = await _db.Games
            .AsSplitQuery()
            .Include(g => g.Nations).ThenInclude(n => n.Characters)
            .Include(g => g.Nations).ThenInclude(n => n.Armies)
            .Include(g => g.Nations).ThenInclude(n => n.Navies)
            .Include(g => g.Nations).ThenInclude(n => n.PopulationCentres)
            .Include(g => g.Nations).ThenInclude(n => n.Relations)
            .Include(g => g.Players)
            .FirstOrDefaultAsync(g => g.Id == gameId);
        if (game == null) throw new OrderRequestException(404, OrderTexts.Get(lang, "err.game-not-found"));
        var nation = game.Nations.FirstOrDefault(n => n.Id == nationId);
        if (nation == null) throw new OrderRequestException(404, OrderTexts.Get(lang, "err.nation-not-found"));

        var def = OrderDefinitions.Orders.FirstOrDefault(o => o.Code == code);
        if (def == null) throw new OrderRequestException(400, OrderTexts.Get(lang, "err.invalid-order-code"));

        var parsed = ParseEstimateParams(parameters);

        // Segunda orden del mismo personaje: se resuelve desde donde deja
        // la primera si era movimiento (mismo criterio que el estimate).
        var effLoc = ch.LocationHex;
        var turn = await _db.Turns
            .Where(t => t.GameId == gameId && t.Status == "orders_open")
            .OrderByDescending(t => t.Number)
            .FirstOrDefaultAsync();
        if (turn != null)
        {
            var firstMove = await _db.Orders
                .Where(o => o.GameId == gameId && o.TurnId == turn.Id
                    && o.CharacterId == characterId && o.Status == "pending"
                    && (excludeOrderId == null || o.Id != excludeOrderId))
                .OrderBy(o => o.SubmittedAt)
                .FirstOrDefaultAsync();
            if (firstMove != null && MoveCodes.Contains(firstMove.Code))
            {
                var stored = ParseStoredParams(firstMove.Parameters);
                if (stored.TryGetValue("destination", out var destEl)
                    && destEl.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(destEl.GetString()))
                    effLoc = destEl.GetString();
            }
        }

        var commandsNavy = nation.Navies.Any(v => v.CommanderId == ch.Id);
        var (eligible, reason) = CheckEligible(ch, def, nation, commandsNavy, lang);
        if (!eligible)
            return new SubmitCheck(false, new List<string> { reason }, new List<string>(),
                new List<OrderFieldSpecDto>(), effLoc);

        var ctx = new EstimateCtx(game, nation, ch, effLoc, parsed, lang);
        var scope = new EstimateScope(_db, ctx);
        var requires = RequiresFor(code, ctx);
        ValidateEstimateParams(code, scope, requires);
        scope.Pending = await PendingNationOrders(gameId, nation.Id);
        if (excludeOrderId != null)
            scope.Pending.RemoveAll(o => o.Id == excludeOrderId);
        scope.Used = SummarizePendingUsage(scope.Pending, nation, game);
        var estimate = EstimateCosts(code, scope);
        if (estimate.MaxAmount == 0)
            scope.Errors.Add(OrderTexts.Get(lang, "err.insufficient-resources-or-capacity-to-execute-ma"));
        CrossOrderConflicts(code, scope);

        return new SubmitCheck(scope.Errors.Count == 0,
            scope.Errors.ToList(), scope.Warnings.ToList(), requires, effLoc);
    }
}
