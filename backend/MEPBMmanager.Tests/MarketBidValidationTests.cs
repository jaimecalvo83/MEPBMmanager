using MEPBMmanager.Api.Orders;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// Puja 310 / venta 320 contra el precio del turno: el estimate avisa con el
/// mismo pronóstico que usa el resolve, pero pujar por encima o por debajo
/// siempre se puede — decide el turno con el precio final.
/// </summary>
public class MarketBidValidationTests
{
    private static MepbmDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MepbmDbContext(opts);
    }

    private static (Game Game, Nation Nation, Character Ch) NewWorld()
    {
        var game = new Game { Id = "g1", Name = "Test", Status = "active" };
        var nation = new Nation
        {
            Id = "n1", GameId = "g1", Name = "Test Nation", Allegiance = "neutral",
            Gold = 100000, Food = 1000, Timber = 1000, Leather = 500, Bronze = 500,
            Steel = 500, Mithril = 500, Mounts = 500, TaxRate = 30,
            Armies = new List<Army>(), Characters = new List<Character>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>()
        };
        var ch = new Character
        {
            Id = "c1", NationId = "n1", Name = "Tester", Type = "commander",
            LocationHex = "10,10", CommandSkill = 20,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        nation.Characters.Add(ch);
        game.Nations.Add(nation);
        return (game, nation, ch);
    }

    private static void OpenTurnWith(MepbmDbContext db, Game game, params Order[] orders)
    {
        db.Games.Add(game);
        db.Turns.Add(new Turn
        {
            Id = "t1", GameId = game.Id, Number = 2,
            Status = "orders_open", Deadline = DateTime.UtcNow.AddDays(7),
        });
        foreach (var order in orders) db.Orders.Add(order);
        db.SaveChanges();
    }

    // Mods 960/965 del turno ANTERIOR (resueltas): son las que aplican.
    private static void PrevTurnWith(MepbmDbContext db, params Order[] orders)
    {
        db.Turns.Add(new Turn
        {
            Id = "t0", GameId = "g1", Number = 1,
            Status = "closed", Deadline = DateTime.UtcNow.AddDays(-7),
        });
        foreach (var order in orders)
        {
            order.TurnId = "t0";
            order.Status = "resolved";
            db.Orders.Add(order);
        }
        db.SaveChanges();
    }

    private static Order ModOrder(string id, int code, string parameters) => new()
    {
        Id = id, GameId = "g1", TurnId = "t1", NationId = "n1", CharacterId = "c1",
        Code = code, Parameters = parameters, Status = "pending",
    };

    private static EstimateScope Scope(MepbmDbContext db, Game game, Nation nation, Character ch, string jsonParams, string lang = "en")
    {
        var pars = System.Text.Json.JsonDocument.Parse(jsonParams).RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        return new EstimateScope(db, new EstimateCtx(game, nation, ch, ch.LocationHex, pars, lang));
    }

    private static List<string> Validate(OrderEstimateService svc, int code, EstimateScope scope)
    {
        svc.ValidateEstimateParams(code, scope, new List<OrderFieldSpecDto>());
        return scope.Errors;
    }

    [Fact]
    public void SharedMath_PriceModPctFor()
    {
        Assert.Equal(7, TurnProcessor.PriceModPctFor("timber",
            new[] { (960, (string?)"timber", 10), (965, (string?)"timber", 3) }));
        Assert.Equal(10, TurnProcessor.PriceModPctFor("timber", new[] { (960, (string?)"timber", 99) }));
        Assert.Equal(0, TurnProcessor.PriceModPctFor("timber", new[] { (315, (string?)"timber", 10) }));
        Assert.Equal(0, TurnProcessor.PriceModPctFor("steel", new[] { (960, (string?)"timber", 10) }));
        Assert.Equal(-5, TurnProcessor.PriceModPctFor("TIMBER", new[] { (965, (string?)"timber", 5) }));
    }

    [Fact]
    public void SharedMath_AdjustedPrices_MatchResolveFormula()
    {
        // timber base sell 8; mithril base sell 63.
        Assert.Equal(8, TurnProcessor.AdjustedSellPrice(8, 0));
        Assert.Equal(7, TurnProcessor.AdjustedSellPrice(8, 10));
        Assert.Equal(8, TurnProcessor.AdjustedSellPrice(8, -10));
        Assert.Equal(69, TurnProcessor.AdjustedSellPrice(63, -10));
        Assert.Equal(13, TurnProcessor.AdjustedBuyPrice(12, 10));
    }

    [Fact]
    public void Validate_310_BidBelowBase_WarnsIt_EnAndEs()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        // Pujar por debajo se puede: avisa pero no bloquea (decide el resolve).
        var scope = Scope(db, game, nation, ch, """{"product":"timber","amount":10,"price":1}""");
        svc.ValidateEstimateParams(310, scope, new List<OrderFieldSpecDto>());
        Assert.Empty(scope.Errors);
        Assert.Contains(scope.Warnings, e => e == "Bid 1 below market price 8");

        var scopeEs = Scope(db, game, nation, ch, """{"product":"timber","amount":10,"price":1}""", "es");
        svc.ValidateEstimateParams(310, scopeEs, new List<OrderFieldSpecDto>());
        Assert.Empty(scopeEs.Errors);
        Assert.Contains(scopeEs.Warnings, e => e == "Puja 1 por debajo del precio de mercado 8");
    }

    [Fact]
    public void Validate_310_BidAtOrAboveMarket_NoBidError()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        foreach (var json in new[]
        {
            """{"product":"timber","amount":10,"price":8}""",
            """{"product":"timber","amount":10,"price":50}""",
            """{"product":"timber","amount":10}""",
        })
        {
            var errors = Validate(svc, 310, Scope(db, game, nation, ch, json));
            Assert.DoesNotContain(errors, e => e.Contains("below market") || e.Contains("por debajo"));
        }
    }

    [Fact]
    public void Validate_310_PrevTurn965_RaisesForecast()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        // 965 -10% en mithril del turno anterior: forecast 63*110/100 = 69.
        OpenTurnWith(db, game);
        PrevTurnWith(db, ModOrder("o965", 965, """{"product":"mithril","percentage":10}"""));

        // 65 pasa la base (63) pero no el pronóstico (69): avisa, no bloquea.
        var scope = Scope(db, game, nation, ch, """{"product":"mithril","amount":5,"price":65}""");
        svc.ValidateEstimateParams(310, scope, new List<OrderFieldSpecDto>());
        Assert.Empty(scope.Errors);
        Assert.Contains(scope.Warnings, e => e == "Bid 65 below market price 69");

        var ok = Validate(svc, 310,
            Scope(db, game, nation, ch, """{"product":"mithril","amount":5,"price":69}"""));
        Assert.DoesNotContain(ok, e => e.Contains("below market"));
    }

    [Fact]
    public void Validate_310_CurrentTurn965_DoesNotApplyYet()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        // La 965 del turno ABIERTO aplica al siguiente: la puja 65 pasa hoy.
        OpenTurnWith(db, game, ModOrder("o965", 965, """{"product":"mithril","percentage":10}"""));

        var errors = Validate(svc, 310,
            Scope(db, game, nation, ch, """{"product":"mithril","amount":5,"price":65}"""));
        Assert.DoesNotContain(errors, e => e.Contains("below market"));
    }

    [Fact]
    public void Validate_310_PrevTurn960_LowersForecast()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        // 960 +10% en timber del turno anterior: forecast 8*90/100 = 7.
        OpenTurnWith(db, game);
        PrevTurnWith(db, ModOrder("o960", 960, """{"product":"timber","percentage":10}"""));

        var errors = Validate(svc, 310,
            Scope(db, game, nation, ch, """{"product":"timber","amount":10,"price":7}"""));
        Assert.DoesNotContain(errors, e => e.Contains("below market"));
    }

    [Fact]
    public void Validate_320_AskAboveBase_WarnsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var scope = Scope(db, game, nation, ch, """{"product":"timber","amount":10,"price":9}""");
        svc.ValidateEstimateParams(320, scope, new List<OrderFieldSpecDto>());
        Assert.Empty(scope.Errors);
        Assert.Contains(scope.Warnings, e => e == "Ask price 9 above market price 8");

        var ok = Validate(svc, 320,
            Scope(db, game, nation, ch, """{"product":"timber","amount":10,"price":8}"""));
        Assert.DoesNotContain(ok, e => e.Contains("above market"));
    }
}
