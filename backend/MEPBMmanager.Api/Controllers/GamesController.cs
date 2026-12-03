using System.Security.Claims;
using MEPBMmanager.Api.Auth;
using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Controllers;

[ApiController]
[Route("api/games")]
public class GamesController : ControllerBase
{
    private readonly MepbmDbContext _db;
    private readonly IEmailSender _email;
    private readonly IConfiguration _cfg;
    private readonly GameStartService _gameStart;

    public GamesController(MepbmDbContext db, IEmailSender email, IConfiguration cfg, GameStartService gameStart)
    {
        _db = db;
        _email = email;
        _cfg = cfg;
        _gameStart = gameStart;
    }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> List()
    {
        var userId = User.GetUserId();

        IQueryable<Game> query = _db.Games;

        if (User.IsTestAdmin())
        {
            // test_admin sees everything
        }
        else
        {
            // game_user: only games where they're a player or game admin
            query = query.Where(g => g.Players.Any(p => p.UserId == userId)
                                     || g.GameAdmins.Any(ga => ga.UserId == userId));
        }

        var games = await query
            .OrderByDescending(g => g.CreatedAt)
            .Select(g => new
            {
                g.Id,
                g.Name,
                g.Status,
                g.CurrentTurn,
                g.MaxTurns,
                g.TurnIntervalDays,
                g.CreatedAt,
                g.StartedAt,
                playerCount = g.Players.Count,
                nationCount = g.Nations.Count,
                isPlayer = g.Players.Any(p => p.UserId == userId),
                isGameAdmin = g.GameAdmins.Any(ga => ga.UserId == userId),
                gameTypeCode = g.GameType.Code
            })
            .ToListAsync();

        return Ok(new { games });
    }

    [HttpDelete("{id}")]
    [Authorize]
    public async Task<IActionResult> Delete(string id)
    {
        var userId = User.GetUserId();

        var game = await _db.Games
            .Include(g => g.GameAdmins)
            .FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        // Only game admin can delete (creator is always a game admin)
        var isGameAdmin = game.GameAdmins.Any(ga => ga.UserId == userId);

        if (!isGameAdmin && !User.IsTestAdmin())
            return BadRequest(new { error = "Only game admin can delete" });

        // Only allow deletion if game never started (setup), was cancelled or already completed
        if (game.Status != "setup" && game.Status != "cancelled" && game.Status != "completed")
            return BadRequest(new { error = "Only setup, cancelled or completed games can be deleted" });

        // Delete all related entities first (foreign key constraints).
        // Orden: dependientes de personaje/turno primero, luego personajes,
        // luego naciones (los Players referencian NationId, van antes).
        var nationIds = await _db.Nations.Where(n => n.GameId == id).Select(n => n.Id).ToListAsync();
        var turnIds = await _db.Turns.Where(t => t.GameId == id).Select(t => t.Id).ToListAsync();
        var characterIds = await _db.Characters.Where(c => nationIds.Contains(c.NationId)).Select(c => c.Id).ToListAsync();

        _db.Guards.RemoveRange(await _db.Guards.Where(g => characterIds.Contains(g.CharacterId)).ToListAsync());
        _db.Spells.RemoveRange(await _db.Spells.Where(s => characterIds.Contains(s.CharacterId)).ToListAsync());
        _db.Artifacts.RemoveRange(await _db.Artifacts.Where(a => a.NationId != null && nationIds.Contains(a.NationId)).ToListAsync());
        _db.Artifacts.RemoveRange(await _db.Artifacts.Where(a => a.HeldByCharacterId != null && characterIds.Contains(a.HeldByCharacterId)).ToListAsync());
        _db.Orders.RemoveRange(await _db.Orders.Where(o => o.GameId == id).ToListAsync());
        _db.Encounters.RemoveRange(await _db.Encounters.Where(e => e.GameId == id).ToListAsync());
        _db.Messages.RemoveRange(await _db.Messages.Where(m => m.GameId == id).ToListAsync());
        _db.GameEvents.RemoveRange(await _db.GameEvents.Where(ge => ge.GameId == id).ToListAsync());
        _db.TurnResults.RemoveRange(await _db.TurnResults.Where(tr => turnIds.Contains(tr.TurnId)).ToListAsync());
        _db.Turns.RemoveRange(await _db.Turns.Where(t => t.GameId == id).ToListAsync());
        _db.MarketPrices.RemoveRange(await _db.MarketPrices.Where(mp => mp.GameId == id).ToListAsync());
        _db.HexTiles.RemoveRange(await _db.HexTiles.Where(h => h.GameId == id).ToListAsync());
        _db.Companies.RemoveRange(await _db.Companies.Where(c => nationIds.Contains(c.NationId)).ToListAsync());

        // Los Players apuntan a NationId: borrarlos antes que las naciones.
        _db.Players.RemoveRange(await _db.Players.Where(p => p.GameId == id).ToListAsync());

        _db.Characters.RemoveRange(await _db.Characters.Where(c => nationIds.Contains(c.NationId)).ToListAsync());
        _db.Armies.RemoveRange(await _db.Armies.Where(a => nationIds.Contains(a.NationId)).ToListAsync());
        _db.Navies.RemoveRange(await _db.Navies.Where(n => nationIds.Contains(n.NationId)).ToListAsync());
        _db.PopulationCentres.RemoveRange(await _db.PopulationCentres.Where(p => p.NationId != null && nationIds.Contains(p.NationId)).ToListAsync());
        _db.NationRelations.RemoveRange(await _db.NationRelations.Where(nr => nationIds.Contains(nr.NationId) || nationIds.Contains(nr.TargetNationId)).ToListAsync());
        _db.Nations.RemoveRange(await _db.Nations.Where(n => n.GameId == id).ToListAsync());

        // Delete game-level entities
        _db.GameAdmins.RemoveRange(await _db.GameAdmins.Where(ga => ga.GameId == id).ToListAsync());

        // Finally delete the game
        _db.Games.Remove(game);
        await _db.SaveChangesAsync();

        return Ok(new { message = "Game deleted successfully" });
    }

