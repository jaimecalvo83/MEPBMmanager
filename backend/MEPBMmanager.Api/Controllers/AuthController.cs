using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using MEPBMmanager.Api.Auth;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace MEPBMmanager.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly MepbmDbContext _db;
    private readonly IConfiguration _config;
    private readonly IEmailSender _emails;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        MepbmDbContext db,
        IConfiguration config,
        IEmailSender emails,
        ILogger<AuthController> logger)
    {
        _db = db;
        _config = config;
        _emails = emails;
        _logger = logger;
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Username) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            request.Password.Length < 6)
        {
            return BadRequest(new { error = "Email, username and password (min 6 chars) are required" });
        }

        var existingUser = await _db.Users.FirstOrDefaultAsync(u => u.Email == request.Email);
        if (existingUser != null)
        {
            // Invitado pendiente (placeholder creado al invitar): reclama la cuenta
            // (misma Id) y todas sus invitaciones/roles quedan enlazados.
            if (!PlaceholderUsers.IsPlaceholder(existingUser))
                return Conflict(new { error = "Email already registered" });

            var usernameTaken = await _db.Users.AnyAsync(u => u.Username == request.Username && u.Id != existingUser.Id);
            if (usernameTaken)
                return Conflict(new { error = "Username already taken" });

            existingUser.Username = request.Username;
            existingUser.Password = BCrypt.Net.BCrypt.HashPassword(request.Password);
            if (!string.IsNullOrWhiteSpace(request.PreferredLanguage))
                existingUser.PreferredLanguage = request.PreferredLanguage;
            await _db.SaveChangesAsync();

            var claimedToken = GenerateToken(existingUser);
            return Ok(new { token = claimedToken, user = new { existingUser.Id, existingUser.Email, existingUser.Username, existingUser.RoleId, existingUser.PreferredLanguage } });
        }

        var usernameExists = await _db.Users.AnyAsync(u => u.Username == request.Username);
        if (usernameExists)
            return Conflict(new { error = "Username already taken" });

        var defaultRole = await _db.Roles.FirstOrDefaultAsync(r => r.Id == "game_user");

        var lang = string.IsNullOrWhiteSpace(request.PreferredLanguage) ? "en" : request.PreferredLanguage;

        var user = new User
        {
            Id = Guid.NewGuid().ToString(),
            Email = request.Email,
            Username = request.Username,
            Password = BCrypt.Net.BCrypt.HashPassword(request.Password),
            RoleId = defaultRole?.Id ?? "game_user",
            PreferredLanguage = lang
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        var token = GenerateToken(user);
        return Ok(new { token, user = new { user.Id, user.Email, user.Username, user.RoleId, user.PreferredLanguage } });
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        // Sin Include: el rol se carga aparte para no convertir el login en
        // inner join (un RoleId sin fila en Roles dejaba fuera al usuario).
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == request.Email);
        if (user == null || PlaceholderUsers.IsPlaceholder(user) || !BCrypt.Net.BCrypt.Verify(request.Password, user.Password))
            return Unauthorized(new { error = "Invalid credentials" });

        var roleName = await _db.Roles
            .Where(r => r.Id == user.RoleId).Select(r => r.Name).FirstOrDefaultAsync();
        var token = GenerateToken(user);
        return Ok(new { token, user = new { user.Id, user.Email, user.Username, user.RoleId, user.PreferredLanguage, role = roleName } });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null)
            return NotFound(new { error = "User not found" });

        var roleName = await _db.Roles
            .Where(r => r.Id == user.RoleId).Select(r => r.Name).FirstOrDefaultAsync();
        return Ok(new { user = new { user.Id, user.Email, user.Username, user.RoleId, user.PreferredLanguage, role = roleName } });
    }

    [HttpPatch("language")]
    [Authorize]
    public async Task<IActionResult> UpdateLanguage([FromBody] UpdateLanguageRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null)
            return NotFound(new { error = "User not found" });

        var lang = request.Language?.ToLower() == "es" ? "es" : "en";
        user.PreferredLanguage = lang;
        await _db.SaveChangesAsync();

        return Ok(new { user.PreferredLanguage });
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 6)
            return BadRequest(new { error = "New password (min 6 chars) is required" });

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null)
            return NotFound(new { error = "User not found" });

        if (PlaceholderUsers.IsPlaceholder(user) ||
            !BCrypt.Net.BCrypt.Verify(request.CurrentPassword ?? "", user.Password))
            return Unauthorized(new { error = "Invalid credentials" });

        user.Password = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        await _db.SaveChangesAsync();

        return Ok(new { ok = true });
    }

    // Siempre 200 con mensaje genérico: no revela si el email existe.
    // El token vivo solo en el email; aquí solo se guarda su SHA256 (24h).
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request)
    {
        var email = request.Email?.Trim() ?? "";
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user != null && !PlaceholderUsers.IsPlaceholder(user))
        {
            var tokenBytes = RandomNumberGenerator.GetBytes(32);
            var token = Convert.ToBase64String(tokenBytes)
                .Replace("+", "-").Replace("/", "_").TrimEnd('=');
            user.PasswordResetTokenHash = HashResetToken(token);
            user.PasswordResetExpiresAt = DateTime.UtcNow.AddHours(24);
            await _db.SaveChangesAsync();

            var appUrl = (_config["AppUrl"] ?? "http://localhost:5173").TrimEnd('/');
            var link = $"{appUrl}/reset-password?email={Uri.EscapeDataString(user.Email)}&token={token}";
            var es = user.PreferredLanguage == "es";
            _logger.LogInformation("Password reset requested for {Email}: {Link}", user.Email, link);
            await _emails.SendAsync(
                user.Email,
                es ? "Recupera tu contraseña de MEPBMmanager" : "Reset your MEPBMmanager password",
                es ? $"Pide un enlace nuevo si caduca (24h).<br><a href=\"{link}\">Cambiar contraseña</a>"
                   : $"Ask for a new link if it expires (24h).<br><a href=\"{link}\">Change password</a>");
        }

        return Ok(new { ok = true });
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 6)
            return BadRequest(new { error = "New password (min 6 chars) is required" });

        var email = request.Email?.Trim() ?? "";
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user == null || PlaceholderUsers.IsPlaceholder(user) ||
            user.PasswordResetTokenHash == null || user.PasswordResetExpiresAt == null ||
            user.PasswordResetExpiresAt < DateTime.UtcNow ||
            !FixedTimeEquals(user.PasswordResetTokenHash, HashResetToken(request.Token ?? "")))
            return BadRequest(new { error = "Invalid or expired token" });

        user.Password = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        user.PasswordResetTokenHash = null;
        user.PasswordResetExpiresAt = null;
        await _db.SaveChangesAsync();

        return Ok(new { ok = true });
    }

    private static string HashResetToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes);
    }

    private static bool FixedTimeEquals(string expectedHex, string actualHex)
    {
        var expected = Encoding.UTF8.GetBytes(expectedHex);
        var actual = Encoding.UTF8.GetBytes(actualHex);
        return expected.Length == actual.Length &&
               CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private string GenerateToken(User user)
    {
        var securityKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(_config["Jwt:Secret"]!));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.RoleId),
            new Claim("preferred_language", user.PreferredLanguage)
        };

        var expirationInDays = _config.GetValue<int>("Jwt:ExpirationInDays", 7);

        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"],
            audience: _config["Jwt:Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddDays(expirationInDays),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

public record RegisterRequest(string Email, string Username, string Password, string? PreferredLanguage);
public record LoginRequest(string Email, string Password);
public record UpdateLanguageRequest(string? Language);
public record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public record ForgotPasswordRequest(string? Email);
public record ResetPasswordRequest(string? Email, string? Token, string? NewPassword);
