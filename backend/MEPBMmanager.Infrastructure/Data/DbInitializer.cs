using MEPBMmanager.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Infrastructure.Data;

public static class DbInitializer
{
    // adminEmail/adminPassword solo aplican en BD nuevas (SeedUsers no toca
    // usuarios existentes). demoUsers=false crea solo el admin (para prod).
    public static async Task SeedAsync(
        MepbmDbContext db,
        string? adminEmail = null,
        string? adminPassword = null,
        bool demoUsers = true)
    {
        await SeedRoles(db);
        await SeedUsers(db);
        await SeedGameTypes(db);
        // Sin SeedNationTemplates: el 2950 real sale de map2950_initial.json
        // (Map2950Seeder) y 1650/pruebas están inhabilitados de momento.
    }

    private static async Task SeedRoles(MepbmDbContext db)
    {
        var roles = new (string Id, string Name, string Description)[]
        {
            ("game_user", "Game User", "Regular player in production games"),
            ("test_user", "Test User", "Regular player in test games"),
            ("game_admin", "Game Admin", "Admin in production games"),
            ("test_admin", "Test Admin", "Full access to everything")
        };

        foreach (var (id, name, description) in roles)
        {
            if (await db.Roles.AnyAsync(r => r.Id == id)) continue;
            db.Roles.Add(new Role
            {
                Id = id,
                Name = name,
                Description = description
            });
        }
        await db.SaveChangesAsync();
    }

    private static async Task SeedUsers(
        MepbmDbContext db,
        string? adminEmail = null,
        string? adminPassword = null,
        bool demoUsers = true)
    {
        if (await db.Users.AnyAsync()) return;

        var users = new List<(string Username, string Email, string Password, string RoleId)>();

        if (demoUsers)
        {
            users.AddRange(new (string Username, string Email, string Password, string RoleId)[]
            {
                ("alice", "alice@example.com", "alicepass1", "game_user"),
                ("bob", "bob@example.com", "bobpass1", "game_user"),
                ("carol", "carol@example.com", "carolpass1", "game_user"),
                ("dave", "dave@example.com", "davepass1", "game_user"),
                ("eve", "eve@example.com", "evepass1", "game_user"),
                ("frank", "frank@example.com", "frankpass1", "game_user"),
                ("grace", "grace@example.com", "gracepass1", "game_user"),
                ("hank", "hank@example.com", "hankpass1", "game_user"),
                ("iris", "iris@example.com", "irispass1", "game_user"),
                ("jack", "jack@example.com", "jackpass1", "game_user"),
                ("tina", "tina@example.com", "tinapass1", "test_admin"),
            });
        }

        // Super-admin inicial: override por env Seed:AdminEmail/Password en BD nuevas.
        var adminEmailNorm = string.IsNullOrWhiteSpace(adminEmail) ? "admin@admin.com" : adminEmail.Trim().ToLower();
        var adminPasswordNorm = string.IsNullOrWhiteSpace(adminPassword) ? "admin123" : adminPassword;
        var adminUsername = adminEmailNorm.Split('@')[0];
        users.Add((adminUsername, adminEmailNorm, adminPasswordNorm, "test_admin"));

        foreach (var (username, email, password, roleId) in users)
        {
            db.Users.Add(new User
            {
                Id = Guid.NewGuid().ToString(),
                Username = username,
                Email = email,
                Password = BCrypt.Net.BCrypt.HashPassword(password),
                RoleId = roleId
            });
        }
        await db.SaveChangesAsync();
    }

    private static async Task SeedGameTypes(MepbmDbContext db)
    {
        // 2950 real + DUO (pruebas: duelo 2P en mapa pequeño).
        // 1650/pruebas clásicas inhabilitados de momento.
        var types = new (string Code, string Name, string Desc)[]
        {
            ("2950", "Third Age 2950", "Guerra del Anillo inminente"),
            ("DUO", "Duelo 2P", "Pruebas: 1 libre + 1 oscuro en mapa pequeño")
        };
        foreach (var t in types)
        {
            if (await db.GameTypes.AnyAsync(g => g.Code == t.Code)) continue;
            db.GameTypes.Add(new GameType
            {
                Id = Guid.NewGuid().ToString(),
                Code = t.Code,
                Name = t.Name,
                Description = t.Desc
            });
        }
        await db.SaveChangesAsync();
    }

    // NOTA: sin templates. El 2950 real sale de map2950_initial.json
    // (Map2950Seeder); 1650/pruebas inhabilitados de momento.
    // Si se rehabilitan, recuperar este fichero de git (era SeedNationTemplates
    // + Build2950Nations + NT + ComputeStartHex + InsertNationTemplateRaw).
}
