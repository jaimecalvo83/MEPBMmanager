using System.Security.Claims;
using System.Text.Json;
using MEPBMmanager.Api.Controllers;
using MEPBMmanager.Api.Orders;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// API sin HTTP: controllers con Claims falsos + InMemory. Cubre lo que los
/// tests de servicio no ven (auth/scope, status codes, causa del 400) y el
/// bucle submit -&gt; process -&gt; report.
/// </summary>
public class OrdersControllerTests
{
    private sealed record World(
        MepbmDbContext Db, Game Game, Nation N1, Nation N2,
        Character Cmd, Character Foe, PopulationCentre Capital, Army Army, Turn Turn);

    private static MepbmDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MepbmDbContext(opts);
    }

    private static JsonElement P(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    private static World NewWorld()
    {
        var db = NewDb();
        var game = new Game { Id = "g1", Name = "Test", Status = "active", CurrentTurn = 1 };
        var n1 = new Nation
        {
            Id = "n1", GameId = "g1", Name = "Test Nation", Allegiance = "neutral",
            Gold = 50000, Food = 5000, Timber = 5000, Leather = 2000, Bronze = 2000,
            Steel = 2000, Mithril = 500, Mounts = 2000, TaxRate = 30,
            Armies = new List<Army>(), Characters = new List<Character>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>(), Players = new List<Player>()
        };
        var n2 = new Nation
        {
            Id = "n2", GameId = "g1", Name = "Foe Nation", Allegiance = "dark_servants",
            Gold = 10000, Food = 1000, Timber = 500, Leather = 200, Bronze = 200,
            Steel = 200, Mithril = 50, Mounts = 200, TaxRate = 30,
            Armies = new List<Army>(), Characters = new List<Character>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>(), Players = new List<Player>()
        };
        var cap = new PopulationCentre
        {
            Id = "pc1", NationId = "n1", Name = "Capitol", Size = "town",
            LocationHex = "10,10", IsCapital = true, Loyalty = 80, Production = 200, Stores = 500
        };
        n1.PopulationCentres.Add(cap);
        var cmd = new Character
        {
            Id = "c1", NationId = "n1", Name = "Commander", Type = "commander",
            LocationHex = "10,10", CommandSkill = 30, Health = 100, MaxHealth = 100,
            ArmyId = "a1", Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        n1.Characters.Add(cmd);
        var foe = new Character
        {
            Id = "c2", NationId = "n2", Name = "Foe", Type = "commander",
            LocationHex = "10,10", CommandSkill = 10, Health = 100, MaxHealth = 100,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        n2.Characters.Add(foe);
        var army = new Army
        {
            Id = "a1", NationId = "n1", Name = "First", LocationHex = "10,10",
            HeavyInfantry = 100, MenAtArms = 200, Morale = 50, Food = 2000
        };
        n1.Armies.Add(army);
        n1.Players.Add(new Player { Id = "p1", UserId = "u1", GameId = "g1", NationId = "n1" });
        var turn = new Turn
        {
            Id = "t1", GameId = "g1", Number = 1, Status = "orders_open",
            Season = "summer", Deadline = DateTime.UtcNow.AddDays(7)
        };
        game.Nations.Add(n1);
        game.Nations.Add(n2);
        game.HexTiles.Add(new HexTile { Id = "h1", GameId = "g1", Q = 10, R = 10, Terrain = "plains" });
        game.Turns.Add(turn);
        db.Games.Add(game);
        db.SaveChanges();
        return new World(db, game, n1, n2, cmd, foe, cap, army, turn);
    }

    private static OrdersController Controller(MepbmDbContext db, string userId)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new OrdersController(db) { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static int Status(IActionResult result) =>
        result is ObjectResult o && o.StatusCode.HasValue ? o.StatusCode.Value
        : result is StatusCodeResult s ? s.StatusCode : 0;

    private static JsonElement Value(IActionResult result) =>
        JsonSerializer.SerializeToElement((result as ObjectResult)?.Value);

    [Fact]
    public async Task Submit_ValidOrder_201AndPersists()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");

        var result = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 300, P("""{"newRate":40}"""), null, null), null);

        Assert.Equal(201, Status(result));
        Assert.Equal(1, w.Db.Orders.Count(o => o.CharacterId == "c1" && o.Status == "pending"));
    }

    [Fact]
    public async Task Submit_GarbageParams_400AndPersistsNothing()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");

        var result = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 300, P("""{"newRate":999}"""), null, null), null);

        Assert.Equal(400, Status(result));
        var body = Value(result);
        Assert.True(body.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0);
        Assert.Equal(0, w.Db.Orders.Count());
    }

    [Fact]
    public async Task Submit_BotInvalidTarget_400()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");

        // 615 contra la propia nación: el front no lo ofrece, la API lo frena.
        var result = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 615, P("""{"targetId":"c1"}"""), null, null), null);

        Assert.Equal(400, Status(result));
        Assert.Equal(0, w.Db.Orders.Count());
    }

    [Fact]
    public async Task Submit_ThirdOrderPerCharacter_400()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");
        w.Db.Orders.Add(new Order
        {
            Id = "o1", GameId = "g1", TurnId = "t1", NationId = "n1", CharacterId = "c1",
            Code = 240, Parameters = "{}", Status = "pending"
        });
        w.Db.Orders.Add(new Order
        {
            Id = "o2", GameId = "g1", TurnId = "t1", NationId = "n1", CharacterId = "c1",
            Code = 250, Parameters = "{}", Status = "pending"
        });
        await w.Db.SaveChangesAsync();

        var result = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 300, P("""{"newRate":40}"""), null, null), null);

        Assert.Equal(400, Status(result));
        Assert.Equal(2, w.Db.Orders.Count());
    }

    [Fact]
    public async Task Submit_Stranger_403()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "stranger");

        var result = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 300, P("""{"newRate":40}"""), null, null), null);

        Assert.Equal(403, Status(result));
        Assert.Equal(0, w.Db.Orders.Count());
    }

    [Fact]
    public async Task Validate_FlagsBadPendingOrder()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");
        w.Db.Orders.Add(new Order
        {
            Id = "o1", GameId = "g1", TurnId = "t1", NationId = "n1", CharacterId = "c1",
            Code = 300, Parameters = """{"newRate":999}""", Status = "pending"
        });
        await w.Db.SaveChangesAsync();

        var result = await ctl.Validate("g1", null, null);

        Assert.IsType<OkObjectResult>(result);
        var body = Value(result);
        var first = body.GetProperty("results").EnumerateArray().First();
        Assert.False(first.GetProperty("Valid").GetBoolean());
        Assert.True(first.GetProperty("Errors").GetArrayLength() > 0);
    }

    [Fact]
    public async Task Estimate_ReturnsOkAndErrorsShape()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");

        var okResult = await ctl.Estimate("g1",
            new EstimateOrderRequest("c1", 300, P("""{"newRate":40}"""), null, null, null), null);
        var badResult = await ctl.Estimate("g1",
            new EstimateOrderRequest("c1", 300, P("""{"newRate":999}"""), null, null, null), null);

        Assert.IsType<OkObjectResult>(okResult);
        Assert.True(Value(okResult).GetProperty("ok").GetBoolean());
        Assert.IsType<OkObjectResult>(badResult);
        Assert.False(Value(badResult).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Cancel_PendingOrder_RemovesIt()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");
        var created = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 300, P("""{"newRate":40}"""), null, null), null);
        var orderId = Value(created).GetProperty("order").GetProperty("Id").GetString()!;

        var result = await ctl.Cancel("g1", orderId, null);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(0, w.Db.Orders.Count());
    }

    [Fact]
    public async Task Cancel_FirstOfTwo_BlockedUntilSecondCancelled()
    {
        var w = NewWorld();
        var first = DateTime.UtcNow;
        w.Db.Orders.Add(new Order
        {
            Id = "o1", GameId = "g1", TurnId = "t1", NationId = "n1",
            CharacterId = "c1", Code = 300, Parameters = "{}", Status = "pending",
            SubmittedAt = first
        });
        w.Db.Orders.Add(new Order
        {
            Id = "o2", GameId = "g1", TurnId = "t1", NationId = "n1",
            CharacterId = "c1", Code = 315, Parameters = "{}", Status = "pending",
            SubmittedAt = first.AddSeconds(1)
        });
        await w.Db.SaveChangesAsync();
        var ctl = Controller(w.Db, "u1");

        // La primera no sale mientras exista la segunda (depende de ella).
        var blocked = await ctl.Cancel("g1", "o1", null);
        Assert.Equal(400, Status(blocked));

        // Segunda fuera y la primera ya se puede quitar.
        Assert.IsType<OkObjectResult>(await ctl.Cancel("g1", "o2", null));
        Assert.IsType<OkObjectResult>(await ctl.Cancel("g1", "o1", null));
        Assert.Equal(0, w.Db.Orders.Count());
    }

    [Fact]
    public async Task Loop_SubmitProcessReport_ChangesTaxRate()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");

        var submitted = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 300, P("""{"newRate":40}"""), null, null), null);
        Assert.Equal(201, Status(submitted));

        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync("g1");
        Assert.Equal(40, w.Db.Nations.First(n => n.Id == "n1").TaxRate);
        Assert.Equal("closed", w.Db.Turns.First(t => t.Id == "t1").Status);

        var report = await new TurnReportService(w.Db).GetReportAsync("g1", "t1", "n1", "en");
        Assert.NotNull(report);
        var sections = Value(new OkObjectResult(report)).GetProperty("sections");
        Assert.True(sections.GetArrayLength() > 0);
    }

    [Fact]
    public async Task Report_SerializesWithWebJsonDefaults()
    {
        // El informe reventaba en HTTP con 500 (colisión training/Training)
        // mientras los tests pasaban: SerializeToElement usa defaults sin
        // camelCase y ASP.NET sí. Este test serializa como la web.
        // Además cubre el índice nuevo: economía (libro), avisos, batallas,
        // especiales y órdenes por personaje, sin secciones de estado.
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");
        var submitted = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 315, P("""{"product":"timber","amount":100}"""), null, null), null);
        Assert.Equal(201, Status(submitted));
        await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync("g1");

        var report = await new TurnReportService(w.Db).GetReportAsync("g1", "t1", "n1", "en");
        Assert.NotNull(report);
        var webDefaults = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var json = JsonSerializer.Serialize(report, webDefaults);
        foreach (var key in new[] { "economy", "misc", "market", "warnings", "battles", "specials", "orders" })
            Assert.Contains($"\"key\":\"{key}\"", json);
        Assert.DoesNotContain("\"key\":\"characters\"", json);
        Assert.DoesNotContain("\"key\":\"population\"", json);
        // Libro: ingresos del turno, compra de mercado y arcas inicial/final.
        var body = Value(new OkObjectResult(report));
        var sections = body.GetProperty("sections").EnumerateArray().ToList();
        var economy = sections.First(s => s.GetProperty("key").GetString() == "economy")
            .GetProperty("entries").EnumerateArray().First();
        Assert.False(economy.GetProperty("nodata").GetBoolean());
        Assert.True(economy.GetProperty("income").GetInt32() > 0);
        Assert.Equal(100, economy.GetProperty("marketBought").EnumerateArray().First()
            .GetProperty("amount").GetInt32());
        Assert.True(economy.GetProperty("closing").GetProperty("gold").GetInt32()
            != economy.GetProperty("opening").GetProperty("gold").GetInt32());
    }

    [Fact]
    public async Task Loop_SubmitProcess_MarketBuyMovesStock()
    {
        var w = NewWorld();
        var ctl = Controller(w.Db, "u1");
        var timberBefore = w.N1.Timber;

        var submitted = await ctl.Submit("g1",
            new SubmitOrderRequest("c1", 315, P("""{"product":"timber","amount":100}"""), null, null), null);
        Assert.Equal(201, Status(submitted));

        var processed = await new TurnProcessor(w.Db, new CombatResolver()).ProcessTurnAsync("g1");
        Assert.NotNull(processed);
        var order = w.Db.Orders.First();
        Assert.Equal("resolved", order.Status);
        Assert.True(w.Db.Nations.First(n => n.Id == "n1").Timber > timberBefore);
    }
}
