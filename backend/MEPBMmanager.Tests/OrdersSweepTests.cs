using System.Security.Claims;
using System.Text;
using System.Text.Json;
using MEPBMmanager.Api.Controllers;
using MEPBMmanager.Api.Orders;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace MEPBMmanager.Tests;

/// <summary>
/// Barrido completo del catálogo de órdenes (OrderDefinitions): cada código se
/// ejecuta de verdad al menos una vez con ÉXITO (vía API submit + process del
/// turno) y una vez SIN ÉXITO (rechazada en submit o fallida en resolve).
/// Cada caso deja una línea SWEEP en el log para la tabla de reparto.
/// Mundo propio InMemory: no toca ninguna partida real.
/// </summary>
public class OrdersSweepTests
{
    private readonly ITestOutputHelper _output;
    private readonly List<string> _failures = new();
    private readonly List<string> _sweep = new();

    public OrdersSweepTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static MepbmDbContext NewDb()
    {
        var builder = new DbContextOptionsBuilder<MepbmDbContext>();
        var pg = Environment.GetEnvironmentVariable("MEPBM_SWEEP_PG");
        if (!string.IsNullOrWhiteSpace(pg))
            builder.UseNpgsql(pg);
        else
            builder.UseInMemoryDatabase(Guid.NewGuid().ToString());
        return new MepbmDbContext(builder.Options);
    }

    private static bool Live =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MEPBM_SWEEP_PG"));

    private string? _gameType2950Id;

    // En modo live los submits usan los mismos ids logicos ("u1".."u4"): se
    // crean usuarios demo con ese Id literal (sin choques con GUIDs), con
    // contrasena bloqueada (no se puede loguear como ellos; tina navega).
    private async Task SetupLiveAsync(MepbmDbContext db)
    {
        if (await db.Games.AnyAsync(g => g.Id == "g1"))
            throw new InvalidOperationException(
                "Live: el juego g1 ya existe. Borra sus filas antes de re-ejecutar el barrido en vivo.");
        var gt = await db.GameTypes.FirstOrDefaultAsync(t => t.Code == "2950");
        if (gt == null)
            throw new InvalidOperationException("Live: no existe GameType 2950 en la base de datos.");
        _gameType2950Id = gt.Id;
        foreach (var (uid, mail, name) in new (string, string, string)[]
        {
            ("u1", "sweep-u1@demo.local", "sweepu1"), ("u2", "sweep-u2@demo.local", "sweepu2"),
            ("u3", "sweep-u3@demo.local", "sweepu3"), ("u4", "sweep-u4@demo.local", "sweepu4"),
        })
        {
            if (!await db.Users.AnyAsync(u => u.Id == uid || u.Email == mail || u.Username == name))
                db.Users.Add(new User
                {
                    Id = uid, Email = mail, Username = name,
                    Password = "*", RoleId = "game_user", PreferredLanguage = "es"
                });
        }
        await db.SaveChangesAsync();
    }

