using System.Text.Json;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

/// <summary>Moving characters, armies, companies and navies.</summary>
public sealed partial class TurnProcessor
{

    private object ProcessMoveCharacter(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Character == null) return MakeResult(order, "No character to move", false);
        if (!parameters.TryGetValue("destination", out var destEl))
            return MakeResult(order, "No destination specified", false);

        var dest = destEl.GetString()!;
        var evasive = parameters.TryGetValue("evasive", out var evEl) && evEl.GetBoolean();
        var hexes = _db.HexTiles.Where(h => h.GameId == game.Id).ToList();
        var res = _movement.MoveCharacter(order.Character, dest, game, hexes, evasive);
        PersistEncounters(res.Encounters);
        order.Status = "resolved";
        order.Result = res.Message;
        return MakeResult(order, $"Character: {res.Message}");
    }


    private object ProcessMoveArmy(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Army == null) return MakeResult(order, "No army to move", false);
        if (!parameters.TryGetValue("destination", out var destEl))
            return MakeResult(order, "No destination specified", false);

        var dest = destEl.GetString()!;
        var evasive = parameters.TryGetValue("evasive", out var evEl) && evEl.GetBoolean();
        var hexes = _db.HexTiles.Where(h => h.GameId == game.Id).ToList();
        var res = _movement.MoveArmy(order.Army, order.Character, dest, game, hexes, evasive, forceMarch: false);
        PersistEncounters(res.Encounters);
        order.Status = "resolved";
        order.Result = res.Message;
        return MakeResult(order, $"Army: {res.Message}");
    }


    // â”€â”€ MOVIMIENTO COMPLETO â”€â”€

    private object ProcessMoveCompany(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Character == null || order.Character.Company == null)
            return MakeResult(order, "No company to move", false);
        if (!parameters.TryGetValue("destination", out var destEl))
            return MakeResult(order, "No destination specified", false);

        var dest = destEl.GetString()!;
        var hexes = _db.HexTiles.Where(h => h.GameId == game.Id).ToList();
        var res = _movement.MoveCompany(order.Character.Company, dest, game, hexes);
        PersistEncounters(res.Encounters);
        order.Status = "resolved";
        order.Result = res.Message;
        return MakeResult(order, $"Company: {res.Message}");
    }


    private object ProcessMoveNavy(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Navy == null) return MakeResult(order, "No navy to move", false);
        if (!parameters.TryGetValue("destination", out var destEl))
            return MakeResult(order, "No destination specified", false);

        var dest = destEl.GetString()!;
        var hexes = _db.HexTiles.Where(h => h.GameId == game.Id).ToList();
        var res = _movement.MoveNavy(order.Navy, dest, game, hexes);
        PersistEncounters(res.Encounters);
        order.Status = "resolved";
        order.Result = res.Message;
        return MakeResult(order, $"Navy: {res.Message}");
    }


    private object ProcessStandAndDefend(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (order.Army == null) return MakeResult(order, "No army to stand", false);

        order.Army.Morale = Math.Min(100, order.Army.Morale + 10);
        order.Status = "resolved";
        order.Result = "Army standing and defending";
        return MakeResult(order, order.Result);
    }


    private object ProcessForceMarch(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Army == null) return MakeResult(order, "No army to force march", false);
        if (!parameters.TryGetValue("destination", out var destEl))
            return MakeResult(order, "No destination specified", false);

        var dest = destEl.GetString()!;
        var hexes = _db.HexTiles.Where(h => h.GameId == game.Id).ToList();
        // Marcha forzada: ignora la parada forzosa ante enemigos.
        // Moral según habilidad nacional (ForceMarchLossDice; base 860: 1-5).
        var res = _movement.MoveArmy(order.Army, order.Character, dest, game, hexes, evasive: false, forceMarch: true);
        var (lo, hi) = NationAbilities.ForceMarchLossDice(order.Nation?.Name, order.Army.Food > 0);
        int loss = hi == 0 ? 0 : _rng.Next(lo, hi + 1);
        if (order.Army != null && loss > 0) order.Army.Morale = Math.Max(0, order.Army.Morale - loss);
        PersistEncounters(res.Encounters);
        order.Status = "resolved";
        order.Result = res.Message + $" (force march, morale -{loss})";
        return MakeResult(order, $"Army: {res.Message} (force march, morale -{loss})");
    }


    // 870: el personaje viaja con ruta real (MP, encuentros, paradas) y al
    // llegar se une al ejército propio que haya en su hex final.
    private object ProcessMoveCharacterJoinArmy(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Character == null) return MakeResult(order, "No character to move", false);
        if (order.Character.ArmyId != null || order.Character.CompanyId != null
            || game.Nations.SelectMany(n => n.Navies).Any(v => v.CommanderId == order.Character!.Id))
            return MakeResult(order, "Character is already in an army", false);
        if (!parameters.TryGetValue("destination", out var destEl))
            return MakeResult(order, "No destination specified", false);

        var dest = destEl.GetString()!;
        var evasive = parameters.TryGetValue("evasive", out var evEl) && evEl.GetBoolean();
        var hexes = _db.HexTiles.Where(h => h.GameId == game.Id).ToList();
        var res = _movement.MoveCharacter(order.Character, dest, game, hexes, evasive);
        PersistEncounters(res.Encounters);

        var army = game.Nations.SelectMany(n => n.Armies)
            .FirstOrDefault(a => a.NationId == order.NationId && a.LocationHex == order.Character.LocationHex);
        order.Status = "resolved";
        if (army == null)
        {
            order.Result = $"{res.Message}; no army to join at {order.Character.LocationHex}";
            return MakeResult(order, $"Character: {order.Result}");
        }
        order.Character.ArmyId = army.Id;
        order.ArmyId = army.Id;
        order.Result = $"{res.Message}; joined {army.Name}";
        return MakeResult(order, $"Character: {order.Result}");
    }
}
