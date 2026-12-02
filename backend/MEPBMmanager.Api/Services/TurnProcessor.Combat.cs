using System.Text.Json;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

/// <summary>Battles, sieges, assaults and battle aftermath.</summary>
public sealed partial class TurnProcessor
{

    private object ProcessAttack(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Navy != null) return ProcessNavyAttack(order, parameters, game);
        if (order.Army == null) return MakeResult(order, "No army for attack", false);

        // Buscar ejército enemigo en el mismo hex
        var enemyArmy = game.Nations
            .Where(n => n.Id != order.NationId)
            .SelectMany(n => n.Armies)
            .FirstOrDefault(a => a.LocationHex == order.Army.LocationHex);

        if (enemyArmy == null)
        {
            order.Status = "resolved";
            order.Result = "No enemy army found at location";
            return MakeResult(order, order.Result);
        }

        var tacticA = parameters.TryGetValue("tactic", out var tEl) ? tEl.GetString() : null;
        var terrain = GetTerrainAtHex(order.Army.LocationHex, game);
        var battleHex = order.Army.LocationHex;
        var (aOff, aDef) = GetSpellMods(order.Army.Id, false);
        var (dOff, dDef) = GetSpellMods(enemyArmy.Id, false);
        var tacticD = DefenderTactic(order, enemyArmy, game);
        var battleResult = _combat.ResolveArmyBattle(order.Army, enemyArmy, game, tacticA, tacticD, terrain, aOff, aDef, dOff, dDef, battleHex);

        if (battleResult.Winner == "attacker") AwardBattleXp(order.Army, game);
        else if (battleResult.Winner == "defender") AwardBattleXp(enemyArmy, game);
        var disbandedA = CleanupDisbanded(order.Army, game);
        var disbandedB = CleanupDisbanded(enemyArmy, game);