    // ── Reanudación/cancelación (solo game admin). La pausa se eliminó:
    // ya no se puede pausar desde la API; Resume queda como salida para
    // partidas que ya estuvieran en pausa, y Cancel sigue siendo solo admin.
    [HttpPost("{id}/resume")]
    [Authorize]
    public async Task<IActionResult> Resume(string id)
    {
        var userId = User.GetUserId();
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (!await _db.GameAdmins.AnyAsync(ga => ga.GameId == id && ga.UserId == userId) && !User.IsTestAdmin())
            return Forbid();

        if (game.Status != "paused")
            return BadRequest(new { error = "Only paused games can be resumed" });

        var pausedFor = game.PausedAtUtc == null ? TimeSpan.Zero : DateTime.UtcNow - game.PausedAtUtc.Value;
        game.Status = game.StartedAt == null ? "setup" : "active";
        game.PausedAtUtc = null;
        if (pausedFor > TimeSpan.Zero)
        {
            // Los plazos no corren en pausa: se desplazan por el tiempo pausado.
            if (game.SetupDeadlineUtc != null)
                game.SetupDeadlineUtc = game.SetupDeadlineUtc.Value.Add(pausedFor);
            var openTurn = await _db.Turns
                .Where(t => t.GameId == id && t.Status == "orders_open")
                .OrderByDescending(t => t.Number).FirstOrDefaultAsync();
            if (openTurn != null)
                openTurn.Deadline = openTurn.Deadline.Add(pausedFor);
        }
        await _db.SaveChangesAsync();
        await NotifyGameLifecycleAsync(id, EmailTemplates.GameResumed);

        return Ok(new { message = "Game resumed", status = game.Status });
    }

    [HttpPost("{id}/cancel")]
    [Authorize]
    public async Task<IActionResult> Cancel(string id)
    {
        var userId = User.GetUserId();
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (!await _db.GameAdmins.AnyAsync(ga => ga.GameId == id && ga.UserId == userId) && !User.IsTestAdmin())
            return Forbid();

        if (game.Status != "setup" && game.Status != "active" && game.Status != "paused")
            return BadRequest(new { error = "Only setup, active or paused games can be cancelled" });

        game.Status = "cancelled";
        game.PausedAtUtc = null;
        await _db.SaveChangesAsync();
        await NotifyGameLifecycleAsync(id, EmailTemplates.GameCancelled);

        return Ok(new { message = "Game cancelled", status = game.Status });
    }

