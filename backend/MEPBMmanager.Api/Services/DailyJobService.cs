using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Services;

// Job diario 11:00 Madrid: recordatorios de setup (días 3/5 + reporte admin + expiración)
// y de turnos (40%/80% solo a pendientes + autoprocesado al deadline con mail de resultados).
public class DailyJobService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _cfg;
    private readonly ILogger<DailyJobService> _log;

    public DailyJobService(IServiceScopeFactory scopes, IConfiguration cfg, ILogger<DailyJobService> log)
    {
        _scopes = scopes;
        _cfg = cfg;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_cfg.GetValue<bool>("Jobs:RunAtStartup", false))
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) { _log.LogError(ex, "DailyJob failed at startup"); }
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!_cfg.GetValue<bool>("Jobs:Enabled", true))
            {
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                continue;
            }
            var now = DateTime.UtcNow;
            var next = GameScheduling.NextElevenAmUtc(now);
            var delay = next - now;
            if (delay < TimeSpan.FromSeconds(30)) delay = TimeSpan.FromSeconds(30);
            _log.LogInformation("DailyJob next run at {Next:u} (in {Delay})", next, delay);
            try { await Task.Delay(delay, stoppingToken); }
            catch (TaskCanceledException) { break; }
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) { _log.LogError(ex, "DailyJob failed"); }
        }
    }

    // Disparable también desde POST /api/jobs/run-daily (test_admin).
    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MepbmDbContext>();
        var email = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var processor = scope.ServiceProvider.GetRequiredService<TurnProcessor>();
        var now = DateTime.UtcNow;
        await ProcessSetupsAsync(db, email, now, ct);
        await ProcessTurnsAsync(db, email, processor, now, ct);
    }

    private async Task ProcessSetupsAsync(MepbmDbContext db, IEmailSender email, DateTime now, CancellationToken ct)
    {
        var appUrl = _cfg["AppUrl"] ?? "http://localhost:5173";
        var games = await db.Games
            .Include(g => g.Players).ThenInclude(p => p.User)
            .Include(g => g.GameAdmins).ThenInclude(ga => ga.User)
            .Where(g => g.Status == "setup" && g.SetupDeadlineUtc != null)
            .ToListAsync(ct);
        foreach (var game in games)
        {
            try
            {
                var deadline = game.SetupDeadlineUtc!.Value;
                var start = deadline.AddDays(-7);
                var elapsed = Math.Max(0, (int)Math.Floor((now - start).TotalDays));
                var pending = game.Players.Where(p => !p.IsReady).ToList();
                var adminUserIds = game.GameAdmins.Select(ga => ga.UserId).ToHashSet();
                var fallbackLang = game.GameAdmins.FirstOrDefault(ga => ga.User != null)?.User?.PreferredLanguage ?? "en";

                foreach (var (day, sent) in new[] { (3, game.SetupReminderDay3Sent), (5, game.SetupReminderDay5Sent) })
                {
                    if (elapsed >= day && !sent && pending.Count > 0)
                    {
                        foreach (var p in pending)
                        {
                            var to = p.User?.Email ?? p.Email;
                            if (string.IsNullOrWhiteSpace(to)) continue;
                            var lang = NormLang(p.User?.PreferredLanguage ?? fallbackLang);
                            var isAdmin = adminUserIds.Contains(p.UserId);
                            var (s, h) = EmailTemplates.SetupReminder(game.Name, appUrl, isAdmin, lang, day, deadline);
                            await email.SendAsync(to, s, h);
                        }
                        if (day == 3) game.SetupReminderDay3Sent = true;
                        else game.SetupReminderDay5Sent = true;
                    }
                }

                // Reporte diario a admins (una vez por día Madrid).
                var madridToday = TimeZoneInfo.ConvertTimeFromUtc(now, GameScheduling.MadridTz).Date;
                var lastReport = game.LastSetupAdminReportUtc == null
                    ? (DateOnly?)null
                    : DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                        DateTime.SpecifyKind(game.LastSetupAdminReportUtc.Value, DateTimeKind.Utc), GameScheduling.MadridTz));
                if (DateOnly.FromDateTime(madridToday) != lastReport)
                {
                    var accepted = game.Players.Where(p => p.IsReady)
                        .Select(p => (Name: p.User?.Username ?? p.User?.Email ?? p.Email ?? "?",
                                      Email: p.User?.Email ?? p.Email ?? "?",
                                      AcceptedAt: p.AcceptedAt == null ? "-" :
                                          GameScheduling.FormatMadrid(p.AcceptedAt.Value, "es")))
                        .ToList();
                    var pendList = pending
                        .Select(p => (Name: p.User?.Username ?? p.Email ?? "?",
                                      Email: p.User?.Email ?? p.Email ?? "?"))
                        .ToList();
                    foreach (var ga in game.GameAdmins.Where(a => a.User != null))
                    {
                        var lang = NormLang(ga.User!.PreferredLanguage);
                        var (s, h) = EmailTemplates.SetupAdminReport(game.Name, lang, deadline, accepted, pendList);
                        await email.SendAsync(ga.User!.Email, s, h);
                    }
                    game.LastSetupAdminReportUtc = now;
                }

                // Expiración: solo el primer día tras el deadline (el Start manual envía el GameStarted con link).
                if (now >= deadline && (now - deadline).TotalDays < 1)
                {
                    var acceptedCount = game.Players.Count(p => p.IsReady);
                    foreach (var ga in game.GameAdmins.Where(a => a.User != null))
                    {
                        var lang = NormLang(ga.User!.PreferredLanguage);
                        var (s, h) = EmailTemplates.SetupExpired(game.Name, appUrl, lang, acceptedCount);
                        await email.SendAsync(ga.User!.Email, s, h);
                    }
                }
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) { _log.LogError(ex, "Setup job failed for game {GameId}", game.Id); }
        }
    }

    private async Task ProcessTurnsAsync(MepbmDbContext db, IEmailSender email, TurnProcessor processor, DateTime now, CancellationToken ct)
    {
        var appUrl = _cfg["AppUrl"] ?? "http://localhost:5173";
        var games = await db.Games.Include(g => g.Players).ThenInclude(p => p.User)
            .Where(g => g.Status == "active").ToListAsync(ct);
        foreach (var game in games)
        {
            try
            {
                var turn = await db.Turns.Where(t => t.GameId == game.Id && t.Status == "orders_open")
                    .OrderByDescending(t => t.Number).FirstOrDefaultAsync(ct);
                if (turn == null) continue;
                var interval = Math.Max(1, game.TurnIntervalDays);
                var start = turn.Deadline.AddDays(-interval);
                var elapsed = Math.Max(0, (int)Math.Floor((now - start).TotalDays));

                // Pendientes = jugadores con nación y 0 órdenes en el turno.
                var ordersByNation = await db.Orders.Where(o => o.TurnId == turn.Id)
                    .GroupBy(o => o.NationId).Select(g => g.Key).ToListAsync(ct);
                var done = new HashSet<string>(ordersByNation);
                var pendingPlayers = game.Players
                    .Where(p => p.NationId != null && !done.Contains(p.NationId!)).ToList();

                if (interval > 1 && pendingPlayers.Count > 0)
                {
                    var (d40, d80) = GameScheduling.ReminderDays(interval);
                    foreach (var (day, pct, sent) in new[] { (d40, 40, turn.Reminder40Sent), (d80, 80, turn.Reminder80Sent) })
                    {
                        if (day > 0 && elapsed >= day && !sent)
                        {
                            foreach (var p in pendingPlayers)
                            {
                                var to = p.User?.Email ?? p.Email;
                                if (string.IsNullOrWhiteSpace(to)) continue;
                                var lang = NormLang(p.User?.PreferredLanguage);
                                var (s, h) = EmailTemplates.TurnReminder(game.Name, appUrl, game.Id, turn.Number, pct, turn.Deadline, lang);
                                await email.SendAsync(to, s, h);
                            }
                            if (pct == 40) turn.Reminder40Sent = true;
                            else turn.Reminder80Sent = true;
                            await db.SaveChangesAsync(ct);
                        }
                    }
                }

                if (now >= turn.Deadline)
                {
                    var processed = await processor.ProcessTurnAsync(game.Id);
                    if (processed != null)
                    {
                        var players = await db.Players.Include(p => p.User)
                            .Where(p => p.GameId == game.Id && p.NationId != null).ToListAsync(ct);
                        foreach (var p in players)
                        {
                            var to = p.User?.Email ?? p.Email;
                            if (string.IsNullOrWhiteSpace(to)) continue;
                            var lang = NormLang(p.User?.PreferredLanguage);
                            var (s, h) = EmailTemplates.TurnProcessed(game.Name, appUrl, game.Id, turn.Number, lang);
                            await email.SendAsync(to, s, h);
                        }
                    }
                }
            }
            catch (Exception ex) { _log.LogError(ex, "Turn job failed for game {GameId}", game.Id); }
        }
    }

    private static string NormLang(string? lang) => string.IsNullOrWhiteSpace(lang) ? "en" : lang!.ToLower() == "es" ? "es" : "en";
}
