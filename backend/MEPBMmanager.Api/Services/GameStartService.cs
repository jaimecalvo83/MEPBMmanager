using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

// Lógica de arranque de partida, antes embebida en GamesController.
// Genera mapa, naciones, personajes, ejércitos, relaciones y turno 1.
public class GameStartService
{
    private readonly MepbmDbContext _db;
    private readonly IEmailSender _email;
    private readonly IConfiguration _cfg;

    public GameStartService(MepbmDbContext db, IEmailSender email, IConfiguration cfg)
    {
        _db = db;
        _email = email;
        _cfg = cfg;
    }

    // Relaciones iniciales 2950 (wiki): Free↔Dark empiezan en guerra (-1,
    // enemigo = level <= -1); mismo bando no-neutral tolerado (1, paso
    // permitido); con neutrales siempre neutral (0). Solo son neutrales
    // con los neutrales.
    internal static int InitialRelationLevel(string allegianceA, string allegianceB)
    {
        if (allegianceA == allegianceB)
            return allegianceA == "neutral" ? 0 : 1;
        if (allegianceA == "neutral" || allegianceB == "neutral")
            return 0;
        return -1;
    }

    private void SeedInitialRelations(string gameId, List<Nation> nations)
    {
        foreach (var a in nations)
        {
            foreach (var b in nations)
            {
                if (a.Id == b.Id) continue;
                _db.NationRelations.Add(new NationRelation
                {
                    Id = Guid.NewGuid().ToString(),
                    NationId = a.Id,
                    TargetNationId = b.Id,
                    Level = InitialRelationLevel(a.Allegiance, b.Allegiance)
                });
            }
        }
    }
    private void InitializeNationAtStart(string gameId, string nationId, Random rng)
    {
        var nation = _db.Nations.FirstOrDefault(n => n.Id == nationId);
        if (nation == null) return;
        var capitalHex = nation.StartHex ?? "0,0";

        // Buscar la plantilla correspondiente para obtener datos enriquecidos
        var game = _db.Games.FirstOrDefault(g => g.Id == gameId);
        var template = game?.GameTypeId != null
            ? _db.NationTemplates.FirstOrDefault(t => t.GameTypeId == game.GameTypeId && t.Name == nation.Name)
            : null;

        // ── Personajes ──
        var ruler = CreateCharacter(nationId, template?.Character1Name ?? "Ruler", "commander", command: 13, agent: 10, emissary: 10, mage: 10, captain: true, hex: capitalHex, champion: true);
        _db.Characters.Add(ruler);

        var commander2 = CreateCharacter(nationId, template?.Character2Name ?? "Commander", "commander", command: 11, agent: 8, emissary: 8, mage: 8, captain: false, hex: capitalHex);
        _db.Characters.Add(commander2);

        var commander3 = CreateCharacter(nationId, template?.Character3Name ?? "Marshal", "commander", command: 10, agent: 7, emissary: 7, mage: 7, captain: false, hex: capitalHex);
        _db.Characters.Add(commander3);

        var agent = CreateCharacter(nationId, template?.Character4Name ?? "Spymaster", "agent", command: 7, agent: 12, emissary: 9, mage: 7, captain: false, hex: capitalHex);
        _db.Characters.Add(agent);

        var emissary = CreateCharacter(nationId, template?.Character5Name ?? "Emissary", "emissary", command: 7, agent: 8, emissary: 12, mage: 7, captain: false, hex: capitalHex);
        _db.Characters.Add(emissary);

        var mage = CreateCharacter(nationId, template?.Character6Name ?? "Sage", "mage", command: 7, agent: 7, emissary: 8, mage: 12, captain: false, hex: capitalHex);
        _db.Characters.Add(mage);

        // ── Asignar ruler al ejército existente ──
        var army = _db.Armies.FirstOrDefault(a => a.NationId == nationId && a.Name == "Main Army");
        if (army != null)
        {
            army.CommanderId = ruler.Id;
            ruler.ArmyId = army.Id;
        }
    }