    // Aviso de ciclo de vida a jugadores y admins (cada uno en su idioma).
    private async Task NotifyGameLifecycleAsync(
        string gameId,
        Func<string, string, string, string, (string Subject, string Html)> template)
    {
        try
        {
            var game = await _db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Id == gameId);
            if (game == null) return;
            var appUrl = _cfg["AppUrl"] ?? "http://localhost:5173";
            var sentTo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var players = await _db.Players.Include(p => p.User).Where(p => p.GameId == gameId).ToListAsync();
            foreach (var player in players)
            {
                var address = player.User?.Email ?? player.Email;
                if (string.IsNullOrWhiteSpace(address) || !sentTo.Add(address)) continue;
                var lang = string.IsNullOrWhiteSpace(player.User?.PreferredLanguage) ? "en" : player.User!.PreferredLanguage;
                var (subject, html) = template(game.Name, appUrl, gameId, lang);
                await _email.SendAsync(address, subject, html);
            }
            var admins = await _db.GameAdmins.Include(ga => ga.User).Where(ga => ga.GameId == gameId).ToListAsync();
            foreach (var admin in admins)
            {
                var address = admin.User?.Email;
                if (string.IsNullOrWhiteSpace(address) || !sentTo.Add(address)) continue;
                var lang = string.IsNullOrWhiteSpace(admin.User?.PreferredLanguage) ? "en" : admin.User!.PreferredLanguage;
                var (subject, html) = template(game.Name, appUrl, gameId, lang);
                await _email.SendAsync(address, subject, html);
            }
        }
        catch { /* el aviso no debe tumbar la operación */ }
    }

    [HttpPost]
    [Authorize]
    public async Task<IActionResult> Create([FromBody] CreateGameRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { error = "Game name is required" });

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // Módulos jugables: 2950 real y DUO (pruebas 2P). Sin fallback silencioso.
        var code = string.IsNullOrWhiteSpace(request.GameTypeCode) ? "2950" : request.GameTypeCode;
        if (code != "2950" && code != "DUO")
            return BadRequest(new { error = "Only the 2950 and DUO modules are enabled for now" });

        var gameType = await _db.GameTypes.FirstOrDefaultAsync(g => g.Code == code);
        if (gameType == null)
            return BadRequest(new { error = "Unknown game type" });

        var playerEmails = request.PlayerEmails ?? new List<string>();
        var adminEmails = (request.AdminEmails ?? new List<string>()).Select(e => e.Trim().ToLower()).ToList();
        var invitedUsers = new List<User>();

        foreach (var email in playerEmails)
        {
            var normalizedEmail = email.Trim().ToLower();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == normalizedEmail);
            if (user != null)
            {
                if (user.Id == userId)
                    return BadRequest(new { error = "Cannot invite yourself as player" });
                invitedUsers.Add(user);
            }
        }

        foreach (var adminEmail in adminEmails)
        {
            if (!playerEmails.Select(e => e.Trim().ToLower()).Contains(adminEmail))
                return BadRequest(new { error = $"Admin email {adminEmail} must be in the player list" });
        }

        if (adminEmails.Count < 1)
            return BadRequest(new { error = "Must invite at least 1 admin." });

        var interval = request.TurnIntervalDays ?? 14;
        if (!GameScheduling.IsValidTurnInterval(interval))
            return BadRequest(new { error = "TurnIntervalDays must be 1, 7 or 14" });

        var game = new Game
        {
            Id = Guid.NewGuid().ToString(),
            Name = request.Name,
            GameTypeId = gameType.Id,
            MaxTurns = request.MaxTurns ?? 200,
            TurnIntervalDays = interval,
            SetupDeadlineUtc = GameScheduling.SetupDeadlineUtc(DateTime.UtcNow)
        };
        _db.Games.Add(game);

        // Creator is always admin (accepted)
        _db.GameAdmins.Add(new GameAdmin
        {
            Id = Guid.NewGuid().ToString(),
            GameId = game.Id,
            UserId = userId,
            IsReady = true,
            AcceptedAt = DateTime.UtcNow
        });

        // Create players for existing users
        var creatorId = userId;
        foreach (var invitedUser in invitedUsers.Where(u => u.Id != creatorId).DistinctBy(u => u.Id))
        {
            _db.Players.Add(new Player
            {
                Id = Guid.NewGuid().ToString(),
                UserId = invitedUser.Id,
                GameId = game.Id,
                IsReady = false
            });

            if (adminEmails.Contains(invitedUser.Email))
            {
                _db.GameAdmins.Add(new GameAdmin
                {
                    Id = Guid.NewGuid().ToString(),
                    GameId = game.Id,
                    UserId = invitedUser.Id,
                    IsReady = false
                });
            }
        }

        // Invitados aún no registrados: User placeholder en la misma transacción
        // (evita violar FK_Players_Users_UserId). Al registrarse con ese email
        // reclaman la cuenta y la invitación ya queda enlazada, incluido admin.
        var placeholderUsers = new List<User>();
        var inviteLang = User.FindFirstValue("preferred_language") ?? "en";
        foreach (var newEmail in playerEmails.Select(e => e.Trim().ToLower()).Distinct())
        {
            if (invitedUsers.Any(u => u.Email == newEmail)) continue;

            var placeholder = await PlaceholderUsers.EnsurePlaceholderAsync(_db, newEmail, inviteLang);
            if (placeholderUsers.Any(u => u.Id == placeholder.Id)) continue;
            placeholderUsers.Add(placeholder);

            _db.Players.Add(new Player
            {
                Id = Guid.NewGuid().ToString(),
                UserId = placeholder.Id,
                GameId = game.Id,
                Email = newEmail,
                IsReady = false
            });

            if (adminEmails.Contains(newEmail))
            {
                _db.GameAdmins.Add(new GameAdmin
                {
                    Id = Guid.NewGuid().ToString(),
                    GameId = game.Id,
                    UserId = placeholder.Id,
                    IsReady = false
                });
            }
        }

        await _db.SaveChangesAsync();

        // Send invitation emails
        var appUrl = _cfg["AppUrl"] ?? "http://localhost:5173";
        var creatorName = User.FindFirstValue(ClaimTypes.Name) ?? "Unknown";
        var gameTypeId = gameType.Code;
        var maxTurns = request.MaxTurns ?? 200;
        var creatorLang = User.FindFirstValue("preferred_language") ?? "en";

        foreach (var invitedUser in invitedUsers.Where(u => u.Id != userId).DistinctBy(u => u.Id))
        {
            var lang = string.IsNullOrWhiteSpace(invitedUser.PreferredLanguage) ? "en" : invitedUser.PreferredLanguage;
            var isAdmin = adminEmails.Contains(invitedUser.Email);
            var (subject, html) = EmailTemplates.GameInviteRegistered(game.Name, gameTypeId, maxTurns, creatorName, appUrl, isAdmin, lang, game.SetupDeadlineUtc);
            await _email.SendAsync(invitedUser.Email, subject, html);
        }

        foreach (var placeholder in placeholderUsers)
        {
            var isAdmin = adminEmails.Contains(placeholder.Email);
            // New users get the creator's language
            var (subject, html) = EmailTemplates.GameInviteUnregistered(game.Name, gameTypeId, maxTurns, creatorName, appUrl, isAdmin, creatorLang, game.SetupDeadlineUtc);
            await _email.SendAsync(placeholder.Email, subject, html);
        }

        return StatusCode(201, new { game = new { game.Id, game.Name, gameTypeCode = gameType.Code, game.Status, game.SetupDeadlineUtc } });
    }

    [HttpGet("{id}")]
    [Authorize]
    public async Task<IActionResult> Get(string id)
    {
        var userId = User.GetUserId();

        var game = await _db.Games
            .Include(g => g.Nations)
            .Include(g => g.Players).ThenInclude(p => p.User)
            .Include(g => g.Turns)
            .Include(g => g.HexTiles)
            .Include(g => g.GameType)
            .FirstOrDefaultAsync(g => g.Id == id);

        if (game == null)
            return NotFound(new { error = "Game not found" });

        // test_admin sees everything; others must be a player
        if (!User.IsTestAdmin())
        {
            var isPlayer = game.Players.Any(p => p.UserId == userId);
            if (!isPlayer)
                return Forbid();
        }

        var result = new
        {
            game.Id,
            game.Name,
            gameTypeCode = game.GameType?.Code,
            game.Status,
            game.CurrentTurn,
            game.MaxTurns,
            game.TurnIntervalDays,
            game.CreatedAt,
            game.StartedAt,
            nations = game.Nations.Select(n => new
            {
                n.Id,
                n.Name,
                n.Allegiance,
                n.Color,
                n.TaxRate,
                n.Gold,
                n.Food,
                n.Timber,
                n.Leather,
                n.Bronze,
                n.Steel,
                n.Mithril,
                n.Mounts
            }),
            players = game.Players.Select(p => new { p.Id, p.NationId, p.Role, p.IsReady, user = new { p.User.Id, p.User.Username } }),
            turns = game.Turns.OrderByDescending(t => t.Number).Take(5)
                .Select(t => new { t.Id, t.Number, t.Status, t.Season, t.Deadline }),
            hexTiles = game.HexTiles
                .Select(h => new { h.Id, h.Q, h.R, h.Terrain, h.OwnerId, h.HasBridge, h.HasFord, h.HasMajorRiver, h.HasMinorRiver, h.HasRoad })
        };

        return Ok(new { game = result });
    }

    [HttpGet("{id}/nations")]
    [Authorize]
    public async Task<IActionResult> GetNations(string id)
    {
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        var takenNationIds = await _db.Players
            .Where(p => p.GameId == id && p.NationId != null)
            .Select(p => p.NationId!)
            .ToHashSetAsync();

        var nations = await _db.Nations
            .Where(n => n.GameId == id)
            .OrderBy(n => n.Name)
            .Select(n => new
            {
                n.Id,
                n.Name,
                n.Allegiance,
                n.Color,
                taken = takenNationIds.Contains(n.Id)
            })
            .ToListAsync();

        return Ok(new { nations });
    }

    [HttpPost("{id}/join")]
    [Authorize]
    public async Task<IActionResult> Join(string id, [FromBody] JoinGameRequest request)
    {
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "setup" && game.Status != "active")
            return BadRequest(new { error = "Cannot join this game" });

        if (game.Status == "active" && request.NationId != null)
            return BadRequest(new { error = "Pick your nation after joining" });

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        var existingPlayer = await _db.Players.FirstOrDefaultAsync(p => p.UserId == userId && p.GameId == id);
        if (existingPlayer != null)
            return Conflict(new { error = "Already joined this game" });

        if (request.NationId != null)
        {
            var nation = await _db.Nations.FirstOrDefaultAsync(n => n.Id == request.NationId && n.GameId == id);
            if (nation == null)
                return NotFound(new { error = "Nation not found" });

            var nationTaken = await _db.Players.FirstOrDefaultAsync(p => p.NationId == request.NationId && p.GameId == id);
            if (nationTaken != null)
                return Conflict(new { error = "Nation already taken" });
        }

        var player = new Player
        {
            Id = Guid.NewGuid().ToString(),
            UserId = userId,
            GameId = id,
            NationId = game.Status == "setup" ? request.NationId : null
        };

        _db.Players.Add(player);
        await _db.SaveChangesAsync();

        return StatusCode(201, new { player = new { player.Id, player.UserId, player.GameId, player.NationId, player.Role, player.IsReady, player.JoinedAt } });
    }

    [HttpPut("{id}/nation")]
    [Authorize]
    public async Task<IActionResult> UpdateNation(string id, [FromBody] UpdateNationRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        var player = await _db.Players.FirstOrDefaultAsync(p => p.UserId == userId && p.GameId == id);
        if (player == null)
            return NotFound(new { error = "You are not a player in this game" });

        // Setup: asignar libremente. Activa: solo reclamar si aún no tienes nación.
        if (game.Status != "setup" && !(game.Status == "active" && player.NationId == null))
            return BadRequest(new { error = "Can only claim a nation during setup, or an unassigned nation in an active game" });

        if (player.NationId != null)
            return BadRequest(new { error = "You already have a nation assigned" });

        var nation = await _db.Nations.FirstOrDefaultAsync(n => n.Id == request.NationId && n.GameId == id);
        if (nation == null)
            return NotFound(new { error = "Nation not found" });

        var nationTaken = await _db.Players.FirstOrDefaultAsync(p => p.NationId == request.NationId && p.GameId == id);
        if (nationTaken != null)
            return Conflict(new { error = "Nation already taken" });

        player.NationId = request.NationId;
        await _db.SaveChangesAsync();

        return Ok(new { player = new { player.Id, player.UserId, player.GameId, player.NationId, player.Role, player.IsReady, player.JoinedAt } });
    }

    [HttpPut("{id}/relations")]
    [Authorize]
    public async Task<IActionResult> SetRelation(string id, [FromBody] SetRelationRequest request)
    {
        var userId = User.GetUserId();

        var game = await _db.Games
            .Include(g => g.Players)
            .Include(g => g.GameAdmins)
            .FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        var player = game.Players.FirstOrDefault(p => p.UserId == userId);
        bool allowed = User.IsTestAdmin()
            || game.GameAdmins.Any(ga => ga.UserId == userId)
            || (player?.NationId == request.NationId);
        if (!allowed)
            return Forbid();

        if (request.NationId == request.TargetNationId)
            return BadRequest(new { error = "Cannot set a relation with itself" });

        var nation = await _db.Nations.FirstOrDefaultAsync(n => n.Id == request.NationId && n.GameId == id);
        var target = await _db.Nations.FirstOrDefaultAsync(n => n.Id == request.TargetNationId && n.GameId == id);
        if (nation == null || target == null)
            return NotFound(new { error = "Nation not found" });

        var rel = await _db.NationRelations
            .FirstOrDefaultAsync(r => r.NationId == request.NationId && r.TargetNationId == request.TargetNationId);
        if (rel == null)
        {
            rel = new NationRelation
            {
                Id = Guid.NewGuid().ToString(),
                NationId = request.NationId,
                TargetNationId = request.TargetNationId
            };
            _db.NationRelations.Add(rel);
        }
        rel.Level = Math.Clamp(request.Level, -2, 2);
        await _db.SaveChangesAsync();

        return Ok(new { relation = new { rel.Id, rel.NationId, rel.TargetNationId, rel.Level } });
    }

    // Delegado en GameStartService (se conserva para GamesControllerTests).
    internal static int InitialRelationLevel(string allegianceA, string allegianceB)
        => GameStartService.InitialRelationLevel(allegianceA, allegianceB);

    [HttpPost("{id}/leave")]
    [Authorize]
    public async Task<IActionResult> Leave(string id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "setup")
            return BadRequest(new { error = "Cannot leave a game that has started" });

        var player = await _db.Players.FirstOrDefaultAsync(p => p.UserId == userId && p.GameId == id);
        if (player == null)
            return NotFound(new { error = "You are not in this game" });

        _db.Players.Remove(player);
        await _db.SaveChangesAsync();

        return Ok(new { message = "Left game" });
    }

    [HttpPost("{id}/accept")]
    [Authorize]
    public async Task<IActionResult> Accept(string id, [FromBody] AcceptGameRequest request)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "setup")
            return BadRequest(new { error = "Game is not in setup phase" });

        var player = await _db.Players.FirstOrDefaultAsync(p => p.UserId == userId && p.GameId == id);
        if (player == null)
            return NotFound(new { error = "You are not invited to this game" });

        if (player.IsReady)
            return BadRequest(new { error = "You have already accepted this game" });

        // Validate WantsToPlayWithUserId if provided
        if (!string.IsNullOrEmpty(request.WantsToPlayWithUserId))
        {
            var targetUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == request.WantsToPlayWithUserId);
            if (targetUser == null)
                return BadRequest(new { error = "User not found" });

            // Must be a player in the same game
            var targetPlayer = await _db.Players.FirstOrDefaultAsync(p => p.UserId == request.WantsToPlayWithUserId && p.GameId == id);
            if (targetPlayer == null)
                return BadRequest(new { error = "Selected user is not in this game" });

            // Cannot choose yourself
            if (request.WantsToPlayWithUserId == userId)
                return BadRequest(new { error = "Cannot choose yourself" });
        }

        player.IsReady = true;
        player.AcceptedAt = DateTime.UtcNow;
        player.WantsToPlayWithUserId = request.WantsToPlayWithUserId;

        // Also update GameAdmin if user is a game admin
        var gameAdmin = await _db.GameAdmins.FirstOrDefaultAsync(ga => ga.UserId == userId && ga.GameId == id);
        if (gameAdmin != null && !gameAdmin.IsReady)
        {
            gameAdmin.IsReady = true;
            gameAdmin.AcceptedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();

        return Ok(new { message = "Game accepted" });
    }

    [HttpGet("{id}/players")]
    [Authorize]
    public async Task<IActionResult> GetPlayers(string id)
    {
        var userId = User.GetUserId();
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        // Check if user is a player in this game (test_admin bypasses this)
        if (!User.IsTestAdmin())
        {
            var currentPlayer = await _db.Players.FirstOrDefaultAsync(p => p.UserId == userId && p.GameId == id);
            if (currentPlayer == null)
                return Forbid();
        }

        var isAdmin = await _db.GameAdmins.AnyAsync(ga => ga.GameId == id && ga.UserId == userId);

        var players = await _db.Players
            .Include(p => p.User)
            .Include(p => p.WantsToPlayWith)
            .Include(p => p.Nation)
            .Where(p => p.GameId == id)
            .OrderBy(p => p.JoinedAt)
            .ToListAsync();

        var result = players.Select(p => new
        {
            p.Id,
            p.UserId,
            username = p.User?.Username,
            email = p.User?.Email ?? p.Email,
            p.Role,
            p.IsReady,
            p.AcceptedAt,
            p.JoinedAt,
            nationId = p.NationId,
            nationName = p.Nation != null ? p.Nation.Name : null,
            allegiance = p.Nation != null ? p.Nation.Allegiance : null,
            // Only admins can see who others want to play with
            wantsToPlayWith = isAdmin ? (p.WantsToPlayWith == null ? null : new
            {
                userId = p.WantsToPlayWith.Id,
                username = p.WantsToPlayWith.Username
            }) : null
        });

        return Ok(new { players = result });
    }

    [HttpGet("{id}/admins")]
    [Authorize]
    public async Task<IActionResult> GetAdmins(string id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        // Check if user is a game admin
        var isAdmin = await _db.GameAdmins.AnyAsync(ga => ga.GameId == id && ga.UserId == userId);
        if (!isAdmin)
            return Forbid();

        var admins = await _db.GameAdmins
            .Include(ga => ga.User)
            .Where(ga => ga.GameId == id)
            .OrderBy(ga => ga.CreatedAt)
            .ToListAsync();

        var result = admins.Select(ga => new
        {
            ga.Id,
            ga.UserId,
            username = ga.User?.Username,
            email = ga.User?.Email,
            ga.IsReady,
            ga.AcceptedAt,
            ga.CreatedAt
        });

        return Ok(new { admins = result });
    }

    [HttpPost("{id}/players")]
    [Authorize]
    public async Task<IActionResult> AddPlayer(string id, [FromBody] AddPlayerRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
            return BadRequest(new { error = "Email is required" });

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games
            .Include(g => g.GameAdmins)
            .Include(g => g.Players)
            .FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "setup")
            return BadRequest(new { error = "Cannot add players after game has started" });

        var isAdmin = game.GameAdmins.Any(ga => ga.UserId == userId);
        if (!isAdmin)
            return Forbid();

        var email = request.Email.Trim().ToLower();

        // Check if already a player (por JOIN: p.User no viene cargado en game.Players
        // y los registrados no tienen Player.Email, así que el chequeo en memoria no los veía).
        var existingPlayer = await _db.Players
            .Include(p => p.User)
            .FirstOrDefaultAsync(p => p.GameId == id && (p.Email == email || p.User.Email == email));
        if (existingPlayer != null)
            return BadRequest(new { error = "User is already a player in this game" });

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        var invitedIsNew = false;

        if (user != null)
        {
            // Existing user — create Player linked to User
            _db.Players.Add(new Player
            {
                Id = Guid.NewGuid().ToString(),
                UserId = user.Id,
                GameId = id,
                IsReady = false
            });

            // If admin checkbox, also create GameAdmin
            if (request.IsAdmin)
            {
                var alreadyAdmin = game.GameAdmins.Any(ga => ga.UserId == user.Id);
                if (!alreadyAdmin)
                {
                    _db.GameAdmins.Add(new GameAdmin
                    {
                        Id = Guid.NewGuid().ToString(),
                        GameId = id,
                        UserId = user.Id,
                        IsReady = false
                    });
                }
            }
        }
        else
        {
            // Invitado aún no registrado: User placeholder (misma transacción).
            // Al registrarse reclama la cuenta y la invitación queda enlazada.
            var creatorLang = User.FindFirstValue("preferred_language") ?? "en";
            user = await PlaceholderUsers.EnsurePlaceholderAsync(_db, email, creatorLang);
            invitedIsNew = true;
            _db.Players.Add(new Player
            {
                Id = Guid.NewGuid().ToString(),
                UserId = user.Id,
                GameId = id,
                Email = email,
                IsReady = false
            });

            if (request.IsAdmin)
            {
                var alreadyAdmin = game.GameAdmins.Any(ga => ga.UserId == user.Id);
                if (!alreadyAdmin)
                {
                    _db.GameAdmins.Add(new GameAdmin
                    {
                        Id = Guid.NewGuid().ToString(),
                        GameId = id,
                        UserId = user.Id,
                        IsReady = false
                    });
                }
            }
        }

        await _db.SaveChangesAsync();

        // Invitación por mail (igual que en Create; si falla no revierte el alta).
        try
        {
            var appUrl = _cfg["AppUrl"] ?? "http://localhost:5173";
            var creatorName = User.FindFirstValue(ClaimTypes.Name) ?? "Unknown";
            var creatorLang = User.FindFirstValue("preferred_language") ?? "en";
            var gameTypeCode = (await _db.GameTypes.AsNoTracking()
                .FirstOrDefaultAsync(gt => gt.Id == game.GameTypeId))?.Code ?? "2950";

            if (!invitedIsNew)
            {
                var lang = string.IsNullOrWhiteSpace(user!.PreferredLanguage) ? "en" : user.PreferredLanguage;
                var (subject, html) = EmailTemplates.GameInviteRegistered(
                    game.Name, gameTypeCode, game.MaxTurns, creatorName, appUrl,
                    request.IsAdmin, lang, game.SetupDeadlineUtc);
                await _email.SendAsync(email, subject, html);
            }
            else
            {
                var (subject, html) = EmailTemplates.GameInviteUnregistered(
                    game.Name, gameTypeCode, game.MaxTurns, creatorName, appUrl,
                    request.IsAdmin, creatorLang, game.SetupDeadlineUtc);
                await _email.SendAsync(email, subject, html);
            }
        }
        catch { /* el alta no debe fallar por el mail */ }

        return Ok(new { message = "Player added", email = email });
    }

    [HttpDelete("{id}/players/{playerId}")]
    [Authorize]
    public async Task<IActionResult> RemovePlayer(string id, string playerId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games
            .Include(g => g.GameAdmins)
            .FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "setup")
            return BadRequest(new { error = "Cannot remove players after game has started" });

        var isAdmin = game.GameAdmins.Any(ga => ga.UserId == userId);
        if (!isAdmin)
            return Forbid();

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId && p.GameId == id);
        if (player == null)
            return NotFound(new { error = "Player not found" });

        if (player.IsReady)
            return BadRequest(new { error = "Cannot remove a player who has already confirmed" });

        // Also remove GameAdmin record if exists
        var gameAdmin = await _db.GameAdmins.FirstOrDefaultAsync(ga => ga.UserId == player.UserId && ga.GameId == id);
        if (gameAdmin != null)
            _db.GameAdmins.Remove(gameAdmin);

        _db.Players.Remove(player);
        await _db.SaveChangesAsync();

        return Ok(new { message = "Player removed" });
    }

    [HttpPost("{id}/accept-admin")]
    [Authorize]
    public async Task<IActionResult> AcceptAdmin(string id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games.FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "setup")
            return BadRequest(new { error = "Game is not in setup phase" });

        var gameAdmin = await _db.GameAdmins.FirstOrDefaultAsync(ga => ga.GameId == id && ga.UserId == userId);
        if (gameAdmin == null)
            return NotFound(new { error = "You are not invited as admin to this game" });

        if (gameAdmin.IsReady)
            return BadRequest(new { error = "You have already accepted this admin role" });

        gameAdmin.IsReady = true;
        gameAdmin.AcceptedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();

        return Ok(new { message = "Admin role accepted" });
    }

    [HttpPost("{id}/start")]
    [Authorize]
    public async Task<IActionResult> Start(string id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games
            .Include(g => g.Players).ThenInclude(p => p.User)
            .Include(g => g.Players).ThenInclude(p => p.WantsToPlayWith)
            .Include(g => g.GameAdmins).ThenInclude(ga => ga.User)
            .FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "setup")
            return BadRequest(new { error = "Game has already started" });

        var isAdmin = game.GameAdmins.Any(ga => ga.UserId == userId);
        if (!isAdmin)
            return Forbid();

        var confirmedPlayers = game.Players.Where(p => p.IsReady).ToList();

        var pendingAdmins = game.GameAdmins.Where(ga => !ga.IsReady).ToList();
        if (pendingAdmins.Any())
        {
            var pendingEmails = pendingAdmins.Select(pa => pa.User?.Email).ToList();
            return BadRequest(new { error = "Not all admins have accepted yet", pendingAdmins = pendingEmails });
        }

        // ── Solo 2950 (datos reales) y DUO (pruebas 2P); el resto de módulos
        // (1650/pruebas) está inhabilitado. La generación vive en GameStartService.
        var gameTypeCode = (await _db.GameTypes.AsNoTracking().FirstOrDefaultAsync(g => g.Id == game.GameTypeId))?.Code ?? "";
        if (gameTypeCode != "2950" && gameTypeCode != "DUO")
            return BadRequest(new { error = "Only the 2950 and DUO modules are enabled for now (1650/pruebas disabled)" });
        if (gameTypeCode == "DUO")
        {
            var duoCount = confirmedPlayers.Count;
            if (duoCount != 2)
                return BadRequest(new { error = "DUO needs exactly 2 confirmed players (one free, one dark)" });
            var duoNations = await _gameStart.StartDuoGame(game);
            await _gameStart.SendGameStartedMailsAsync(game.Id, 1);
            return Ok(new { message = "Game started (DUO test module)", nations = duoNations, players = duoCount });
        }
        if (gameTypeCode == "2950")
        {
            var c = confirmedPlayers.Count;
            if (!((c >= 6 && c <= 10) || (c >= 11 && c <= 15) || (c >= 16 && c <= 20) || (c >= 21 && c <= 25)))
                return BadRequest(new { error = "2950 needs 6-10, 11-15, 16-20 or 21-25 confirmed players (templates 4+4+2 / 6+6+3 / 8+8+4 / 10+10+5, surplus nations as NPCs)" });
            var nationCount = await _gameStart.StartReal2950Game(game);
            await _gameStart.SendGameStartedMailsAsync(game.Id, 1);
            return Ok(new { message = "Game started (2950 real module)", nations = nationCount, players = confirmedPlayers.Count });
        }

        // Solo 2950 y DUO estan habilitados (validado arriba).
        return BadRequest(new { error = "Unsupported module" });
    }

    [HttpPost("{id}/process-turn")]
    [Authorize]
    public async Task<IActionResult> ProcessTurn(string id, [FromServices] TurnProcessor processor)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var game = await _db.Games
            .Include(g => g.GameAdmins)
            .FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = "Game not found" });

        if (game.Status != "active")
            return BadRequest(new { error = "Game is not active" });

        var isAdmin = game.GameAdmins.Any(ga => ga.UserId == userId);
        if (!isAdmin)
            return Forbid();

        var result = await processor.ProcessTurnAsync(id);
        if (result == null)
            return NotFound(new { error = "Game not found" });

        return Ok(result);
    }

    [HttpGet("{id}/turns/{turnId}/report")]
    [Authorize]
    public async Task<IActionResult> GetTurnReport(string id, string turnId, [FromServices] TurnReportService reportService, [FromQuery] string? lang = null, [FromQuery] string? nationId = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var lng = lang == "es" ? "es" : "en";
        var game = await _db.Games.Include(g => g.Players).FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = lng == "es" ? "Partida no encontrada" : "Game not found" });

        // Informe por nación estilo PDF turno 0: cualquier miembro de la partida
        // puede ver cualquier nación, da igual quién loguee.
        var player = game.Players.FirstOrDefault(p => p.UserId == userId);
        var isStaff = User.IsTestAdmin()
            || await _db.GameAdmins.AnyAsync(ga => ga.GameId == id && ga.UserId == userId);
        if (player == null && !isStaff)
            return StatusCode(403, new { error = lng == "es" ? "No eres miembro de esta partida" : "Not a member of this game" });
        string? resolvedNation = null;
        if (nationId != null)
        {
            var belongs = await _db.Nations.AnyAsync(n => n.Id == nationId && n.GameId == id);
            if (!belongs)
                return NotFound(new { error = lng == "es" ? "Nación no encontrada" : "Nation not found" });
            resolvedNation = nationId;
        }
        resolvedNation ??= player?.NationId;
        resolvedNation ??= await _db.Nations.Where(n => n.GameId == id)
            .OrderBy(n => n.Name).Select(n => n.Id).FirstOrDefaultAsync();
        if (resolvedNation == null)
            return NotFound(new { error = lng == "es" ? "Sin naciones en la partida" : "No nations in game" });

        var report = await reportService.GetReportAsync(id, turnId, resolvedNation, lng);
        if (report == null)
            return NotFound(new { error = lng == "es" ? "Turno no encontrado" : "Turn not found" });

        return Ok(report);
    }

    // Snapshot por nación: un solo documento estructurado con el estado vivo
    // (tesoro, PCs, ejércitos, armadas, personajes, relaciones, mercado) más
    // el informe del turno. Cualquier miembro puede ver cualquier nación.
    [HttpGet("{id}/nations/{nationId}/snapshot")]
    [Authorize]
    public async Task<IActionResult> GetNationSnapshot(
        string id, string nationId,
        [FromServices] NationSnapshotService snapshots,
        [FromQuery] string? turnId = null, [FromQuery] string? lang = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var lng = lang == "es" ? "es" : "en";
        var game = await _db.Games.Include(g => g.Players).FirstOrDefaultAsync(g => g.Id == id);
        if (game == null)
            return NotFound(new { error = lng == "es" ? "Partida no encontrada" : "Game not found" });

        var player = game.Players.FirstOrDefault(p => p.UserId == userId);
        var isStaff = User.IsTestAdmin()
            || await _db.GameAdmins.AnyAsync(ga => ga.GameId == id && ga.UserId == userId);
        if (player == null && !isStaff)
            return StatusCode(403, new { error = lng == "es" ? "No eres miembro de esta partida" : "Not a member of this game" });

        var belongs = await _db.Nations.AnyAsync(n => n.Id == nationId && n.GameId == id);
        if (!belongs)
            return NotFound(new { error = lng == "es" ? "Nación no encontrada" : "Nation not found" });

        var snapshot = await snapshots.GetSnapshotAsync(id, nationId, turnId, lng);
        if (snapshot == null)
            return NotFound(new { error = lng == "es" ? "Turno no encontrado" : "Turn not found" });

        return Ok(snapshot);
    }

    [HttpGet("{id}/state")]
    [Authorize]
    public async Task<IActionResult> State(string id, [FromQuery] string? nationId = null)
    {
        var userId = User.GetUserId();

        var player = await _db.Players
            .Include(p => p.Nation)
            .FirstOrDefaultAsync(p => p.UserId == userId && p.GameId == id);

        var isTestAdmin = User.IsTestAdmin();
        var isGameAdmin = await _db.GameAdmins.AnyAsync(ga => ga.GameId == id && ga.UserId == userId);

        if (player == null && !isTestAdmin && !isGameAdmin)
            return StatusCode(403, new { error = "Not a player in this game" });

        var game = await _db.Games.Include(g => g.GameType).FirstOrDefaultAsync(g => g.Id == id);
        var currentTurn = await _db.Turns
            .Where(t => t.GameId == id && t.Number == game!.CurrentTurn)
            .OrderByDescending(t => t.Number)
            .FirstOrDefaultAsync();

        var recentTurns = await _db.Turns
            .Where(t => t.GameId == id)
            .OrderByDescending(t => t.Number)
            .Take(5)
            .Select(t => new { t.Id, t.Number, t.Status, t.Season, t.Deadline, t.ProcessedAt })
            .ToListAsync();

        // ── Determine switchable nations and active nation ──
        string? activeNationId = null;
        List<string> switchableNationIds; // nations the user can switch between

        if (isTestAdmin)
        {
            // test_admin: can switch between ALL nations
            switchableNationIds = await _db.Nations
                .Where(n => n.GameId == id)
                .OrderBy(n => n.Name)
                .Select(n => n.Id)
                .ToListAsync();

            if (nationId != null && switchableNationIds.Contains(nationId))
                activeNationId = nationId;
            else
                activeNationId = player?.NationId ?? switchableNationIds.FirstOrDefault();
        }
        else if (isGameAdmin && player?.NationId != null)
        {
            // game_admin: can switch between nations of SAME allegiance only
            var myAllegiance = player.Nation!.Allegiance;
            switchableNationIds = await _db.Nations
                .Where(n => n.GameId == id && n.Allegiance == myAllegiance)
                .OrderBy(n => n.Name)
                .Select(n => n.Id)
                .ToListAsync();

            if (nationId != null && switchableNationIds.Contains(nationId))
                activeNationId = nationId;
            else
                activeNationId = player.NationId;
        }
        else
        {
            // Regular player or game_admin without a nation: only their own
            switchableNationIds = player?.NationId != null
                ? new List<string> { player.NationId }
                : new List<string>();
            activeNationId = player?.NationId;
        }

        // ── Fetch entities ONLY for the active nation ──
        var activeSet = activeNationId != null
            ? new HashSet<string> { activeNationId }
            : new HashSet<string>();

        var characters = await _db.Characters.Where(c => activeSet.Contains(c.NationId))
            .Include(c => c.Artifacts).Include(c => c.Spells).ToListAsync();
        var armies = await _db.Armies.Where(a => activeSet.Contains(a.NationId)).ToListAsync();
        var navies = await _db.Navies.Where(n => activeSet.Contains(n.NationId)).ToListAsync();
        var populationCentres = await _db.PopulationCentres.Where(p => p.NationId != null && activeSet.Contains(p.NationId)).ToListAsync();
        var hexTiles = await _db.HexTiles.Where(h => h.GameId == id).ToListAsync();
        var relations = await _db.NationRelations.Where(nr => activeSet.Contains(nr.NationId)).ToListAsync();

        // ── Nation list: all switchable nations with basic info ──
        var visibleNations = await _db.Nations
            .Where(n => switchableNationIds.Contains(n.Id))
            .Select(n => new
            {
                n.Id,
                n.Name,
                n.Allegiance,
                n.Color,
                n.TaxRate,
                n.Gold,
                n.Food,
                n.Timber,
                n.Leather,
                n.Bronze,
                n.Steel,
                n.Mithril,
                n.Mounts,
                n.VictoryPoints,
                n.WarshipStrength
            })
            .ToListAsync();

        var activeNation = activeNationId != null
            ? visibleNations.FirstOrDefault(n => n.Id == activeNationId)
            : null;

        // ── Habilidades especiales del módulo (NationAbilities por nombre) ──
        var abilities = new List<object>();
        if (activeNation != null && NationAbilities.SlugByDisplayName.TryGetValue(activeNation.Name, out var slug)
            && NationAbilities.ByNationSlug.TryGetValue(slug, out var ids))
            abilities.AddRange(ids.Select(a => new { id = a, name = NationAbilities.DisplayNames.TryGetValue(a, out var n) ? n : a, nameEn = NationAbilities.DisplayNamesEn.TryGetValue(a, out var e) ? e : a }));

        // ── Basic roster (all nations) for tabs like Relations ──
        var allNations = await _db.Nations
            .Where(n => n.GameId == id)
            .OrderBy(n => n.Name)
            .Select(n => new { n.Id, n.Name, n.Allegiance, n.Color, n.VictoryPoints, n.IsEliminated })
            .ToListAsync();

        return Ok(new
        {
            game = new { game!.Id, game.Name, gameTypeCode = game.GameType?.Code, game.Status, game.StartedAt, game.CurrentTurn, game.MaxTurns, game.TurnIntervalDays },
            player = player == null ? null : new { player.Id, player.UserId, player.GameId, player.NationId, player.IsReady, player.JoinedAt },
            nation = activeNation == null ? null : new
            {
                activeNation.Id,
                activeNation.Name,
                activeNation.Allegiance,
                activeNation.Color,
                activeNation.TaxRate,
                activeNation.Gold,
                activeNation.Food,
                activeNation.Timber,
                activeNation.Leather,
                activeNation.Bronze,
                activeNation.Steel,
                activeNation.Mithril,
                activeNation.Mounts,
                activeNation.VictoryPoints,
                activeNation.WarshipStrength,
                abilities
            },
            nations = visibleNations,
            allNations,
            currentTurn = currentTurn == null ? null : new { currentTurn.Id, currentTurn.Number, currentTurn.Status, currentTurn.Season, currentTurn.Deadline },
            turns = recentTurns,
            isGameAdmin,
            characters = characters.Select(c => new
            {
                c.Id,
                c.NationId,
                c.Name,
                c.Type,
                c.IsChampion,
                c.CommandSkill,
                c.AgentSkill,
                c.EmissarySkill,
                c.MageSkill,
                c.Health,
                c.MaxHealth,
                c.Stealth,
                c.ChallengeRank,
                c.LocationHex,
                c.IsDead,
                c.IsKidnapped,
                c.HeldByNationId,
                c.CompanyId,
                c.ArmyId,
                artifacts = c.Artifacts.Select(a => new { a.Id, a.Name, a.Type, a.Bonus, a.Alignment, a.LocationHex, a.NationId,
                    wikiId = ArtifactCatalog2950.Find(a.Name)?.Id,
                    primaryBenefit = ArtifactCatalog2950.Find(a.Name)?.Primary,
                    secondaryPower = ArtifactCatalog2950.Find(a.Name)?.Secondary,
                    primaryEs = ArtifactCatalog2950Es.FindByName(a.Name)?.Primary,
                    secondaryEs = ArtifactCatalog2950Es.FindByName(a.Name)?.Secondary,
                    nameEs = ArtifactCatalog2950Es.NameEsByName(a.Name) }),
                spells = c.Spells.Where(s => s.IsKnown).Select(s => new
                {
                    s.SpellId,
                    name = SpellCatalog.Get(s.SpellId)?.Name ?? $"Spell {s.SpellId}",
                    s.Rank,
                    college = SpellCatalog.Get(s.SpellId)?.Type.ToString(),
                    minRank = SpellCatalog.Get(s.SpellId)?.MinCastingRank,
                    wikiCollege = SpellCatalog.Get(s.SpellId)?.WikiCollege,
                    nameEs = SpellCatalog.Get(s.SpellId)?.NameEs,
                    collegeEs = SpellCatalog.Get(s.SpellId)?.CollegeEs,
                    castOrderEs = SpellCatalog.Get(s.SpellId)?.CastOrderEs,
                    difficulty = SpellCatalog.Get(s.SpellId)?.Difficulty,
                    castOrder = SpellCatalog.Get(s.SpellId)?.CastOrder,
                    prerequisites = SpellCatalog.Get(s.SpellId)?.Prerequisites,
                    requiredInfo = SpellCatalog.Get(s.SpellId)?.RequiredInfo,
                    effect = SpellCatalog.Get(s.SpellId)?.Effect,
                    difficultyEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se1) ? se1.Difficulty : null,
                    prerequisitesEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se3) ? se3.Prerequisites : null,
                    requiredInfoEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se4) ? se4.RequiredInfo : null,
                    effectEs = SpellDefinitionsEs.ById.TryGetValue(s.SpellId, out var se5) ? se5.Effect : null
                })
            }),
            armies = armies.Select(a => new
            {
                a.Id,
                a.NationId,
                a.Name,
                a.LocationHex,
                a.CommanderId,
                a.HeavyCavalry,
                a.LightCavalry,
                a.HeavyInfantry,
                a.LightInfantry,
                a.Archers,
                a.MenAtArms,
                a.HCWeaponRank,
                a.HCArmourRank,
                a.LCWeaponRank,
                a.LCArmourRank,
                a.HIWeaponRank,
                a.HIArmourRank,
                a.LIWeaponRank,
                a.LIArmourRank,
                a.ArcherWeaponRank,
                a.ArcherArmourRank,
                a.MAAWeaponRank,
                a.MAAArmourRank,
                a.Morale,
                a.Training,
                a.HCTraining,
                a.LCTraining,
                a.HITraining,
                a.LITraining,
                a.ArcherTraining,
                a.MAATraining,
                a.Food,
                a.SpareWeapons,
                a.SpareWeaponsMaterial,
                a.SpareArmour,
                a.SpareArmourMaterial,
                a.WarMachines,
                a.IsOnManoeuvres
            }),
            navies = navies.Select(n => new
            {
                n.Id,
                n.NationId,
                n.Warships,
                n.Transports,
                n.LocationHex,
                n.CommanderId,
                n.Strength
            }),
            populationCentres = populationCentres.Select(pc => new
            {
                pc.Id,
                pc.NationId,
                pc.Name,
                pc.Size,
                pc.LocationHex,
                pc.Loyalty,
                pc.Production,
                pc.Stores,
                pc.IsCapital,
                pc.IsHidden,
                pc.IsSieged,
                pc.HasHarbour,
                pc.HasPort,
                pc.Fortification
            }),
            hexTiles = hexTiles.Select(h => new { h.Id, q = h.Q, r = h.R, h.Terrain, h.OwnerId, h.HasBridge, h.HasFord, h.HasMajorRiver, h.HasMinorRiver, h.HasRoad }),
            relations = relations.Select(rel => new { rel.Id, rel.TargetNationId, rel.Level })
        });
    }

}

public record CreateGameRequest(string Name, string? GameTypeCode, int? MaxTurns, int? TurnIntervalDays, List<string>? PlayerEmails, List<string>? AdminEmails);
public record JoinGameRequest(string? NationId);
public record UpdateNationRequest(string NationId);
public record SetRelationRequest(string NationId, string TargetNationId, int Level);
public record AcceptGameRequest(string? WantsToPlayWithUserId);
public record AddPlayerRequest(string Email, bool IsAdmin = false);