    private static JsonElement P(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    private static OrdersController Controller(MepbmDbContext db, string userId)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new OrdersController(db) { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static int Status(IActionResult result) =>
        result is ObjectResult o && o.StatusCode.HasValue ? o.StatusCode.Value
        : result is StatusCodeResult s ? s.StatusCode : 0;

    private static string Body(IActionResult result)
    {
        try
        {
            var el = JsonSerializer.SerializeToElement((result as ObjectResult)?.Value);
            if (el.ValueKind == JsonValueKind.Object)
            {
                if (el.TryGetProperty("order", out var ord) && ord.TryGetProperty("Id", out var id))
                    return "order:" + id.GetString();
                if (el.TryGetProperty("error", out var err))
                    return "error:" + err.GetString();
                if (el.TryGetProperty("errors", out var errs))
                    return "errors:" + string.Join("|", errs.EnumerateArray().Select(e => e.GetString()));
            }
            return el.ToString();
        }
        catch { return "?"; }
    }

    // ── Constructores de mundo ────────────────────────────────────────────

    private sealed record World(MepbmDbContext Db, Game Game);

    private static void AddNation(MepbmDbContext db, string gameId, string id, string name, string allegiance,
        int gold, int food = 1000000, int timber = 500000, int leather = 300000,
        int bronze = 200000, int steel = 50000, int mithril = 20000, int mounts = 200000,
        string color = "")
    {
        db.Nations.Add(new Nation
        {
            Id = id, GameId = gameId, Name = name, Allegiance = allegiance, Color = color,
            Gold = gold, Food = food, Timber = timber, Leather = leather,
            Bronze = bronze, Steel = steel, Mithril = mithril, Mounts = mounts,
            TaxRate = 40,
            Armies = new List<Army>(), Characters = new List<Character>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>(), Players = new List<Player>()
        });
    }

    private static void AddRelation(MepbmDbContext db, string nationId, string targetId, int level)
    {
        db.NationRelations.Add(new NationRelation
        {
            Id = Guid.NewGuid().ToString(), NationId = nationId, TargetNationId = targetId, Level = level
        });
    }

    private static void AddTile(MepbmDbContext db, string gameId, int q, int r, string terrain,
        bool bridge = false, bool minorRiver = false)
    {
        db.HexTiles.Add(new HexTile
        {
            Id = $"h{q}_{r}", GameId = gameId, Q = q, R = r, Terrain = terrain,
            HasBridge = bridge, HasMinorRiver = minorRiver
        });
    }

    private static void AddPC(MepbmDbContext db, string id, string nationId, string name, string size,
        string hex, bool capital = false, int loyalty = 75, int production = 300, int stores = 8000,
        bool harbour = false, bool port = false, string fort = "", bool hidden = false)
    {
        db.PopulationCentres.Add(new PopulationCentre
        {
            Id = id, NationId = nationId, Name = name, Size = size, LocationHex = hex,
            Loyalty = loyalty, Production = production, Stores = stores,
            IsCapital = capital, IsHidden = hidden, IsSieged = false,
            HasHarbour = harbour, HasPort = port, Fortification = fort
        });
    }

    private static void AddChar(MepbmDbContext db, string id, string nationId, string name, string type,
        string hex, int cmd = 10, int agt = 0, int ems = 0, int mag = 0,
        string? armyId = null, string? companyId = null, int hp = 100, int cr = 0)
    {
        db.Characters.Add(new Character
        {
            Id = id, NationId = nationId, Name = name, Type = type, LocationHex = hex,
            CommandSkill = cmd, AgentSkill = agt, EmissarySkill = ems, MageSkill = mag,
            Health = hp, MaxHealth = 100, ArmyId = armyId, CompanyId = companyId,
            ChallengeRank = cr, Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        });
    }

    private static void AddArmy(MepbmDbContext db, string id, string nationId, string name, string hex,
        string? commanderId, int hi = 0, int li = 0, int ma = 0, int hc = 0, int lc = 0, int ar = 0,
        int food = 5000, int morale = 60, int spareW = 0, string spareWMat = "", int spareA = 0,
        string spareAMat = "", int warMachines = 0, int weaponRank = 0, int armourRank = 0)
    {
        db.Armies.Add(new Army
        {
            Id = id, NationId = nationId, Name = name, LocationHex = hex, CommanderId = commanderId,
            HeavyInfantry = hi, LightInfantry = li, MenAtArms = ma,
            HeavyCavalry = hc, LightCavalry = lc, Archers = ar,
            Food = food, Morale = morale, Training = 30,
            SpareWeapons = spareW, SpareWeaponsMaterial = spareWMat,
            SpareArmour = spareA, SpareArmourMaterial = spareAMat,
            WarMachines = warMachines,
            HCWeaponRank = weaponRank, LCWeaponRank = weaponRank, HIWeaponRank = weaponRank,
            LIWeaponRank = weaponRank, ArcherWeaponRank = weaponRank, MAAWeaponRank = weaponRank,
            HCArmourRank = armourRank, LCArmourRank = armourRank, HIArmourRank = armourRank,
            LIArmourRank = armourRank, ArcherArmourRank = armourRank, MAAArmourRank = armourRank
        });
    }

    private static void AddNavy(MepbmDbContext db, string id, string nationId, string hex,
        int warships, int transports, string? commanderId)
    {
        db.Navies.Add(new Navy
        {
            Id = id, NationId = nationId, LocationHex = hex,
            Warships = warships, Transports = transports, CommanderId = commanderId, Strength = 3
        });
    }

    private static void AddCompany(MepbmDbContext db, string id, string nationId, string name, string hex)
    {
        db.Companies.Add(new Company { Id = id, NationId = nationId, Name = name, LocationHex = hex });
    }

    private static void AddSpell(MepbmDbContext db, string charId, int spellId, bool lost = false)
    {
        db.Spells.Add(new Spell
        {
            Id = Guid.NewGuid().ToString(), CharacterId = charId,
            SpellId = spellId, IsKnown = true, IsLost = lost, Rank = 0
        });
    }

    private static void AddArtifact(MepbmDbContext db, string id, string name, string type,
        string nationId, string? holderId, string? hex, int bonus = 0, string align = "none")
    {
        var art = new Artifact
        {
            Id = id, Name = name, Type = type, Bonus = bonus, Alignment = align,
            NationId = nationId, HeldByCharacterId = holderId, LocationHex = hex, IsAtCapital = false
        };
        db.Artifacts.Add(art);
        // Sin queries intermedias: el holder ya está guardado (SaveChanges previo).
        if (holderId != null)
            db.Characters.First(c => c.Id == holderId).Artifacts.Add(art);
    }

    private static void AddMarketRow(MepbmDbContext db, string gameId, string good, int buy, int sell, int supply)
    {
        db.MarketPrices.Add(new MarketPrice
        {
            Id = Guid.NewGuid().ToString(), GameId = gameId, Good = good,
            BuyPrice = buy, SellPrice = sell, Supply = supply,
            OriginalUnitPrice = buy, OriginalSupply = supply
        });
    }

    // SWEEP-LOG (se vuelca a fichero al final para la tabla de reparto)
    private void Sweep(int turn, int code, string mode, string nation, string ch, string pars,
        string submit, string status, string result)
    {
        var line = $"SWEEP|T{turn}|{code}|{mode}|{nation}|{ch}|{pars}|submit={submit}|{status}|{(result ?? "").Replace("\n", " ").Trim()}";
        if (line.Length > 400) line = line[..400];
        _sweep.Add(line);
    }

    private void Check(bool cond, string label, string detail = "")
    {
        if (!cond) _failures.Add($"{label} :: {detail}");
    }

    private World BuildWorld(MepbmDbContext db)
    {
        const string g = "g1";
        db.Games.Add(new Game
        {
            Id = g, Name = "BARRIDO - Todas las ordenes", Status = "active", CurrentTurn = 1,
            GameTypeId = _gameType2950Id
        });

        // Naciones: N1 free, N2 dark (enemigas -1), N3/N4 neutrales, N5 inactiva.
        AddNation(db, g, "n1", "Northern Gondor", "free_peoples", 5000000, color: "#3b82f6");
        AddNation(db, g, "n2", "Witch-king", "dark_servants", 5000000, color: "#ef4444");
        AddNation(db, g, "n3", "White Wizard", "neutral", 5000000, color: "#eab308");
        AddNation(db, g, "n4", "Dunlendings", "neutral", 100, food: 500, timber: 100, leather: 0, bronze: 0, steel: 0, mithril: 0, mounts: 0, color: "#a16207");
        AddNation(db, g, "n5", "Rhun Easterlings", "neutral", 5000, color: "#6b7280");
        foreach (var (a, b, l) in new (string, string, int)[]
        {
            ("n1", "n2", -1), ("n2", "n1", -1),
            ("n1", "n3", 0), ("n3", "n1", 0), ("n1", "n4", 0), ("n4", "n1", 0),
            ("n1", "n5", 0), ("n5", "n1", 0), ("n2", "n3", 0), ("n3", "n2", 0),
            ("n2", "n4", 0), ("n4", "n2", 0), ("n2", "n5", 0), ("n5", "n2", 0),
            ("n3", "n4", 0), ("n4", "n3", 0), ("n3", "n5", 0), ("n5", "n3", 0),
            ("n4", "n5", 0), ("n5", "n4", 0),
        }) AddRelation(db, a, b, l);

        // Jugadores (uno por nación activa).
        db.Players.Add(new Player { Id = "p1", UserId = "u1", GameId = g, NationId = "n1" });
        db.Players.Add(new Player { Id = "p2", UserId = "u2", GameId = g, NationId = "n2" });
        db.Players.Add(new Player { Id = "p3", UserId = "u3", GameId = g, NationId = "n3" });
        db.Players.Add(new Player { Id = "p4", UserId = "u4", GameId = g, NationId = "n4" });

        // Tiles.
        AddTile(db, g, 10, 10, "plains");
        AddTile(db, g, 11, 10, "plains");
        AddTile(db, g, 12, 10, "plains");
        AddTile(db, g, 10, 11, "water");
        AddTile(db, g, 11, 11, "plains");
        AddTile(db, g, 12, 11, "plains");
        AddTile(db, g, 10, 12, "plains");
        AddTile(db, g, 11, 12, "plains");
        AddTile(db, g, 12, 12, "plains");
        AddTile(db, g, 13, 10, "plains", bridge: true);
        AddTile(db, g, 13, 11, "plains");
        AddTile(db, g, 14, 10, "plains", minorRiver: true);
        AddTile(db, g, 33, 23, "plains");
        AddTile(db, g, 34, 23, "mountains");

        // PCs N1.
        AddPC(db, "pc-cap1", "n1", "Minas Tirith", "city", "10,10", capital: true, stores: 8000, port: true);
        AddPC(db, "pc-t2", "n1", "Pelargir Town", "town", "11,10");
        AddPC(db, "pc-v1", "n1", "Lossarnach", "village", "11,10");
        AddPC(db, "pc-f1", "n1", "Erech", "town", "11,10", fort: "Tower");
        AddPC(db, "pc-t3", "n1", "Calembel", "major town", "12,10");
        AddPC(db, "pc-hb", "n1", "Ethring", "town", "12,11", harbour: true);
        AddPC(db, "pc-pt", "n1", "Linhir", "town", "11,12", port: true);
        AddPC(db, "pc-st", "n1", "Tarnost", "town", "11,11", stores: 8000);
        AddPC(db, "pc-950", "n1", "Dol Amroth", "major town", "10,12");
        // PCs N2.
        AddPC(db, "pc-cap2", "n2", "Minas Morgul", "city", "12,12", capital: true);
        AddPC(db, "pc-d1", "n2", "Ruined Hamlet", "village", "10,10", loyalty: 40);
        AddPC(db, "pc-c1", "n2", "Taken Hamlet", "village", "13,10", loyalty: 40);
        AddPC(db, "pc-s1", "n2", "Sieged Hamlet", "village", "14,10", loyalty: 40);
        AddPC(db, "pc-w1", "n2", "Threat Hamlet", "village", "12,10", loyalty: 40);
        AddPC(db, "pc-sab", "n2", "Sabotage Town", "town", "10,10", loyalty: 40, harbour: true, port: true, fort: "walls", stores: 5000, production: 300);
        AddPC(db, "pc-n2v", "n2", "Spy Village", "village", "11,10", loyalty: 40);
        // PCs N3/N4/N5.
        AddPC(db, "pc-cap3", "n3", "Isengard", "town", "10,12", capital: true);
        AddPC(db, "pc-cap4", "n4", "Dunhold", "village", "13,11", capital: true);
        AddPC(db, "pc-cap5", "n5", "Rhunhold", "village", "12,12", capital: true);

        // Mercado (base estática: buy/sell/pool).
        AddMarketRow(db, g, "timber", 12, 8, 5000);
        AddMarketRow(db, g, "leather", 8, 5, 6000);
        AddMarketRow(db, g, "bronze", 12, 8, 4000);
        AddMarketRow(db, g, "steel", 14, 9, 3000);
        AddMarketRow(db, g, "mithril", 95, 63, 500);
        AddMarketRow(db, g, "food", 3, 2, 24293);
        AddMarketRow(db, g, "mounts", 22, 15, 2000);

        // Turno 1 abierto.
        db.Turns.Add(new Turn
        {
            Id = "t1", GameId = g, Number = 1, Status = "orders_open",
            Season = "summer", Deadline = DateTime.UtcNow.AddDays(7)
        });
        db.SaveChanges();
        return new World(db, db.Games.First(x => x.Id == g));
    }

    private static void BuildActors(MepbmDbContext db)
    {
        // ── N1 Northern Gondor ──
        AddChar(db, "c-cap", "n1", "Boromir", "commander", "10,10", cmd: 90);
        AddChar(db, "c-cap2", "n1", "Denethor", "commander", "10,10", cmd: 40);
        AddChar(db, "c-cap3", "n1", "Imrahil", "commander", "10,10", cmd: 50);
        AddChar(db, "c-cap4", "n1", "Forlong", "commander", "10,10", cmd: 40);
        AddChar(db, "c-cap5", "n1", "Dervorin", "commander", "10,10", cmd: 40);
        AddChar(db, "c-205", "n1", "AxeBearer", "commander", "10,10", cmd: 40);
        AddChar(db, "c-360a", "n1", "SwordGiver", "commander", "10,10", cmd: 30);
        AddChar(db, "c-360b", "n1", "SwordTaker", "commander", "10,10", cmd: 30);
        AddChar(db, "c-drop", "n1", "Dropper", "commander", "10,10", cmd: 30);
        AddChar(db, "c-boots", "n1", "Bootswalker", "commander", "10,10", cmd: 30);
        AddChar(db, "c-hide", "n1", "Hider", "commander", "10,10", cmd: 30);
        AddChar(db, "c-war", "n1", "Warlord", "commander", "10,10", cmd: 90, armyId: "a-atk");
        AddChar(db, "c-m225", "n1", "Warmage", "mage", "10,10", mag: 40, armyId: "a-atk");
        AddChar(db, "c-wounded", "n1", "Wounded", "commander", "10,10", cmd: 30, hp: 50);
        AddChar(db, "c-v502", "n1", "SpellVictim", "commander", "10,10", cmd: 20);
        AddChar(db, "c-war2", "n1", "WarlordTwo", "commander", "10,10", cmd: 90, armyId: "a-atk2");
        AddChar(db, "c-war3", "n1", "WarlordThree", "commander", "13,10", cmd: 80, armyId: "a-cap");
        AddChar(db, "c-war4", "n1", "WarlordFour", "commander", "14,10", cmd: 80, armyId: "a-sie");
        AddChar(db, "c-des", "n1", "Destroyer", "commander", "10,10", cmd: 80, armyId: "a-des");
        AddChar(db, "c-def", "n1", "Defender", "commander", "10,10", cmd: 70, armyId: "a-def");
        AddChar(db, "c-def2", "n1", "DefenderTwo", "commander", "10,10", cmd: 60, armyId: "a-def");
        AddChar(db, "c-std", "n1", "Stander", "commander", "10,10", cmd: 60, armyId: "a-std");
        AddChar(db, "c-thr", "n1", "Threater", "commander", "10,10", cmd: 80, armyId: "a-thr");
        AddChar(db, "c-free1", "n1", "Freeman", "commander", "10,10", cmd: 40);
        AddChar(db, "c-trA", "n1", "Transferer", "commander", "10,10", cmd: 70, armyId: "a-trA");
        AddChar(db, "c-trB", "n1", "TransfererTwo", "commander", "10,10", cmd: 60, armyId: "a-trA");
        AddChar(db, "c-trC", "n1", "TransfererThree", "commander", "10,10", cmd: 60, armyId: "a-trA");
        AddChar(db, "c-trD", "n1", "TransfererFour", "commander", "10,10", cmd: 60, armyId: "a-trA");
        AddChar(db, "c-trBcmd", "n1", "DestCommander", "commander", "10,10", cmd: 50, armyId: "a-trB");
        AddChar(db, "c-spl", "n1", "Splitter", "commander", "10,10", cmd: 80, armyId: "a-split");
        AddChar(db, "c-disb", "n1", "Disbander", "commander", "10,10", cmd: 30, armyId: "a-disb");
        AddChar(db, "c-ret", "n1", "Retirer", "commander", "10,10", cmd: 60, armyId: "a-ret");
        AddChar(db, "c-mv", "n1", "Mover", "commander", "10,10", cmd: 70, armyId: "a-mv");
        AddChar(db, "c-mv2", "n1", "MoverTwo", "commander", "10,10", cmd: 60, armyId: "a-mv");
        AddChar(db, "c-fm", "n1", "Marcher", "commander", "10,10", cmd: 70, armyId: "a-fm");
        AddChar(db, "c-780a", "n1", "Giver", "commander", "10,10", cmd: 70, armyId: "a-780");
        AddChar(db, "c-780b", "n1", "Receiver", "commander", "10,10", cmd: 50);
        AddChar(db, "c-790c", "n1", "ArmyBoss", "commander", "10,10", cmd: 60, armyId: "a-790");
        AddChar(db, "c-790", "n1", "ArmyLeaver", "commander", "10,10", cmd: 30, armyId: "a-790");
        AddChar(db, "c-785", "n1", "ArmyJoiner", "commander", "10,10", cmd: 30);
        AddChar(db, "c-mk40", "n1", "Machinist", "commander", "10,10", cmd: 40, armyId: "a-mk40");
        AddChar(db, "c-mk44", "n1", "Armourer", "commander", "10,10", cmd: 40, armyId: "a-mk44");
        AddChar(db, "c-mk48", "n1", "Weaponsmith", "commander", "10,10", cmd: 40, armyId: "a-mk48");
        AddChar(db, "c-upw", "n1", "UpgraderW", "commander", "10,10", cmd: 40, armyId: "a-upw");
        AddChar(db, "c-upa", "n1", "UpgraderA", "commander", "10,10", cmd: 40, armyId: "a-upa");
        AddChar(db, "c-r1", "n1", "RecruitOne", "commander", "10,10", cmd: 60, armyId: "a-r1");
        AddChar(db, "c-r2", "n1", "RecruitTwo", "commander", "10,10", cmd: 60, armyId: "a-r2");
        AddChar(db, "c-r3", "n1", "RecruitThree", "commander", "11,10", cmd: 60, armyId: "a-r3");
        AddChar(db, "c-r4", "n1", "RecruitFour", "commander", "11,10", cmd: 60, armyId: "a-r4");
        AddChar(db, "c-r5", "n1", "RecruitFive", "commander", "12,10", cmd: 60, armyId: "a-r5");
        AddChar(db, "c-r6", "n1", "RecruitSix", "commander", "12,10", cmd: 60, armyId: "a-r6");
        AddChar(db, "c-ship1", "n1", "Shipwright", "commander", "10,10", cmd: 30, armyId: "a-sh1");
        AddChar(db, "c-ship2", "n1", "ShipwrightTwo", "commander", "10,10", cmd: 30, armyId: "a-sh2");
        AddChar(db, "c-nvA", "n1", "Admiral", "commander", "10,10", cmd: 60);
        AddChar(db, "c-nvB", "n1", "AdmiralTwo", "commander", "10,10", cmd: 60);
        AddChar(db, "c-anc", "n1", "Anchorer", "commander", "10,10", cmd: 30);
        AddChar(db, "c-anc2", "n1", "AnchorerTwo", "commander", "10,10", cmd: 30);
        AddChar(db, "c-shx", "n1", "ShipMover", "commander", "10,10", cmd: 30);
        AddChar(db, "c-mkt1", "n1", "TraderOne", "commander", "10,10", cmd: 30);
        AddChar(db, "c-mkt2", "n1", "TraderTwo", "commander", "10,10", cmd: 30);
        AddChar(db, "c-dip1", "n1", "Diplomat", "commander", "10,10", cmd: 80);
        AddChar(db, "c-em1", "n1", "EmissaryOne", "emissary", "10,10", ems: 90);
        AddChar(db, "c-em6", "n1", "NamerOne", "commander", "10,10", cmd: 30);
        AddChar(db, "c-em7", "n1", "NamerTwo", "commander", "10,10", cmd: 30);
        AddChar(db, "c-em9", "n1", "EmissaryNine", "emissary", "12,10", ems: 90);
        AddChar(db, "c-em9b", "n1", "EmissaryNineB", "emissary", "11,10", ems: 80);
        AddChar(db, "c-em2", "n1", "EmissaryTwo", "emissary", "12,10", ems: 90);
        AddChar(db, "c-em3", "n1", "EmissaryThree", "emissary", "13,10", ems: 80);
        AddChar(db, "c-em4", "n1", "EmissaryFour", "emissary", "14,10", ems: 90);
        AddChar(db, "c-em5", "n1", "EmissaryFive", "emissary", "13,11", ems: 90);
        AddChar(db, "c-em8", "n1", "EmissaryEight", "emissary", "10,10", ems: 90);
        AddChar(db, "c-em10", "n1", "EmissaryTen", "emissary", "11,10", ems: 90);
        AddChar(db, "c-emlow", "n1", "EmissaryLow", "emissary", "13,11", ems: 1);
        AddChar(db, "c-com1", "n1", "BuilderOne", "commander", "11,10", cmd: 30);
        AddChar(db, "c-com2", "n1", "BuilderTwo", "commander", "14,10", cmd: 30, armyId: "a-br");
        AddArmy(db, "a-br", "n1", "Bridge Army", "14,10", "c-com2", hi: 200);
        AddChar(db, "c-com3", "n1", "BuilderThree", "commander", "12,11", cmd: 30);
        AddChar(db, "c-com4", "n1", "BuilderFour", "commander", "11,12", cmd: 30);
        AddChar(db, "c-ag1", "n1", "AgentOne", "agent", "11,10", agt: 90);
        AddChar(db, "c-ag2", "n1", "AgentTwo", "agent", "11,10", agt: 90);
        AddChar(db, "c-ag12", "n1", "AgentTwelve", "agent", "11,10", agt: 90);
        AddChar(db, "c-ag13", "n1", "AgentThirteen", "agent", "11,10", agt: 90);
        AddChar(db, "c-ag4", "n1", "AgentFour", "agent", "10,10", agt: 90);
        AddChar(db, "c-ally10", "n1", "GuardedAlly", "commander", "10,10", cmd: 20);
        AddChar(db, "c-ag5", "n1", "AgentFive", "commander", "13,10", cmd: 30, agt: 90);
        AddChar(db, "c-ag6", "n1", "AgentSix", "agent", "10,10", agt: 90);
        AddChar(db, "c-ag7", "n1", "AgentSeven", "agent", "10,10", agt: 90);
        AddChar(db, "c-ag8", "n1", "AgentEight", "agent", "11,10", agt: 90);
        AddChar(db, "c-ag9", "n1", "AgentNine", "agent", "11,10", agt: 90);
        AddChar(db, "c-ag10", "n1", "AgentTen", "agent", "11,10", agt: 90);
        AddChar(db, "c-ag11", "n1", "AgentEleven", "commander", "10,10", cmd: 40, agt: 90);
        AddChar(db, "c-aglow", "n1", "AgentLow", "agent", "11,10", agt: 5);
        AddChar(db, "c-825", "n1", "TeleportMage", "mage", "10,10", mag: 30);
        AddChar(db, "c-ring", "n1", "Ringbearer", "mage", "33,23", mag: 30);
        AddChar(db, "c-900", "n1", "FinderMage", "mage", "11,10", mag: 30);
        AddChar(db, "c-705r", "n1", "Researcher", "mage", "10,10", mag: 40);
        AddChar(db, "c-940", "n1", "Loremaster", "mage", "10,10", mag: 90);
        AddChar(db, "c-m1low", "n1", "WeakMage", "mage", "10,10", mag: 1);
        AddChar(db, "c-mlow710", "n1", "WeakMageTwo", "mage", "10,10", mag: 1);
        AddChar(db, "c-m0", "n1", "NoSkillMage", "mage", "12,10", mag: 0);
        AddChar(db, "c-comlow", "n1", "WeakCommander", "commander", "13,10", cmd: 0);
        AddChar(db, "c-870", "n1", "JoinWalker", "commander", "10,10", cmd: 30);
        AddChar(db, "c-870f", "n1", "JoinFailer", "commander", "10,10", cmd: 30);
        AddChar(db, "c-duel", "n1", "Duellist", "commander", "10,10", cmd: 100, mag: 100, agt: 100, cr: 168);
        AddChar(db, "c-ref", "n1", "Refuser", "commander", "10,10", cmd: 30);
        AddChar(db, "c-enc1", "n1", "Encounterer", "commander", "11,10", cmd: 90);
        AddChar(db, "c-enc2", "n1", "Investigator", "agent", "11,10", agt: 90);
        AddChar(db, "c-doomed", "n1", "Doomed", "commander", "10,10", cmd: 20);
        AddChar(db, "c-745", "n1", "Founder", "commander", "10,10", cmd: 40);
        AddChar(db, "c-755", "n1", "CompanyJoiner", "commander", "10,10", cmd: 30);
        AddChar(db, "c-760", "n1", "CompanyLeaver", "commander", "10,10", cmd: 30, companyId: "comp-B");
        AddChar(db, "c-750", "n1", "CompanyEnder", "commander", "10,10", cmd: 30, companyId: "comp-C");
        AddChar(db, "c-820a", "n1", "CompanyMover", "commander", "10,10", cmd: 40, companyId: "comp-A");
        AddChar(db, "c-820b", "n1", "CompanyMate", "commander", "10,10", cmd: 30, companyId: "comp-A");
        AddChar(db, "V1", "n1", "KidnapVictimOne", "commander", "11,10", cmd: 0);
        AddChar(db, "V2", "n1", "KidnapVictimTwo", "commander", "11,10", cmd: 0);
        AddChar(db, "f-cmd", "n1", "FailCommander", "commander", "10,10", cmd: 30);
        AddChar(db, "f-ag", "n1", "FailAgent", "agent", "11,10", agt: 30);
        AddChar(db, "f-em", "n1", "FailEmissary", "emissary", "10,10", ems: 30);
        AddChar(db, "f-mg", "n1", "FailMage", "mage", "10,10", mag: 30);

        // ── N2 Witch-king ──
        AddChar(db, "c-e1", "n2", "OrcBossOne", "commander", "10,10", cmd: 20, armyId: "a-e1");
        AddChar(db, "c-e2", "n2", "OrcBossTwo", "commander", "10,10", cmd: 20, armyId: "a-e2");
        AddChar(db, "c-e3", "n2", "OrcBossThree", "commander", "10,10", cmd: 40, armyId: "a-e3");
        AddChar(db, "c-e4", "n2", "OrcBossFour", "commander", "10,10", cmd: 40, armyId: "a-e4");
        AddChar(db, "c-c330a", "n2", "DarkMage", "mage", "10,10", mag: 90, armyId: "a-e4");
        AddChar(db, "c-vduel", "n2", "DuelVictim", "commander", "10,10", cmd: 0, cr: 0);
        AddChar(db, "c-chal", "n2", "Challenger", "commander", "10,10", cmd: 40);
        AddChar(db, "c-vag", "n2", "VictimAgent", "agent", "11,10", agt: 40);
        AddChar(db, "c-n2ag", "n2", "DoubleTarget", "agent", "11,10", agt: 40);
        AddChar(db, "W1", "n2", "TakenOne", "commander", "11,10", cmd: 0);
        AddChar(db, "W2", "n2", "TakenTwo", "commander", "11,10", cmd: 0);
        AddChar(db, "W3", "n2", "TakenThree", "commander", "11,10", cmd: 0);
        AddChar(db, "W4", "n2", "TakenFour", "commander", "11,10", cmd: 0);
        AddChar(db, "W5", "n2", "TakenFive", "commander", "11,10", cmd: 0);
        AddChar(db, "c-bearer", "n2", "ArtifactBearer", "commander", "11,10", cmd: 20);
        AddChar(db, "c-ag3", "n2", "EnemyAgent", "agent", "11,10", agt: 90);
        AddChar(db, "c-n2guard", "n2", "EnemyGuard", "agent", "11,10", agt: 90);

        // ── N3 White Wizard ──
        AddChar(db, "c-n3m1", "n3", "WhiteMage", "mage", "10,12", mag: 80);
        AddChar(db, "c-n3e2", "n3", "WhiteEmissary", "emissary", "11,10", ems: 40);

        // ── N4 Dunlendings ──
        AddChar(db, "c-n4cap", "n4", "DunBoss", "commander", "13,11", cmd: 30);
        AddChar(db, "c-n4v", "n4", "BribeVictim", "emissary", "10,10", ems: 30);
        AddChar(db, "c-n4poor", "n4", "PoorTrader", "commander", "13,11", cmd: 20);
        AddChar(db, "c-n4poor2", "n4", "PoorTraderTwo", "commander", "13,11", cmd: 20);
        AddChar(db, "c-n4x", "n4", "DoomTester", "commander", "34,23", cmd: 20);
        // Pools de un solo uso para los fallos de submit (evitan el tope de 2).
        for (int i = 0; i < 90; i++)
            AddChar(db, $"fC{i:000}", "n1", $"FailCmd{i:000}", "commander", "10,10", cmd: 30);
        for (int i = 0; i < 24; i++)
            AddChar(db, $"fA{i:00}", "n1", $"FailAgt{i:00}", "agent", "11,10", agt: 30);
        for (int i = 0; i < 20; i++)
            AddChar(db, $"fE{i:00}", "n1", $"FailEmi{i:00}", "emissary", "10,10", ems: 30);
        for (int i = 0; i < 12; i++)
            AddChar(db, $"fN{i:00}", "n4", $"FailDun{i:00}", "commander", "13,11", cmd: 20);

        // ── N5 inactiva ──
        AddChar(db, "c-n5a", "n5", "IdleOne", "commander", "12,12", cmd: 20);
        AddChar(db, "c-n5b", "n5", "IdleTwo", "commander", "12,12", cmd: 20);

        // Ejércitos N1.
        AddArmy(db, "a-atk", "n1", "Attack Army", "10,10", "c-war", hi: 800, ma: 200);
        AddArmy(db, "a-atk2", "n1", "Attack Army Two", "10,10", "c-war2", li: 600, ar: 200);
        AddArmy(db, "a-def", "n1", "Defence Army", "10,10", "c-def", hi: 400);
        AddArmy(db, "a-std", "n1", "Stand Army", "10,10", "c-std", hi: 200);
        AddArmy(db, "a-thr", "n1", "Threat Army", "12,10", "c-thr", hi: 500);
        AddArmy(db, "a-trA", "n1", "Supply Army", "10,10", "c-trA", ma: 400, food: 4000, warMachines: 10, weaponRank: 30, armourRank: 30);
        AddArmy(db, "a-trB", "n1", "Supply Army Two", "10,10", "c-trBcmd", ma: 200, weaponRank: 30, armourRank: 30);
        AddArmy(db, "a-split", "n1", "Split Army", "10,10", "c-spl", hi: 500);
        AddArmy(db, "a-disb", "n1", "Gone Army", "10,10", "c-disb", li: 200);
        AddArmy(db, "a-ret", "n1", "Retire Army", "10,10", "c-ret", hi: 300, ma: 100);
        AddArmy(db, "a-mv", "n1", "March Army", "10,10", "c-mv", hi: 300, food: 4000);
        AddArmy(db, "a-fm", "n1", "Fast Army", "10,10", "c-fm", hi: 300, food: 4000);
        AddArmy(db, "a-780", "n1", "Command Army", "10,10", "c-780a", hi: 300);
        AddArmy(db, "a-790", "n1", "Join Army", "10,10", "c-790c", hi: 200);
        AddArmy(db, "a-mk40", "n1", "Forge Army", "10,10", "c-mk40", hi: 200);
        AddArmy(db, "a-mk44", "n1", "Forge Army Two", "10,10", "c-mk44", hi: 200);
        AddArmy(db, "a-mk48", "n1", "Forge Army Three", "10,10", "c-mk48", hi: 200);
        AddArmy(db, "a-upw", "n1", "Upgrade Army", "10,10", "c-upw", hi: 200, ma: 100, spareW: 10, spareWMat: "steel");
        AddArmy(db, "a-upa", "n1", "Upgrade Army Two", "10,10", "c-upa", hi: 200, ar: 50, spareA: 10, spareAMat: "steel");
        AddArmy(db, "a-r1", "n1", "Recruit Army One", "10,10", "c-r1", ma: 100);
        AddArmy(db, "a-r2", "n1", "Recruit Army Two", "10,10", "c-r2", ma: 100);
        AddArmy(db, "a-r3", "n1", "Recruit Army Three", "11,10", "c-r3", ma: 100);
        AddArmy(db, "a-r4", "n1", "Recruit Army Four", "11,10", "c-r4", ma: 100);
        AddArmy(db, "a-r5", "n1", "Recruit Army Five", "12,10", "c-r5", ma: 100);
        AddArmy(db, "a-r6", "n1", "Recruit Army Six", "12,10", "c-r6", ma: 100);
        AddArmy(db, "a-sh1", "n1", "Yard Army", "10,10", "c-ship1", hi: 100);
        AddArmy(db, "a-sh2", "n1", "Yard Army Two", "10,10", "c-ship2", hi: 100);
        AddArmy(db, "a-cap", "n1", "Capture Army", "13,10", "c-war3", hi: 1500, morale: 80);
        AddArmy(db, "a-sie", "n1", "Siege Army", "14,10", "c-war4", hi: 400);
        AddArmy(db, "a-des", "n1", "Destroy Army", "10,10", "c-des", hi: 1200, morale: 80);
        // Ejércitos N2.
        AddArmy(db, "a-e1", "n2", "Tiny One", "10,10", "c-e1", ma: 20, morale: 30);
        AddArmy(db, "a-e2", "n2", "Tiny Two", "10,10", "c-e2", ma: 20, morale: 30);
        AddArmy(db, "a-e3", "n2", "Scouted Force", "10,10", "c-e3", ma: 100, morale: 40);
        AddArmy(db, "a-e4", "n2", "Dark Force", "10,10", "c-e4", hi: 200, morale: 50);

        // Armadas N1 en 10,10.
        AddNavy(db, "nv-A", "n1", "10,10", 5, 2, "c-nvA");
        AddNavy(db, "nv-B", "n1", "10,10", 4, 2, "c-nvB");
        AddNavy(db, "nv-C", "n1", "10,10", 3, 0, null);
        AddNavy(db, "nv-D", "n1", "10,10", 3, 0, null);
        AddNavy(db, "nv-E", "n1", "10,10", 1, 0, null);

        // Compañías precreadas.
        AddCompany(db, "comp-A", "n1", "Grey Company", "10,10");
        AddCompany(db, "comp-B", "n1", "Blue Company", "10,10");
        AddCompany(db, "comp-C", "n1", "Red Company", "10,10");

        // Hechizos conocidos.
        AddSpell(db, "c-m225", 202);
        AddSpell(db, "c-m225", 4);
        AddSpell(db, "c-c330a", 502);
        AddSpell(db, "c-c330a", 512);
        AddSpell(db, "c-n3m1", 510);
        AddSpell(db, "c-n3m1", 420);
        foreach (var s in new[] { 404, 406, 402, 412, 413, 420 }) AddSpell(db, "c-940", s);
        AddSpell(db, "c-825", 302);
        AddSpell(db, "c-ring", 302);
        AddSpell(db, "c-900", 2);
        AddSpell(db, "c-705r", 6);
        AddSpell(db, "c-705r", 8);
        AddSpell(db, "c-m1low", 302);
        AddSpell(db, "f-mg", 4);
        AddSpell(db, "f-mg", 202);
        AddSpell(db, "f-mg", 302);
        AddSpell(db, "f-mg", 420);
        db.SaveChanges();

        // Artefactos.
        AddArtifact(db, "art-axe", "Durin Axe", "Axe", "n1", "c-205", "10,10", bonus: 750, align: "good");
        AddArtifact(db, "art-swordA", "Sword Alpha", "Sword", "n1", "c-360a", "10,10", bonus: 100);
        AddArtifact(db, "art-swordB", "Sword Beta", "Sword", "n2", "c-bearer", "11,10", bonus: 100);
        AddArtifact(db, "art-boots", "Swift Boots", "Boots", "n1", "c-boots", "10,10");
        AddArtifact(db, "art-mirror", "Far Mirror", "Mirror", "n1", "c-boots", "10,10");
        AddArtifact(db, "art-cloak", "Grey Cloak", "Cloak", "n1", "c-hide", "10,10");
        AddArtifact(db, "art-drop", "Loose Dagger", "Dagger", "n1", "c-drop", "10,10");
        AddArtifact(db, "art-loose1", "Buried Blade", "Dagger", "n1", null, "11,10");
        AddArtifact(db, "art-loose3", "Hidden Blade", "Dagger", "n1", null, "12,10");
        AddArtifact(db, "art-lore", "Seeing Orb", "Orb", "n1", null, "10,10");
        AddArtifact(db, "14", "One Ring", "Ring", "n1", "c-ring", "33,23");

        // Encuentros.
        db.Encounters.Add(new Encounter
        {
            Id = "enc1", GameId = "g1", LocationHex = "11,10", CharacterId = "c-enc1",
            Type = "creature", Description = "A hungry warg", IsResolved = false
        });
        db.Encounters.Add(new Encounter
        {
            Id = "enc2", GameId = "g1", LocationHex = "11,10", CharacterId = "c-enc2",
            Type = "lore", Description = "Old runes", IsResolved = false
        });
        db.SaveChanges();
    }

    // ── Helpers de ejecución ──────────────────────────────────────────────

    private sealed record SubResult(int Status, string? OrderId, string Info);

    private static async Task<SubResult> Submit(MepbmDbContext db, string userId, string charId,
        int code, string pars, string? armyId = null, string? navyId = null)
    {
        var ctl = Controller(db, userId);
        var res = await ctl.Submit("g1",
            new SubmitOrderRequest(charId, code, P(pars), armyId, navyId), null);
        var st = Status(res);
        var body = Body(res);
        string? oid = null;
        if (st == 201 && body.StartsWith("order:"))
            oid = body["order:".Length..];
        return new SubResult(st, oid, body);
    }

    private static async Task<string> ProcessTurn(MepbmDbContext db)
    {
        var open = db.Turns.First(t => t.GameId == "g1" && t.Status == "orders_open");
        await new TurnProcessor(db, new CombatResolver()).ProcessTurnAsync("g1");
        return open.Id;
    }

    private static Order ReadOrder(MepbmDbContext db, string orderId) =>
        db.Orders.First(o => o.Id == orderId);

    // Caso ÉXITO: submit 201 + resolved tras procesar.
    private async Task<string?> Ok(MepbmDbContext db, int turn, string userId, string nation,
        string charId, string charName, int code, string pars, string? armyId = null, string? navyId = null)
    {
        var s = await Submit(db, userId, charId, code, pars, armyId, navyId);
        if (s.Status != 201 || s.OrderId == null)
        {
            _failures.Add($"T{turn} OK-{code} {nation}/{charName} {pars}: submit={s.Status} {s.Info}");
            Sweep(turn, code, "SUCCESS", nation, charName, pars, $"{s.Status}", "SUBMIT-FAIL", s.Info);
            return null;
        }
        return s.OrderId;
    }

    private void ExpectResolved(MepbmDbContext db, int turn, string turnId, int code, string nation,
        string charName, string pars, string orderId, string mustContain = "")
    {
        var o = ReadOrder(db, orderId);
        var ok = ResultSuccess(db, turnId, orderId) ?? (o.Status == "resolved");
        Sweep(turn, code, "SUCCESS", nation, charName, pars, "201", $"{o.Status} ok={ok}", o.Result ?? "");
        // La aserción es el MENSAJE (mustContain): el flag resolved/failed del
        // motor no distingue "tirada fallida" (resolved + texto de fallo).
        if (mustContain != "" && !((o.Result ?? "").Contains(mustContain, StringComparison.OrdinalIgnoreCase)))
            _failures.Add($"T{turn} OK-{code} {nation}/{charName}: falta '{mustContain}' en '{o.Result}' (status={o.Status} ok={ok})");
    }

    // Éxito real según el TurnResult (lo que ve el informe). Algunos resolves
    // dejan Status=resolved con mensaje de fallo (MarkResolved); el flag
    // success del resultado es la fuente de verdad.
    private static bool? ResultSuccess(MepbmDbContext db, string turnId, string orderId)
    {
        try
        {
            var tr = db.TurnResults.FirstOrDefault(r => r.TurnId == turnId);
            if (tr == null) return null;
            using var doc = JsonDocument.Parse(tr.Content);
            if (!doc.RootElement.TryGetProperty("results", out var arr)
                || arr.ValueKind != JsonValueKind.Array) return null;
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Object
                    && el.TryGetProperty("orderId", out var id)
                    && id.GetString() == orderId)
                    return el.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            }
        }
        catch { }
        return null;
    }

