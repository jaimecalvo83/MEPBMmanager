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
using Microsoft.Extensions.Logging.Abstractions;

namespace MEPBMmanager.Tests;

/// <summary>
/// Auth sin HTTP: AuthController con Claims falsos + InMemory + remitente falso.
/// Cubre registro con reclamación de invitado, cambio de contraseña y el ciclo
/// forgot -&gt; reset (hash, caducidad, un solo uso, sin enumerar, placeholders fuera).
/// </summary>
public class AuthControllerTests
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
            ["Jwt:Secret"] = new string('x', 40),
            ["Jwt:Issuer"] = "test",
            ["Jwt:Audience"] = "test",
            ["AppUrl"] = "http://localhost:5173",
        }).Build();
        return new Harness(new MepbmDbContext(opts), new FakeEmails(), config);
    }

    private static AuthController Controller(Harness harness, string? userId)
    {
        var claims = userId == null
            ? new List<Claim>()
            : new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new AuthController(harness.Db, harness.Config, harness.Emails, NullLogger<AuthController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static bool IsOk(IActionResult result) => result is OkObjectResult;

    private static int Status(IActionResult result) =>
        result is ObjectResult o && o.StatusCode.HasValue ? o.StatusCode.Value
        : result is StatusCodeResult s ? s.StatusCode : 0;

    private static JsonElement Value(IActionResult result) =>
        JsonSerializer.SerializeToElement((result as ObjectResult)?.Value);

    private static string UserIdOf(IActionResult registerResult) =>
        Value(registerResult).GetProperty("user").GetProperty("Id").GetString()!;

    private static string TokenFromLastEmail(FakeEmails emails)
    {
        var body = emails.Sent[^1].Body;
        var marker = "token=";
        var start = body.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var end = body.IndexOfAny(['"', '\'', '&', '<'], start);
        return body[start..(end < 0 ? body.Length : end)];
    }

    [Fact]
    public async Task Register_Then_Login_And_Me()
    {
        var harness = NewHarness();
        var anonymous = Controller(harness, null);

        var registered = await anonymous.Register(new RegisterRequest("a@x.com", "alice", "secret1", "es"));
        Assert.True(IsOk(registered));
        var userId = UserIdOf(registered);

        var logged = await anonymous.Login(new LoginRequest("a@x.com", "secret1"));
        Assert.True(IsOk(logged));

        var me = await Controller(harness, userId).Me();
        Assert.True(IsOk(me));
        Assert.Equal("alice", Value(me).GetProperty("user").GetProperty("Username").GetString());
    }

    [Fact]
    public async Task Register_ReclaimsPlaceholder_KeepingId()
    {
        var harness = NewHarness();
        var placeholder = await PlaceholderUsers.EnsurePlaceholderAsync(harness.Db, "guest@x.com", "en");
        await harness.Db.SaveChangesAsync();
        var placeholderId = placeholder.Id;

        var registered = await Controller(harness, null)
            .Register(new RegisterRequest("guest@x.com", "guestuser", "secret1", null));
        Assert.True(IsOk(registered));
        Assert.Equal(placeholderId, UserIdOf(registered));

        var logged = await Controller(harness, null).Login(new LoginRequest("guest@x.com", "secret1"));
        Assert.True(IsOk(logged));
    }

    [Fact]
    public async Task Login_Placeholder_IsRejected()
    {
        var harness = NewHarness();
        await PlaceholderUsers.EnsurePlaceholderAsync(harness.Db, "ghost@x.com", "en");
        await harness.Db.SaveChangesAsync();

        var logged = await Controller(harness, null).Login(new LoginRequest("ghost@x.com", "whatever"));
        Assert.Equal(401, Status(logged));
    }

    [Fact]
    public async Task ChangePassword_RotatesCredential()
    {
        var harness = NewHarness();
        var anonymous = Controller(harness, null);
        var userId = UserIdOf(await anonymous.Register(new RegisterRequest("b@x.com", "bob", "oldpass1", null)));

        var changed = await Controller(harness, userId)
            .ChangePassword(new ChangePasswordRequest("oldpass1", "newpass1"));
        Assert.True(IsOk(changed));

        Assert.True(IsOk(await anonymous.Login(new LoginRequest("b@x.com", "newpass1"))));
        Assert.Equal(401, Status(await anonymous.Login(new LoginRequest("b@x.com", "oldpass1"))));
    }

    [Fact]
    public async Task ChangePassword_WrongCurrent_401()
    {
        var harness = NewHarness();
        var userId = UserIdOf(await Controller(harness, null)
            .Register(new RegisterRequest("c@x.com", "carol", "oldpass1", null)));

        var changed = await Controller(harness, userId)
            .ChangePassword(new ChangePasswordRequest("nope", "newpass1"));
        Assert.Equal(401, Status(changed));
    }

    [Fact]
    public async Task ChangePassword_ShortNew_400()
    {
        var harness = NewHarness();
        var userId = UserIdOf(await Controller(harness, null)
            .Register(new RegisterRequest("d@x.com", "dave", "oldpass1", null)));

        var changed = await Controller(harness, userId)
            .ChangePassword(new ChangePasswordRequest("oldpass1", "abc"));
        Assert.Equal(400, Status(changed));
    }

    [Fact]
    public async Task Forgot_UnknownEmail_StillOkWithoutSideEffects()
    {
        var harness = NewHarness();

        var result = await Controller(harness, null).ForgotPassword(new ForgotPasswordRequest("nobody@x.com"));
        Assert.True(IsOk(result));
        Assert.Empty(harness.Emails.Sent);
    }

    [Fact]
    public async Task Forgot_Known_SetsHashAndSendsLink()
    {
        var harness = NewHarness();
        await Controller(harness, null).Register(new RegisterRequest("e@x.com", "erin", "secret12", null));

        var result = await Controller(harness, null).ForgotPassword(new ForgotPasswordRequest("e@x.com"));
        Assert.True(IsOk(result));
        Assert.Single(harness.Emails.Sent);

        var user = await harness.Db.Users.SingleAsync(u => u.Email == "e@x.com");
        Assert.NotNull(user.PasswordResetTokenHash);
        Assert.True(user.PasswordResetExpiresAt > DateTime.UtcNow);
        // El email trae un enlace con token y el hash no es el token en claro.
        var token = TokenFromLastEmail(harness.Emails);
        Assert.NotEmpty(token);
        Assert.DoesNotContain(token, user.PasswordResetTokenHash);
    }

    [Fact]
    public async Task Forgot_Placeholder_NoTokenNoEmail()
    {
        var harness = NewHarness();
        await PlaceholderUsers.EnsurePlaceholderAsync(harness.Db, "invited@x.com", "en");
        await harness.Db.SaveChangesAsync();

        var result = await Controller(harness, null).ForgotPassword(new ForgotPasswordRequest("invited@x.com"));
        Assert.True(IsOk(result));
        Assert.Empty(harness.Emails.Sent);
        var user = await harness.Db.Users.SingleAsync(u => u.Email == "invited@x.com");
        Assert.Null(user.PasswordResetTokenHash);
    }

    [Fact]
    public async Task Reset_WithEmailedToken_SucceedsOnce()
    {
        var harness = NewHarness();
        var anonymous = Controller(harness, null);
        await anonymous.Register(new RegisterRequest("f@x.com", "fred", "secret12", null));
        await anonymous.ForgotPassword(new ForgotPasswordRequest("f@x.com"));
        var token = TokenFromLastEmail(harness.Emails);

        var reset = await anonymous.ResetPassword(new ResetPasswordRequest("f@x.com", token, "brandnew1"));
        Assert.True(IsOk(reset), "reset con token del email debe ser Ok");
        var relogin = await anonymous.Login(new LoginRequest("f@x.com", "brandnew1"));
        Assert.True(IsOk(relogin), "login con la nueva contraseña debe ser Ok");

        var user = await harness.Db.Users.SingleAsync(u => u.Email == "f@x.com");
        Assert.Null(user.PasswordResetTokenHash);

        var reuse = await anonymous.ResetPassword(new ResetPasswordRequest("f@x.com", token, "another11"));
        Assert.Equal(400, Status(reuse));
    }

    [Fact]
    public async Task Login_WithSeededRole_ReturnsRoleName()
    {
        var harness = NewHarness();
        harness.Db.Roles.Add(new Role { Id = "game_user", Name = "Game User" });
        await harness.Db.SaveChangesAsync();

        var anonymous = Controller(harness, null);
        await anonymous.Register(new RegisterRequest("r@x.com", "ruth", "secret12", null));

        var logged = await anonymous.Login(new LoginRequest("r@x.com", "secret12"));
        Assert.True(IsOk(logged));
        Assert.Equal("Game User", Value(logged).GetProperty("user").GetProperty("role").GetString());
    }

    [Fact]
    public async Task Reset_WrongToken_400()
    {
        var harness = NewHarness();
        var anonymous = Controller(harness, null);
        await anonymous.Register(new RegisterRequest("g@x.com", "gina", "secret12", null));
        await anonymous.ForgotPassword(new ForgotPasswordRequest("g@x.com"));

        var reset = await anonymous.ResetPassword(new ResetPasswordRequest("g@x.com", "not-the-token", "brandnew1"));
        Assert.Equal(400, Status(reset));
    }

    [Fact]
    public async Task Reset_Expired_400()
    {
        var harness = NewHarness();
        var anonymous = Controller(harness, null);
        await anonymous.Register(new RegisterRequest("h@x.com", "hank", "secret12", null));
        await anonymous.ForgotPassword(new ForgotPasswordRequest("h@x.com"));
        var token = TokenFromLastEmail(harness.Emails);

        var user = await harness.Db.Users.SingleAsync(u => u.Email == "h@x.com");
        user.PasswordResetExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await harness.Db.SaveChangesAsync();

        var reset = await anonymous.ResetPassword(new ResetPasswordRequest("h@x.com", token, "brandnew1"));
        Assert.Equal(400, Status(reset));
    }
}
