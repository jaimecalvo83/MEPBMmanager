using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// Magia perdida con acceso, interrogatorios que informan, 900 que localiza
/// sin fabricar y 990 que termina la partida. Tiradas deterministas por
/// habilidad extrema (100 siempre supera umbrales ≤ 14, 0 nunca).
/// </summary>
public class MagicAgentsTests
{
    private sealed record World(MepbmDbContext Db, Game Game, Nation N1, Nation N2, Turn Turn);

    private static MepbmDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MepbmDbContext(opts);
    }

    private static Nation NewNation(string id, string name, string allegiance) => new()
    {
        Id = id, GameId = "g1", Name = name, Allegiance = allegiance,
        Gold = 50000, Food = 5000, Timber = 5000, Leather = 2000, Bronze = 2000,
        Steel = 2000, Mithril = 100, Mounts = 2000, TaxRate = 30,
        Armies = new List<Army>(), Characters = new List<Character>(),
        PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
        Relations = new List<NationRelation>()
    };

    private static World NewWorld(string n1Name = "Northmen", string n1Allegiance = "free_peoples")
    {
        var db = NewDb();
        var game = new Game { Id = "g1", Name = "Test Game", Status = "active", CurrentTurn = 1 };
        var n1 = NewNation("n1", n1Name, n1Allegiance);
        var n2 = NewNation("n2", "Foe Nation", "dark_servants");
        game.Nations.Add(n1);
        game.Nations.Add(n2);
        game.HexTiles.Add(new HexTile { Id = "h1", GameId = "g1", Q = 10, R = 10, Terrain = "plains" });
        game.HexTiles.Add(new HexTile { Id = "h2", GameId = "g1", Q = 34, R = 23, Terrain = "mountains" });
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

    private static Character NewChar(string id, string nationId, string name, string hex,
        string type = "agent", int agt = 50) => new()
        {
            Id = id, NationId = nationId, Name = name, Type = type,
            LocationHex = hex, CommandSkill = 30, AgentSkill = agt,
            EmissarySkill = 15, MageSkill = 40, Health = 100, MaxHealth = 100,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };

    private static Order NewOrder(World w, Character ch, int code, string pars) => new()
    {
        Id = Guid.NewGuid().ToString(),
        GameId = w.Game.Id,
        TurnId = w.Turn.Id,
        NationId = ch.NationId,
        Nation = ch.NationId == w.N1.Id ? w.N1 : w.N2,
        CharacterId = ch.Id,
        Character = ch,
        Code = code,
        Parameters = pars,
        Status = "pending"
    };

    private static async Task<Order> RunSingle(World w, Order order)
    {
        w.Db.Orders.Add(order);
        await w.Db.SaveChangesAsync();
        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);
        return order;
    }

    [Fact]
    public async Task Interrogate635_RevealsHostageIntel()
    {
        var w = NewWorld();
        var spy = NewChar("c1", "n1", "Spy", "10,10", agt: 50);
        var hostage = NewChar("c2", "n2", "Captive", "10,10", agt: 20);
        hostage.IsKidnapped = true;
        hostage.HeldByNationId = "n1";
        w.N1.Characters.Add(spy);
        w.N2.Characters.Add(hostage);
        await w.Db.SaveChangesAsync();

        var order = await RunSingle(w, NewOrder(w, spy, 635, """{"targetId":"c2"}"""));

        Assert.Equal("resolved", order.Status);
        Assert.Contains("Captive", order.Result);
        Assert.Contains("Foe Nation", order.Result);
        Assert.Contains("agent 20", order.Result);
        Assert.InRange(spy.AgentSkill, 51, 55);
    }

    [Fact]
    public async Task Interrogate635_Fail_Damages_AndForeignHeld_Rejected()
    {
        var w = NewWorld();
        var rookie = NewChar("c1", "n1", "Rookie", "10,10", agt: 0);
        var hostage = NewChar("c2", "n2", "Captive", "10,10");
        hostage.IsKidnapped = true;
        hostage.HeldByNationId = "n1";
        w.N1.Characters.Add(rookie);
        w.N2.Characters.Add(hostage);
        await w.Db.SaveChangesAsync();

        var fail = await RunSingle(w, NewOrder(w, rookie, 635, """{"targetId":"c2"}"""));
        Assert.Equal("resolved", fail.Status);
        Assert.Contains("uncooperative", fail.Result);
        Assert.Equal(90, hostage.Health);

        var w2 = NewWorld();
        var spy = NewChar("c1", "n1", "Spy", "10,10", agt: 100);
        var others = NewChar("c2", "n2", "Captive", "10,10");
        others.IsKidnapped = true;
        others.HeldByNationId = "n2";
        w2.N1.Characters.Add(spy);
        w2.N2.Characters.Add(others);
        await w2.Db.SaveChangesAsync();

        var rejected = await RunSingle(w2, NewOrder(w2, spy, 635, """{"targetId":"c2"}"""));
        Assert.Equal("failed", rejected.Status);
        Assert.Contains("held by your nation", rejected.Result);
    }

    [Fact]
    public async Task Find900_LocatesLoose_WithoutFabricating()
    {
        var w = NewWorld();
        var mage = NewChar("c1", "n1", "Mage", "10,10", type: "mage", agt: 0);
        mage.MageSkill = 100;
        w.N1.Characters.Add(mage);
        w.Db.Artifacts.Add(new Artifact
            { Id = "a1", NationId = "n2", Name = "Lost Sword", Type = "Sword", LocationHex = "10,10" });
        await w.Db.SaveChangesAsync();
        var before = w.Db.Artifacts.Count();

        var order = await RunSingle(w, NewOrder(w, mage, 900, "{}"));

        Assert.Equal("resolved", order.Status);
        Assert.Contains("Lost Sword", order.Result);
        Assert.Equal(before, w.Db.Artifacts.Count());
        Assert.Equal("c1", w.Db.Artifacts.Single(a => a.Id == "a1").HeldByCharacterId);
    }

    [Fact]
    public async Task Find900_EmptyHex_AndLowMage_Fail()
    {
        var w = NewWorld();
        var mage = NewChar("c1", "n1", "Mage", "10,10", type: "mage", agt: 0);
        mage.MageSkill = 100;
        w.N1.Characters.Add(mage);
        await w.Db.SaveChangesAsync();

        var empty = await RunSingle(w, NewOrder(w, mage, 900, "{}"));
        Assert.Equal("resolved", empty.Status);
        Assert.Contains("No artifact found", empty.Result);
        Assert.Empty(w.Db.Artifacts.ToList());

        var w2 = NewWorld();
        var weak = NewChar("c1", "n1", "Weak", "10,10", type: "mage", agt: 0);
        weak.MageSkill = 0;
        w2.N1.Characters.Add(weak);
        w2.Db.Artifacts.Add(new Artifact
            { Id = "a1", NationId = "n2", Name = "Lost Sword", Type = "Sword", LocationHex = "10,10" });
        await w2.Db.SaveChangesAsync();

        var fail = await RunSingle(w2, NewOrder(w2, weak, 900, "{}"));
        Assert.Contains("No artifact found", fail.Result);
        Assert.Null(w2.Db.Artifacts.Single(a => a.Id == "a1").HeldByCharacterId);
    }

    [Fact]
    public async Task Find900_EnemyHeld_RevealsWithoutTaking()
    {
        var w = NewWorld();
        var mage = NewChar("c1", "n1", "Mage", "10,10", type: "mage", agt: 0);
        mage.MageSkill = 100;
        var holder = NewChar("c2", "n2", "Holder", "10,10");
        w.N1.Characters.Add(mage);
        w.N2.Characters.Add(holder);
        w.Db.Artifacts.Add(new Artifact
            { Id = "a1", NationId = "n2", Name = "Kept Ring", Type = "Ring", LocationHex = "10,10", HeldByCharacterId = "c2" });
        await w.Db.SaveChangesAsync();

        var order = await RunSingle(w, NewOrder(w, mage, 900, "{}"));

        Assert.Equal("resolved", order.Status);
        Assert.Contains("Kept Ring", order.Result);
        Assert.Contains("Holder", order.Result);
        Assert.Equal("c2", w.Db.Artifacts.Single(a => a.Id == "a1").HeldByCharacterId);
    }

    [Fact]
    public async Task OneRing990_SingleWield_Fails()
    {
        var w = NewWorld();
        var bearer = NewChar("c1", "n1", "Bearer", "34,23", type: "mage", agt: 0);
        w.N1.Characters.Add(bearer);
        w.Db.Artifacts.Add(new Artifact
            { Id = "14", NationId = "n1", Name = "The One Ring", Type = "Ring", LocationHex = "34,23", HeldByCharacterId = "c1" });
        await w.Db.SaveChangesAsync();

        var order = await RunSingle(w, NewOrder(w, bearer, 990, "{}"));

        Assert.Equal("failed", order.Status);
        Assert.Contains("twice", order.Result);
        Assert.Equal("active", w.Game.Status);
    }

    [Fact]
    public async Task OneRing990_DoubleWield_CompletesGame()
    {
        var w = NewWorld();
        var bearer = NewChar("c1", "n1", "Bearer", "34,23", type: "mage", agt: 0);
        w.N1.Characters.Add(bearer);
        w.Db.Artifacts.Add(new Artifact
            { Id = "14", NationId = "n1", Name = "The One Ring", Type = "Ring", LocationHex = "34,23", HeldByCharacterId = "c1" });
        await w.Db.SaveChangesAsync();
        w.Db.Orders.Add(NewOrder(w, bearer, 990, "{}"));
        await w.Db.SaveChangesAsync();

        var second = await RunSingle(w, NewOrder(w, bearer, 990, "{}"));

        Assert.Equal("completed", w.Game.Status);
        Assert.DoesNotContain("14", w.Db.Artifacts.Select(a => a.Id).ToList());
        Assert.True(w.Db.GameEvents.Any(e => e.Type == "one_ring"));
        var first = w.Db.Orders.First(o => o.Id != second.Id && o.Code == 990);
        Assert.Equal("resolved", first.Status);
        Assert.Contains("Mount Doom", first.Result);
        Assert.Equal("failed", second.Status);
        Assert.Contains("already disposed", second.Result);
    }

    [Fact]
    public async Task OneRing990_Evil_GoesToSauron_NeutralRefused()
    {
        var evil = NewWorld("Dog Lord", "dark_servants");
        var bearer = NewChar("c1", "n1", "Bearer", "34,23", type: "mage", agt: 0);
        evil.N1.Characters.Add(bearer);
        evil.Db.Artifacts.Add(new Artifact
            { Id = "14", NationId = "n1", Name = "The One Ring", Type = "Ring", LocationHex = "34,23", HeldByCharacterId = "c1" });
        await evil.Db.SaveChangesAsync();
        evil.Db.Orders.Add(NewOrder(evil, bearer, 990, "{}"));
        await evil.Db.SaveChangesAsync();

        await RunSingle(evil, NewOrder(evil, bearer, 990, "{}"));

        Assert.Equal("completed", evil.Game.Status);
        Assert.Contains(evil.Db.Orders.Where(o => o.Code == 990).Select(o => o.Result).ToList(),
            r => r.Contains("Sauron"));

        var neutral = NewWorld("White Wizard", "neutral");
        var bearer2 = NewChar("c1", "n1", "Bearer", "34,23", type: "mage", agt: 0);
        neutral.N1.Characters.Add(bearer2);
        await neutral.Db.SaveChangesAsync();

        var refused = await RunSingle(neutral, NewOrder(neutral, bearer2, 990, "{}"));
        Assert.Equal("failed", refused.Status);
    }

    [Fact]
    public async Task Research705_LostSpells_NeedGrantedAccess()
    {
        // White Wizard aprende 510; Blind Sorcerer 502; Dwarves ni 502.
        var white = NewWorld("White Wizard", "neutral");
        var mage = NewChar("c1", "n1", "Mage", "10,10", type: "mage", agt: 0);
        mage.MageSkill = 60;
        white.N1.Characters.Add(mage);
        white.N1.PopulationCentres.Add(new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Home", Size = "town", LocationHex = "10,10" });
        await white.Db.SaveChangesAsync();

        var learned = await RunSingle(white, NewOrder(white, mage, 705, """{"spellId":510}"""));
        Assert.Equal("resolved", learned.Status);
        Assert.True(mage.Spells.Any(s => s.SpellId == 510 && s.IsKnown && !s.IsLost));

        var dark = NewWorld("Blind Sorcerer", "dark_servants");
        var mage2 = NewChar("c1", "n1", "Mage", "10,10", type: "mage", agt: 0);
        mage2.MageSkill = 60;
        dark.N1.Characters.Add(mage2);
        dark.N1.PopulationCentres.Add(new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Home", Size = "town", LocationHex = "10,10" });
        await dark.Db.SaveChangesAsync();

        var learned2 = await RunSingle(dark, NewOrder(dark, mage2, 705, """{"spellId":502}"""));
        Assert.Equal("resolved", learned2.Status);

        var dwarf = NewWorld("Dwarves", "free_peoples");
        var mage3 = NewChar("c1", "n1", "Mage", "10,10", type: "mage", agt: 0);
        mage3.MageSkill = 60;
        dwarf.N1.Characters.Add(mage3);
        dwarf.N1.PopulationCentres.Add(new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Home", Size = "town", LocationHex = "10,10" });
        await dwarf.Db.SaveChangesAsync();

        var denied = await RunSingle(dwarf, NewOrder(dwarf, mage3, 705, """{"spellId":502}"""));
        Assert.Equal("failed", denied.Status);
        Assert.Contains("not available", denied.Result);
    }

    [Fact]
    public async Task Cast330_LostWithAccess_Resolves()
    {
        var w = NewWorld("White Wizard", "neutral");
        var mage = NewChar("c1", "n1", "Mage", "10,10", type: "mage", agt: 0);
        mage.MageSkill = 100;
        mage.Spells.Add(new Spell { Id = "sp1", CharacterId = "c1", SpellId = 510, IsKnown = true, IsLost = false });
        w.N1.Characters.Add(mage);
        await w.Db.SaveChangesAsync();
        var foodBefore = w.N1.Food;

        var order = await RunSingle(w, NewOrder(w, mage, 330, """{"spellId":510}"""));

        Assert.Equal("resolved", order.Status);
        Assert.True(w.N1.Food > foodBefore);
    }
}