    // Caso FALLO: o bien submit != 201, o bien la orden resuelve como failed.
    // Se registra DÓNDE falló para la tabla (submit vs resolve).
    private async Task Fail(MepbmDbContext db, int turn, string userId, string nation,
        string charName, string charId, int code, string pars)
    {
        var s = await Submit(db, userId, charId, code, pars);
        if (s.Status != 201 || s.OrderId == null)
        {
            Sweep(turn, code, "FAIL-SUBMIT", nation, charName, pars, $"{s.Status}", "-", s.Info);
            return;
        }
        _pendingFailChecks.Add((turn, code, nation, charName, pars, s.OrderId));
    }

    private readonly List<(int Turn, int Code, string Nation, string Char, string Pars, string OrderId)> _pendingFailChecks = new();

    private void CheckPendingFails(MepbmDbContext db, string turnId)
    {
        foreach (var (turn, code, nation, ch, pars, oid) in _pendingFailChecks)
        {
            var o = ReadOrder(db, oid);
            var ok = ResultSuccess(db, turnId, oid) ?? (o.Status == "resolved");
            Sweep(turn, code, "FAIL-RESOLVE", nation, ch, pars, "201", $"{o.Status} ok={ok}", o.Result ?? "");
            if (ok)
                _failures.Add($"T{turn} FAIL-{code} {nation}/{ch}: esperaba fallo, fue éxito ({o.Result})");
        }
        _pendingFailChecks.Clear();
    }