    private static Character CreateCharacter(
        string nationId, string name, string type,
        int command, int agent, int emissary, int mage,
        bool captain, string hex, bool champion = false)
    {
        return new Character
        {
            Id = Guid.NewGuid().ToString(),
            NationId = nationId,
            Name = name,
            Type = type,
            IsChampion = champion,
            CommandSkill = command,
            AgentSkill = agent,
            EmissarySkill = emissary,
            MageSkill = mage,
            Health = 100,
            MaxHealth = 100,
            Stealth = 0,
            ChallengeRank = 0,
            LocationHex = hex,
            IsDead = false,
            IsKidnapped = false,
            HeldByNationId = null,
            CompanyId = null,
            ArmyId = null
        };
    }
    // ── Módulo DUO (pruebas): duelo 1 libre + 1 oscuro en mapa pequeño ──
    // Dos naciones fijas con capitales en extremos opuestos, un ejército
    // modesto cada una y 6 personajes (vía InitializeNationAtStart, que
    // enlaza al gobernante con el "Main Army"). Sin PNJ.
    public async Task<int> StartDuoGame(Game game)
    {
        var rng = new Random();
        var confirmed = game.Players.Where(p => p.IsReady)
            .OrderBy(p => p.AcceptedAt ?? p.JoinedAt).ToList();

        const int radius = 4;
        CreateAdaptiveMap(game.Id, game.GameTypeId!, radius, _db);

        var metas = new[]
        {
            new { Name = "Riders of Rohan", Allegiance = "free_peoples", Color = "#228B22", Capital = "Edoras", Town = "Aldburg" },
            new { Name = "Dog Lord", Allegiance = "dark_servants", Color = "#8B0000", Capital = "Dol Guldur", Town = "Morannon" },
        };
        var nations = new List<Nation>();
        for (int i = 0; i < 2; i++)
        {
            var meta = metas[i];
            var startHex = ComputeNationStartHex(i, 2, radius, meta.Allegiance);
            var nation = new Nation
            {
                Id = Guid.NewGuid().ToString(),
                GameId = game.Id,
                Name = meta.Name,
                Allegiance = meta.Allegiance,
                Color = meta.Color,
                StartHex = startHex,
                // Cifras hinchadas a propósito: el DUO es entorno de pruebas
                // (probar economía, mercado, batallas largas y magia).
                Gold = 100000,
                Food = 50000,
                Timber = 20000,
                Leather = 10000,
                Bronze = 5000,
                Steel = 2500,
                Mithril = 500,
                Mounts = 3000,
                TaxRate = 40
            };
            _db.Nations.Add(nation);
            nations.Add(nation);

            _db.PopulationCentres.Add(new PopulationCentre
            {
                Id = Guid.NewGuid().ToString(),
                NationId = nation.Id,
                Name = meta.Capital,
                Size = "city",
                LocationHex = startHex,
                Loyalty = 75,
                Production = 2000,
                Stores = 5000,
                IsCapital = true,
                HasHarbour = false,
                HasPort = false,
                Fortification = "Stone Walls"
            });
            _db.PopulationCentres.Add(new PopulationCentre
            {
                Id = Guid.NewGuid().ToString(),
                NationId = nation.Id,
                Name = meta.Town,
                Size = "town",
                LocationHex = GetAdjacentHex(startHex, rng, 2 * radius),
                Loyalty = 55,
                Production = 1000,
                Stores = 2500,
                IsCapital = false,
                HasHarbour = false,
                HasPort = false,
                Fortification = ""
            });

            _db.Armies.Add(new Army
            {
                Id = Guid.NewGuid().ToString(),
                NationId = nation.Id,
                Name = "Main Army",
                LocationHex = startHex,
                // Acero (rango 60+) en armas y armaduras + tropas de sobra:
                // las batallas duran rondas de verdad.
                HeavyCavalry = 150,
                LightCavalry = 250,
                HeavyInfantry = 800,
                LightInfantry = 600,
                Archers = 400,
                MenAtArms = 300,
                HCWeaponRank = 65,
                HCArmourRank = 70,
                LCWeaponRank = 65,
                LCArmourRank = 70,
                HIWeaponRank = 65,
                HIArmourRank = 70,
                LIWeaponRank = 65,
                LIArmourRank = 70,
                ArcherWeaponRank = 65,
                ArcherArmourRank = 70,
                MAAWeaponRank = 65,
                MAAArmourRank = 70,
                Morale = 80,
                Training = 70,
                Food = 8000,
                WarMachines = 0,
                IsOnManoeuvres = false
            });
        }
        await _db.SaveChangesAsync();

        foreach (var nation in nations)
            InitializeNationAtStart(game.Id, nation.Id, rng);

        // Magia y artefactos para probar de todo: mago dopado con 3 hechizos
        // y campeón con arma de combate con nombre.
        var spellSeeds = new[] { (Id: 2, Rank: 30), (Id: 102, Rank: 30), (Id: 104, Rank: 30) };
        foreach (var nation in nations)
        {
            var mage = _db.Characters.Local
                .FirstOrDefault(c => c.NationId == nation.Id && c.Type == "mage")
                ?? await _db.Characters.FirstOrDefaultAsync(c => c.NationId == nation.Id && c.Type == "mage");
            if (mage != null)
            {
                mage.MageSkill = 30;
                mage.ChallengeRank = 30;
                foreach (var (spellId, rank) in spellSeeds)
                {
                    _db.Spells.Add(new Spell
                    {
                        Id = Guid.NewGuid().ToString(),
                        CharacterId = mage.Id,
                        SpellId = spellId,
                        IsKnown = true,
                        IsLost = false,
                        Rank = rank
                    });
                }
            }

            var champion = _db.Characters.Local
                .FirstOrDefault(c => c.NationId == nation.Id && c.IsChampion)
                ?? await _db.Characters.FirstOrDefaultAsync(c => c.NationId == nation.Id && c.IsChampion);
            if (champion != null)
            {
                var evil = nation.Allegiance != "free_peoples";
                _db.Artifacts.Add(new Artifact
                {
                    Id = Guid.NewGuid().ToString(),
                    NationId = nation.Id,
                    Name = evil ? "Stinging Tongue" : "Glamdring",
                    Type = "weapon",
                    Alignment = evil ? "Evil" : "Good",
                    Bonus = 300,
                    LocationHex = champion.LocationHex,
                    HeldByCharacterId = champion.Id,
                    IsAtCapital = false
                });
            }
        }

        confirmed[0].NationId = nations[0].Id;
        confirmed[1].NationId = nations[1].Id;

        SeedInitialRelations(game.Id, nations);

        _db.Turns.Add(new Turn
        {
            Id = Guid.NewGuid().ToString(),
            GameId = game.Id,
            Number = 1,
            Status = "orders_open",
            Season = "summer",
            Deadline = GameScheduling.TurnDeadlineUtc(DateTime.UtcNow, game.TurnIntervalDays)
        });
        game.Status = "active";
        game.CurrentTurn = 1;
        game.StartedAt = DateTime.UtcNow;
        SeedMarketPrices(game.Id);
        await _db.SaveChangesAsync();
        return nations.Count;
    }
    public async Task<int> StartReal2950Game(Game game)
    {
        var data = Map2950Seeder.Load(AppContext.BaseDirectory);

        // ── Plantilla por baremo + PNJs (naciones sobrantes, máx 4) ──
        var rng = new Random();
        var confirmedCount = game.Players.Count(p => p.IsReady);
        var templateSize = Map2950Seeder.TemplateSizeFor(confirmedCount);
        var template = Map2950Seeder.Templates[templateSize];
        var (playedSlugs, _) = Map2950Seeder.SplitNpcs(template, confirmedCount);
        var selectedSlugs = new HashSet<string>(
            template.Free.Concat(template.Dark).Concat(template.Neutral));

        // ── Create the cropped 2950 hex map (recorte de plantilla ∪ contenido) ──
        var q1 = template.Q1; var q2 = template.Q2; var r1 = template.R1; var r2 = template.R2;
        foreach (var c in data.Centres.Where(c => selectedSlugs.Contains(c.NationSlug)))
        { q1 = Math.Min(q1, c.Q); q2 = Math.Max(q2, c.Q); r1 = Math.Min(r1, c.R); r2 = Math.Max(r2, c.R); }
        foreach (var a in data.Armies.Where(a => selectedSlugs.Contains(a.NationSlug)))
        { q1 = Math.Min(q1, a.Q); q2 = Math.Max(q2, a.Q); r1 = Math.Min(r1, a.R); r2 = Math.Max(r2, a.R); }
        foreach (var c in data.Characters.Where(c => selectedSlugs.Contains(c.NationSlug)))
        { q1 = Math.Min(q1, c.Q); q2 = Math.Max(q2, c.Q); r1 = Math.Min(r1, c.R); r2 = Math.Max(r2, c.R); }
        Map2950Seeder.CreateMap(game.Id, game.GameTypeId!, data, _db, (q1, q2, r1, r2));

        // ── Create the selected module nations (jugadas + PNJ) ──
        // Recursos iniciales: nationStats del JSON (Game 299 Turn 0) si existe, si no valores por defecto.
        var nationsBySlug = new Dictionary<string, Nation>();
        var allNations = new List<Nation>();
        var metasBySlug = data.Nations.ToDictionary(n => n.Slug);
        foreach (var slug in template.Free.Concat(template.Dark).Concat(template.Neutral))
        {
            var meta = metasBySlug[slug];
            data.NationStats.TryGetValue(meta.Slug, out var st);
            var nation = new Nation
            {
                Id = Guid.NewGuid().ToString(),
                GameId = game.Id,
                Name = meta.DisplayName,
                Allegiance = meta.Allegiance,
                Color = meta.Color,
                StartHex = meta.CapitalHex ?? "22,20",
                Gold = st?.Gold ?? 10000,
                Food = st?.Food ?? 5000,
                Timber = st?.Timber ?? 2000,
                Leather = st?.Leather ?? 1000,
                Bronze = st?.Bronze ?? 500,
                Steel = st?.Steel ?? 200,
                Mithril = st?.Mithril ?? 50,
                Mounts = st?.Mounts ?? 300,
                TaxRate = st?.TaxRate ?? 40,
                VictoryPoints = st?.VictoryPoints ?? 0,
                WarshipStrength = st?.WarshipStrength ?? 3
            };
            _db.Nations.Add(nation);
            nationsBySlug[meta.Slug] = nation;
            allNations.Add(nation);
        }

        // ── Create all population centres from the module ──
        foreach (var c in data.Centres)
        {
            if (!nationsBySlug.TryGetValue(c.NationSlug, out var nation))
                continue;

            var size = c.Size switch
            {
                "City" => "city",
                "Major Town" => "major town",
                "Town" => "town",
                "Village" => "village",
                "Camp" => "camp",
                _ => "village"
            };
            var fort = c.Fortification switch
            {
                "Citadel" => "Citadel Walls",
                "Castle" => "Stone Walls",
                "Stone Walls" => "Stone Walls",
                "Keep" => "Walls",
                "Fort" => "Fort",
                "Tower" => "Tower",
                _ => ""
            };
            var production = size switch { "citadel" => 400, "city" => 300, "fortress" => 250, "major town" => 250, "town" => 200, "camp" => 60, _ => 100 };
            var stores = size switch { "citadel" => 1000, "city" => 800, "fortress" => 600, "major town" => 600, "town" => 400, "camp" => 100, _ => 200 };
            // Lealtad Turn 0 (Game 299): capital 75, Major Town 75, Town 55, Village 40, Camp 30.
            var loyalty = c.IsCapital ? 75 : size switch
            {
                "major town" => 75,
                "town" => 55,
                "village" => 40,
                "camp" => 30,
                _ => 55
            };

            _db.PopulationCentres.Add(new PopulationCentre
            {
                Id = Guid.NewGuid().ToString(),
                NationId = nation.Id,
                Name = c.Name,
                Size = size,
                LocationHex = $"{c.Q},{c.R}",
                Loyalty = loyalty,
                Production = production,
                Stores = stores,
                IsCapital = c.IsCapital,
                IsHidden = c.IsHidden,
                IsSieged = false,
                HasHarbour = c.HasHarbour,
                HasPort = c.HasPort,
                Fortification = fort
            });
        }

        // ── Create armies and navies from the module ──
        foreach (var a in data.Armies)
        {
            if (!nationsBySlug.TryGetValue(a.NationSlug, out var nation))
                continue;

            if (a.TotalLandTroops > 0)
            {
                // Training/armas/armadura/comida del JSON (Game 299 Turn 0) si existen, si no genéricos.
                _db.Armies.Add(new Army
                {
                    Id = Guid.NewGuid().ToString(),
                    NationId = nation.Id,
                    Name = $"{nation.Name} Army (Start)",
                    LocationHex = $"{a.Q},{a.R}",
                    IsOnManoeuvres = false,
                    HeavyCavalry = a.HeavyCavalry,
                    LightCavalry = a.LightCavalry,
                    HeavyInfantry = a.HeavyInfantry,
                    LightInfantry = a.LightInfantry,
                    Archers = a.Archers,
                    MenAtArms = a.MenAtArms,
                    HCWeaponRank = a.Weapons,
                    HCArmourRank = a.Armour,
                    LCWeaponRank = a.Weapons,
                    LCArmourRank = a.Armour,
                    HIWeaponRank = a.Weapons,
                    HIArmourRank = a.Armour,
                    LIWeaponRank = a.Weapons,
                    LIArmourRank = a.Armour,
                    ArcherWeaponRank = a.Weapons,
                    ArcherArmourRank = a.Armour,
                    MAAWeaponRank = a.Weapons,
                    MAAArmourRank = a.Armour,
                    Morale = a.Morale,
                    Training = a.Training,
                    WarMachines = 0,
                    Food = a.Food
                });
            }

            if (a.Warships > 0 || a.Transports > 0)
            {
                _db.Navies.Add(new Navy
                {
                    Id = Guid.NewGuid().ToString(),
                    NationId = nation.Id,
                    Warships = a.Warships,
                    Transports = a.Transports,
                    LocationHex = $"{a.Q},{a.R}",
                    Strength = nation.WarshipStrength
                });
            }
        }

        // ── Create starting characters from the module (wiki.mepbm.com/2950) ──
        foreach (var c in data.Characters)
        {
            if (!nationsBySlug.TryGetValue(c.NationSlug, out var nation))
                continue;

            var ch = new Character
            {
                Id = Guid.NewGuid().ToString(),
                NationId = nation.Id,
                Name = c.Name,
                Type = c.Type,
                IsChampion = c.IsChampion,
                CommandSkill = c.Command,
                AgentSkill = c.Agent,
                EmissarySkill = c.Emissary,
                MageSkill = c.Mage,
                Health = 100,
                MaxHealth = 100,
                Stealth = c.Stealth,
                ChallengeRank = c.Challenge,
                LocationHex = $"{c.Q},{c.R}",
                IsDead = false,
                IsKidnapped = false
            };
            _db.Characters.Add(ch);
            foreach (var sid in c.SpellIds)
                _db.Spells.Add(new Spell
                {
                    Id = Guid.NewGuid().ToString(),
                    CharacterId = ch.Id,
                    SpellId = sid,
                    IsKnown = true,
                    IsLost = SpellCatalog.Get(sid)?.IsLost ?? false,
                    Rank = c.SpellRanks.TryGetValue(sid, out var rank) ? rank : 0
                });
            // Artefactos iniciales (Game 299 Turn 0): catálogo data.Artifacts + asignación por personaje.
            foreach (var aid in c.ArtifactIds)
            {
                data.Artifacts.TryGetValue(aid, out var ainfo);
                _db.Artifacts.Add(new Artifact
                {
                    Id = Guid.NewGuid().ToString(),
                    NationId = nation.Id,
                    Name = ainfo?.Name ?? $"Artifact #{aid}",
                    Type = ainfo?.Type ?? "misc",
                    Alignment = ainfo?.Alignment ?? "none",
                    Bonus = 0,
                    LocationHex = null,
                    HeldByCharacterId = ch.Id,
                    IsAtCapital = false
                });
            }
        }
        await _db.SaveChangesAsync();

        // ── Top commander leads the nation's largest army (if leaderless) ──
        // El módulo puede fijar el mando exacto (commands:"Q,R", p. ej. Woodmen, Northmen, Rohan, Dunadan).
        // Si en el hex hay armada además de ejército (p. ej. Girion II en 42,17), se asigna también la armada.
        foreach (var nation in allNations)
        {
            var led = new HashSet<string>();
            foreach (var c in data.Characters.Where(c => nationsBySlug.TryGetValue(c.NationSlug, out var nn) && nn.Id == nation.Id && c.CommandsAt != null))
            {
                var boss = _db.Characters.Local.FirstOrDefault(ch => ch.NationId == nation.Id && ch.Name == c.Name);
                var army = _db.Armies.Local.FirstOrDefault(a => a.NationId == nation.Id && a.LocationHex == c.CommandsAt && a.CommanderId == null);
                if (boss != null && army != null)
                {
                    army.CommanderId = boss.Id;
                    boss.ArmyId = army.Id;
                    boss.LocationHex = army.LocationHex;
                    led.Add(boss.Id);
                    var navy = _db.Navies.Local.FirstOrDefault(n => n.NationId == nation.Id && n.LocationHex == c.CommandsAt && n.CommanderId == null);
                    if (navy != null)
                        navy.CommanderId = boss.Id;
                }
                else if (boss != null)
                {
                    // Sin ejército en el hex (solo armada): asignar mando naval directo.
                    var navyOnly = _db.Navies.Local.FirstOrDefault(n => n.NationId == nation.Id && n.LocationHex == c.CommandsAt && n.CommanderId == null);
                    if (navyOnly != null)
                    {
                        navyOnly.CommanderId = boss.Id;
                        boss.LocationHex = navyOnly.LocationHex;
                        led.Add(boss.Id);
                    }
                }
            }
            var boss2 = _db.Characters.Local
                .Where(ch => ch.NationId == nation.Id && !led.Contains(ch.Id))
                .OrderByDescending(ch => ch.CommandSkill)
                .FirstOrDefault();
            var main = _db.Armies.Local
                .Where(a => a.NationId == nation.Id && a.CommanderId == null)
                .OrderByDescending(a => a.HeavyCavalry + a.LightCavalry + a.HeavyInfantry
                    + a.LightInfantry + a.Archers + a.MenAtArms)
                .FirstOrDefault();
            if (boss2 != null && main != null)
            {
                main.CommanderId = boss2.Id;
                boss2.ArmyId = main.Id;
                boss2.LocationHex = main.LocationHex;
            }
        }

        // ── Assign confirmed players to played nations (1:1 mezclado) ──
        // Las PNJ quedan sin jugador y pueden incorporarse luego (nación libre).
        var confirmedPlayers = game.Players.Where(p => p.IsReady).ToList();
        var playable = playedSlugs.Select(s => nationsBySlug[s]).OrderBy(_ => rng.Next()).ToList();
        for (int i = 0; i < confirmedPlayers.Count; i++)
            confirmedPlayers[i].NationId = playable[i % playable.Count].Id;

        // ── Initial relations: 2950 rule (Free↔Dark at war, neutrals neutral) ──
        SeedInitialRelations(game.Id, allNations);

        // ── Start the game ──
        _db.Turns.Add(new Turn
        {
            Id = Guid.NewGuid().ToString(),
            GameId = game.Id,
            Number = 1,
            Status = "orders_open",
            Season = "summer",
            Deadline = GameScheduling.TurnDeadlineUtc(DateTime.UtcNow, game.TurnIntervalDays)
        });
        game.Status = "active";
        game.CurrentTurn = 1;
        game.StartedAt = DateTime.UtcNow;
        SeedMarketPrices(game.Id);
        await _db.SaveChangesAsync();
        return allNations.Count;
    }
    // Norma para mapas GENERADOS (DUO y legado): cuadrados 0-based, sin
    // negativos (q,r de 0 a 2*size). El 2950 mantiene sus canónicas porque
    // son las del mapa real (correspondencia con reglamento/JPG).
    private static string ComputeNationStartHex(int index, int total, int mapRadius, string allegiance)
    {
        // Spread nations evenly around the map edge
        // Free peoples on one half, dark servants on the other, neutrals near center
        double angle;
        int radius;

        if (allegiance == "neutral")
        {
            // Neutrals near the center
            angle = 2 * Math.PI * index / total;
            radius = Math.Max(3, mapRadius / 3);
        }
        else
        {
            // Main alliances: spread around the edge
            angle = 2 * Math.PI * index / total;
            radius = Math.Max(mapRadius - 2, 4);
        }

        int q = Math.Clamp(mapRadius + (int)Math.Round(radius * Math.Cos(angle)), 0, 2 * mapRadius);
        int r = Math.Clamp(mapRadius + (int)Math.Round(radius * Math.Sin(angle)), 0, 2 * mapRadius);

        return $"{q},{r}";
    }
    private static string GetAdjacentHex(string hex, Random rng, int? maxCoord = null)
    {
        var parts = hex.Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var q) || !int.TryParse(parts[1], out var r))
            return hex;

        // Hex cube directions: 6 adjacent hexes
        var directions = new (int dq, int dr)[]
        {
            (1, 0), (-1, 0), (0, 1), (0, -1), (1, -1), (-1, 1)
        };

        var dir = directions[rng.Next(directions.Length)];
        q += dir.dq;
        r += dir.dr;
        if (maxCoord != null)
        {
            q = Math.Clamp(q, 0, maxCoord.Value);
            r = Math.Clamp(r, 0, maxCoord.Value);
        }
        return $"{q},{r}";
    }
    private static void CreateAdaptiveMap(string gameId, string gameTypeId, int size, MepbmDbContext db)
    {
        for (int q = 0; q <= 2 * size; q++)
        {
            for (int r = 0; r <= 2 * size; r++)
            {
                db.HexTiles.Add(new HexTile
                {
                    Id = Guid.NewGuid().ToString(),
                    GameId = gameId,
                    GameTypeId = gameTypeId,
                    Q = q,
                    R = r,
                    Terrain = GetTerrainForHex(q, r)
                });
            }
        }
    }
    private static string GetTerrainForHex(int q, int r)
    {
        var noise = Math.Sin(q * 0.5) * Math.Cos(r * 0.3) + Math.Sin((q + r) * 0.2);

        if (noise > 0.7) return "mountains";
        if (noise > 0.3) return "forest";
        if (noise > -0.3) return "plains";
        if (noise > -0.7) return "rough";
        return "swamp";
    }
    // Mercado inicial: una fila por producto (PUO/POO fijos = base y pool
    // estáticos; Supply/BuyPrice/SellPrice evolucionan con POR/PUR).
    private void SeedMarketPrices(string gameId)
    {
        var existing = _db.MarketPrices.Where(mp => mp.GameId == gameId).Select(mp => mp.Good).ToHashSet();
        foreach (var product in TurnProcessor.MarketProductList())
        {
            if (existing.Contains(product)) continue;
            var (buy, sell) = TurnProcessor.MarketRate(product);
            _db.MarketPrices.Add(new MarketPrice
            {
                Id = Guid.NewGuid().ToString(),
                GameId = gameId,
                Good = product,
                BuyPrice = buy,
                SellPrice = sell,
                Supply = TurnProcessor.MarketBuyPoolFor(product),
                OriginalUnitPrice = buy,
                OriginalSupply = TurnProcessor.MarketBuyPoolFor(product)
            });
        }
    }
    // Mail de inicio con link al turno (se envía al arrancar, manual o futuro auto-start).
    public async Task SendGameStartedMailsAsync(string gameId, int turnNumber)
    {
        try
        {
            var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == gameId);
            if (game == null) return;
            var appUrl = _cfg["AppUrl"] ?? "http://localhost:5173";
            var players = await _db.Players.Include(p => p.User)
                .Where(p => p.GameId == gameId && p.IsReady).ToListAsync();
            foreach (var p in players)
            {
                var email = p.User?.Email ?? p.Email;
                if (string.IsNullOrWhiteSpace(email)) continue;
                var lang = string.IsNullOrWhiteSpace(p.User?.PreferredLanguage) ? "en" : p.User!.PreferredLanguage;
                var (subject, html) = EmailTemplates.GameStarted(game.Name, appUrl, gameId, turnNumber, lang);
                await _email.SendAsync(email, subject, html);
            }
        }
        catch { /* el arranque no debe fallar por el mail */ }
    }
}