        order.Status = "resolved";
        order.Result = WithDisbanded(battleResult.Message + (tacticD != null ? $" [defender tactic {tacticD}]" : ""), disbandedA, disbandedB) + battleResult.Detail;
        EmitBattleEvent(order, enemyArmy.NationId, battleHex, battleResult.Message);
        return MakeResult(order, WithDisbanded($"Attack: {battleResult.Message} (Attacker lost {battleResult.AttackerCasualties}, Defender lost {battleResult.DefenderCasualties}){(tacticD != null ? $" [defender tactic {tacticD}]" : "")}", disbandedA, disbandedB));
    }


    // Táctica del defensor: la de su orden 240 de este turno para ese ejército
    // (la del comandante si hay varias). Sin 240, neutra como hasta ahora.
    // No aplica a armadas (sin 240) ni a guarniciones de PC (asalto).
    private static string? DefenderTactic(Order order, Army enemyArmy, Game game)
    {
        var defend = game.Turns.SelectMany(t => t.Orders)
            .Where(o => o.TurnId == order.TurnId && o.Code == 240
                && o.ArmyId == enemyArmy.Id && o.Status != "failed")
            .OrderByDescending(o => o.CharacterId == enemyArmy.CommanderId)
            .FirstOrDefault();
        if (defend == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(defend.Parameters ?? "{}");
            if (doc.RootElement.TryGetProperty("tactic", out var tacticEl))
                return tacticEl.GetString();
        }
        catch { }
        return null;
    }


    private object ProcessNavyAttack(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        var navy = order.Navy!;
        // Hex local: ReflectNavyLanding/CleanupDisbandedNavy pueden hacer Remove
        // de la armada y EF anula la navegación order.Navy después.
        var navyHex = navy.LocationHex;
        var tacticA = parameters.TryGetValue("tactic", out var tEl) ? tEl.GetString() : null;
        // Buscar armada enemiga en el mismo hex
        var enemyNavy = game.Nations
            .Where(n => n.Id != order.NationId)
            .SelectMany(n => n.Navies)
            .FirstOrDefault(v => v.LocationHex == navy.LocationHex);

        if (enemyNavy == null)
        {
            // Sin armada enemiga: la armada desembarca (ancla naves, tropas a tierra) para
            // atacar un ejército o centro de población enemigo en el hex (reglamento G-4).
            var enemyArmy = game.Nations
                .Where(n => n.Id != order.NationId)
                .SelectMany(n => n.Armies)
                .FirstOrDefault(a => a.LocationHex == navy.LocationHex);
            if (enemyArmy != null)
            {
                var landed = NavyToArmy(navy, game);
                var terrain = GetTerrainAtHex(navy.LocationHex, game);
                var (aOff, aDef) = GetSpellMods(navy.Id, true);
                var (dOff, dDef) = GetSpellMods(enemyArmy.Id, false);
                var tacticD = DefenderTactic(order, enemyArmy, game);
                var res = _combat.ResolveArmyBattle(landed, enemyArmy, game, tacticA, tacticD, terrain, aOff, aDef, dOff, dDef, landed.LocationHex);
                ReflectNavyLanding(navy, landed, game);
                var disbandedFoe = CleanupDisbanded(enemyArmy, game);
                order.Status = "resolved";
                order.Result = WithDisbanded($"Navy landed and attacked army: {res.Message}{(tacticD != null ? $" [defender tactic {tacticD}]" : "")}", disbandedFoe) + res.Detail;
                EmitBattleEvent(order, enemyArmy.NationId, navyHex, res.Message);
                return MakeResult(order, WithDisbanded($"Naval landing: {res.Message} (Attacker lost {res.AttackerCasualties}, Defender lost {res.DefenderCasualties})", disbandedFoe));
            }

            var enemyPC = game.Nations
                .Where(n => n.Id != order.NationId)
                .SelectMany(n => n.PopulationCentres)
                .FirstOrDefault(pc => pc.LocationHex == navy.LocationHex);
            if (enemyPC != null)
            {
                var landed = NavyToArmy(navy, game);
                var terrain = GetTerrainAtHex(navy.LocationHex, game);
                var (aOff, aDef) = GetSpellMods(navy.Id, true);
                var defNatPc = enemyPC.NationId;
                var res = _combat.ResolvePopulationCentreAssault(landed, enemyPC, game, "capture", tacticA, terrain, aOff, aDef);
                ReflectNavyLanding(navy, landed, game);
                order.Status = "resolved";
                order.Result = $"Navy landed and assaulted {enemyPC.Name}: {res.Message}" + res.Detail;
                EmitBattleEvent(order, defNatPc, navyHex, res.Message);
                return MakeResult(order, $"Naval landing assault: {res.Message} (lost {res.AttackerCasualties} troops)");
            }

            order.Status = "resolved";
            order.Result = "No enemy navy, army or population centre at location";
            return MakeResult(order, order.Result);
        }

        var (naOff, naDef) = GetSpellMods(navy.Id, true);
        var (ndOff, ndDef) = GetSpellMods(enemyNavy.Id, true);
        var battleResult = _combat.ResolveNavyBattle(navy, enemyNavy, game, tacticA, null, naOff, naDef, ndOff, ndDef, navy.LocationHex);

        CleanupDisbandedNavy(navy, game);
        CleanupDisbandedNavy(enemyNavy, game);

        order.Status = "resolved";
        order.Result = battleResult.Message + battleResult.Detail;
        EmitBattleEvent(order, enemyNavy.NationId, navyHex, battleResult.Message);
        return MakeResult(order, $"Naval attack: {battleResult.Message} (Attacker lost {battleResult.AttackerCasualties}, Defender lost {battleResult.DefenderCasualties})");
    }


    private void CleanupDisbandedNavy(Navy navy, Game game)
    {
        if (navy.Warships + navy.Transports > 0) return;
        var nation = game.Nations.FirstOrDefault(n => n.Id == navy.NationId);
        nation?.Navies.Remove(navy);
        _db.Navies.Remove(navy);
    }


    // Convierte una armada en un ejército episodivo al desembarcar: cada transporte
    // lleva hasta 250 infantería (reglamento G-4). Las naves de guerra se anclan.
    private Army NavyToArmy(Navy navy, Game game)
    {
        int infantry = navy.Transports * 250;
        return new Army
        {
            Id = Guid.NewGuid().ToString(),
            NationId = navy.NationId,
            Name = (navy.Nation?.Name ?? "Navy") + " landing force",
            LocationHex = navy.LocationHex,
            CommanderId = navy.CommanderId,
            LightInfantry = infantry,
            Morale = Math.Min(100, navy.Strength),
            Training = 10,
            LIWeaponRank = 10,
            LIArmourRank = 0
        };
    }


    // Refleja las bajas del desembarco en la armada (se pierden transportes proporcionales).
    private void ReflectNavyLanding(Navy navy, Army landed, Game game)
    {
        int initialInf = navy.Transports * 250;
        int remaining = TotalTroops(landed);
        if (initialInf <= 0 || remaining <= 0)
        {
            navy.Warships = 0;
            navy.Transports = 0;
            var nation = game.Nations.FirstOrDefault(n => n.Id == navy.NationId);
            nation?.Navies.Remove(navy);
            _db.Navies.Remove(navy);
            return;
        }
        navy.Transports = (int)Math.Round((double)remaining / 250.0);
    }


    private object ProcessAttackNation(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Navy != null) return ProcessNavyAttack(order, parameters, game);
        if (order.Army == null) return MakeResult(order, "No army for attack", false);

        // Buscar ejército enemigo en el mismo hex
        var enemyArmy = game.Nations
            .Where(n => n.Id != order.NationId)
            .SelectMany(n => n.Armies)
            .FirstOrDefault(a => a.LocationHex == order.Army.LocationHex);

        if (enemyArmy == null)
        {
            // Ataque a nación sin ejército: captura automática
            order.Status = "resolved";
            order.Result = "Nation attacked: no resistance";
            return MakeResult(order, order.Result);
        }

        var tacticA = parameters.TryGetValue("tactic", out var tEl) ? tEl.GetString() : null;
        var terrain = GetTerrainAtHex(order.Army.LocationHex, game);
        var battleHex = order.Army.LocationHex;
        var (aOff, aDef) = GetSpellMods(order.Army.Id, false);
        var (dOff, dDef) = GetSpellMods(enemyArmy.Id, false);
        var tacticD = DefenderTactic(order, enemyArmy, game);
        var battleResult = _combat.ResolveArmyBattle(order.Army, enemyArmy, game, tacticA, tacticD, terrain, aOff, aDef, dOff, dDef, battleHex);

        if (battleResult.Winner == "attacker") AwardBattleXp(order.Army, game);
        else if (battleResult.Winner == "defender") AwardBattleXp(enemyArmy, game);
        var disbandedC = CleanupDisbanded(order.Army, game);
        var disbandedD = CleanupDisbanded(enemyArmy, game);

        order.Status = "resolved";
        order.Result = WithDisbanded($"Nation attack: {battleResult.Message}{(tacticD != null ? $" [defender tactic {tacticD}]" : "")}", disbandedC, disbandedD) + battleResult.Detail;
        EmitBattleEvent(order, enemyArmy.NationId, battleHex, battleResult.Message);
        return MakeResult(order, order.Result);
    }


    private static int TotalTroops(Army a)
        => a.HeavyCavalry + a.LightCavalry + a.HeavyInfantry + a.LightInfantry + a.Archers + a.MenAtArms;


    // XP de batalla: +2 training al ejército vencedor y +1 mando a su comandante.
    private void AwardBattleXp(Army army, Game game)
    {
        army.Training = Math.Min(100, army.Training + 2);
        if (string.IsNullOrEmpty(army.CommanderId)) return;
        var boss = game.Nations.SelectMany(n => n.Characters).FirstOrDefault(c => c.Id == army.CommanderId);
        if (boss != null && !boss.IsDead)
            boss.CommandSkill = Math.Min(100, boss.CommandSkill + 1);
    }


    // Reglamento: ejército con menos de 100 tropas tras el combate se disuelve.
    // Devuelve el nombre si disuelve para anunciarlo en el informe.
    private string? CleanupDisbanded(Army army, Game game)
    {
        if (TotalTroops(army) >= 100) return null;
        var name = army.Name;
        foreach (var c in army.Characters.ToList()) c.ArmyId = null;
        var nation = game.Nations.FirstOrDefault(n => n.Id == army.NationId);
        nation?.Armies.Remove(army);
        _db.Armies.Remove(army);
        return name;
    }

    private static string WithDisbanded(string message, params string?[] names)
    {
        var list = names.Where(n => n != null).ToList();
        return list.Count == 0 ? message : $"{message} ({string.Join(", ", list)} disbanded: under 100 troops)";
    }


    private object ProcessDefend(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (order.Army == null) return MakeResult(order, "No army to defend", false);

        order.Army.Morale = Math.Min(100, order.Army.Morale + 5);
        order.Army.Training = Math.Min(20, order.Army.Training + 1);
        order.Status = "resolved";
        order.Result = "Army defending position (+5 morale, +1 training)";
        return MakeResult(order, order.Result);
    }


    private object ProcessCapturePC(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Army == null) return MakeResult(order, "No army for capture", false);

        var targetPC = game.Nations
            .Where(n => n.Id != order.NationId)
            .SelectMany(n => n.PopulationCentres)
            .FirstOrDefault(pc => pc.LocationHex == order.Army.LocationHex);

        if (targetPC == null)
        {
            order.Status = "resolved";
            order.Result = "No population centre at location";
            return MakeResult(order, order.Result);
        }

        var tactic = parameters.TryGetValue("tactic", out var tEl) ? tEl.GetString() : null;
        var terrain = GetTerrainAtHex(order.Army.LocationHex, game);
        var capHex = order.Army.LocationHex;
        var (aOff, aDef) = GetSpellMods(order.Army.Id, false);
        var defNatCap = targetPC.NationId;
        var result = _combat.ResolvePopulationCentreAssault(order.Army, targetPC, game, "capture", tactic, terrain, aOff, aDef);

        if (result.Winner == "attacker") AwardBattleXp(order.Army, game);
        var disbandedE = CleanupDisbanded(order.Army, game);
        order.Status = "resolved";
        order.Result = WithDisbanded(result.Message, disbandedE) + result.Detail;
        EmitBattleEvent(order, defNatCap, capHex, result.Message);
        return MakeResult(order, WithDisbanded($"Capture: {result.Message} (lost {result.AttackerCasualties} troops)", disbandedE));
    }


    private object ProcessSiegePC(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Army == null) return MakeResult(order, "No army for siege", false);

        var targetPC = game.Nations
            .Where(n => n.Id != order.NationId)
            .SelectMany(n => n.PopulationCentres)
            .FirstOrDefault(pc => pc.LocationHex == order.Army.LocationHex);

        if (targetPC == null)
        {
            order.Status = "resolved";
            order.Result = "No population centre to besiege";
            return MakeResult(order, order.Result);
        }

        targetPC.IsSieged = true;
        targetPC.Loyalty = Math.Max(0, targetPC.Loyalty - 20);
        order.Army.Morale = Math.Min(100, order.Army.Morale + 5);
        order.Status = "resolved";
        var armyPower = _combat.CalculateArmyPower(order.Army);
        var siegeHex = order.Army.LocationHex;
        order.Result = $"Siege established on {targetPC.Name} (loyalty now {targetPC.Loyalty}, army power {armyPower} vs {targetPC.Size} {targetPC.Fortification ?? "unfortified"})";
        EmitBattleEvent(order, targetPC.NationId, siegeHex, order.Result);
        return MakeResult(order, order.Result);
    }


    private object ProcessDestroyPC(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Army == null) return MakeResult(order, "No army for destroy", false);

        var targetPC = game.Nations
            .Where(n => n.Id != order.NationId)
            .SelectMany(n => n.PopulationCentres)
            .FirstOrDefault(pc => pc.LocationHex == order.Army.LocationHex);

        if (targetPC == null)
        {
            order.Status = "resolved";
            order.Result = "No population centre at location";
            return MakeResult(order, order.Result);
        }

        var tactic = parameters.TryGetValue("tactic", out var tEl) ? tEl.GetString() : null;
        var terrain = GetTerrainAtHex(order.Army.LocationHex, game);
        var desHex = order.Army.LocationHex;
        var (aOff, aDef) = GetSpellMods(order.Army.Id, false);
        var defNatDes = targetPC.NationId;
        var result = _combat.ResolvePopulationCentreAssault(order.Army, targetPC, game, "destroy", tactic, terrain, aOff, aDef);

        if (result.Winner == "attacker") AwardBattleXp(order.Army, game);
        var disbandedF = CleanupDisbanded(order.Army, game);
        order.Status = "resolved";
        order.Result = WithDisbanded(result.Message, disbandedF) + result.Detail;
        EmitBattleEvent(order, defNatDes, desHex, result.Message);
        return MakeResult(order, WithDisbanded($"Destroy: {result.Message} (lost {result.AttackerCasualties} troops)", disbandedF));
    }


    // ══════════════════════════════════════════════════════════════
    //  UTILIDADES
    // ══════════════════════════════════════════════════════════════
    // Evento de batalla/duelo para que el informe del DEFENSOR también
    // muestre el combate (el informe solo lista las órdenes propias).
    private void EmitBattleEvent(Order order, string? defenderNationId, string hex, string summary)
    {
        if (string.IsNullOrEmpty(defenderNationId) || defenderNationId == order.NationId) return;
        var safe = (summary ?? "").Replace("\\", "\\\\").Replace("\"", "'");
        if (safe.Length > 500) safe = safe[..500];
        _db.GameEvents.Add(new GameEvent
        {
            Id = Guid.NewGuid().ToString(),
            GameId = order.GameId,
            TurnId = order.TurnId,
            Type = order.Code == 210 ? "duel" : "battle",
            Data = $"{{\"orderId\":\"{order.Id}\",\"code\":{order.Code},\"attackerNationId\":\"{order.NationId}\",\"defenderNationId\":\"{defenderNationId}\",\"hex\":\"{hex}\",\"summary\":\"{safe}\"}}"
        });
    }

    private static void ReduceTroops(Army army, int casualties)
    {
        var total = army.HeavyCavalry + army.LightCavalry
                  + army.HeavyInfantry + army.LightInfantry
                  + army.Archers + army.MenAtArms;

        if (total == 0) return;
        var ratio = (double)(total - casualties) / total;
        army.HeavyCavalry = Math.Max(0, army.HeavyCavalry - (int)(army.HeavyCavalry * ratio));
        army.LightCavalry = Math.Max(0, army.LightCavalry - (int)(army.LightCavalry * ratio));
        army.HeavyInfantry = Math.Max(0, army.HeavyInfantry - (int)(army.HeavyInfantry * ratio));
        army.LightInfantry = Math.Max(0, army.LightInfantry - (int)(army.LightInfantry * ratio));
        army.Archers = Math.Max(0, army.Archers - (int)(army.Archers * ratio));
        army.MenAtArms = Math.Max(0, army.MenAtArms - (int)(army.MenAtArms * ratio));
    }
}