    // Diagnóstico por turno: recursos N1/N2 + posiciones clave + mercado.
    private void LogState(MepbmDbContext db, int turn)
    {
        foreach (var nid in new[] { "n1", "n2" })
        {
            var n = db.Nations.First(x => x.Id == nid);
            _sweep.Add($"SWEEP|T{turn}|RES|{n.Name}|gold={n.Gold} timber={n.Timber} food={n.Food} steel={n.Steel} mounts={n.Mounts}");
        }
        var n1n = db.Nations.First(x => x.Id == "n1");
        _sweep.Add($"SWEEP|T{turn}|NAV|n1navies={n1n.Navies.Count}[{string.Join(",", n1n.Navies.Select(v => $"{v.Id}@{v.LocationHex}:{v.Warships}/{v.Transports}/{v.CommanderId}"))}]");
        foreach (var cid in new[] { "W1", "W2", "W3", "W4", "W5", "V1", "V2", "c-ag13", "c-ring" })
        {
            var c = db.Characters.FirstOrDefault(x => x.Id == cid);
            if (c != null)
                _sweep.Add($"SWEEP|T{turn}|POS|{c.Name}|{c.LocationHex} kid={c.IsKidnapped} held={c.HeldByNationId} dead={c.IsDead} army={c.ArmyId}");
        }
        foreach (var pid in new[] { "pc-t3", "pc-f1", "pc-v1", "pc-950", "pc-cap1" })
        {
            var p = db.PopulationCentres.FirstOrDefault(x => x.Id == pid);
            if (p != null)
                _sweep.Add($"SWEEP|T{turn}|PC|{p.Name}|{p.LocationHex} size={p.Size} nat={p.NationId} harb={p.HasHarbour} port={p.HasPort} fort={p.Fortification} cap={p.IsCapital}");
        }
        foreach (var good in new[] { "steel", "timber" })
        {
            var m = db.MarketPrices.FirstOrDefault(x => x.GameId == "g1" && x.Good == good);
            if (m != null)
                _sweep.Add($"SWEEP|T{turn}|MKT|{good}|buy={m.BuyPrice} sell={m.SellPrice} supply={m.Supply}");
        }
    }

