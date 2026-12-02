using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// Fase de desafíos: el duelo necesita un enemigo que siga en la casilla.
/// Si el objetivo se pira este turno (él o su compañía/ejército/armada),
/// el duelo se desasigna en vez de celebrarse con un ausente.
/// </summary>
public class ChallengePhaseTests
{
    private sealed record Seed(MepbmDbContext Db, Game Game, Turn Turn);

    private static MepbmDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MepbmDbContext(opts);
    }

    private static Character NewChar(string id, string nationId, string name, string hex, string? armyId = null)
    {
        return new Character
        {
            Id = id, NationId = nationId, Name = name, Type = "commander",
            LocationHex = hex, CommandSkill = 20, AgentSkill = 10,
            EmissarySkill = 10, MageSkill = 10, Health = 100, MaxHealth = 100,
            ArmyId = armyId, Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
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

    private static Seed NewWorld()
    {
        var db = NewDb();
        var game = new Game { Id = "g1", Name = "Duel Test", Status = "active", CurrentTurn = 1 };
        var n1 = NewNation("n1", "Free", "free_peoples");
        var n2 = NewNation("n2", "Dark", "dark_servants");
        n1.PopulationCentres.Add(new PopulationCentre
        {
            Id = "pc1", NationId = "n1", Name = "Capitol", Size = "town",
            LocationHex = "10,10", IsCapital = true, Loyalty = 80, Production = 200, Stores = 500
        });
        n2.PopulationCentres.Add(new PopulationCentre
        {
            Id = "pc2", NationId = "n2", Name = "Dark Capitol", Size = "town",
            LocationHex = "20,20", IsCapital = true, Loyalty = 80, Production = 200, Stores = 500
        });
        n1.Characters.Add(NewChar("c-duelist", "n1", "Challenger", "10,10"));
        n2.Characters.Add(NewChar("c-target", "n2", "Target", "10,10"));
        game.Nations.Add(n1);
        game.Nations.Add(n2);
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
        return new Seed(db, game, turn);
    }

    private static Order NewOrder(Seed s, string nationId, string charId, Character ch, int code, string pars, string? armyId = null)
    {
        return new Order
        {
            Id = Guid.NewGuid().ToString(),
            GameId = s.Game.Id,
            TurnId = s.Turn.Id,
            NationId = nationId,
            CharacterId = charId,
            Character = ch,
            ArmyId = armyId,
            Code = code,
            Parameters = pars,
            Status = "pending"
        };
    }

    [Fact]
    public async Task TargetMovesAway_DuelUnassigned()
    {
        var s = NewWorld();
        var challenger = s.Db.Characters.First(c => c.Id == "c-duelist");
        var target = s.Db.Characters.First(c => c.Id == "c-target");

        s.Db.Orders.Add(NewOrder(s, "n1", challenger.Id, challenger, 210, """{"targetId":"c-target"}"""));
        s.Db.Orders.Add(NewOrder(s, "n2", target.Id, target, 810, """{"destination":"11,10"}"""));
        await s.Db.SaveChangesAsync();
        await new TurnProcessor(s.Db, new CombatResolver()).ProcessTurnAsync(s.Game.Id);

        var duel = s.Db.Orders.First(o => o.Code == 210);
        Assert.Contains("leaves the hex", duel.Result);
        // Nadie lucha: ambos viven y el objetivo sí se movió.
        Assert.False(challenger.IsDead);
        Assert.False(target.IsDead);
        Assert.Equal("11,10", target.LocationHex);
    }

    [Fact]
    public async Task TargetDraggedByArmy_DuelUnassigned()
    {
        var s = NewWorld();
        var army = new Army
        {
            Id = "a2", NationId = "n2", Name = "Dark Army", LocationHex = "10,10",
            MenAtArms = 100, Training = 20, Morale = 40, Food = 500
        };
        s.Db.Armies.Add(army);
        var target = s.Db.Characters.First(c => c.Id == "c-target");
        target.ArmyId = "a2";
        // El retador manda su propio ejército: pasa la regla de comandante
        // y el duelo solo puede caer por la huida del objetivo.
        var ownArmy = new Army
        {
            Id = "a1", NationId = "n1", Name = "Free Army", LocationHex = "10,10",
            MenAtArms = 100, Training = 20, Morale = 40, Food = 500
        };
        s.Db.Armies.Add(ownArmy);
        var challenger = s.Db.Characters.First(c => c.Id == "c-duelist");
        challenger.ArmyId = "a1";

        s.Db.Orders.Add(NewOrder(s, "n1", challenger.Id, challenger, 210, """{"targetId":"c-target"}"""));
        s.Db.Orders.Add(NewOrder(s, "n2", target.Id, target, 850, """{"destination":"11,10"}""", armyId: "a2"));
        await s.Db.SaveChangesAsync();
        await new TurnProcessor(s.Db, new CombatResolver()).ProcessTurnAsync(s.Game.Id);

        var duel = s.Db.Orders.First(o => o.Code == 210);
        Assert.Contains("leaves the hex", duel.Result);
        Assert.False(challenger.IsDead);
        Assert.False(target.IsDead);
    }

    [Fact]
    public async Task TargetStays_DuelHappens()
    {
        var s = NewWorld();
        var challenger = s.Db.Characters.First(c => c.Id == "c-duelist");
        var target = s.Db.Characters.First(c => c.Id == "c-target");

        s.Db.Orders.Add(NewOrder(s, "n1", challenger.Id, challenger, 210, """{"targetId":"c-target"}"""));
        await s.Db.SaveChangesAsync();
        await new TurnProcessor(s.Db, new CombatResolver()).ProcessTurnAsync(s.Game.Id);

        var duel = s.Db.Orders.First(o => o.Code == 210);
        Assert.DoesNotContain("leaves the hex", duel.Result);
        Assert.Contains("defeats", duel.Result);
    }
}
