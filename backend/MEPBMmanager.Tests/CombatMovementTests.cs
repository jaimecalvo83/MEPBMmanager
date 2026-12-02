using MEPBMmanager.Api.Orders;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// Táctica del defensor (240 propia), 870 con ruta real y scry 416 en orden
/// aleatorio. Las batallas sin hechizos ni artefactos son deterministas.
/// </summary>
public class CombatMovementTests
{
    private static Army MakeArmy(string id, string nationId, string hex, int hi, int morale = 50, int ma = 0)
    {
        return new Army
        {
            Id = id, NationId = nationId, Name = "Army " + id, LocationHex = hex,
            HeavyInfantry = hi, MenAtArms = ma, Training = 30, Morale = morale, Food = 2000
        };
    }

    private static Game MakeGame(Nation n1, Nation n2) =>
        new() { Id = "g1", Name = "Test", Status = "active", Nations = new List<Nation> { n1, n2 } };

    private static Nation MakeNation(string id, string name) => new()
    {
        Id = id, GameId = "g1", Name = name, Allegiance = "neutral",
        Gold = 50000, Food = 5000, Timber = 5000, Leather = 2000, Bronze = 2000,
        Steel = 2000, Mithril = 100, Mounts = 2000, TaxRate = 30,
        Armies = new List<Army>(), Characters = new List<Character>(),
        PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
        Relations = new List<NationRelation>()
    };

    private static Character NewChar(string id, string nationId, string name, string hex,
        int cmd = 30, string? armyId = null) => new()
        {
            Id = id, NationId = nationId, Name = name, Type = "commander",
            LocationHex = hex, CommandSkill = cmd, Health = 100, MaxHealth = 100,
            ArmyId = armyId, Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };

    [Fact]
    public void DefenderTactic_RaisesDefenderPower()
    {
        // Atacante testimonial (10 MA) contra defensor intacto (5000 HI):
        // los poderes se calculan sobre supervivientes deterministas.
        static (Army atk, Army def, Game game) Setup()
        {
            var n1 = MakeNation("na", "A");
            var n2 = MakeNation("nb", "B");
            var atk = MakeArmy("a1", "na", "10,10", 0, ma: 10);
            var def = MakeArmy("a2", "nb", "10,10", 5000);
            n1.Armies.Add(atk);
            n2.Armies.Add(def);
            return (atk, def, MakeGame(n1, n2));
        }

        var plain = Setup();
        var withTactic = Setup();
        var resolver = new CombatResolver();
        var noTactic = resolver.ResolveArmyBattle(plain.atk, plain.def, plain.game, "st", null);
        var flanking = resolver.ResolveArmyBattle(withTactic.atk, withTactic.def, withTactic.game, "st", "fl");

        Assert.Equal("defender", noTactic.Winner);
        Assert.Equal("defender", flanking.Winner);
        Assert.True(flanking.DefenderPower > noTactic.DefenderPower);
        Assert.Equal(noTactic.AttackerPower, flanking.AttackerPower);
    }

    private sealed record World(MepbmDbContext Db, Game Game, Nation N1, Nation N2, Turn Turn);

