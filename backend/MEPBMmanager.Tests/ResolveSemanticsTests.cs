using MEPBMmanager.Api.Orders;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// Semántica real del resolve para las órdenes que eran genéricas o stubs:
/// 925/910/915 informan, 600 vigila y penaliza, 580 cubre y 585 destapa,
/// 357 mueve buques, 794 fondea y 935 revela. Tiradas deterministas por
/// habilidad extrema (100 siempre supera, 0 nunca).
/// </summary>
public class ResolveSemanticsTests
{
    private sealed record World(
        MepbmDbContext Db, Game Game, Nation N1, Nation N2, Turn Turn);

    private static MepbmDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MepbmDbContext(opts);
    }

    private static Character NewChar(string id, string nationId, string name, string hex,
        string type = "commander", int cmd = 10, int agt = 0, int ems = 0, int mag = 0)
    {
        return new Character
        {
            Id = id, NationId = nationId, Name = name, Type = type,
            LocationHex = hex, CommandSkill = cmd, AgentSkill = agt,
            EmissarySkill = ems, MageSkill = mag, Health = 100, MaxHealth = 100,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
    }

    private static World NewWorld()
    {
        var db = NewDb();
        var game = new Game { Id = "g1", Name = "Test Game", Status = "active", CurrentTurn = 1 };
        Nation NewNation(string id, string name, string allegiance) => new()
        {
            Id = id, GameId = "g1", Name = name, Allegiance = allegiance,
            Gold = 50000, Food = 5000, Timber = 5000, Leather = 2000, Bronze = 2000,
            Steel = 2000, Mithril = 100, Mounts = 2000, TaxRate = 30,
            Armies = new List<Army>(), Characters = new List<Character>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>()
        };
        var n1 = NewNation("n1", "Scouts", "neutral");
        var n2 = NewNation("n2", "Foe Nation", "dark_servants");
        game.Nations.Add(n1);
        game.Nations.Add(n2);
        game.HexTiles.Add(new HexTile { Id = "h1", GameId = "g1", Q = 10, R = 10, Terrain = "plains" });
        game.HexTiles.Add(new HexTile { Id = "h2", GameId = "g1", Q = 11, R = 10, Terrain = "forest" });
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

    private static Order NewOrder(World w, Character ch, int code, string pars)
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
    public async Task Recon925_ReportsForeignForces_OrNothing()
    {
        var w = NewWorld();
        w.N2.Armies.Add(new Army
        {
            Id = "a2", NationId = "n2", Name = "Foe Army", LocationHex = "10,10",
            MenAtArms = 100, Morale = 40, Food = 500
        });
        w.N2.PopulationCentres.Add(new PopulationCentre
        {
            Id = "pc2", NationId = "n2", Name = "Foe Town", Size = "town",
            LocationHex = "10,10", Loyalty = 50
        });
        var scout = NewChar("c1", "n1", "Scout", "10,10", cmd: 100);
        var blind = NewChar("c2", "n1", "Blind", "10,10", cmd: 0, agt: 0);
        w.N1.Characters.Add(scout);
        w.N1.Characters.Add(blind);
        await w.Db.SaveChangesAsync();

        var ok = await RunSingle(w, NewOrder(w, scout, 925, "{}"));
        Assert.Equal("resolved", ok.Status);
        Assert.Contains("Foe Army", ok.Result);
        Assert.Contains("Foe Town", ok.Result);

        // Mundo aparte: sin habilidad nunca ve nada.
        var w2 = NewWorld();
        var blind2 = NewChar("c9", "n1", "Blind", "10,10", cmd: 0, agt: 0);
        w2.N1.Characters.Add(blind2);
        await w2.Db.SaveChangesAsync();
        var fail = await RunSingle(w2, NewOrder(w2, blind2, 925, "{}"));
        Assert.Contains("nothing found", fail.Result);
    }

    [Fact]
    public async Task Scout910And915_ReportCombinedIntel()
    {
        foreach (var code in new[] { 910, 915 })
        {
            var w = NewWorld();
            w.N2.Characters.Add(NewChar("c-foe", "n2", "Foe Agent", "10,10", type: "agent", agt: 20));
            var scout = NewChar("c1", "n1", "Scout", "10,10", agt: 100);
            w.N1.Characters.Add(scout);
            await w.Db.SaveChangesAsync();

            var ok = await RunSingle(w, NewOrder(w, scout, code, """{"hex":"10,10"}"""));
            Assert.Equal("resolved", ok.Status);
            Assert.Contains("Foe Agent", ok.Result);
        }
    }

    [Fact]
    public async Task CounterEspionage600_SpotsAgent_AndGuardsHex()
    {
        // Sin guardia: asesino 11 + d6 >= 12 siempre mata.
        var open = NewWorld();
        var victim = NewChar("v", "n1", "Victim", "10,10");
        var killer = NewChar("k", "n2", "Killer", "10,10", type: "agent", agt: 11);
        open.N1.Characters.Add(victim);
        open.N2.Characters.Add(killer);
        await open.Db.SaveChangesAsync();
        var kill = await RunSingle(open, NewOrder(open, killer, 615, """{"targetId":"v"}"""));
        Assert.Contains("succeeded", kill.Result);

        // Con guardia 600 previa: 11 + d6 - 10 <= 7 < 12 siempre falla.
        var guarded = NewWorld();
        var victim2 = NewChar("v", "n1", "Victim", "10,10");
        var watcher = NewChar("w", "n1", "Watcher", "10,10", type: "agent", agt: 100);
        var foeSpy = NewChar("s", "n2", "Foe Spy", "10,10", type: "agent", agt: 20);
        var killer2 = NewChar("k", "n2", "Killer", "10,10", type: "agent", agt: 11);
        guarded.N1.Characters.Add(victim2);
        guarded.N1.Characters.Add(watcher);
        guarded.N2.Characters.Add(foeSpy);
        guarded.N2.Characters.Add(killer2);
        await guarded.Db.SaveChangesAsync();
        guarded.Db.Orders.Add(NewOrder(guarded, watcher, 600, "{}"));
        await guarded.Db.SaveChangesAsync();
        var kill2 = await RunSingle(guarded, NewOrder(guarded, killer2, 615, """{"targetId":"v"}"""));

        var watch = guarded.Db.Orders.First(o => o.Code == 600);
        Assert.Contains("Foe Spy", watch.Result);
        Assert.Contains("counter-espionage -10", kill2.Result);
        Assert.False(victim2.IsDead);
    }

    [Fact]
    public async Task Rumours580_ShieldsNation_FromUncover585()
    {
        // Sin cobertura: la 585 lista los dos PCs extranjeros (ciudad primero).
        var open = NewWorld();
        open.N2.PopulationCentres.Add(new PopulationCentre
            { Id = "pc-city", NationId = "n2", Name = "Dark City", Size = "city", LocationHex = "11,10", Loyalty = 60 });
        open.N2.PopulationCentres.Add(new PopulationCentre
            { Id = "pc-town", NationId = "n2", Name = "Dark Town", Size = "town", LocationHex = "11,10", Loyalty = 60 });
        var seeker = NewChar("c1", "n1", "Seeker", "10,10", type: "emissary", ems: 100);
        open.N1.Characters.Add(seeker);
        await open.Db.SaveChangesAsync();
        var plain = await RunSingle(open, NewOrder(open, seeker, 585, "{}"));
        Assert.Contains("Dark City", plain.Result);
        Assert.Contains("Dark Town", plain.Result);

        // Con 580 previa (emitida DESPUÉS en la lista: la fase la adelanta):
        // el secreto par (Dark City) sale falso, el impar real.
        var covered = NewWorld();
        covered.N2.PopulationCentres.Add(new PopulationCentre
            { Id = "pc-city", NationId = "n2", Name = "Dark City", Size = "city", LocationHex = "11,10", Loyalty = 60 });
        covered.N2.PopulationCentres.Add(new PopulationCentre
            { Id = "pc-town", NationId = "n2", Name = "Dark Town", Size = "town", LocationHex = "11,10", Loyalty = 60 });
        var seeker2 = NewChar("c1", "n1", "Seeker", "10,10", type: "emissary", ems: 100);
        var liar = NewChar("c2", "n2", "Liar", "11,10", type: "emissary", ems: 10);
        covered.N1.Characters.Add(seeker2);
        covered.N2.Characters.Add(liar);
        await covered.Db.SaveChangesAsync();
        covered.Db.Orders.Add(NewOrder(covered, seeker2, 585, "{}"));
        await covered.Db.SaveChangesAsync();
        await RunSingle(covered, NewOrder(covered, liar, 580, "{}"));

        var cover = covered.Db.Orders.First(o => o.Code == 580);
        Assert.Contains("False rumours", cover.Result);
        var uncover = covered.Db.Orders.First(o => o.Code == 585);
        Assert.DoesNotContain("Dark City", uncover.Result);
        Assert.Contains("Dark Town", uncover.Result);
        Assert.Contains("Rumours of", uncover.Result);
    }

    [Fact]
    public async Task Uncover585_FocusesOnForeignPcNation()
    {
        var w = NewWorld();
        w.N2.PopulationCentres.Add(new PopulationCentre
            { Id = "pc2", NationId = "n2", Name = "Foe Town", Size = "town", LocationHex = "10,10", Loyalty = 60 });
        var seeker = NewChar("c1", "n1", "Seeker", "10,10", type: "emissary", ems: 100);
        w.N1.Characters.Add(seeker);
        await w.Db.SaveChangesAsync();

        var ok = await RunSingle(w, NewOrder(w, seeker, 585, """{"hex":"10,10"}"""));
        Assert.Contains("Foe Town", ok.Result);
    }

    [Fact]
    public async Task Transfer357_MovesShipsBetweenOwnNavies()
    {
        var w = NewWorld();
        var boss = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(boss);
        w.N1.Navies.Add(new Navy { Id = "v1", NationId = "n1", LocationHex = "10,10", CommanderId = "c1", Warships = 5, Transports = 3 });
        w.N1.Navies.Add(new Navy { Id = "v2", NationId = "n1", LocationHex = "10,10", Warships = 0, Transports = 0 });
        w.N1.Navies.Add(new Navy { Id = "v3", NationId = "n1", LocationHex = "11,10", Warships = 1, Transports = 1 });
        await w.Db.SaveChangesAsync();

        var ok = await RunSingle(w, NewOrder(w, boss, 357, """{"warships":2,"transports":1,"navyId":"v2"}"""));
        Assert.Equal("resolved", ok.Status);
        Assert.Contains("Transferred 2 warships and 1 transports", ok.Result);
        Assert.Equal(3, w.N1.Navies.First(v => v.Id == "v1").Warships);
        Assert.Equal(2, w.N1.Navies.First(v => v.Id == "v2").Warships);

        var w2 = NewWorld();
        var boss2 = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w2.N1.Characters.Add(boss2);
        w2.N1.Navies.Add(new Navy { Id = "v1", NationId = "n1", LocationHex = "10,10", Warships = 5, Transports = 3 });
        w2.N1.Navies.Add(new Navy { Id = "v3", NationId = "n1", LocationHex = "11,10", Warships = 1, Transports = 1 });
        await w2.Db.SaveChangesAsync();
        var far = await RunSingle(w2, NewOrder(w2, boss2, 357, """{"warships":1,"navyId":"v3"}"""));
        Assert.Equal("failed", far.Status);
        Assert.Contains("same hex", far.Result);
    }

    [Fact]
    public async Task Anchor794_NeedsOwnPort()
    {
        var w = NewWorld();
        var boss = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(boss);
        w.N1.Navies.Add(new Navy { Id = "v1", NationId = "n1", LocationHex = "10,10", CommanderId = "c1", Warships = 2 });
        w.N1.PopulationCentres.Add(new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Port", Size = "town", LocationHex = "10,10", HasPort = true });
        await w.Db.SaveChangesAsync();

        var ok = await RunSingle(w, NewOrder(w, boss, 794, "{}"));
        Assert.Equal("resolved", ok.Status);
        Assert.Contains("Anchored 2 warships", ok.Result);
        Assert.Null(w.N1.Navies.First(v => v.Id == "v1").CommanderId);

        var w2 = NewWorld();
        var boss2 = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w2.N1.Characters.Add(boss2);
        w2.N1.Navies.Add(new Navy { Id = "v1", NationId = "n1", LocationHex = "10,10", CommanderId = "c1", Warships = 2 });
        w2.N1.PopulationCentres.Add(new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Inland", Size = "town", LocationHex = "10,10" });
        await w2.Db.SaveChangesAsync();
        var inland = await RunSingle(w2, NewOrder(w2, boss2, 794, "{}"));
        Assert.Equal("failed", inland.Status);
    }

    [Fact]
    public async Task Scry935_RevealsHex()
    {
        var w = NewWorld();
        var mage = NewChar("c1", "n1", "Mage", "10,10", type: "mage", mag: 20);
        w.N1.Characters.Add(mage);
        w.N1.PopulationCentres.Add(new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Home", Size = "town", LocationHex = "10,10" });
        w.N2.PopulationCentres.Add(new PopulationCentre
            { Id = "pc2", NationId = "n2", Name = "Foe Town", Size = "town", LocationHex = "11,10", Loyalty = 60 });
        w.N2.Navies.Add(new Navy { Id = "v9", NationId = "n2", LocationHex = "11,10", Warships = 4, Transports = 1 });
        var orb = new Artifact
        {
            Id = "art1", NationId = "n1", Name = "Orb", Type = "Orb",
            LocationHex = "10,10", HeldByCharacterId = "c1"
        };
        w.Db.Artifacts.Add(orb);
        await w.Db.SaveChangesAsync();

        var ok = await RunSingle(w, NewOrder(w, mage, 935, """{"artifactId":"art1","hex":"11,10"}"""));
        Assert.Equal("resolved", ok.Status);
        Assert.Contains("forest", ok.Result);
        Assert.Contains("Foe Town", ok.Result);
        Assert.Contains("4 warships", ok.Result);
    }

    [Fact]
    public void Eligible_357_580_585_NoLongerBlocked()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var w = NewWorld();
        var cmd = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        var emi = NewChar("c2", "n1", "Emi", "10,10", type: "emissary", ems: 10);

        foreach (var (ch, code) in new[] { (cmd, 357), (emi, 580), (emi, 585) })
        {
            var def = Domain.Constants.OrderDefinitions.Orders.First(o => o.Code == code);
            var (ok, reason) = svc.CheckEligible(ch, def, w.N1, commandsNavy: false, lang: "en");
            Assert.True(ok, $"{code}: {reason}");
        }
    }
}
