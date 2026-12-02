using System.Text.Json;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

/// <summary>Finding, moving and wielding artifacts.</summary>
public sealed partial class TurnProcessor
{

    // Tipos de artefacto que cuentan como arma de combate (205). Los tipos
    // protectores (Armor/Shield/Helm/...) y trinkets no valen para combatir.
    public static readonly HashSet<string> CombatArtifactTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Sword", "Weapon", "Bow", "Mace", "Scimitar", "Hammer", "Lance",
        "Club", "Flail", "Axe", "Bola", "Spear"
    };

    public static readonly HashSet<string> MovementArtifactTypes = new(StringComparer.OrdinalIgnoreCase) { "Boots" };

    public static readonly HashSet<string> ScryingArtifactTypes = new(StringComparer.OrdinalIgnoreCase) { "Mirror", "Orb", "Sphere" };

    public static readonly HashSet<string> HidingArtifactTypes = new(StringComparer.OrdinalIgnoreCase) { "Cloak", "Robes" };


    // â”€â”€ ARTIFACTS â”€â”€

    private object ProcessUseCombatArtifact(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("artifactId", out var artEl))
            return MakeResult(order, "Missing artifactId: choose a held combat artifact", false);
        var artifact = _db.Artifacts.Find(artEl.GetString());
        if (artifact == null || artifact.HeldByCharacterId != order.Character?.Id)
            return MakeResult(order, "Artifact not held by character", false);
        if (!CombatArtifactTypes.Contains(artifact.Type ?? ""))
            return MakeResult(order, $"{artifact.Name} is not a combat artifact", false);
        if (!ArtifactUsableBy(artifact, order.Nation))
            return MakeResult(order, $"{artifact.Name} alignment does not match your allegiance", false);

        order.Character!.CommandSkill += artifact.Bonus;
        order.Status = "resolved";
        order.Result = $"Used {artifact.Name}: +{artifact.Bonus} command";
        return MakeResult(order, order.Result);
    }


    private object ProcessTransferArtifact(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("targetId", out var tgtEl))
            return MakeResult(order, "Missing targetId", false);
        var ids = IdList(parameters, "artifactId");
        if (ids.Count == 0)
            return MakeResult(order, "Missing artifactId(s)", false);

        var targetId = tgtEl.GetString();
        var target = _db.Characters.Find(targetId);
        if (target == null || target.IsKidnapped)
            return MakeResult(order, "Target not found or is a hostage", false);
        if (target.LocationHex != order.Character?.LocationHex)
            return MakeResult(order, "Both characters must be at the same location", false);

        var moved = new List<string>();
        foreach (var artifactId in ids)
        {
            var artifact = _db.Artifacts.Find(artifactId);
            if (artifact == null) continue;
            artifact.HeldByCharacterId = targetId;
            moved.Add(artifact.Name);
        }
        if (moved.Count == 0) return MakeResult(order, "No artifacts transferred", false);
        order.Status = "resolved";
        order.Result = $"Transferred {string.Join(", ", moved)} to {target.Name}";
        return MakeResult(order, order.Result);
    }


    private object ProcessDropArtifact(Order order, Dictionary<string, JsonElement> parameters)
    {
        var ids = IdList(parameters, "artifactId");
        if (ids.Count == 0 || ids.Count > 6)
            return MakeResult(order, "Give 1-6 artifactId(s)", false);

        var dropped = new List<string>();
        foreach (var artifactId in ids)
        {
            var artifact = _db.Artifacts.Find(artifactId);
            if (artifact == null) continue;
            artifact.HeldByCharacterId = null;
            artifact.LocationHex = order.Character?.LocationHex;
            dropped.Add(artifact.Name);
        }
        if (dropped.Count == 0) return MakeResult(order, "No artifacts dropped", false);
        order.Status = "resolved";
        order.Result = $"Dropped {string.Join(", ", dropped)}";
        return MakeResult(order, order.Result);
    }


    private object ProcessPickUpArtifact(Order order, Dictionary<string, JsonElement> parameters)
    {
        var ids = IdList(parameters, "artifactId");
        if (ids.Count == 0 || ids.Count > 6)
            return MakeResult(order, "Give 1-6 artifactId(s)", false);

        var picked = new List<string>();
        foreach (var artifactId in ids)
        {
            var artifact = _db.Artifacts.Find(artifactId);
            if (artifact == null) continue;
            if (order.Character != null)
                artifact.HeldByCharacterId = order.Character.Id;
            picked.Add(artifact.Name);
        }
        if (picked.Count == 0) return MakeResult(order, "No artifacts picked up", false);
        order.Status = "resolved";
        order.Result = $"Picked up {string.Join(", ", picked)}";
        return MakeResult(order, order.Result);
    }


    private object ProcessUseMovementArtifact(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("artifactId", out var artEl))
            return MakeResult(order, "Missing artifactId: choose a held movement artifact", false);
        var artifact = _db.Artifacts.Find(artEl.GetString());
        if (artifact == null || artifact.HeldByCharacterId != order.Character?.Id)
            return MakeResult(order, "Artifact not held by character", false);
        if (!MovementArtifactTypes.Contains(artifact.Type ?? ""))
            return MakeResult(order, $"{artifact.Name} is not a movement artifact", false);
        if (!ArtifactUsableBy(artifact, order.Nation))
            return MakeResult(order, $"{artifact.Name} alignment does not match your allegiance", false);

        if (parameters.TryGetValue("destination", out var destEl))
        {
            var dest = destEl.GetString();
            if (order.Army != null) order.Army.LocationHex = dest!;
            if (order.Character != null) order.Character.LocationHex = dest!;
        }

        order.Status = "resolved";
        order.Result = $"Used {artifact.Name} for movement";
        return MakeResult(order, order.Result);
    }


    // 900 (canon): localizar un artefacto perdido/oculto EN el hex (nunca se
    // fabrica). Éxito según rango de MAGO, poder del artefacto y terreno; con
    // artifactId sospechoso y presente, +4. Lo suelto se recoge; en manos
    // enemigas solo se revela (quitarlo es trabajo de 685).
    private object ProcessFindArtifact(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Character == null) return MakeResult(order, "No character", false);
        var hex = order.Character.LocationHex ?? "";
        var wantedId = parameters.TryGetValue("artifactId", out var idEl) ? idEl.GetString() : null;

        var loose = _db.Artifacts
            .Where(a => a.HeldByCharacterId == null && a.LocationHex == hex).ToList();
        var heldFoe = game.Nations.SelectMany(n => n.Characters)
            .Where(c => c.LocationHex == hex && !c.IsDead && c.NationId != order.NationId)
            .SelectMany(c => _db.Artifacts.Where(a => a.HeldByCharacterId == c.Id)
                .Select(a => new { Artifact = a, Holder = c })).ToList();

        Artifact? target = null;
        Character? holder = null;
        var focused = false;
        if (wantedId != null)
        {
            target = loose.FirstOrDefault(a => a.Id == wantedId);
            var heldMatch = target == null
                ? heldFoe.FirstOrDefault(h => h.Artifact.Id == wantedId) : null;
            if (heldMatch != null)
            {
                target = heldMatch.Artifact;
                holder = heldMatch.Holder;
            }
            focused = target != null;
        }
        target ??= loose.FirstOrDefault();
        if (target == null && holder == null)
        {
            var foeFirst = heldFoe.FirstOrDefault();
            if (foeFirst != null)
            {
                target = foeFirst.Artifact;
                holder = foeFirst.Holder;
            }
        }
        if (target == null)
        {
            order.Status = "resolved";
            order.Result = $"No artifact found at {hex}";
            return MakeResult(order, order.Result);
        }

        var terrain = GetTerrainAtHex(hex, game);
        var threshold = terrain is "forest" or "mountains" or "swamp" ? 16 : 14;
        var roll = order.Character.MageSkill + _rng.Next(1, 7) + (focused ? 4 : 0);
        if (roll < threshold)
        {
            order.Status = "resolved";
            order.Result = $"No artifact found at {hex} (roll {roll})";
            return MakeResult(order, order.Result);
        }

        if (holder != null)
        {
            order.Status = "resolved";
            order.Result = $"Sensed {target.Name} held by {holder.Name} ({holder.Nation?.Name ?? "?"}) at {hex} (roll {roll})";
            return MakeResult(order, order.Result);
        }
        target.HeldByCharacterId = order.Character.Id;
        order.Status = "resolved";
        order.Result = $"Found {target.Name} at {hex} (roll {roll})";
        return MakeResult(order, order.Result);
    }


    private object ProcessUseScryingArtifact(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (!parameters.TryGetValue("artifactId", out var artEl))
            return MakeResult(order, "Missing artifactId: choose a held scrying artifact", false);
        var artifact = _db.Artifacts.Find(artEl.GetString());
        if (artifact == null || artifact.HeldByCharacterId != order.Character?.Id)
            return MakeResult(order, "Artifact not held by character", false);
        if (!ScryingArtifactTypes.Contains(artifact.Type ?? ""))
            return MakeResult(order, $"{artifact.Name} is not a scrying artifact", false);
        if (!ArtifactUsableBy(artifact, order.Nation))
            return MakeResult(order, $"{artifact.Name} alignment does not match your allegiance", false);

        // Como el scry 414: revela terreno, barcos y fuerzas ajenas del hex.
        var scryHex = parameters.TryGetValue("hex", out var sHex) ? sHex.GetString() : order.Character?.LocationHex;
        var terrain = GetTerrainAtHex(scryHex ?? "", game);
        var ships = game.Nations.SelectMany(n => n.Navies)
            .Where(v => v.LocationHex == scryHex)
            .Select(v => $"{v.Nation?.Name ?? "?"} navy: {v.Warships} warships, {v.Transports} transports").ToList();
        var intel = ScoutIntelAt(game, order.NationId, scryHex ?? "");
        var seen = ships.Concat(intel).ToList();
        order.Status = "resolved";
        order.Result = seen.Count > 0
            ? $"Used {artifact.Name}: scrying {scryHex} ({terrain}) — {string.Join("; ", seen)}"
            : $"Used {artifact.Name}: scrying {scryHex} ({terrain}) — nothing";
        return MakeResult(order, order.Result);
    }


    private object ProcessUseHidingArtifact(Order order, Dictionary<string, JsonElement> parameters)
    {
        if (!parameters.TryGetValue("artifactId", out var artEl))
            return MakeResult(order, "Missing artifactId: choose a held hiding artifact", false);
        var artifact = _db.Artifacts.Find(artEl.GetString());
        if (artifact == null || artifact.HeldByCharacterId != order.Character?.Id)
            return MakeResult(order, "Artifact not held by character", false);
        if (!HidingArtifactTypes.Contains(artifact.Type ?? ""))
            return MakeResult(order, $"{artifact.Name} is not a hiding artifact", false);
        if (!ArtifactUsableBy(artifact, order.Nation))
            return MakeResult(order, $"{artifact.Name} alignment does not match your allegiance", false);

        if (order.Character != null)
            order.Character.Stealth += 10;

        order.Status = "resolved";
        order.Result = $"Used {artifact.Name}: +10 stealth";
        return MakeResult(order, order.Result);
    }


    // 990 (canon): deshacerse del Anillo Único. Exige darse DOS veces en el
    // mismo turno por el mismo personaje, en 34,23 y en solitario, con el
    // #14 en mano y bando no neutral. Sin tirada: el Anillo se consume y la
    // partida termina con victoria para el bando del personaje (bien: Monte
    // del Destino; mal: entregado a Sauron).
    private object ProcessOneRing(Order order, Dictionary<string, JsonElement> parameters, Game game)
    {
        if (order.Nation.Allegiance == "neutral")
            return MakeResult(order, "Neutral nations cannot wield the One Ring", false);
        if (order.Character?.ArmyId != null || order.Character?.CompanyId != null
            || (order.Character != null && _db.Navies.Any(v => v.CommanderId == order.Character.Id)))
            return MakeResult(order, "Bearer must travel alone (no army, company or navy)", false);
        if ((order.Character?.LocationHex ?? "") != "34,23")
            return MakeResult(order, "The bearer must be at Mount Doom (34,23)", false);
        var bearerArt = order.Character == null ? null :
            _db.Artifacts.FirstOrDefault(a => a.HeldByCharacterId == order.Character.Id
                && (a.Id == "14" || (a.Name != null && a.Name.ToLower().Contains("one ring"))));
        if (bearerArt == null)
            return MakeResult(order, "Bearer must possess artifact #14 The One Ring", false);
        var twinCount = game.Turns.SelectMany(t => t.Orders).Count(o =>
            o.TurnId == order.TurnId && o.Code == 990 && o.CharacterId == order.CharacterId && o.Status != "failed");
        if (twinCount < 2)
            return MakeResult(order, "The One Ring must be wielded twice in the same turn", false);
        if (game.Status == "completed")
            return MakeResult(order, "The One Ring is already disposed", false);

        _db.Artifacts.Remove(bearerArt);
        game.Status = "completed";
        var good = order.Nation.Allegiance == "free_peoples";
        _db.GameEvents.Add(new GameEvent
        {
            Id = Guid.NewGuid().ToString(),
            GameId = order.GameId,
            TurnId = order.TurnId,
            Type = "one_ring",
            Data = $"{{\"nationId\":\"{order.NationId}\",\"characterId\":\"{order.CharacterId}\",\"allegiance\":\"{order.Nation.Allegiance}\"}}"
        });
        order.Status = "resolved";
        order.Result = good
            ? "The One Ring is cast into Mount Doom! Victory goes to the Free Peoples"
            : "The One Ring is given to Sauron! Victory goes to the Dark Servants";
        return MakeResult(order, order.Result);
    }
}