    private static World NewWorld()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new MepbmDbContext(opts);
        var n1 = MakeNation("n1", "Attackers");
        var n2 = MakeNation("n2", "Defenders");
        var game = MakeGame(n1, n2);
        game.HexTiles.Add(new HexTile { Id = "h1", GameId = "g1", Q = 10, R = 10, Terrain = "plains" });
        game.HexTiles.Add(new HexTile { Id = "h2", GameId = "g1", Q = 11, R = 10, Terrain = "plains" });
        var turn = new Turn
        {
            Id = "t1", GameId = "g1", Number = 1, Status = "orders_open",
            Season = "summer", Deadline = DateTime.UtcNow.AddDays(7), Game = game
        };
        game.Turns.Add(turn);
        db.Games.Add(game);
        db.SaveChanges();
        return new World(db, game, n1, n2, turn);
    }

    private static Order NewOrder(World w, Character ch, int code, string pars, Army? army = null)
    {
        return new Order
        {
            Id = Guid.NewGuid().ToString(),
            GameId = w.Game.Id,
            TurnId = w.Turn.Id,
            NationId = ch.NationId,
            Nation = ch.NationId == w.N1.Id ? w.N1 : w.N2,
            CharacterId = ch.Id,
            Character = ch,
            ArmyId = army?.Id ?? ch.ArmyId,
            Army = army,
            Code = code,
            Parameters = pars,
            Status = "pending"
        };
    }

    private static async Task<Order> RunSingle(World w, Order order)
    {
        w.Db.Orders.Add(order);
        await w.Db.SaveChangesAsync();
        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);
        return order;
    }

    [Fact]
    public async Task Attack230_UsesDefender240Tactic()
    {
        var w = NewWorld();
        var a1 = MakeArmy("a1", "n1", "10,10", 1000);
        var a2 = MakeArmy("a2", "n2", "10,10", 1000);
        a2.CommanderId = "c-def";
        w.N1.Armies.Add(a1);
        w.N2.Armies.Add(a2);
        var atk = NewChar("c-atk", "n1", "Attacker", "10,10", armyId: "a1");
        var def = NewChar("c-def", "n2", "Defender", "10,10", armyId: "a2");
        w.N1.Characters.Add(atk);
        w.N2.Characters.Add(def);
        await w.Db.SaveChangesAsync();
        w.Db.Orders.Add(NewOrder(w, def, 240, """{"tactic":"fl"}""", a2));
        await w.Db.SaveChangesAsync();
        var attack = await RunSingle(w, NewOrder(w, atk, 230, """{"tactic":"ch"}""", a1));

        Assert.Equal("resolved", attack.Status);
        Assert.Contains("[defender tactic fl]", attack.Result);
        var defend = w.Db.Orders.First(o => o.Code == 240);
        Assert.Equal("resolved", defend.Status);
    }

    [Fact]
    public async Task Attack230_Without240_NoDefenderTactic()
    {
        var w = NewWorld();
        var a1 = MakeArmy("a1", "n1", "10,10", 1000);
        var a2 = MakeArmy("a2", "n2", "10,10", 1000);
        w.N1.Armies.Add(a1);
        w.N2.Armies.Add(a2);
        var atk = NewChar("c-atk", "n1", "Attacker", "10,10", armyId: "a1");
        w.N1.Characters.Add(atk);
        await w.Db.SaveChangesAsync();

        var attack = await RunSingle(w, NewOrder(w, atk, 230, """{"tactic":"ch"}""", a1));

        Assert.Equal("resolved", attack.Status);
        Assert.DoesNotContain("defender tactic", attack.Result);
    }

    [Fact]
    public async Task Combat225_DefensiveSpellProtectsDefender()
    {
        // Espejo MA400 vs MA400. Con 225+104 (fijo -1000, sin tiradas) ligado al
        // defensor, este sufre menos bajas y el desglose lo muestra.
        static async Task<(int DefCas, string Result)> Run(bool withSpell)
        {
            var w = NewWorld();
            var a1 = MakeArmy("a1", "n1", "10,10", 0, ma: 400);
            var a2 = MakeArmy("a2", "n2", "10,10", 0, ma: 400);
            w.N1.Armies.Add(a1);
            w.N2.Armies.Add(a2);
            var atk = NewChar("c-atk", "n1", "Attacker", "10,10", armyId: "a1");
            var mage = NewChar("c-mag", "n2", "Mage", "10,10", armyId: "a2");
            mage.Type = "mage";
            mage.MageSkill = 60;
            mage.Spells.Add(new Spell { Id = "sp1", CharacterId = "c-mag", SpellId = 104, IsKnown = true });
            w.N1.Characters.Add(atk);
            w.N2.Characters.Add(mage);
            await w.Db.SaveChangesAsync();
            if (withSpell)
            {
                w.Db.Orders.Add(NewOrder(w, mage, 225, """{"spellId":104}""", a2));
                await w.Db.SaveChangesAsync();
            }
            var attack = await RunSingle(w, NewOrder(w, atk, 230, """{"tactic":"ch"}""", a1));
            // Ojo: si el ejército se desbanda sale de la BD; se lee del objeto.
            var total = a2.HeavyCavalry + a2.LightCavalry + a2.HeavyInfantry
                + a2.LightInfantry + a2.Archers + a2.MenAtArms;
            return (400 - total, attack.Result ?? "");
        }

        var plain = await Run(false);
        var warded = await Run(withSpell: true);

        Assert.True(warded.DefCas < plain.DefCas);
        Assert.Contains("-750", warded.Result);
    }

    [Fact]
    public async Task Join870_MovesAlongRoute_AndJoinsAtDestination()
    {
        var w = NewWorld();
        var joined = MakeArmy("a2", "n1", "11,10", 200);
        w.N1.Armies.Add(joined);
        var lone = NewChar("c1", "n1", "Lone", "10,10");
        w.N1.Characters.Add(lone);
        await w.Db.SaveChangesAsync();

        var order = await RunSingle(w, NewOrder(w, lone, 870, """{"destination":"11,10"}"""));

        Assert.Equal("resolved", order.Status);
        Assert.Equal("11,10", lone.LocationHex);
        Assert.Equal("a2", lone.ArmyId);
        Assert.Contains("joined", order.Result);
    }

    [Fact]
    public async Task Join870_UnreachedDestination_NoJoin()
    {
        var w = NewWorld();
        foreach (var (id, q) in new[] { ("h3", 12), ("h4", 13), ("h5", 14), ("h6", 15) })
            w.Game.HexTiles.Add(new HexTile { Id = id, GameId = "g1", Q = q, R = 10, Terrain = "plains" });
        var lone = NewChar("c1", "n1", "Lone", "10,10");
        w.N1.Characters.Add(lone);
        await w.Db.SaveChangesAsync();

        // 5 hexes de llanura (15 MP) superan el presupuesto de 14.
        var order = await RunSingle(w, NewOrder(w, lone, 870, """{"destination":"15,10"}"""));

        Assert.Equal("resolved", order.Status);
        Assert.Equal("14,10", lone.LocationHex);
        Assert.Null(lone.ArmyId);
        Assert.Contains("no army to join", order.Result);
    }

    [Fact]
    public async Task Join870_AlreadyInArmy_Fails()
    {
        var w = NewWorld();
        var a1 = MakeArmy("a1", "n1", "10,10", 200);
        w.N1.Armies.Add(a1);
        var attached = NewChar("c1", "n1", "Attached", "10,10", armyId: "a1");
        w.N1.Characters.Add(attached);
        await w.Db.SaveChangesAsync();

        var order = await RunSingle(w, NewOrder(w, attached, 870, """{"destination":"11,10"}"""));

        Assert.Equal("failed", order.Status);
        Assert.Contains("already in an army", order.Result);
    }

    [Fact]
    public void Validate_870_InArmy_ReportsIt()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var db = new MepbmDbContext(opts);
        var n1 = MakeNation("n1", "Attackers");
        var game = MakeGame(n1, MakeNation("n2", "Defenders"));
        var ch = NewChar("c1", "n1", "Attached", "10,10", armyId: "a1");
        var scope = new EstimateScope(db, new EstimateCtx(game, n1, ch, ch.LocationHex,
            new Dictionary<string, System.Text.Json.JsonElement>(), "en"));

        new OrderEstimateService(db).ValidateEstimateParams(870, scope, new List<OrderFieldSpecDto>());

        Assert.Contains(scope.Errors, e => e.Contains("already in an army"));
    }

    [Fact]
    public async Task Scry416_ListsNearbyCentres()
    {
        var w = NewWorld();
        var mage = NewChar("c1", "n1", "Mage", "10,10");
        mage.Type = "mage";
        mage.MageSkill = 60;
        mage.Spells.Add(new Spell { Id = "sp1", CharacterId = "c1", SpellId = 416, IsKnown = true });
        w.N1.Characters.Add(mage);
        w.N1.PopulationCentres.Add(new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Home", Size = "town", LocationHex = "10,10", Production = 200, Stores = 500 });
        w.N2.PopulationCentres.Add(new PopulationCentre
            { Id = "pc2", NationId = "n2", Name = "Far", Size = "village", LocationHex = "11,10", Production = 100, Stores = 50 });
        await w.Db.SaveChangesAsync();

        var order = await RunSingle(w, NewOrder(w, mage, 940, """{"spellId":416}"""));

        Assert.Equal("resolved", order.Status);
        Assert.Contains("Home", order.Result);
        Assert.Contains("Far", order.Result);
    }
}