    [Fact]
    public async Task Sweep_AllOrders_SuccessAndFailure()
    {
        var db = NewDb();
        if (Live)
            await SetupLiveAsync(db);
        var w = BuildWorld(db);
        BuildActors(db);
        var okIds = new List<(int Code, string Nation, string Char, string Pars, string Oid, string Must)>();
        async Task<string?> OK(int code, string user, string nation, string chId, string chName,
            string pars, string must = "", string? armyId = null, string? navyId = null)
        {
            var oid = await Ok(db, 1, user, nation, chId, chName, code, pars, armyId, navyId);
            if (oid != null) okIds.Add((code, nation, chName, pars, oid, must));
            return oid;
        }

        // ═══ TURNO 1: ÉXITOS ═══
        // N1 Northern Gondor (u1). Orden de envío = orden de resolución.
        await OK(755, "u1", "Northern Gondor", "c-755", "CompanyJoiner", """{"commanderId":"c-820a"}""", "Joined company 'Grey Company'");
        await OK(820, "u1", "Northern Gondor", "c-820a", "CompanyMover", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(300, "u1", "Northern Gondor", "c-cap", "Boromir", """{"newRate":40}""", "Tax rate changed to 40%");
        await OK(725, "u1", "Northern Gondor", "c-cap", "Boromir", """{"name":"Halbarad"}""", "Halbarad for 10000 gold");
        await OK(205, "u1", "Northern Gondor", "c-205", "AxeBearer", """{"artifactId":"art-axe"}""", "Used Durin Axe");
        await OK(810, "u1", "Northern Gondor", "c-205", "AxeBearer", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(360, "u1", "Northern Gondor", "c-360a", "SwordGiver", """{"artifactId":["art-swordA"],"targetId":"c-360b"}""", "Transferred Sword Alpha");
        await OK(810, "u1", "Northern Gondor", "c-360a", "SwordGiver", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(925, "u1", "Northern Gondor", "c-360b", "SwordTaker", """{}""", "Recon of 10,10");
        await OK(810, "u1", "Northern Gondor", "c-360b", "SwordTaker", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(792, "u1", "Northern Gondor", "c-drop", "Dropper", """{"artifactId":["art-drop"]}""", "Dropped Loose Dagger");
        await OK(805, "u1", "Northern Gondor", "c-boots", "Bootswalker", """{"artifactId":"art-boots","destination":"11,10"}""", "Used Swift Boots");
        await OK(935, "u1", "Northern Gondor", "c-boots", "Bootswalker", """{"artifactId":"art-mirror","hex":"12,10"}""", "Used Far Mirror");
        await OK(945, "u1", "Northern Gondor", "c-hide", "Hider", """{"artifactId":"art-cloak"}""", "+10 stealth");
        // El Warmage viaja en a-atk: sus órdenes van ANTES de la 230, que es la
        // batalla de ese ejército (ResolveBattleCharacters da 10% de muerte a
        // pasajeros no comandantes y Random no está sembrado: si la batalla se
        // resuelve antes, a veces muere y 225/120 fallan con "Character is dead").
        // El bonus de hechizo no se mueve: los 225 se recopilan en fase previa.
        await OK(225, "u1", "Northern Gondor", "c-m225", "Warmage", """{"spellId":202}""", "Call Fire");
        await OK(120, "u1", "Northern Gondor", "c-m225", "Warmage", """{"spellId":4,"targetId":"c-wounded"}""", "Heal successful");
        await OK(230, "u1", "Northern Gondor", "c-war", "Warlord", """{"tactic":"ch"}""", "wins");
        await OK(235, "u1", "Northern Gondor", "c-war2", "WarlordTwo", """{"tactic":"fl"}""", "wins");
        await OK(250, "u1", "Northern Gondor", "c-des", "Destroyer", """{"pcId":"pc-d1"}""", "Destroyed");
        await OK(255, "u1", "Northern Gondor", "c-war3", "WarlordThree", """{"pcId":"pc-c1"}""", "Taken Hamlet");
        await OK(810, "u1", "Northern Gondor", "c-war3", "WarlordThree", """{"destination":"12,10"}""", "Reached 12,10");
        await OK(260, "u1", "Northern Gondor", "c-war4", "WarlordFour", """{"pcId":"pc-s1"}""", "Sieged Hamlet");
        await OK(810, "u1", "Northern Gondor", "c-war4", "WarlordFour", """{"destination":"13,10"}""", "Reached 13,10");
        await OK(240, "u1", "Northern Gondor", "c-def", "Defender", """{"tactic":"st"}""", "defending position");
        await OK(840, "u1", "Northern Gondor", "c-def2", "DefenderTwo", """{}""", "standing and defending");
        await OK(810, "u1", "Northern Gondor", "c-def2", "DefenderTwo", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(840, "u1", "Northern Gondor", "c-std", "Stander", """{}""", "standing and defending");
        await OK(498, "u1", "Northern Gondor", "c-thr", "Threater", """{"amount":10,"pcId":"pc-w1"}""", "Threatened Threat Hamlet");
        await OK(810, "u1", "Northern Gondor", "c-thr", "Threater", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(870, "u1", "Northern Gondor", "c-870", "JoinWalker", """{"destination":"12,10"}""", "joined Threat Army");
        await OK(870, "u1", "Northern Gondor", "c-870f", "JoinFailer", """{"destination":"12,11"}""", "no army to join");
        await OK(340, "u1", "Northern Gondor", "c-trA", "Transferer", """{"amount":200}""", "Transferred 200 food to Supply Army");
        await OK(345, "u1", "Northern Gondor", "c-trA", "Transferer", """{"amount":200}""", "to nation reserve");
        await OK(347, "u1", "Northern Gondor", "c-trB", "TransfererTwo", """{"destArmyId":"a-trB","amount":50}""", "Transferred 50 food");
        await OK(349, "u1", "Northern Gondor", "c-trB", "TransfererTwo", """{"destArmyId":"a-trB","amount":5}""", "Transferred 5 war");
        await OK(351, "u1", "Northern Gondor", "c-trC", "TransfererThree", """{"destArmyId":"a-trB","amount":10}""", "Transferred 10 weapon");
        await OK(353, "u1", "Northern Gondor", "c-trC", "TransfererThree", """{"destArmyId":"a-trB","amount":10}""", "Transferred 10 armour");
        await OK(355, "u1", "Northern Gondor", "c-trD", "TransfererFour", """{"destArmyId":"a-trB","amount":200}""", "Transferred 200 troops");
        await OK(435, "u1", "Northern Gondor", "c-trBcmd", "DestCommander", """{}""", "manoeuvres");
        await OK(765, "u1", "Northern Gondor", "c-spl", "Splitter", """{"commanderId":"c-free1"}""", "Split Army");
        await OK(775, "u1", "Northern Gondor", "c-disb", "Disbander", """{}""", "Disbanded army");
        await OK(425, "u1", "Northern Gondor", "c-ret", "Retirer", """{"hi":100,"ma":50}""", "Retired");
        await OK(850, "u1", "Northern Gondor", "c-mv", "Mover", """{"destination":"11,10"}""", "11,10");
        await OK(430, "u1", "Northern Gondor", "c-mv2", "MoverTwo", """{}""", "manoeuvres");
        await OK(860, "u1", "Northern Gondor", "c-fm", "Marcher", """{"destination":"12,10"}""", "12,10");
        await OK(780, "u1", "Northern Gondor", "c-780a", "Giver", """{"targetId":"c-780b"}""", "transferred to Receiver");
        await OK(790, "u1", "Northern Gondor", "c-790", "ArmyLeaver", """{}""", "Left army");
        await OK(785, "u1", "Northern Gondor", "c-785", "ArmyJoiner", """{"commanderId":"c-790c"}""", "Joined army of ArmyBoss");
        await OK(440, "u1", "Northern Gondor", "c-mk40", "Machinist", """{"amount":10}""", "Built 10 war machines");
        await OK(444, "u1", "Northern Gondor", "c-mk44", "Armourer", """{"amount":20,"material":"steel"}""", "Forged 20 steel armour");
        await OK(448, "u1", "Northern Gondor", "c-mk48", "Weaponsmith", """{"amount":20,"material":"bronze"}""", "Forged 20 bronze weapons");
        await OK(370, "u1", "Northern Gondor", "c-upw", "UpgraderW", """{"material":"steel","hi":200,"ma":100}""", "Weapons upgraded to steel");
        await OK(375, "u1", "Northern Gondor", "c-upa", "UpgraderA", """{"material":"steel","hi":200,"ar":50}""", "Armour upgraded to steel");
        await OK(400, "u1", "Northern Gondor", "c-r1", "RecruitOne", """{"amount":20,"weapons":"steel","armour":"steel"}""", "Recruited 20 HeavyCavalry");
        await OK(404, "u1", "Northern Gondor", "c-r2", "RecruitTwo", """{"amount":20,"weapons":"bronze","armour":"leather"}""", "Recruited 20 LightCavalry");
        await OK(408, "u1", "Northern Gondor", "c-r3", "RecruitThree", """{"amount":20,"weapons":"steel","armour":"steel"}""", "Recruited 20 HeavyInfantry");
        await OK(412, "u1", "Northern Gondor", "c-r4", "RecruitFour", """{"amount":20,"weapons":"bronze","armour":"leather"}""", "Recruited 20 LightInfantry");
        await OK(416, "u1", "Northern Gondor", "c-r5", "RecruitFive", """{"amount":20}""", "Recruited 20 Archers");
        await OK(420, "u1", "Northern Gondor", "c-r6", "RecruitSix", """{"amount":20}""", "Recruited 20 MenAtArms");
        await OK(452, "u1", "Northern Gondor", "c-ship1", "Shipwright", """{"amount":2}""", "Built 2 warships");
        await OK(948, "u1", "Northern Gondor", "c-ship1", "Shipwright", """{"resource":"timber","amount":200}""", "Caravan transported 200 timber");
        await OK(456, "u1", "Northern Gondor", "c-ship2", "ShipwrightTwo", """{"amount":2}""", "Built 2 transports");
        await OK(947, "u1", "Northern Gondor", "c-ship2", "ShipwrightTwo", """{"resource":"timber","amount":200}""", "Stockpiled 200 timber");
        await OK(270, "u1", "Northern Gondor", "c-nvA", "Admiral", """{"amount":1}""", "Destroyed 1 warships");
        await OK(275, "u1", "Northern Gondor", "c-nvA", "Admiral", """{"warships":1,"transports":0}""", "Scuttled 1 warships");
        await OK(280, "u1", "Northern Gondor", "c-nvB", "AdmiralTwo", """{"warships":1,"transports":1}""", "Abandoned 1 warships");
        await OK(830, "u1", "Northern Gondor", "c-nvB", "AdmiralTwo", """{"destination":"10,11"}""", "10,11", navyId: "nv-B");
        await OK(310, "u1", "Northern Gondor", "c-mkt1", "TraderOne", """{"product":"steel","amount":100,"price":9}""", "Bid won: bought 100 steel");
        await OK(315, "u1", "Northern Gondor", "c-mkt1", "TraderOne", """{"product":"timber","amount":100}""", "Bought 100 timber");
        await OK(320, "u1", "Northern Gondor", "c-mkt2", "TraderTwo", """{"product":"bronze","amount":100,"price":8}""", "Sold 100 bronze");
        await OK(325, "u1", "Northern Gondor", "c-mkt2", "TraderTwo", """{"product":"leather","percentage":2}""", "Nation sold 3840 leather");
        await OK(180, "u1", "Northern Gondor", "c-dip1", "Diplomat", """{"nationId":"n4"}""", "improved to 10");
        await OK(185, "u1", "Northern Gondor", "c-dip1", "Diplomat", """{"nationId":"n2"}""", "worsened to -11");
        await OK(520, "u1", "Northern Gondor", "c-em1", "EmissaryOne", """{}""", "raised to");
        await OK(725, "u1", "Northern Gondor", "c-em1", "EmissaryOne", """{"name":"Emissaryson"}""", "Emissaryson");
        await OK(728, "u1", "Northern Gondor", "c-em6", "NamerOne", """{"name":"Beregond"}""", "Beregond");
        await OK(734, "u1", "Northern Gondor", "c-em6", "NamerOne", """{"name":"Emisarius"}""", "Emisarius");
        await OK(737, "u1", "Northern Gondor", "c-em7", "NamerTwo", """{"name":"Magenamee"}""", "Magenamee");
        await OK(770, "u1", "Northern Gondor", "c-em7", "NamerTwo", """{"name":"Ithilien Guard","troops":200,"troopType":"MenAtArms","weapons":"steel","armour":"steel","food":100}""", "Hired a");
        await OK(725, "u1", "Northern Gondor", "c-cap2", "Denethor", """{"name":"Thirdborn"}""", "Thirdborn");
        await OK(947, "u1", "Northern Gondor", "c-cap2", "Denethor", """{"resource":"timber","amount":200}""", "Stockpiled 200 timber");
        await OK(960, "u1", "Northern Gondor", "c-cap3", "Imrahil", """{"product":"steel","percentage":10}""", "Requested +10%");
        await OK(470, "u1", "Northern Gondor", "c-cap3", "Imrahil", """{"amount":500,"pcId":"pc-cap1"}""", "Destroyed 500 stores");
        await OK(965, "u1", "Northern Gondor", "c-cap4", "Forlong", """{"product":"timber","percentage":10}""", "Requested -10%");
        await OK(725, "u1", "Northern Gondor", "c-cap4", "Forlong", """{"name":"Fourthborn"}""", "Fourthborn");
        await OK(731, "u1", "Northern Gondor", "c-cap5", "Dervorin", """{"name":"Agentkaa","agent":30}""", "Agentkaa");
        await OK(725, "u1", "Northern Gondor", "c-cap5", "Dervorin", """{"name":"Fifthborn"}""", "Fifthborn");
        await OK(494, "u1", "Northern Gondor", "c-com1", "BuilderOne", """{"level":"2","pcId":"pc-f1"}""", "Fortified Erech to Fort");
        await OK(480, "u1", "Northern Gondor", "c-com1", "BuilderOne", """{"pcId":"pc-f1"}""", "Fortifications removed from Erech");
        await OK(490, "u1", "Northern Gondor", "c-com2", "BuilderTwo", """{"hex":"14,10"}""", "Bridge built at 14,10");
        await OK(460, "u1", "Northern Gondor", "c-com3", "BuilderThree", """{"pcId":"pc-hb"}""", "Harbour removed from Ethring");
        await OK(465, "u1", "Northern Gondor", "c-com4", "BuilderFour", """{"pcId":"pc-pt"}""", "Port removed from Linhir");
        await OK(810, "u1", "Northern Gondor", "c-com4", "BuilderFour", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(615, "u1", "Northern Gondor", "c-ag1", "AgentOne", """{"targetId":"c-vag"}""", "is dead");
        await OK(620, "u1", "Northern Gondor", "c-ag1", "AgentOne", """{"targetId":"W1"}""", "captured");
        await OK(620, "u1", "Northern Gondor", "c-ag2", "AgentTwo", """{"targetId":"W2"}""", "captured");
        await OK(620, "u1", "Northern Gondor", "c-ag2", "AgentTwo", """{"targetId":"W3"}""", "captured");
        await OK(620, "u1", "Northern Gondor", "c-ag12", "AgentTwelve", """{"targetId":"W4"}""", "captured");
        await OK(620, "u1", "Northern Gondor", "c-ag12", "AgentTwelve", """{"targetId":"W5"}""", "captured");
        await OK(605, "u1", "Northern Gondor", "c-ag4", "AgentFour", """{"hex":"10,12"}""", "Guarding location 10,12");
        await OK(610, "u1", "Northern Gondor", "c-ag4", "AgentFour", """{"targetId":"c-ally10"}""", "Guarding GuardedAlly");
        await OK(665, "u1", "Northern Gondor", "c-ag5", "AgentFive", """{"hex":"13,10"}""", "sabotaged");
        await OK(670, "u1", "Northern Gondor", "c-ag6", "AgentSix", """{"hex":"10,10","pcId":"pc-sab"}""", "Sabotaged fortifications");
        await OK(675, "u1", "Northern Gondor", "c-ag6", "AgentSix", """{"hex":"10,10","pcId":"pc-sab"}""", "Sabotaged harbour");
        await OK(680, "u1", "Northern Gondor", "c-ag7", "AgentSeven", """{"hex":"10,10","pcId":"pc-sab","store":"timber","amount":200}""", "Sabotaged production");
        await OK(690, "u1", "Northern Gondor", "c-ag7", "AgentSeven", """{"nationId":"n2","amount":2000}""", "Stole 2000 gold");
        await OK(685, "u1", "Northern Gondor", "c-ag8", "AgentEight", """{"artifactId":"art-swordB"}""", "Stole artifact Sword Beta");
        await OK(905, "u1", "Northern Gondor", "c-ag8", "AgentEight", """{"commanderId":"c-e3"}""", "Scout of OrcBossThree");
        await OK(910, "u1", "Northern Gondor", "c-ag9", "AgentNine", """{"hex":"11,10"}""", "Scout area at 11,10");
        await OK(915, "u1", "Northern Gondor", "c-ag9", "AgentNine", """{"hex":"11,10"}""", "Scout hex at 11,10");
        await OK(920, "u1", "Northern Gondor", "c-ag10", "AgentTen", """{"hex":"11,10"}""", "Scout PC at 11,10");
        await OK(930, "u1", "Northern Gondor", "c-ag10", "AgentTen", """{"hex":"11,10"}""", "Scout chars at 11,10");
        await OK(930, "u1", "Northern Gondor", "c-ag11", "AgentEleven", """{"hex":"10,10"}""", "Scout chars at 10,10");
        await OK(925, "u1", "Northern Gondor", "c-ag11", "AgentEleven", """{}""", "Recon of 10,10");
        await OK(825, "u1", "Northern Gondor", "c-825", "TeleportMage", """{"spellId":302,"destination":"12,10"}""", "moved to 12,10");
        await OK(810, "u1", "Northern Gondor", "c-825", "TeleportMage", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(810, "u1", "Northern Gondor", "c-ring", "Ringbearer", """{"destination":"34,23"}""", "Reached 34,23");
        await OK(900, "u1", "Northern Gondor", "c-900", "FinderMage", """{}""", "Found Buried Blade");
        await OK(700, "u1", "Northern Gondor", "c-900", "FinderMage", """{"spellId":[2]}""", "Forgot Minor Heal");
        await OK(705, "u1", "Northern Gondor", "c-705r", "Researcher", """{"spellId":420}""", "Researched Reveal Character");
        await OK(710, "u1", "Northern Gondor", "c-705r", "Researcher", """{}""", "Apprentice trained");
        await OK(940, "u1", "Northern Gondor", "c-940", "Loremaster", """{"spellId":420,"targetId":"V1"}""", "KidnapVictimOne");
        await OK(940, "u1", "Northern Gondor", "c-940", "Loremaster", """{"spellId":404,"nationId":"n2"}""", "7 centres");
        await OK(535, "u1", "Northern Gondor", "c-em9", "EmissaryNine", """{"pcId":"pc-t3"}""", "Harbour added to Calembel");
        await OK(949, "u1", "Northern Gondor", "c-em9b", "EmissaryNineB", """{"targetId":"c-n3e2","pcId":"pc-t2"}""", "Pelargir");
        await OK(550, "u1", "Northern Gondor", "c-em2", "EmissaryTwo", """{"pcId":"pc-v1"}""", "Improved Calembel to city");
        await OK(565, "u1", "Northern Gondor", "c-em2", "EmissaryTwo", """{"hex":"12,11"}""", "Ethring");
        await OK(552, "u1", "Northern Gondor", "c-em3", "EmissaryThree", """{"name":"Camp Alpha"}""", "Camp Alpha posted at 13,10");
        await OK(580, "u1", "Northern Gondor", "c-em3", "EmissaryThree", """{}""", "False rumours");
        await OK(555, "u1", "Northern Gondor", "c-em4", "EmissaryFour", """{"name":"Camp Beta"}""", "Camp Beta created at 14,10");
        await OK(580, "u1", "Northern Gondor", "c-em4", "EmissaryFour", """{}""", "False rumours");
        await OK(525, "u1", "Northern Gondor", "c-em5", "EmissaryFive", """{"hex":"13,11"}""", "lowered to");
        await OK(585, "u1", "Northern Gondor", "c-em5", "EmissaryFive", """{"hex":"13,11"}""", "Secrets uncovered");
        await OK(505, "u1", "Northern Gondor", "c-em8", "EmissaryEight", """{"targetId":"c-n4v","amount":5000}""", "Bribe successful");
        await OK(580, "u1", "Northern Gondor", "c-em8", "EmissaryEight", """{}""", "False rumours");
        await OK(500, "u1", "Northern Gondor", "c-em10", "EmissaryTen", """{"targetId":"c-n2ag"}""", "Double agent recruited");
        await OK(285, "u1", "Northern Gondor", "c-enc1", "Encounterer", """{}""", "Defeated the creature");
        await OK(810, "u1", "Northern Gondor", "c-enc1", "Encounterer", """{"destination":"12,10"}""", "Reached 12,10");
        await OK(290, "u1", "Northern Gondor", "c-enc2", "Investigator", """{}""", "Learned lore");
        await OK(810, "u1", "Northern Gondor", "c-enc2", "Investigator", """{"destination":"12,10"}""", "Reached 12,10");
        await OK(210, "u1", "Northern Gondor", "c-duel", "Duellist", """{"targetId":"c-vduel"}""", "slain");
        await OK(810, "u1", "Northern Gondor", "c-duel", "Duellist", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(215, "u1", "Northern Gondor", "c-ref", "Refuser", """{}""", "refused");
        await OK(810, "u1", "Northern Gondor", "c-ref", "Refuser", """{"destination":"11,10"}""", "Reached 11,10");
        await OK(740, "u1", "Northern Gondor", "c-doomed", "Doomed", """{}""", "Doomed retired");
        await OK(745, "u1", "Northern Gondor", "c-745", "Founder", """{"name":"Rangers"}""", "Rangers' created");
        await OK(750, "u1", "Northern Gondor", "c-750", "CompanyEnder", """{}""", "disbanded");
        await OK(760, "u1", "Northern Gondor", "c-760", "CompanyLeaver", """{}""", "Left");

        // N2 Witch-king (u2).
        await OK(330, "u2", "Witch-king", "c-c330a", "DarkMage", """{"spellId":502,"targetId":"c-v502"}""", "loses 30 HP");
        await OK(330, "u2", "Witch-king", "c-c330a", "DarkMage", """{"spellId":512,"amount":50}""", "created 50 men-at-arms");
        await OK(620, "u2", "Witch-king", "c-ag3", "EnemyAgent", """{"targetId":"V1"}""", "captured");
        await OK(620, "u2", "Witch-king", "c-ag3", "EnemyAgent", """{"targetId":"V2"}""", "captured");
        await OK(210, "u2", "Witch-king", "c-chal", "Challenger", """{"targetId":"c-ref"}""", "refused");

        // N3 White Wizard (u3).
        await OK(330, "u3", "White Wizard", "c-n3m1", "WhiteMage", """{"spellId":510,"amount":500}""", "created 500 food");
        await OK(705, "u3", "White Wizard", "c-n3m1", "WhiteMage", """{"spellId":408}""", "Researched Perceive Nationality");

        // N4 Dunlendings (u4).
        await OK(175, "u4", "Dunlendings", "c-n4cap", "DunBoss", """{"allegiance":"dark_servants"}""", "dark_servants");

        // ═══ TURNO 1: FALLOS DE SUBMIT ═══
        // Cada caso usa un actor fresco de un solo uso (los rechazos no
        // persisten, pero los submit que sí entran consumirían el tope de 2).
        int _pc = 0, _pa = 0, _pe = 0, _pn = 0;
        async Task NO(int code, string user, string nation, string chId, string chName, string pars)
        {
            string actor = chId, actorName = chName, actorUser = user, actorNation = nation;
            if (chId == "f-cmd") { actor = $"fC{_pc:000}"; actorName = $"FailCmd{_pc:000}"; _pc++; }
            else if (chId == "f-ag") { actor = $"fA{_pa:00}"; actorName = $"FailAgt{_pa:00}"; _pa++; }
            else if (chId == "f-em") { actor = $"fE{_pe:00}"; actorName = $"FailEmi{_pe:00}"; _pe++; }
            else if (chId == "c-n4poor" || chId == "c-n4poor2")
            { actor = $"fN{_pn:00}"; actorName = $"FailDun{_pn:00}"; _pn++; actorUser = "u4"; actorNation = "Dunlendings"; }
            await Fail(db, 1, actorUser, actorNation, actorName, actor, code, pars);
        }
        await NO(175, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"allegiance":"orcos"}""");
        await NO(180, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"nationId":"ZZ"}""");
        await NO(185, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(205, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"artifactId":"art-mirror"}""");
        await NO(210, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"targetId":"c-360b"}""");
        await NO(225, "u1", "Northern Gondor", "f-mg", "FailMage", """{"spellId":302}""");
        await NO(230, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(235, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(240, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(250, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(255, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(260, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(270, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"amount":1}""");
        await NO(275, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"warships":1}""");
        await NO(280, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"warships":1}""");
        await NO(300, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"newRate":5}""");
        await NO(310, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"product":"steel","amount":100,"price":8}""");
        await NO(315, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"product":"iron","amount":100}""");
        await NO(320, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"product":"steel","amount":100,"price":10}""");
        await NO(325, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"product":"steel","percentage":0}""");
        await NO(330, "u1", "Northern Gondor", "f-mg", "FailMage", """{"spellId":999}""");
        await NO(120, "u1", "Northern Gondor", "f-mg", "FailMage", """{"spellId":202}""");
        await NO(340, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":200}""");
        await NO(345, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":200}""");
        await NO(347, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":50}""");
        await NO(349, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":5}""");
        await NO(351, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":10}""");
        await NO(353, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":10}""");
        await NO(355, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":200}""");
        await NO(357, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"warships":0,"transports":0,"navyId":"nv-E"}""");
        await NO(370, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"material":"steel","ar":50}""");
        await NO(375, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"material":"iron"}""");
        await NO(400, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":20,"weapons":"leather","armour":"steel"}""");
        await NO(404, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":0,"weapons":"bronze","armour":"leather"}""");
        await NO(408, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":20,"weapons":"iron","armour":"steel"}""");
        await NO(412, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":20,"weapons":"bronze","armour":"wood"}""");
        await NO(416, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":0}""");
        await NO(420, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":-5}""");
        await NO(425, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"hi":0,"ma":0,"ar":0,"li":0,"lc":0,"hc":0}""");
        await NO(430, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(435, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(440, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":10}""");
        await NO(444, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":20,"material":"Steel"}""");
        await NO(448, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"amount":20,"material":"wood"}""");
        await NO(452, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"amount":2}""");
        await NO(456, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"amount":2}""");
        await NO(460, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"pcId":"pc-cap1"}""");
        await NO(465, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"pcId":"pc-cap4"}""");
        await NO(475, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"hex":"11,10"}""");
        await NO(480, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"pcId":"pc-nope"}""");
        await NO(490, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"hex":"11,10"}""");
        await NO(494, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"level":"5","pcId":"pc-cap1"}""");
        await NO(498, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"pcId":"pc-cap1"}""");
        await NO(552, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"name":"Poor Camp"}""");
        await NO(555, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"name":"Poor Camp Two"}""");
        await NO(560, "u1", "Northern Gondor", "f-em", "FailEmissary", """{}""");
        await NO(565, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"hex":"13,10"}""");
        await NO(580, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(585, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"hex":"11,12"}""");
        await NO(500, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"targetId":"c-em1"}""");
        await NO(505, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"targetId":"c-em1","amount":5000}""");
        await NO(505, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"targetId":"c-n4v","amount":100}""");
        await NO(520, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(525, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"pcId":"pc-cap1"}""");
        await NO(530, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"pcId":"pc-cap1"}""");
        await NO(535, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"pcId":"pc-cap1"}""");
        await NO(550, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"pcId":"pc-cap1"}""");
        await NO(600, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(605, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(610, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(615, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(620, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(625, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(630, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(635, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(640, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(645, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(650, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(655, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"targetId":"c-360b"}""");
        await NO(660, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"targetId":"c-360b","amount":1000}""");
        await NO(665, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"hex":"11,10"}""");
        await NO(670, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"pcId":"pc-cap1"}""");
        await NO(675, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"pcId":"pc-cap1"}""");
        await NO(680, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"pcId":"pc-cap1","store":"timber","amount":200}""");
        await NO(685, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"artifactId":"art-axe"}""");
        await NO(690, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"nationId":"n1","amount":2000}""");
        await NO(700, "u1", "Northern Gondor", "f-mg", "FailMage", """{"spellId":[]}""");
        await NO(705, "u1", "Northern Gondor", "f-mg", "FailMage", """{"spellId":512}""");
        await NO(725, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"name":"Bob"}""");
        await NO(728, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"name":"ThisNameIsWayTooLongForACharacter"}""");
        await NO(731, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"name":"Ab"}""");
        await NO(734, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"name":"X!"}""");
        await NO(737, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"name":"ab"}""");
        await NO(745, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(750, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(755, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"commanderId":"c-360b"}""");
        await NO(760, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(765, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"commanderId":"c-360b"}""");
        await NO(770, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"name":"Bad Army","troops":200,"troopType":"MenAtArms","weapons":"leather","armour":"steel","food":100}""");
        await NO(775, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(780, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"targetId":"c-360b"}""");
        await NO(785, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"commanderId":"c-360b"}""");
        await NO(790, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(792, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"artifactId":[]}""");
        await NO(794, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{}""");
        await NO(796, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"artifactId":["a1","a2","a3","a4","a5","a6","a7"]}""");
        await NO(798, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"navyId":"nv-A"}""");
        await NO(805, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"artifactId":"art-axe","destination":"11,10"}""");
        await NO(810, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"destination":"zzz"}""");
        await NO(820, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"destination":"11,10"}""");
        await NO(830, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"destination":"10,11"}""");
        await NO(850, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"destination":"zzz"}""");
        await NO(860, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"destination":"11,10"}""");
        await NO(905, "u1", "Northern Gondor", "f-ag", "FailAgent", """{"commanderId":"c-360b"}""");
        await NO(910, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"hex":"11,12"}""");
        await NO(915, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"hex":"11,12"}""");
        await NO(920, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"hex":"zzz"}""");
        await NO(930, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"hex":"11,12"}""");
        await NO(840, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(360, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"artifactId":[],"targetId":"c-360b"}""");
        await NO(363, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"targetId":"c-360b"}""");
        await NO(285, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(290, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(935, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"artifactId":"art-boots","hex":"12,10"}""");
        await NO(945, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"artifactId":"art-axe"}""");
        await NO(940, "u1", "Northern Gondor", "f-mg", "FailMage", """{"spellId":202}""");
        await NO(942, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(100, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(947, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"resource":"timber","amount":9000000}""");
        await NO(948, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"resource":"timber","amount":200}""");
        await NO(949, "u1", "Northern Gondor", "f-em", "FailEmissary", """{"targetId":"c-em1"}""");
        await NO(950, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"pcId":"pc-v1"}""");
        await NO(960, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"product":"steel","percentage":20}""");
        await NO(965, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{"product":"iron","percentage":5}""");
        await NO(990, "u1", "Northern Gondor", "f-cmd", "FailCommander", """{}""");
        await NO(990, "u4", "Dunlendings", "c-n4x", "DoomTester", """{}""");

        // ── Procesar turno 1 y verificar éxitos ──
        var t1id = await ProcessTurn(db);
        LogState(db, 1);
        try
        {
            var tr1 = db.TurnResults.First(r => r.TurnId == t1id);
            using var doc = JsonDocument.Parse(tr1.Content);
            var seq = string.Join(",", doc.RootElement.GetProperty("results").EnumerateArray()
                .Select(e => e.TryGetProperty("code", out var c) ? c.GetInt32().ToString() : "?"));
            _sweep.Add($"SWEEP|T1|SEQ|{seq}");
        }
        catch { }
        foreach (var (code, nation, ch, pars, oid, must) in okIds)
            ExpectResolved(db, 1, t1id, code, nation, ch, pars, oid, must);
        CheckPendingFails(db, t1id);
        var n5holds = db.Orders.Count(o => o.TurnId == t1id && o.NationId == "n5" && o.Status == "auto_hold");
        Check(n5holds == 2, "T1 auto_hold N5", $"esperaba 2, hay {n5holds}");
        Sweep(1, 100, "SUCCESS", "Rhun Easterlings", "IdleOne+IdleTwo", "{} auto", "auto", "auto_hold", $"{n5holds} auto_hold generadas");
        var steelBuyT2 = db.MarketPrices.First(m => m.GameId == "g1" && m.Good == "steel").BuyPrice;
        Sweep(1, 960, "SUCCESS", "Northern Gondor", "Imrahil", "steel+10%", "201", "resolved", $"buy T2={steelBuyT2}");
        okIds.Clear();

        // ═══ TURNO 2: CADENAS + FALLOS EN RESOLVE ═══
        async Task<string?> OK2(int code, string user, string nation, string chId, string chName,
            string pars, string must = "")
        {
            var oid = await Ok(db, 2, user, nation, chId, chName, code, pars);
            if (oid != null) okIds.Add((code, nation, chName, pars, oid, must));
            return oid;
        }
        async Task NO2(int code, string user, string nation, string chId, string chName, string pars)
        {
            await Fail(db, 2, user, nation, chName, chId, code, pars);
        }
        // Cadenas de rehenes (secuestrados en T1).
        await OK2(363, "u1", "Northern Gondor", "c-ag1", "AgentOne", """{"targetId":"W1"}""", "Transferred hostage TakenOne");
        await OK2(625, "u1", "Northern Gondor", "c-ag1", "AgentOne", """{"targetId":"W1"}""", "Released TakenOne");
        await OK2(635, "u1", "Northern Gondor", "c-ag2", "AgentTwo", """{"targetId":"W2"}""", "Interrogation successful");
        await OK2(640, "u1", "Northern Gondor", "c-ag2", "AgentTwo", """{"targetId":"W3"}""", "Took custody of TakenThree");
        await OK2(645, "u1", "Northern Gondor", "c-ag12", "AgentTwelve", """{"targetId":"W4"}""", "imprisoned");
        await OK2(650, "u1", "Northern Gondor", "c-ag12", "AgentTwelve", """{"targetId":"W5"}""", "executed");
        await OK2(655, "u1", "Northern Gondor", "c-ag13", "AgentThirteen", """{"targetId":"W2"}""", "Ransom demanded");
        await OK2(630, "u1", "Northern Gondor", "c-ag13", "AgentThirteen", """{"targetId":"V1"}""", "freed");
        await OK2(660, "u1", "Northern Gondor", "c-cap2", "Denethor", """{"targetId":"V2","amount":1000}""", "Ransom offered");
        await OK2(947, "u1", "Northern Gondor", "c-cap2", "Denethor", """{"resource":"timber","amount":200}""", "Stockpiled 200 timber");
        // Cadenas de artefactos/barcos/campamento/puerto.
        await OK2(810, "u1", "Northern Gondor", "c-drop", "Dropper", """{"destination":"10,10"}""", "Reached 10,10");
        await OK2(796, "u1", "Northern Gondor", "c-drop", "Dropper", """{"artifactId":["art-drop"]}""", "Picked up Loose Dagger");
        await OK2(798, "u1", "Northern Gondor", "c-anc2", "AnchorerTwo", """{"navyId":"nv-C"}""", "Took command of navy");
        await OK2(530, "u1", "Northern Gondor", "c-em9", "EmissaryNine", """{"pcId":"pc-t3"}""", "improved to port");
        await OK2(580, "u1", "Northern Gondor", "c-em9", "EmissaryNine", """{}""", "False rumours");
        await OK2(560, "u1", "Northern Gondor", "c-em4", "EmissaryFour", """{"hex":"14,10"}""", "abandoned");
        await OK2(580, "u1", "Northern Gondor", "c-em4", "EmissaryFour", """{}""", "False rumours");
        await OK2(940, "u1", "Northern Gondor", "c-940", "Loremaster", """{"spellId":406,"commanderId":"c-e3"}""", "OrcBossThree's force");
        await OK2(940, "u1", "Northern Gondor", "c-940", "Loremaster", """{"spellId":402,"allegiance":"free_peoples"}""", "Northern Gondor (11 centres");
        // Trasladadas de T1: en el turno grande algo interfiere con la
        // selección de armada (357/794). Aquí van solas para aislarlo.
        await OK2(357, "u1", "Northern Gondor", "c-shx", "ShipMover", """{"warships":2,"transports":0,"navyId":"nv-E"}""", "Transferred 2 warships");
        await OK2(810, "u1", "Northern Gondor", "c-shx", "ShipMover", """{"destination":"11,10"}""", "Reached 11,10");
        await OK2(794, "u1", "Northern Gondor", "c-anc", "Anchorer", """{}""", "Anchored");
        // Guardia + contraespionaje N2 para el robo frustrado.
        await OK2(605, "u2", "Witch-king", "c-n2guard", "EnemyGuard", """{"hex":"11,10"}""", "Guarding location 11,10");
        await OK2(600, "u2", "Witch-king", "c-n2guard", "EnemyGuard", """{}""", "Counter-espionage watch");
        // Tiradas fallidas deterministas (el motor las deja resolved con texto
        // de fallo: se verifica el MENSAJE).
        await OK2(825, "u1", "Northern Gondor", "c-m1low", "WeakMage", """{"spellId":302,"destination":"11,10"}""", "failed");
        await OK2(900, "u1", "Northern Gondor", "c-m0", "NoSkillMage", """{}""", "No artifact found");
        await OK2(585, "u1", "Northern Gondor", "c-emlow", "EmissaryLow", """{"hex":"13,11"}""", "No secrets found");
        await OK2(710, "u1", "Northern Gondor", "c-mlow710", "WeakMageTwo", """{}""", "failed");
        // Fallos duros (MakeResult false): robo frustrado y puente inexistente.
        await NO2(690, "u1", "Northern Gondor", "c-aglow", "AgentLow", """{"nationId":"n2","amount":2000}""");
        await NO2(475, "u1", "Northern Gondor", "c-comlow", "WeakCommander", """{"hex":"13,10"}""");
        await OK2(925, "u1", "Northern Gondor", "c-comlow", "WeakCommander", """{}""", "nothing found");
        await NO2(315, "u4", "Dunlendings", "c-n4poor", "PoorTrader", """{"product":"steel","amount":100}""");
        await NO2(320, "u4", "Dunlendings", "c-n4poor2", "PoorTraderTwo", """{"product":"steel","amount":100,"price":9}""");
        await NO2(500, "u1", "Northern Gondor", "c-em10", "EmissaryTen", """{"targetId":"c-n2ag"}""");
        await NO2(215, "u1", "Northern Gondor", "c-doomed", "Doomed", """{}""");
        await NO2(500, "u1", "Northern Gondor", "c-em10", "EmissaryTen", """{"targetId":"c-n2ag"}""");
        await NO2(215, "u1", "Northern Gondor", "c-doomed", "Doomed", """{}""");

        // ── Procesar turno 2 y verificar ──
        var t2id = await ProcessTurn(db);
        LogState(db, 2);
        foreach (var (code, nation, ch, pars, oid, must) in okIds)
            ExpectResolved(db, 2, t2id, code, nation, ch, pars, oid, must);
        CheckPendingFails(db, t2id);
        okIds.Clear();

        // ═══ TURNO 3: lore restante + capital + anillo (fallo simple) ═══
        LogState(db, 29);
        async Task<string?> OK3(int code, string user, string nation, string chId, string chName,
            string pars, string must = "")
        {
            var oid = await Ok(db, 3, user, nation, chId, chName, code, pars);
            if (oid != null) okIds.Add((code, nation, chName, pars, oid, must));
            return oid;
        }
        await OK3(940, "u1", "Northern Gondor", "c-940", "Loremaster", """{"spellId":412,"artifactId":"art-lore"}""", "Seeing Orb");
        await OK3(940, "u1", "Northern Gondor", "c-940", "Loremaster", """{"spellId":413,"hex":"11,10"}""", "Scry reveals");
        await OK3(950, "u1", "Northern Gondor", "c-cap5", "Dervorin", """{"pcId":"pc-950"}""", "Capital relocated to Dol Amroth");
        var ringSingle = await Submit(db, "u1", "c-ring", 990, """{}""");
        if (ringSingle.Status != 201 || ringSingle.OrderId == null)
        {
            _failures.Add($"T3 990-simple: ni siquiera entró ({ringSingle.Status} {ringSingle.Info})");
            Sweep(3, 990, "FAIL-SUBMIT", "Northern Gondor", "Ringbearer", "{}", $"{ringSingle.Status}", "-", ringSingle.Info);
        }
        else _pendingFailChecks.Add((3, 990, "Northern Gondor", "Ringbearer", "{}", ringSingle.OrderId));

        var t3id = await ProcessTurn(db);
        foreach (var (code, nation, ch, pars, oid, must) in okIds)
            ExpectResolved(db, 3, t3id, code, nation, ch, pars, oid, must);
        CheckPendingFails(db, t3id);
        okIds.Clear();
        Check(db.PopulationCentres.First(p => p.Id == "pc-950").IsCapital, "T3 capital movida", "pc-950 no es capital");

        // ═══ TURNO 4: EL ANILLO (doble 990 = victoria) ═══
        var r1 = await Submit(db, "u1", "c-ring", 990, """{}""");
        var r2 = await Submit(db, "u1", "c-ring", 990, """{}""");
        Check(r1.Status == 201 && r2.Status == 201, "T4 doble 990 entra", $"{r1.Status}/{r2.Status}");
        var t4id = await ProcessTurn(db);
        if (r1.OrderId != null)
        {
            var o1 = ReadOrder(db, r1.OrderId);
            var ok1 = ResultSuccess(db, t4id, r1.OrderId) ?? (o1.Status == "resolved");
            Sweep(4, 990, "SUCCESS", "Northern Gondor", "Ringbearer", "{} x2 (1/2)", "201", $"{o1.Status} ok={ok1}", o1.Result ?? "");
            Check(ok1, "T4 anillo resuelto", $"{o1.Status} {o1.Result}");
        }
        if (r2.OrderId != null)
        {
            var o2 = ReadOrder(db, r2.OrderId);
            var ok2 = ResultSuccess(db, t4id, r2.OrderId) ?? (o2.Status == "resolved");
            Sweep(4, 990, "FAIL-RESOLVE", "Northern Gondor", "Ringbearer", "{} x2 (2/2)", "201", $"{o2.Status} ok={ok2}", o2.Result ?? "");
            Check(!ok2, "T4 segundo 990 ya-dispuesto", $"{o2.Status} {o2.Result}");
        }
        Check(db.Games.First(g => g.Id == "g1").Status == "completed", "T4 partida completada", "sigue activa");

        // ── Volcado SWEEP + veredicto ──
        var path = Path.Combine(Path.GetTempPath(), "orders_sweep.txt");
        File.WriteAllLines(path, _sweep.OrderBy(l => l));
        _output.WriteLine($"SWEEP-LINES: {_sweep.Count} -> {path}");
        foreach (var f in _failures) _output.WriteLine("SWEEP-FAIL: " + f);
        Assert.Empty(_failures);
    }
}
