using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// Mercado vivo y logística con origen: las filas MarketPrice se siembran al
/// arrancar y cristalizan POR/PUR cada turno (precios entre turnos, no
/// estáticos); 960/965 aplican al turno siguiente; 947/948 mueven de la
/// reserva a Stores (nada sale de la nada); 798 toma el mando sin crear.
/// </summary>
public class MarketEvolutionTests
{
    private sealed record World(MepbmDbContext Db, Game Game, Nation N1, Nation N2);

    private static MepbmDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MepbmDbContext(opts);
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
        var n1 = NewNation("n1", "Traders", "neutral");
        var n2 = NewNation("n2", "Friends", "neutral");
        game.Nations.Add(n1);
        game.Nations.Add(n2);
        db.Games.Add(game);
        db.SaveChanges();
        return new World(db, game, n1, n2);
    }

    private static Character NewChar(string id, string nationId, string name, string hex,
        string type = "commander", int cmd = 10) => new()
        {
            Id = id, NationId = nationId, Name = name, Type = type,
            LocationHex = hex, CommandSkill = cmd, Health = 100, MaxHealth = 100,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };

    private static Order NewOrder(World w, Character ch, Turn turn, int code, string pars) => new()
    {
        Id = Guid.NewGuid().ToString(),
        GameId = w.Game.Id,
        TurnId = turn.Id,
        NationId = ch.NationId,
        Nation = ch.NationId == w.N1.Id ? w.N1 : w.N2,
        CharacterId = ch.Id,
        Character = ch,
        Code = code,
        Parameters = pars,
        Status = "pending"
    };

    private static Turn OpenTurn(World w, int number, string id = "t-open")
    {
        var turn = new Turn
        {
            Id = id, GameId = w.Game.Id, Number = number,
            Status = "orders_open", Season = "summer", Deadline = DateTime.UtcNow.AddDays(7), Game = w.Game,
        };
        w.Game.Turns.Add(turn);
        w.Db.SaveChanges();
        return turn;
    }

    [Fact]
    public async Task ProcessTurn_SeedsRows_AndEvolvesPrices()
    {
        var w = NewWorld();
        var ch = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(ch);
        var turn = OpenTurn(w, 1);
        // Venta gorda de timber: la oferta sube y el precio del turno baja.
        w.Db.Orders.Add(NewOrder(w, ch, turn, 320, """{"product":"timber","amount":1000}"""));
        await w.Db.SaveChangesAsync();

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);

        var timber = w.Db.MarketPrices.Single(mp => mp.GameId == "g1" && mp.Good == "timber");
        Assert.Equal(7, w.Db.MarketPrices.Count(mp => mp.GameId == "g1"));
        Assert.True(timber.Supply > 5000, $"supply {timber.Supply} should grow with sells");
        Assert.True(timber.BuyPrice < 12, $"buy {timber.BuyPrice} should drop with oversupply");
        var steel = w.Db.MarketPrices.Single(mp => mp.GameId == "g1" && mp.Good == "steel");
        Assert.Equal(14, steel.BuyPrice);
    }

    [Fact]
    public async Task Mod960_PrevTurn_AppliesNextTurn()
    {
        // t1 cerrada con 960 +10% timber resuelta; t2 abierta con puja 7:
        // sin mod fallaría (7 < 8), con mod pasa (forecast 7).
        var w = NewWorld();
        var ch = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(ch);
        w.Db.Turns.Add(new Turn
        {
            Id = "t1", GameId = "g1", Number = 1, Status = "closed",
            Season = "summer", Deadline = DateTime.UtcNow.AddDays(-7), Game = w.Game,
        });
        w.Db.Orders.Add(new Order
        {
            Id = "o960", GameId = "g1", TurnId = "t1", NationId = "n1", Nation = w.N1,
            CharacterId = "c1", Character = ch, Code = 960,
            Parameters = """{"product":"timber","percentage":10}""", Status = "resolved",
        });
        var t2 = OpenTurn(w, 2, "t2");
        var bid = NewOrder(w, ch, t2, 310, """{"product":"timber","amount":10,"price":7}""");
        w.Db.Orders.Add(bid);
        await w.Db.SaveChangesAsync();

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);

        Assert.Equal("resolved", bid.Status);
        Assert.Contains("Bid won", bid.Result);
    }

    [Fact]
    public async Task Mod960_CurrentTurn_DoesNotApplyYet()
    {
        // 960 pendiente del turno abierto: la puja 7 sigue bajo mercado (8).
        var w = NewWorld();
        var ch = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(ch);
        var t2 = OpenTurn(w, 2, "t2");
        w.Db.Orders.Add(NewOrder(w, ch, t2, 960, """{"product":"timber","percentage":10}"""));
        var bid = NewOrder(w, ch, t2, 310, """{"product":"timber","amount":10,"price":7}""");
        w.Db.Orders.Add(bid);
        await w.Db.SaveChangesAsync();

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);

        Assert.Equal("failed", bid.Status);
        Assert.Contains("below market price 8", bid.Result);
    }

    [Fact]
    public async Task Transport947_MovesStockToOwnStores()
    {
        var w = NewWorld();
        var ch = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(ch);
        var pc = new PopulationCentre
            { Id = "pc1", NationId = "n1", Name = "Home", Size = "town", LocationHex = "10,10", Stores = 100 };
        w.N1.PopulationCentres.Add(pc);
        var turn = OpenTurn(w, 1);
        var order = NewOrder(w, ch, turn, 947, """{"resource":"timber","amount":300}""");
        w.Db.Orders.Add(order);
        await w.Db.SaveChangesAsync();

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);

        Assert.Equal("resolved", order.Status);
        // Producción del turno (50 + 20 de primavera) menos lo movido: 5000 + 70 - 300.
        Assert.Equal(4770, w.N1.Timber);
        Assert.Equal(400, pc.Stores);
    }

    [Fact]
    public async Task Transport948_ToAlly_ChargesGold()
    {
        var w = NewWorld();
        var ch = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(ch);
        w.N1.Relations.Add(new NationRelation { Id = "r1", NationId = "n1", TargetNationId = "n2", Level = 1 });
        var allyPc = new PopulationCentre
            { Id = "pc2", NationId = "n2", Name = "Ally", Size = "town", LocationHex = "10,10", Stores = 0 };
        w.N2.PopulationCentres.Add(allyPc);
        var turn = OpenTurn(w, 1);
        var order = NewOrder(w, ch, turn, 948, """{"resource":"food","amount":100}""");
        w.Db.Orders.Add(order);
        await w.Db.SaveChangesAsync();

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);

        Assert.Equal("resolved", order.Status);
        Assert.Equal(100, allyPc.Stores);
        Assert.Equal(4900, w.N1.Food);
        Assert.Contains("for 500 gold", order.Result);
    }

    [Fact]
    public async Task PickUp798_TakesCommand_NoShipsCreated()
    {
        var w = NewWorld();
        var ch = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        w.N1.Characters.Add(ch);
        w.N1.Navies.Add(new Navy
            { Id = "v1", NationId = "n1", LocationHex = "10,10", CommanderId = null, Warships = 2, Transports = 1 });
        var turn = OpenTurn(w, 1);
        var order = NewOrder(w, ch, turn, 798, """{"navyId":"v1"}""");
        w.Db.Orders.Add(order);
        await w.Db.SaveChangesAsync();

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);

        var navy = w.N1.Navies.Single(v => v.Id == "v1");
        Assert.Equal("resolved", order.Status);
        Assert.Equal("c1", navy.CommanderId);
        Assert.Equal(2, navy.Warships);
        Assert.Equal(1, navy.Transports);
        Assert.Equal(1, w.N1.Navies.Count);
    }

    [Fact]
    public async Task PickUp798_CommandedNavy_Fails()
    {
        var w = NewWorld();
        var ch = NewChar("c1", "n1", "Boss", "10,10", cmd: 30);
        var other = NewChar("c2", "n1", "Other", "10,10", cmd: 20);
        w.N1.Characters.Add(ch);
        w.N1.Characters.Add(other);
        w.N1.Navies.Add(new Navy
            { Id = "v1", NationId = "n1", LocationHex = "10,10", CommanderId = "c2", Warships = 2 });
        var turn = OpenTurn(w, 1);
        var order = NewOrder(w, ch, turn, 798, """{"navyId":"v1"}""");
        w.Db.Orders.Add(order);
        await w.Db.SaveChangesAsync();

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync(w.Game.Id);

        Assert.Equal("failed", order.Status);
        Assert.Equal("c2", w.N1.Navies.Single(v => v.Id == "v1").CommanderId);
    }
}
