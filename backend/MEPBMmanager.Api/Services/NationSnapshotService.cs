using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

// Snapshot de turno por nación: un solo documento estructurado con todo lo
// de la nación (tesoro, PCs con renta, ejércitos con equipo/entreno y costes,
// armadas, personajes con hechizos/artefactos/órdenes completos, compañías,
// prisioneros, artefactos sueltos, mensajes enviados, relaciones en ambos
// sentidos, mercado, clasificación y totales) más el informe del turno.
// El controlador solo autentica y delega; toda la composición vive aquí.
// Fórmulas reutilizadas del TurnProcessor (misma fuente de verdad, sin duplicar reglas).
public class NationSnapshotService
{
    private readonly MepbmDbContext _db;
    private readonly TurnReportService _reports;

    public NationSnapshotService(MepbmDbContext db, TurnReportService reports)
    {
        _db = db;
        _reports = reports;
    }

    public async Task<object?> GetSnapshotAsync(string gameId, string nationId, string? turnId = null, string lang = "en")
    {
        var lng = lang == "es" ? "es" : "en";

        var game = await _db.Games.AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == gameId);
        if (game == null) return null;

        var nation = await _db.Nations.AsSplitQuery().AsNoTracking()
            .Include(n => n.Characters).ThenInclude(c => c.Spells)
            .Include(n => n.Characters).ThenInclude(c => c.Artifacts)
            .Include(n => n.Armies)
            .Include(n => n.Navies)
            .Include(n => n.PopulationCentres)
            .Include(n => n.Relations)
            .Include(n => n.Companies).ThenInclude(co => co.Characters)
            .FirstOrDefaultAsync(n => n.Id == nationId && n.GameId == gameId);
        if (nation == null) return null;

