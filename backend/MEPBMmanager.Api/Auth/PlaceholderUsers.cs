using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Auth;

// Invitados aún no registrados: se crea un User placeholder con la contraseña
// bloqueada ("*", nunca un hash BCrypt) para no violar FK_Players_Users_UserId.
// Al registrarse con ese mismo email, Register "reclama" la fila (misma Id) y
// todas las invitaciones pendientes (Player + GameAdmin) ya quedan enlazadas.
public static class PlaceholderUsers
{
    public const string LockedPasswordMarker = "*";

    public static bool IsPlaceholder(User user) => user.Password == LockedPasswordMarker;

    // Devuelve el existente o crea el placeholder (sin SaveChanges; lo hace el llamador).
    public static async Task<User> EnsurePlaceholderAsync(MepbmDbContext db, string email, string lang)
    {
        var existing = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (existing != null) return existing;

        var baseName = email.Split('@')[0];
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "player";
        var username = baseName;
        for (var i = 2; await db.Users.AnyAsync(u => u.Username == username); i++)
            username = $"{baseName}{i}";

        var user = new User
        {
            Id = Guid.NewGuid().ToString(),
            Email = email,
            Username = username,
            Password = LockedPasswordMarker,
            RoleId = Roles.GameUser,
            PreferredLanguage = string.IsNullOrWhiteSpace(lang) ? "en" : lang
        };
        db.Users.Add(user);
        return user;
    }
}
