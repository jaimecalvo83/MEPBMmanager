using System.Security.Claims;
using MEPBMmanager.Api.Auth;
using MEPBMmanager.Api.Controllers;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace MEPBMmanager.Tests;

/// <summary>
/// Módulo DUO (pruebas 2P): arranque con exactamente 2 confirmados crea el
/// duelo 1 libre + 1 oscuro en mapa pequeño; otro número se rechaza.
/// </summary>
public class DuoGameTests
{
    private sealed class FakeEmails : IEmailSender
    {
        public Task SendAsync(string to, string subject, string htmlBody) => Task.CompletedTask;
    }

    private sealed record Harness(MepbmDbContext Db, IConfiguration Config);

    private static Harness NewHarness()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AppUrl"] = "http://localhost:5173",
        }).Build();
        var harness = new Harness(new MepbmDbContext(opts), config);
        harness.Db.GameTypes.Add(new GameType
        {
            Id = "gt-duo", Code = "DUO", Name = "Duelo 2P", Description = "Pruebas"
        });
        harness.Db.SaveChanges();
        return harness;
    }

    private static GamesController Controller(Harness harness, string userId)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new GamesController(harness.Db, new FakeEmails(), harness.Config,
            new GameStartService(harness.Db, new FakeEmails(), harness.Config))
        { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static Game NewDuoGame(Harness harness, int confirmed)
    {
        var game = new Game
        {
            Id = Guid.NewGuid().ToString(),
            Name = "Duo",
            GameTypeId = "gt-duo",
            Status = "setup",
            TurnIntervalDays = 14
        };
        harness.Db.Games.Add(game);
        harness.Db.GameAdmins.Add(new GameAdmin
        {
            Id = Guid.NewGuid().ToString(),
            GameId = game.Id,
            UserId = "admin1",
            IsReady = true,
            AcceptedAt = DateTime.UtcNow
        });
        for (int i = 0; i < confirmed; i++)
        {
            var accepted = DateTime.UtcNow.AddMinutes(i);
            harness.Db.Players.Add(new Player
            {
                Id = Guid.NewGuid().ToString(),
                UserId = $"duo{i}",
                GameId = game.Id,
                IsReady = true,
                AcceptedAt = accepted,
                JoinedAt = accepted
            });
        }
        harness.Db.SaveChanges();
        return game;
    }

    private static int Status(IActionResult result) =>
        result is ObjectResult o && o.StatusCode.HasValue ? o.StatusCode.Value : 0;

    [Fact]
    public async Task Start_Duo_TwoPlayers_CreatesFreeVsDark()
    {
        var harness = NewHarness();
        var game = NewDuoGame(harness, 2);

        var started = await Controller(harness, "admin1").Start(game.Id);
        Assert.IsType<OkObjectResult>(started);

        var after = await harness.Db.Games.FindAsync(game.Id);
        Assert.Equal("active", after!.Status);
        Assert.Equal(1, after.CurrentTurn);

        var nations = await harness.Db.Nations.Where(n => n.GameId == game.Id).OrderBy(n => n.Name).ToListAsync();
        Assert.Equal(2, nations.Count);
        Assert.Contains(nations, n => n.Allegiance == "free_peoples");
        Assert.Contains(nations, n => n.Allegiance == "dark_servants");

        // Mapa pequeño con capitales, ejércitos y personajes por nación.
        Assert.True(await harness.Db.HexTiles.AnyAsync(h => h.GameId == game.Id));
        // Norma de mapas generados: cuadrados 0-based, sin negativos.
        var coords = await harness.Db.HexTiles.Where(h => h.GameId == game.Id).Select(h => new { h.Q, h.R }).ToListAsync();
        Assert.True(coords.Count > 0);
        Assert.Equal(0, coords.Min(c => c.Q));
        Assert.Equal(0, coords.Min(c => c.R));
        Assert.Equal(coords.Max(c => c.Q), coords.Max(c => c.R));
        foreach (var nation in nations)
        {
            Assert.True(await harness.Db.PopulationCentres.AnyAsync(p => p.NationId == nation.Id && p.IsCapital));
            Assert.True(await harness.Db.Armies.AnyAsync(a => a.NationId == nation.Id));
            Assert.True(await harness.Db.Characters.CountAsync(c => c.NationId == nation.Id) >= 6);
        }

        // En guerra y con turno abierto; cada jugador con su nación en el mapa.
        Assert.Equal(2, await harness.Db.NationRelations.CountAsync(r => r.Level == -1));
        Assert.True(await harness.Db.Turns.AnyAsync(t => t.GameId == game.Id && t.Number == 1 && t.Status == "orders_open"));
        foreach (var nation in nations)
        {
            var parts = nation.StartHex!.Split(',');
            Assert.True(int.Parse(parts[0]) >= 0 && int.Parse(parts[1]) >= 0);
        }
        var assigned = await harness.Db.Players.Where(p => p.GameId == game.Id).Select(p => p.NationId).ToListAsync();
        Assert.Equal(2, assigned.Distinct().Count());
        Assert.All(assigned, id => Assert.NotNull(id));
    }

    [Fact]
    public async Task Start_Duo_NeedsExactlyTwo()
    {
        var oneHarness = NewHarness();
        var one = NewDuoGame(oneHarness, 1);
        Assert.Equal(400, Status(await Controller(oneHarness, "admin1").Start(one.Id)));

        var threeHarness = NewHarness();
        var three = NewDuoGame(threeHarness, 3);
        Assert.Equal(400, Status(await Controller(threeHarness, "admin1").Start(three.Id)));
    }
}