        Domain.Entities.Turn? turn;
        if (turnId != null)
            turn = await _db.Turns.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == turnId && t.GameId == gameId);
        else
            turn = await _db.Turns.AsNoTracking()
                .Where(t => t.GameId == gameId && t.Number == game.CurrentTurn)
                .OrderByDescending(t => t.Number)
                .FirstOrDefaultAsync();
        if (turnId != null && turn == null) return null;

        var market = await _db.MarketPrices.AsNoTracking()
            .Where(m => m.GameId == gameId).OrderBy(m => m.Good).ToListAsync();

        // Terreno y accidentes por hex (para situar PCs, ejércitos y pjs).
        var hexes = await _db.HexTiles.AsNoTracking()
            .Where(h => h.GameId == gameId)
            .Select(h => new { hex = h.Q + "," + h.R, h.Terrain, h.HasBridge, h.HasFord, h.HasMajorRiver, h.HasMinorRiver, h.HasRoad })
            .ToListAsync();
        var hexByCoord = hexes.ToDictionary(h => h.hex);
        object? TerrainOf(string? coord)
        {
            if (coord != null && hexByCoord.TryGetValue(coord, out var hex))
                return new { hex.Terrain, hex.HasBridge, hex.HasFord, hex.HasMajorRiver, hex.HasMinorRiver, hex.HasRoad };
            return null;
        }

        var roster = await _db.Nations.AsNoTracking()
            .Where(n => n.GameId == gameId)
            .OrderBy(n => n.Name)
            .Select(n => new { n.Id, n.Name, n.Allegiance, n.VictoryPoints, n.IsEliminated })
            .ToListAsync();
        var rosterById = roster.ToDictionary(n => n.Id);

        var abilities = new List<object>();
        if (NationAbilities.SlugByDisplayName.TryGetValue(nation.Name, out var slug)
            && NationAbilities.ByNationSlug.TryGetValue(slug, out var ids))
            abilities.AddRange(ids.Select(a => new
            {
                id = a,
                name = NationAbilities.DisplayNames.TryGetValue(a, out var displayName) ? displayName : a,
                nameEn = NationAbilities.DisplayNamesEn.TryGetValue(a, out var displayNameEn) ? displayNameEn : a
            }));

        List<object> turnOrders = new();
        if (turn != null)
        {
            var rawOrders = await _db.Orders.AsNoTracking()
                .Include(o => o.Character)
                .Where(o => o.GameId == gameId && o.TurnId == turn.Id && o.NationId == nationId)
                .OrderBy(o => o.Character!.Name).ThenBy(o => o.Code)
                .Select(o => new
                {
                    o.Id,
                    characterId = o.CharacterId,
                    character = o.Character != null ? o.Character.Name : "?",
                    o.Code,
                    o.Parameters,
                    o.Status,
                    o.Result
                })
                .ToListAsync();
            // Como en el informe: el combate real ya sale entero en batallas,
            // en la ficha del personaje va resumido.
            turnOrders = rawOrders
                .Select(o =>
                {
                    var real = TurnReportService.IsRealBattleResult(o.Code, o.Result);
                    return (object)new
                    {
                        o.Id,
                        o.characterId,
                        o.character,
                        o.Code,
                        o.Parameters,
                        o.Status,
                        result = real ? TurnReportService.BattleSummary(o.Result) : o.Result,
                        summarized = real
                    };
                })
                .ToList();
        }
        var ordersByCharacter = turnOrders
            .Cast<dynamic>()
            .GroupBy(o => (string)o.character)
            .ToDictionary(g => g.Key, g => (object)g.ToList());

        // Prisioneros: personajes de otras naciones en manos de esta.
        var prisoners = await _db.Characters.AsNoTracking()
            .Where(c => c.HeldByNationId == nationId && c.NationId != nationId)
            .OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, c.Type, ownerNationId = c.NationId, c.Health, c.MaxHealth, c.Stealth, c.ChallengeRank, c.IsDead })
            .ToListAsync();

        // Relaciones entrantes: quién nos considera qué.
        var incomingRelations = await _db.NationRelations.AsNoTracking()
            .Where(r => r.TargetNationId == nationId)
            .Join(_db.Nations.AsNoTracking(), r => r.NationId, n => n.Id,
                (r, n) => new { r.Level, sourceNationId = n.Id, sourceName = n.Name, sourceAllegiance = n.Allegiance })
            .OrderBy(r => r.sourceName)
            .ToListAsync();

        // Artefactos de la nación que nadie porta (capital, escondidos...).
        var looseArtifacts = await _db.Artifacts.AsNoTracking()
            .Where(a => a.NationId == nationId && a.HeldByCharacterId == null)
            .OrderBy(a => a.Name)
            .Select(a => new { a.Id, a.Name, a.Type, a.Bonus, a.Alignment, a.LocationHex, a.IsAtCapital })
            .ToListAsync();

        // Mensajes enviados por la nación (diplomacia propia, últimos 50).
        var messages = await _db.Messages.AsNoTracking()
            .Where(m => m.GameId == gameId && m.SenderId == nationId)
            .OrderByDescending(m => m.CreatedAt)
            .Take(50)
            .Select(m => new { m.Id, m.Subject, m.Content, m.CreatedAt })
            .ToListAsync();

        // Totales con las mismas fórmulas del turno (sin duplicar reglas).
        var upkeep = TurnProcessor.NationUpkeep(nation);
        var expectedRevenue = nation.PopulationCentres.Sum(p => TurnProcessor.GetPCTax(p.Size, nation.TaxRate));
        var minedGold = nation.PopulationCentres.Sum(p => Math.Max(0, p.Production));
        var totalTroops = nation.Armies.Sum(a => a.HeavyCavalry + a.LightCavalry + a.HeavyInfantry + a.LightInfantry + a.Archers + a.MenAtArms);
        var foodPerTurn = nation.Armies.Sum(a => TurnProcessor.GetArmyFoodCost(a));
        var totalWarships = nation.Navies.Sum(n => n.Warships);
        var totalTransports = nation.Navies.Sum(n => n.Transports);

        object? report = null;
        if (turn != null)
            report = await _reports.GetReportAsync(gameId, turn.Id, nationId, lng);

        return new
        {
            exportedAt = DateTime.UtcNow,
            lang = lng,
            game = new { game.Id, game.Name, game.Status, game.CurrentTurn, game.MaxTurns, game.TurnIntervalDays, game.StartedAt },
            turn = turn == null ? null : new
            {
                turn.Id, turn.Number, turn.Season, turn.Status, turn.Deadline, turn.ProcessedAt
            },
            nation = new
            {
                nation.Id,
                nation.Name,
                nation.Allegiance,
                nation.Color,
                nation.TaxRate,
                nation.VictoryPoints,
                nation.WarshipStrength,
                nation.IsEliminated,
                abilities
            },
            totals = new
            {
                upkeep,
                expectedRevenue,
                minedGold,
                totalTroops,
                foodPerTurn,
                totalWarships,
                totalTransports,
                populationCentres = nation.PopulationCentres.Count,
                armies = nation.Armies.Count,
                navies = nation.Navies.Count,
                characters = nation.Characters.Count(c => !c.IsDead),
                charactersDead = nation.Characters.Count(c => c.IsDead),
                prisoners = prisoners.Count,
                looseArtifacts = looseArtifacts.Count
            },
            treasury = new
            {
                nation.Gold,
                nation.Food,
                nation.Timber,
                nation.Leather,
                nation.Bronze,
                nation.Steel,
                nation.Mithril,
                nation.Mounts
            },
            populationCentres = nation.PopulationCentres
                .OrderByDescending(p => p.IsCapital).ThenBy(p => p.Name)
                .Select(pc => new
                {
                    pc.Id,
                    pc.Name,
                    pc.Size,
                    pc.LocationHex,
                    terrain = TerrainOf(pc.LocationHex),
                    pc.Loyalty,
                    pc.Production,
                    pc.Stores,
                    taxIncome = Math.Max(0, pc.Production) + TurnProcessor.GetPCTax(pc.Size, nation.TaxRate),
                    pc.IsCapital,
                    pc.IsHidden,
                    pc.IsSieged,
                    pc.HasHarbour,
                    pc.HasPort,
                    pc.Fortification,
                    fortLevel = TurnProcessor.FortLevel(pc.Fortification)
                }).ToList(),
            armies = nation.Armies.OrderBy(a => a.Name).Select(a => new
            {
                a.Id,
                a.Name,
                a.LocationHex,
                terrain = TerrainOf(a.LocationHex),
                a.CommanderId,
                commander = nation.Characters.FirstOrDefault(c => c.Id == a.CommanderId)?.Name,
                a.HeavyCavalry,
                a.LightCavalry,
                a.HeavyInfantry,
                a.LightInfantry,
                a.Archers,
                a.MenAtArms,
                troops = a.HeavyCavalry + a.LightCavalry + a.HeavyInfantry + a.LightInfantry + a.Archers + a.MenAtArms,
                weapons = new
                {
                    heavyCavalry = a.HCWeaponRank,
                    lightCavalry = a.LCWeaponRank,
                    heavyInfantry = a.HIWeaponRank,
                    lightInfantry = a.LIWeaponRank,
                    archers = a.ArcherWeaponRank,
                    menAtArms = a.MAAWeaponRank
                },
                armour = new
                {
                    heavyCavalry = a.HCArmourRank,
                    lightCavalry = a.LCArmourRank,
                    heavyInfantry = a.HIArmourRank,
                    lightInfantry = a.LIArmourRank,
                    archers = a.ArcherArmourRank,
                    menAtArms = a.MAAArmourRank
                },
                training = new
                {
                    average = a.Training,
                    heavyCavalry = a.HCTraining,
                    lightCavalry = a.LCTraining,
                    heavyInfantry = a.HITraining,
                    lightInfantry = a.LITraining,
                    archers = a.ArcherTraining,
                    menAtArms = a.MAATraining
                },
                a.Morale,
                a.Food,
                foodPerTurn = TurnProcessor.GetArmyFoodCost(a),
                upkeepGold = a.HeavyCavalry * 6 + a.LightCavalry * 3 + a.HeavyInfantry * 4
                    + a.LightInfantry * 2 + a.Archers * 2 + a.MenAtArms,
                a.SpareWeapons,
                a.SpareWeaponsMaterial,
                a.SpareArmour,
                a.SpareArmourMaterial,
                a.WarMachines,
                a.IsOnManoeuvres
            }).ToList(),
            navies = nation.Navies.OrderBy(n => n.LocationHex).Select(n => new
            {
                n.Id,
                n.LocationHex,
                terrain = TerrainOf(n.LocationHex),
                n.Warships,
                n.Transports,
                n.CommanderId,
                commander = nation.Characters.FirstOrDefault(c => c.Id == n.CommanderId)?.Name,
                n.Strength
            }).ToList(),
            characters = nation.Characters.OrderBy(c => c.Name).Select(c => new
            {
                c.Id,
                c.Name,
                c.Type,
                c.IsChampion,
                skills = new { command = c.CommandSkill, agent = c.AgentSkill, emissary = c.EmissarySkill, mage = c.MageSkill },
                c.Health,
                c.MaxHealth,
                c.Stealth,
                c.ChallengeRank,
                c.LocationHex,
                terrain = TerrainOf(c.LocationHex),
                c.IsDead,
                c.IsKidnapped,
                c.HeldByNationId,
                heldByNation = c.HeldByNationId != null && rosterById.TryGetValue(c.HeldByNationId, out var jailer) ? jailer.Name : null,
                c.CompanyId,
                company = nation.Companies.FirstOrDefault(co => co.Id == c.CompanyId)?.Name,
                c.ArmyId,
                army = nation.Armies.FirstOrDefault(a => a.Id == c.ArmyId)?.Name,
                commandsArmy = nation.Armies.FirstOrDefault(a => a.CommanderId == c.Id)?.Name,
                commandsNavyAt = nation.Navies.FirstOrDefault(n => n.CommanderId == c.Id)?.LocationHex,
                artifacts = c.Artifacts.Select(a => new
                {
                    a.Id,
                    a.Name,
                    a.Type,
                    a.Bonus,
                    a.Alignment,
                    a.LocationHex,
                    a.IsAtCapital,
                    wikiId = ArtifactCatalog2950.Find(a.Name)?.Id,
                    primaryBenefit = ArtifactCatalog2950.Find(a.Name)?.Primary,
                    secondaryPower = ArtifactCatalog2950.Find(a.Name)?.Secondary,
                    primaryEs = ArtifactCatalog2950Es.FindByName(a.Name)?.Primary,
                    secondaryEs = ArtifactCatalog2950Es.FindByName(a.Name)?.Secondary,
                    nameEs = ArtifactCatalog2950Es.NameEsByName(a.Name)
                }).ToList(),
                spells = c.Spells.Where(s => s.IsKnown).Select(s => new
                {
                    s.SpellId,
                    name = SpellCatalog.Get(s.SpellId)?.Name ?? $"Spell {s.SpellId}",
                    s.Rank,
                    college = SpellCatalog.Get(s.SpellId)?.Type.ToString(),
                    minRank = SpellCatalog.Get(s.SpellId)?.MinCastingRank,
                    wikiCollege = SpellCatalog.Get(s.SpellId)?.WikiCollege,
                    nameEs = SpellCatalog.Get(s.SpellId)?.NameEs,
                    collegeEs = SpellCatalog.Get(s.SpellId)?.CollegeEs,
                    castOrderEs = SpellCatalog.Get(s.SpellId)?.CastOrderEs,
                    difficulty = SpellCatalog.Get(s.SpellId)?.Difficulty,
                    castOrder = SpellCatalog.Get(s.SpellId)?.CastOrder,
                    prerequisites = SpellCatalog.Get(s.SpellId)?.Prerequisites,
                    requiredInfo = SpellCatalog.Get(s.SpellId)?.RequiredInfo,
                    effect = SpellCatalog.Get(s.SpellId)?.Effect,
                    difficultyEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se1) ? se1.Difficulty : null,
                    prerequisitesEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se3) ? se3.Prerequisites : null,
                    requiredInfoEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se4) ? se4.RequiredInfo : null,
                    effectEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se5) ? se5.Effect : null
                }).ToList(),
                orders = ordersByCharacter.TryGetValue(c.Name, out var list) ? list : new List<object>()
            }).ToList(),
            companies = nation.Companies.Select(co => new
            {
                co.Id,
                co.Name,
                co.LocationHex,
                terrain = TerrainOf(co.LocationHex),
                members = co.Characters.Select(c => c.Name).ToList()
            }).ToList(),
            prisoners = prisoners.Select(c => new
            {
                c.Id,
                c.Name,
                c.Type,
                c.ownerNationId,
                ownerNation = rosterById.TryGetValue(c.ownerNationId, out var owner) ? owner.Name : c.ownerNationId,
                c.Health,
                c.MaxHealth,
                c.Stealth,
                c.ChallengeRank,
                c.IsDead
            }).ToList(),
            looseArtifacts = looseArtifacts.Select(a => new
            {
                a.Id,
                a.Name,
                a.Type,
                a.Bonus,
                a.Alignment,
                a.LocationHex,
                a.IsAtCapital,
                wikiId = ArtifactCatalog2950.Find(a.Name)?.Id,
                primaryBenefit = ArtifactCatalog2950.Find(a.Name)?.Primary,
                secondaryPower = ArtifactCatalog2950.Find(a.Name)?.Secondary,
                primaryEs = ArtifactCatalog2950Es.FindByName(a.Name)?.Primary,
                secondaryEs = ArtifactCatalog2950Es.FindByName(a.Name)?.Secondary,
                nameEs = ArtifactCatalog2950Es.NameEsByName(a.Name)
            }).ToList(),
            messages = messages.Select(m => new { m.Id, m.Subject, m.Content, m.CreatedAt }).ToList(),
            relations = nation.Relations
                .OrderBy(r => rosterById.TryGetValue(r.TargetNationId, out var target) ? target.Name : r.TargetNationId)
                .Select(r => new
                {
                    r.TargetNationId,
                    targetName = rosterById.TryGetValue(r.TargetNationId, out var target) ? target.Name : r.TargetNationId,
                    targetAllegiance = rosterById.TryGetValue(r.TargetNationId, out var targetAllegiance) ? targetAllegiance.Allegiance : null,
                    r.Level
                }).ToList(),
            incomingRelations = incomingRelations.Select(r => new
            {
                r.sourceNationId,
                r.sourceName,
                r.sourceAllegiance,
                r.Level
            }).ToList(),
            market = market.Select(m => new
            {
                product = m.Good,
                available = m.Supply,
                buyPrice = m.BuyPrice,
                sellPrice = m.SellPrice,
                originalPrice = m.OriginalUnitPrice,
                originalSupply = m.OriginalSupply
            }).ToList(),
            standings = roster.Select(n => new
            {
                n.Id,
                n.Name,
                n.Allegiance,
                n.VictoryPoints,
                n.IsEliminated
            }).ToList(),
            report
        };
    }
}
