using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

[assembly: InternalsVisibleTo("MEPBMmanager.Tests")]

var builder = WebApplication.CreateBuilder(args);

// Database
builder.Services.AddDbContext<MepbmDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// JWT Authentication (fail-fast en Production con secreto placeholder o corto)
var jwtSecret = builder.Configuration["Jwt:Secret"]!;
if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Length < 32
    || jwtSecret.Contains("change-this-in-production", StringComparison.OrdinalIgnoreCase)
    || jwtSecret.Contains("change-in-production", StringComparison.OrdinalIgnoreCase))
{
    var msg = "Jwt:Secret no válido: define un secreto real de mínimo 32 caracteres " +
              "(env Jwt__Secret / ${JWT_SECRET} en frontend/.env). El backend no arranca en Production con el placeholder de desarrollo.";
    if (builder.Environment.IsProduction())
        throw new InvalidOperationException(msg);
    Console.WriteLine($"ADVERTENCIA: {msg}");
}
var key = Encoding.ASCII.GetBytes(jwtSecret);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;
    options.MapInboundClaims = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(key),
        ValidateIssuer = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidateAudience = true,
        ValidAudience = builder.Configuration["Jwt:Audience"],
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero,
        RoleClaimType = ClaimTypes.Role
    };
});

builder.Services.AddAuthorization();
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddScoped<TurnProcessor>();
builder.Services.AddScoped<GameStartService>();
builder.Services.AddScoped<CombatResolver>();
builder.Services.AddScoped<TurnReportService>();
builder.Services.AddScoped<NationSnapshotService>();
builder.Services.AddSingleton<MEPBMmanager.Api.Services.IEmailSender, MEPBMmanager.Api.Services.SmtpEmailSender>();
builder.Services.AddSingleton<DailyJobService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DailyJobService>());
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MEPBMmanager.Api.Services.SmtpSettings>>().Value);
builder.Services.Configure<MEPBMmanager.Api.Services.SmtpSettings>(
    builder.Configuration.GetSection("Smtp"));

// CORS: orígenes configurables (en prod el navegador va al puerto 80 y nginx
// proxea /api en mismo origen; esto cubre acceso directo y otros despliegues).
// Env: Cors__AllowedOrigins="https://juego.ejemplo.com,http://localhost:5173"
var allowedOrigins = (builder.Configuration.GetValue<string>("Cors:AllowedOrigins") ?? "http://localhost:5173")
    .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
if (allowedOrigins.Length == 0) allowedOrigins = ["http://localhost:5173"];
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var app = builder.Build();

for (int attempt = 1; attempt <= 10; attempt++)
{
    try
    {
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MepbmDbContext>();
            await db.Database.MigrateAsync();
            
            var gameTypeCount = await db.GameTypes.CountAsync();
            Console.WriteLine($"GameTypes in DB: {gameTypeCount}");
            
            await DbInitializer.SeedAsync(db,
                builder.Configuration["Seed:AdminEmail"],
                builder.Configuration["Seed:AdminPassword"],
                builder.Configuration.GetValue<bool?>("Seed:DemoUsers") ?? true);
            Console.WriteLine("Seed completed successfully");
            
            var ntCount = await db.NationTemplates.CountAsync();
            Console.WriteLine($"NationTemplates in DB: {ntCount}");
        }
        break;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"DB init attempt {attempt} failed: {ex.InnerException?.Message ?? ex.Message}");
        if (attempt == 10) throw;
        await Task.Delay(3000);
    }
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors("AllowFrontend");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Liveness + readiness para healthchecks (compose) y balanceadores.
// Sin auth a propósito. 200 solo si hay conexión a postgres.
app.MapGet("/health", async (MepbmDbContext db) =>
{
    try
    {
        var ok = await db.Database.CanConnectAsync();
        return ok ? Results.Ok(new { status = "healthy" }) : Results.Problem("Database unreachable", statusCode: 503);
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message, statusCode: 503);
    }
});

// Métricas mínimas en formato Prometheus (sin auth, solo contadores).
// Para el perfil monitoring del compose (scrape cada 30s).
app.MapGet("/metrics", async (MepbmDbContext db) =>
{
    try
    {
        var games = await db.Games.GroupBy(g => g.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync();
        var pendingOrders = await db.Orders.CountAsync(o => o.Status == "pending");
        var openTurns = await db.Turns.CountAsync(t => t.Status == "orders_open");
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# HELP mepbm_up Backend reachable (always 1 here).");
        sb.AppendLine("# TYPE mepbm_up gauge");
        sb.AppendLine("mepbm_up 1");
        sb.AppendLine("# HELP mepbm_games_total Games by status.");
        sb.AppendLine("# TYPE mepbm_games_total gauge");
        foreach (var g in games)
            sb.AppendLine($"mepbm_games_total{{status=\"{g.Status}\"}} {g.Count}");
        sb.AppendLine("# HELP mepbm_orders_pending_total Pending orders.");
        sb.AppendLine("# TYPE mepbm_orders_pending_total gauge");
        sb.AppendLine($"mepbm_orders_pending_total {pendingOrders}");
        sb.AppendLine("# HELP mepbm_turns_open_total Turns accepting orders.");
        sb.AppendLine("# TYPE mepbm_turns_open_total gauge");
        sb.AppendLine($"mepbm_turns_open_total {openTurns}");
        return Results.Text(sb.ToString(), "text/plain; version=0.0.4");
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message, statusCode: 503);
    }
});

app.Run();
