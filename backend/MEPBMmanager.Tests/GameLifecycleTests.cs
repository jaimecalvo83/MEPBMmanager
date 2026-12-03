using System.Security.Claims;
using System.Text.Json;
using MEPBMmanager.Api.Auth;
using MEPBMmanager.Api.Controllers;
using MEPBMmanager.Api.Orders;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace MEPBMmanager.Tests;

/// <summary>
/// Ciclo de vida sin HTTP: GamesController con Claims falsos + InMemory.
/// Cubre reanudación/cancelación (permisos, transiciones, desplazamiento
/// de deadlines) y su efecto: sin órdenes, sin process-turn, sin start, con
/// borrado de canceladas. La pausa se eliminó de la API: los tests fijan el
/// estado "paused" directamente en BD para cubrir Resume heredado.
/// Los jobs ya solo miran setup/active.
/// </summary>
public class GameLifecycleTests
{
    private sealed class FakeEmails : IEmailSender
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = new();
        public Task SendAsync(string to, string subject, string htmlBody)
        {
            Sent.Add((to, subject, htmlBody));
            return Task.CompletedTask;
        }
    }

    private sealed record Harness(MepbmDbContext Db, FakeEmails Emails, IConfiguration Config);

    private static Harness NewHarness()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AppUrl"] = "http://localhost:5173",
        }).Build();
        return new Harness(new MepbmDbContext(opts), new FakeEmails(), config);
    }

    private static GamesController Controller(Harness harness, string userId, bool testAdmin = false)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        if (testAdmin) claims.Add(new Claim(ClaimTypes.Role, Roles.TestAdmin));
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new GamesController(harness.Db, harness.Emails, harness.Config,
            new GameStartService(harness.Db, harness.Emails, harness.Config))
        { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static Game NewGame(
        Harness harness, string status, string adminId,
        DateTime? setupDeadline = null, DateTime? startedAt = null)
    {
        var game = new Game
        {
            Id = Guid.NewGuid().ToString(),
            Name = "Lifecycle",
            Status = status,
            SetupDeadlineUtc = setupDeadline,
            StartedAt = startedAt,
        };
        harness.Db.Games.Add(game);
        harness.Db.GameAdmins.Add(new GameAdmin
        {
            Id = Guid.NewGuid().ToString(),
            GameId = game.Id,
            UserId = adminId,
            IsReady = true,
        });
        harness.Db.SaveChanges();
        return game;
    }

    private static int Status(IActionResult result) =>
        result is ObjectResult o && o.StatusCode.HasValue ? o.StatusCode.Value
        : result is StatusCodeResult s ? s.StatusCode
        : result is ForbidResult ? 403
        : 0;

    private static bool IsOk(IActionResult result) => result is OkObjectResult;

    private static JsonElement Value(IActionResult result) =>
        JsonSerializer.SerializeToElement((result as ObjectResult)?.Value);

    // La pausa ya no existe en la API: se fija el estado directamente en BD.
    private static async Task PauseDirectly(Harness harness, Game game, double daysAgo)
    {
        var tracked = await harness.Db.Games.FindAsync(game.Id);
        tracked!.Status = "paused";
        tracked.PausedAtUtc = DateTime.UtcNow.AddDays(-daysAgo);
        await harness.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task Resume_NonAdmin_Forbid_Missing_404()
    {
        var harness = NewHarness();
        var game = NewGame(harness, "setup", "admin1");
        await PauseDirectly(harness, game, 1);

        Assert.Equal(403, Status(await Controller(harness, "intruder").Resume(game.Id)));
        Assert.Equal(404, Status(await Controller(harness, "admin1").Resume("missing")));
        Assert.Equal(400, Status(await Controller(harness, "admin1").Resume(NewGame(harness, "setup", "admin1").Id)));
    }

    [Fact]
    public async Task Resume_Setup_ShiftsSetupDeadline()
    {
        var harness = NewHarness();
        var before = DateTime.UtcNow;
        var game = NewGame(harness, "setup", "admin1", setupDeadline: before.AddDays(3));

        // Dos días en pausa: al reanudar el deadline se desplaza dos días.
        await PauseDirectly(harness, game, 2);

        var resumed = await Controller(harness, "admin1").Resume(game.Id);
        Assert.True(IsOk(resumed));
        Assert.Equal("setup", Value(resumed).GetProperty("status").GetString());

        var after = await harness.Db.Games.FindAsync(game.Id);
        Assert.Null(after!.PausedAtUtc);
        Assert.True(after.SetupDeadlineUtc > before.AddDays(3).AddHours(47));
    }

    [Fact]
    public async Task Resume_Active_ShiftsOpenTurnDeadline()
    {
        var harness = NewHarness();
        var game = NewGame(harness, "active", "admin1", startedAt: DateTime.UtcNow.AddDays(-5));
        var turnDeadline = DateTime.UtcNow.AddDays(4);
        harness.Db.Turns.Add(new Turn
        {
            Id = Guid.NewGuid().ToString(),
            GameId = game.Id,
            Number = 1,
            Status = "orders_open",
            Deadline = turnDeadline,
        });
        await harness.Db.SaveChangesAsync();
        await PauseDirectly(harness, game, 1);

        var resumed = await Controller(harness, "admin1").Resume(game.Id);
        Assert.True(IsOk(resumed));
        Assert.Equal("active", Value(resumed).GetProperty("status").GetString());

        var turn = await harness.Db.Turns.FirstAsync(t => t.GameId == game.Id);
        Assert.True(turn.Deadline > turnDeadline.AddHours(23));
    }

    [Fact]
    public async Task Cancel_BlocksStartProcessAndOrders_AllowsDelete()
    {
        var harness = NewHarness();
        var game = NewGame(harness, "active", "admin1", startedAt: DateTime.UtcNow.AddDays(-1));
        harness.Db.Nations.Add(new Nation { Id = "n1", GameId = game.Id, Name = "N", Allegiance = "neutral" });
        harness.Db.Characters.Add(new Character
        {
            Id = "c1", NationId = "n1", Name = "Cmd", Type = "commander",
            LocationHex = "10,10", Health = 100, MaxHealth = 100,
        });
        harness.Db.Players.Add(new Player { Id = "p1", UserId = "player1", GameId = game.Id, NationId = "n1", IsReady = true });
        harness.Db.Turns.Add(new Turn
        {
            Id = "t1", GameId = game.Id, Number = 1,
            Status = "orders_open", Deadline = DateTime.UtcNow.AddDays(2),
        });
        await harness.Db.SaveChangesAsync();

        Assert.True(IsOk(await Controller(harness, "admin1").Cancel(game.Id)));
        Assert.Equal("cancelled", (await harness.Db.Games.FindAsync(game.Id))!.Status);

        // Start y process-turn rechazados; submit de orden rechazado.
        Assert.Equal(400, Status(await Controller(harness, "admin1").Start(game.Id)));
        var processor = new TurnProcessor(harness.Db, new CombatResolver());
        Assert.Equal(400, Status(await Controller(harness, "admin1").ProcessTurn(game.Id, processor)));

        var ordersCtl = new OrdersController(harness.Db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, "player1") }, "test"))
                }
            }
        };
        var submit = await ordersCtl.Submit(game.Id,
            new SubmitOrderRequest("c1", 300, JsonDocument.Parse("""{"newRate":40}""").RootElement.Clone(), null, null), "en");
        Assert.Equal(400, Status(submit));

        // Pero la cancelada en setup sí se puede borrar para limpiar.
        var setup = NewGame(harness, "setup", "admin1");
        Assert.True(IsOk(await Controller(harness, "admin1").Cancel(setup.Id)));
        Assert.True(IsOk(await Controller(harness, "admin1").Delete(setup.Id)));
        Assert.Null(await harness.Db.Games.FindAsync(setup.Id));
    }

    [Fact]
    public async Task Cancel_Terminal_NoResumeNoCancel()
    {
        var harness = NewHarness();
        var game = NewGame(harness, "setup", "admin1");
        Assert.True(IsOk(await Controller(harness, "admin1").Cancel(game.Id)));

        Assert.Equal(400, Status(await Controller(harness, "admin1").Resume(game.Id)));
        Assert.Equal(400, Status(await Controller(harness, "admin1").Cancel(game.Id)));
    }

    [Fact]
    public async Task Cancel_NonAdmin_Forbid()
    {
        var harness = NewHarness();
        var game = NewGame(harness, "setup", "admin1");

        Assert.Equal(403, Status(await Controller(harness, "intruder").Cancel(game.Id)));
    }

    [Fact]
    public async Task Cancel_NotifiesPlayersAndAdmins()
    {
        var harness = NewHarness();
        var game = NewGame(harness, "setup", "admin1");
        harness.Db.Users.Add(new User { Id = "admin1", Email = "admin@x.com", Username = "admin", Password = "x" });
        harness.Db.Players.Add(new Player
        {
            Id = "p1", UserId = "player1", GameId = game.Id,
            Email = "player@x.com", IsReady = false,
            User = new User { Id = "player1", Email = "player@x.com", Username = "player", Password = "x" },
        });
        await harness.Db.SaveChangesAsync();

        Assert.True(IsOk(await Controller(harness, "admin1").Cancel(game.Id)));
        Assert.Equal(2, harness.Emails.Sent.Count);
    }
}
