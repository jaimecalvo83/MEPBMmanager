using System.Security.Claims;
using System.Text.Json;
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
/// CRUD de Games sin HTTP: GamesController con Claims falsos + InMemory.
/// Cubre lo que GameLifecycleTests no toca: Create (validaciones), List
/// (visibilidad jugador vs test_admin), Get (403 extraños), Join/Leave,
/// Accept, Add/RemovePlayer, UpdateNation, SetRelation, GetNations y State.
/// </summary>
public class GamesControllerTests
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
        var h = new Harness(new MepbmDbContext(opts), new FakeEmails(), config);
        h.Db.GameTypes.Add(new GameType { Id = "gt2950", Code = "2950", Name = "Third Age 2950" });
        h.Db.Users.Add(new User { Id = "creator", Email = "creator@x.com", Username = "creator", Password = "hash", RoleId = "game_user" });
        h.Db.Users.Add(new User { Id = "invited", Email = "invited@x.com", Username = "invited", Password = "hash", RoleId = "game_user" });
        h.Db.Users.Add(new User { Id = "stranger", Email = "stranger@x.com", Username = "stranger", Password = "hash", RoleId = "game_user" });
        h.Db.SaveChanges();
        return h;
    }

    private static GamesController Controller(Harness h, string userId, bool testAdmin = false)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId), new(ClaimTypes.Name, userId) };
        if (testAdmin) claims.Add(new Claim(ClaimTypes.Role, Roles.TestAdmin));
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new GamesController(h.Db, h.Emails, h.Config,
            new GameStartService(h.Db, h.Emails, h.Config))
        { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static int Status(IActionResult result) =>
        result is ObjectResult o && o.StatusCode.HasValue ? o.StatusCode.Value
        : result is StatusCodeResult s ? s.StatusCode
        : result is ForbidResult ? 403
        : result is OkObjectResult ? 200
        : 0;

    private static bool IsOk(IActionResult result) => result is OkObjectResult;

    private static JsonElement Value(IActionResult result) =>
        JsonSerializer.SerializeToElement((result as ObjectResult)?.Value);

    private static async Task<string> CreateGameAsync(Harness h, string creator = "creator",
        string name = "G", List<string>? players = null, List<string>? admins = null)
    {
        var result = await Controller(h, creator).Create(new CreateGameRequest(
            name, "2950", 200, 14,
            players ?? new List<string> { "invited@x.com" },
            admins ?? new List<string> { "invited@x.com" }));
        Assert.Equal(201, Status(result));
        return Value(result).GetProperty("game").GetProperty("Id").GetString()!;
    }

    [Fact]
    public async Task Create_RequiresName_400()
    {
        var h = NewHarness();
        var result = await Controller(h, "creator").Create(new CreateGameRequest(
            "", "2950", 200, 14, new List<string>(), new List<string> { "invited@x.com" }));
        Assert.Equal(400, Status(result));
    }

    [Fact]
    public async Task Create_RejectsNon2950_400()
    {
        var h = NewHarness();
        var result = await Controller(h, "creator").Create(new CreateGameRequest(
            "G", "1650", 200, 14, new List<string>(), new List<string> { "invited@x.com" }));
        Assert.Equal(400, Status(result));
    }

    [Fact]
    public async Task Create_NeedsAtLeastOneAdmin_400()
    {
        var h = NewHarness();
        var result = await Controller(h, "creator").Create(new CreateGameRequest(
            "G", "2950", 200, 14, new List<string> { "invited@x.com" }, new List<string>()));
        Assert.Equal(400, Status(result));
    }

    [Fact]
    public async Task Create_AdminMustBeInPlayerList_400()
    {
        var h = NewHarness();
        var result = await Controller(h, "creator").Create(new CreateGameRequest(
            "G", "2950", 200, 14, new List<string> { "invited@x.com" }, new List<string> { "other@x.com" }));
        Assert.Equal(400, Status(result));
    }

    [Fact]
    public async Task Create_InvalidInterval_400()
    {
        var h = NewHarness();
        var result = await Controller(h, "creator").Create(new CreateGameRequest(
            "G", "2950", 200, 3, new List<string> { "invited@x.com" }, new List<string> { "invited@x.com" }));
        Assert.Equal(400, Status(result));
    }

    [Fact]
    public async Task Create_2950_OK_CreatorIsAdmin_AndInvitesSent()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        Assert.True(await h.Db.GameAdmins.AnyAsync(ga => ga.GameId == gameId && ga.UserId == "creator"));
        Assert.True(await h.Db.Players.AnyAsync(p => p.GameId == gameId));
        Assert.NotEmpty(h.Emails.Sent);
    }

    [Fact]
    public async Task List_PlayerSeesOwn_TestAdminSeesAll()
    {
        var h = NewHarness();
        var g1 = await CreateGameAsync(h, "creator", "G1");
        // Segundo juego donde creator no participa.
        h.Db.Games.Add(new Game { Id = "other", Name = "Other", Status = "setup", GameTypeId = "gt2950" });
        h.Db.GameAdmins.Add(new GameAdmin { Id = Guid.NewGuid().ToString(), GameId = "other", UserId = "stranger", IsReady = true });
        await h.Db.SaveChangesAsync();

        var mine = Value(await Controller(h, "creator").List());
        Assert.DoesNotContain(mine.GetProperty("games").EnumerateArray(),
            g => g.GetProperty("Id").GetString() == "other");

        var all = Value(await Controller(h, "creator", testAdmin: true).List());
        Assert.Contains(all.GetProperty("games").EnumerateArray(),
            g => g.GetProperty("Id").GetString() == "other");
        Assert.Contains(all.GetProperty("games").EnumerateArray(),
            g => g.GetProperty("Id").GetString() == g1);
    }

    [Fact]
    public async Task Get_Stranger_403_Player_200()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        Assert.Equal(403, Status(await Controller(h, "stranger").Get(gameId)));
        Assert.True(IsOk(await Controller(h, "creator", testAdmin: true).Get(gameId)));
        Assert.Equal(404, Status(await Controller(h, "creator", testAdmin: true).Get("missing")));
    }

    [Fact]
    public async Task Join_Then_DoubleJoin_409()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        var joined = await Controller(h, "stranger").Join(gameId, new JoinGameRequest(null));
        Assert.Equal(201, Status(joined));
        Assert.Equal(409, Status(await Controller(h, "stranger").Join(gameId, new JoinGameRequest(null))));
    }

    [Fact]
    public async Task Join_NationTaken_409()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        h.Db.Nations.Add(new Nation { Id = "n1", GameId = gameId, Name = "N1", Allegiance = "neutral" });
        h.Db.Nations.Add(new Nation { Id = "n2", GameId = gameId, Name = "N2", Allegiance = "neutral" });
        await h.Db.SaveChangesAsync();

        Assert.Equal(201, Status(await Controller(h, "stranger").Join(gameId, new JoinGameRequest("n1"))));
        // invited ya es player (creado en Create) pero sin nación: reclamar n1 debe dar conflicto.
        var invitedCtl = Controller(h, "invited");
        var clash = await invitedCtl.UpdateNation(gameId, new UpdateNationRequest("n1"));
        Assert.Equal(409, Status(clash));
        Assert.True(IsOk(await invitedCtl.UpdateNation(gameId, new UpdateNationRequest("n2"))));
    }

    [Fact]
    public async Task Leave_Setup_OK_AfterStart_400()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        Assert.Equal(201, Status(await Controller(h, "stranger").Join(gameId, new JoinGameRequest(null))));
        // stranger no es player con nación; leave existe porque hizo join.
        var strangerPlayer = await h.Db.Players.FirstAsync(p => p.GameId == gameId && p.UserId == "stranger");
        Assert.True(IsOk(await Controller(h, "stranger").Leave(gameId)));
        Assert.Null(await h.Db.Players.FindAsync(strangerPlayer.Id));

        var game = await h.Db.Games.FindAsync(gameId);
        game!.Status = "active";
        await h.Db.SaveChangesAsync();
        Assert.Equal(400, Status(await Controller(h, "invited").Leave(gameId)));
    }

    [Fact]
    public async Task Accept_SetsReady_DoubleAccept_400()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        Assert.True(IsOk(await Controller(h, "invited").Accept(gameId, new AcceptGameRequest(null))));
        Assert.True(await h.Db.Players
            .Where(p => p.GameId == gameId && p.UserId == "invited")
            .Select(p => p.IsReady).FirstAsync());
        Assert.Equal(400, Status(await Controller(h, "invited").Accept(gameId, new AcceptGameRequest(null))));
    }

    [Fact]
    public async Task AddPlayer_AdminOK_StrangerForbid_Duplicate400()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        Assert.True(IsOk(await Controller(h, "creator")
            .AddPlayer(gameId, new AddPlayerRequest("stranger@x.com", false))));
        Assert.Equal(403, Status(await Controller(h, "stranger")
            .AddPlayer(gameId, new AddPlayerRequest("nobody@x.com", false))));
        Assert.Equal(400, Status(await Controller(h, "creator")
            .AddPlayer(gameId, new AddPlayerRequest("stranger@x.com", false))));
    }

    [Fact]
    public async Task RemovePlayer_BlocksConfirmed_AllowsPending()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        await Controller(h, "invited").Accept(gameId, new AcceptGameRequest(null));
        var confirmed = await h.Db.Players.FirstAsync(p => p.GameId == gameId && p.UserId == "invited");
        Assert.Equal(400, Status(await Controller(h, "creator").RemovePlayer(gameId, confirmed.Id)));

        await Controller(h, "creator").AddPlayer(gameId, new AddPlayerRequest("stranger@x.com", false));
        var pending = await h.Db.Players.FirstAsync(p => p.GameId == gameId && p.UserId == "stranger");
        Assert.True(IsOk(await Controller(h, "creator").RemovePlayer(gameId, pending.Id)));
    }

    [Fact]
    public void InitialRelationLevel_2950Rule()
    {
        // Mismo bando no-neutral tolerado, con neutrales siempre neutral,
        // Free↔Dark en guerra. Solo son neutrales con los neutrales.
        Assert.Equal(1, GamesController.InitialRelationLevel("free_peoples", "free_peoples"));
        Assert.Equal(1, GamesController.InitialRelationLevel("dark_servants", "dark_servants"));
        Assert.Equal(-1, GamesController.InitialRelationLevel("free_peoples", "dark_servants"));
        Assert.Equal(-1, GamesController.InitialRelationLevel("dark_servants", "free_peoples"));
        Assert.Equal(0, GamesController.InitialRelationLevel("free_peoples", "neutral"));
        Assert.Equal(0, GamesController.InitialRelationLevel("neutral", "dark_servants"));
        Assert.Equal(0, GamesController.InitialRelationLevel("neutral", "neutral"));
    }

    [Fact]
    public async Task SetRelation_SelfRelation_400_Clamp_And_Forbid()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        h.Db.Nations.Add(new Nation { Id = "n1", GameId = gameId, Name = "N1", Allegiance = "neutral" });
        h.Db.Nations.Add(new Nation { Id = "n2", GameId = gameId, Name = "N2", Allegiance = "neutral" });
        var invited = await h.Db.Players.FirstAsync(p => p.GameId == gameId && p.UserId == "invited");
        invited.NationId = "n1";
        await h.Db.SaveChangesAsync();

        Assert.Equal(400, Status(await Controller(h, "invited")
            .SetRelation(gameId, new SetRelationRequest("n1", "n1", 2))));
        Assert.Equal(403, Status(await Controller(h, "stranger")
            .SetRelation(gameId, new SetRelationRequest("n1", "n2", 1))));

        var ok = await Controller(h, "invited").SetRelation(gameId, new SetRelationRequest("n1", "n2", 99));
        Assert.True(IsOk(ok));
        Assert.Equal(2, await h.Db.NationRelations
            .Where(r => r.NationId == "n1" && r.TargetNationId == "n2")
            .Select(r => r.Level).FirstAsync());
    }

    [Fact]
    public async Task GetNations_TakenFlag_And_State_403_200()
    {
        var h = NewHarness();
        var gameId = await CreateGameAsync(h);
        h.Db.Nations.Add(new Nation { Id = "n1", GameId = gameId, Name = "N1", Allegiance = "neutral" });
        h.Db.Nations.Add(new Nation { Id = "n2", GameId = gameId, Name = "N2", Allegiance = "neutral" });
        var invited = await h.Db.Players.FirstAsync(p => p.GameId == gameId && p.UserId == "invited");
        invited.NationId = "n1";
        await h.Db.SaveChangesAsync();

        var nations = Value(await Controller(h, "creator", testAdmin: true).GetNations(gameId));
        var list = nations.GetProperty("nations").EnumerateArray().ToList();
        Assert.True(list.First(n => n.GetProperty("Id").GetString() == "n1").GetProperty("taken").GetBoolean());
        Assert.False(list.First(n => n.GetProperty("Id").GetString() == "n2").GetProperty("taken").GetBoolean());

        Assert.Equal(403, Status(await Controller(h, "stranger").State(gameId, null)));
        Assert.True(IsOk(await Controller(h, "invited").State(gameId, null)));
    }
}
