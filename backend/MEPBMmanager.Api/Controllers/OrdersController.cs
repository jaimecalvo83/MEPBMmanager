using System.Security.Claims;
using MEPBMmanager.Api.Auth;
using MEPBMmanager.Api.Orders;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Infrastructure.Data;
using MEPBMmanager.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Controllers;

[ApiController]
[Route("api/games/{gameId}/orders")]
public class OrdersController : ControllerBase
{
    private readonly MepbmDbContext _db;

    public OrdersController(MepbmDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> List(string gameId, [FromQuery] string? nationId = null, [FromQuery] string? lang = null)
    {
        var lng = OrderTexts.Norm(lang);
        var scope = await ResolveListScope(gameId, nationId);
        if (scope == null)
            return StatusCode(403, new { error = OrderTexts.Get(lng, "err.not-a-player-in-this-game") });

        var currentTurn = await _db.Turns
            .Where(t => t.GameId == gameId && t.Status == "orders_open")
            .OrderByDescending(t => t.Number)
            .FirstOrDefaultAsync();

        if (currentTurn == null)
            return Ok(new { orders = Array.Empty<object>(), turn = (object?)null });

        var orders = await _db.Orders
            .Include(o => o.Character)
            .Where(o => o.GameId == gameId && o.TurnId == currentTurn.Id && o.NationId == scope)
            .OrderBy(o => o.Code).ThenBy(o => o.SubmittedAt)
            .ToListAsync();

        var orderDtos = orders.Select(o => new
        {
            o.Id,
            o.TurnId,
            o.NationId,
            o.CharacterId,
            o.ArmyId,
            o.Code,
            o.Parameters,
            o.Status,
            o.Result,
            o.SubmittedAt,
            character = new { name = o.Character.Name }
        });

        return Ok(new { orders = orderDtos, turn = new { currentTurn.Id, currentTurn.Number, currentTurn.Status, currentTurn.Season, currentTurn.Deadline } });
    }

    [HttpPost]
    [Authorize]
    public async Task<IActionResult> Submit(string gameId, [FromBody] SubmitOrderRequest request, [FromQuery] string? lang = null)
    {
        var lng = OrderTexts.Norm(lang);
        var nationId = await ResolveScopeNation(gameId, request.CharacterId);
        if (nationId == null)
            return StatusCode(403, new { error = OrderTexts.Get(lng, "err.not-a-player-in-this-game") });

        var blocked = await GameAcceptingOrders(gameId, lng);
        if (blocked != null) return blocked;

        var currentTurn = await _db.Turns
            .Where(t => t.GameId == gameId && t.Status == "orders_open")
            .OrderByDescending(t => t.Number)
            .FirstOrDefaultAsync();

        if (currentTurn == null)
            return BadRequest(new { error = OrderTexts.Get(lng, "err.no-turn-accepting-orders") });

        var character = await _db.Characters
            .FirstOrDefaultAsync(c => c.Id == request.CharacterId && c.NationId == nationId);

        if (character == null)
            return NotFound(new { error = OrderTexts.Get(lng, "err.character-not-found") });

        if (character.IsDead || character.IsKidnapped)
            return BadRequest(new { error = OrderTexts.Get(lng, "err.character-cannot-act") });

        if (!IsValidOrderCode(request.Code))
            return BadRequest(new { error = OrderTexts.Get(lng, "err.invalid-order-code") });

        var pendingCount = await _db.Orders.CountAsync(o => o.GameId == gameId
            && o.TurnId == currentTurn.Id && o.CharacterId == request.CharacterId && o.Status == "pending");
        if (pendingCount >= 2)
            return BadRequest(new { error = OrderTexts.Get(lng, "err.character-already-has-2-orders-this-turn") });

        if (request.ArmyId != null && !await _db.Armies.AnyAsync(a => a.Id == request.ArmyId && a.NationId == nationId))
            return BadRequest(new { error = OrderTexts.Get(lng, "err.army-not-found") });
        if (request.NavyId != null && !await _db.Navies.AnyAsync(v => v.Id == request.NavyId && v.NationId == nationId))
            return BadRequest(new { error = OrderTexts.Get(lng, "err.navy-not-found") });

        // Validación autoritativa en servidor (misma que el estimate):
        // un submit directo por API o un bot no puede colar basura.
        // Se normaliza primero (armyId efectivo + strings numéricos a
        // números) y se GUARDA lo normalizado: lo validado == lo resuelto.
        var mergedPars = OrderEstimateService.NormalizeParams(
            request.Parameters, request.ArmyId, character.ArmyId);
        try
        {
            var check = await new OrderEstimateService(_db).ValidateSubmitAsync(
                gameId, request.CharacterId, request.Code, mergedPars, lng, nationId,
                requestArmyId: request.ArmyId);
            if (!check.Ok)
                return BadRequest(new
                {
                    error = check.Errors.FirstOrDefault() ?? OrderTexts.Get(lng, "err.invalid-order-code"),
                    errors = check.Errors
                });
        }
        catch (OrderRequestException ex)
        {
            return StatusCode(ex.Status, new { error = ex.Message });
        }

        var order = new Order
        {
            Id = Guid.NewGuid().ToString(),
            GameId = gameId,
            TurnId = currentTurn.Id,
            NationId = nationId,
            CharacterId = request.CharacterId,
            ArmyId = request.ArmyId ?? character.ArmyId,
            NavyId = request.NavyId ?? (request.Code == 830 ? await _db.Navies
                .Where(v => v.NationId == nationId && v.CommanderId == character.Id)
                .Select(v => v.Id).FirstOrDefaultAsync() : null),
            Code = request.Code,
            Parameters = mergedPars.HasValue ? mergedPars.Value.GetRawText() : "{}",
            Status = "pending"
        };

        _db.Orders.Add(order);
        await _db.SaveChangesAsync();

        return StatusCode(201, new
        {
            order = new
            {
                order.Id,
                order.GameId,
                order.TurnId,
                order.NationId,
                order.CharacterId,
                order.ArmyId,
                order.Code,
                order.Parameters,
                order.Status,
                order.Result,
                order.SubmittedAt
            }
        });
    }

    [HttpDelete("{orderId}")]
    [Authorize]
    public async Task<IActionResult> Cancel(string gameId, string orderId, [FromQuery] string? lang = null)
    {
        var lng = OrderTexts.Norm(lang);
        var userId = User.GetUserId();
        var playerNation = await GetPlayerNationId(gameId);

        var order = await _db.Orders
            .FirstOrDefaultAsync(o => o.Id == orderId && o.GameId == gameId && o.Status == "pending");

        if (order == null)
            return NotFound(new { error = OrderTexts.Get(lng, "err.order-not-found-or-cannot-be-cancelled") });

        if (order.NationId != playerNation && !await IsStaff(gameId, userId))
            return StatusCode(403, new { error = OrderTexts.Get(lng, "err.not-a-player-in-this-game") });

        // La 2ª orden depende de la 1ª (tras mover, etc.): con las dos
        // dadas, la primera no se puede cancelar sin quitar antes la segunda.
        var siblings = await _db.Orders
            .Where(o => o.GameId == gameId && o.TurnId == order.TurnId
                && o.CharacterId == order.CharacterId && o.Status == "pending")
            .OrderBy(o => o.SubmittedAt).ThenBy(o => o.Code)
            .Select(o => o.Id)
            .ToListAsync();
        if (siblings.Count > 1 && siblings[0] == order.Id)
            return BadRequest(new { error = OrderTexts.Get(lng, "err.cancel-second-order-first") });

        var blocked = await GameAcceptingOrders(gameId, lng);
        if (blocked != null) return blocked;

        _db.Orders.Remove(order);
        await _db.SaveChangesAsync();

        return Ok(new { message = "Order cancelled" });
    }

    [HttpPost("validate")]
    [Authorize]
    public async Task<IActionResult> Validate(string gameId, [FromQuery] string? nationId = null, [FromQuery] string? lang = null)
    {
        var lng = OrderTexts.Norm(lang);
        var scope = await ResolveListScope(gameId, nationId);
        if (scope == null)
            return StatusCode(403, new { error = OrderTexts.Get(lng, "err.not-a-player-in-this-game") });

        var blocked = await GameAcceptingOrders(gameId, lng);
        if (blocked != null) return blocked;

        var currentTurn = await _db.Turns
            .Where(t => t.GameId == gameId && t.Status == "orders_open")
            .OrderByDescending(t => t.Number)
            .FirstOrDefaultAsync();

        if (currentTurn == null)
            return BadRequest(new { error = OrderTexts.Get(lng, "err.no-turn-accepting-orders") });

        var orders = await _db.Orders
            .Include(o => o.Character)
            .Where(o => o.GameId == gameId && o.TurnId == currentTurn.Id && o.NationId == scope && o.Status == "pending")
            .ToListAsync();

        // Validación real por orden (misma que submit y estimate) para que
        // el botón Validar no dé verde a lo que el resolve va a fallar.
        var svc = new OrderEstimateService(_db);
        var validationResults = new List<OrderValidationResult>();
        foreach (var order in orders.OrderBy(o => o.SubmittedAt).ThenBy(o => o.Code))
        {
            var result = new OrderValidationResult
            {
                OrderId = order.Id,
                CharacterName = order.Character.Name,
                OrderCode = order.Code,
                Valid = true,
                Errors = new List<string>()
            };
            System.Text.Json.JsonElement? pars = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(order.Parameters))
                    pars = System.Text.Json.JsonDocument.Parse(order.Parameters).RootElement.Clone();
            }
            catch { pars = null; }
            try
            {
                var check = await svc.ValidateSubmitAsync(
                    gameId, order.CharacterId, order.Code, pars, lng, order.NationId, order.Id,
                    requestArmyId: order.ArmyId);
                result.Valid = check.Ok;
                result.Errors = check.Errors;
            }
            catch (OrderRequestException ex)
            {
                result.Valid = false;
                result.Errors = new List<string> { ex.Message };
            }
            validationResults.Add(result);
        }

        return Ok(new { results = validationResults });
    }

    // —— Eligibility: which orders the character can take now ——
    [HttpGet("eligible")]
    [Authorize]
    public async Task<IActionResult> Eligible(string gameId, [FromQuery] string characterId, [FromQuery] string? lang = null)
    {
        var lng = OrderTexts.Norm(lang);
        var nationId = await ResolveScopeNation(gameId, characterId);
        if (nationId == null)
            return StatusCode(403, new { error = OrderTexts.Get(lng, "err.not-a-player-in-this-game") });
        try
        {
            return Ok(await new OrderEstimateService(_db).EligibleAsync(gameId, characterId, lng, nationId));
        }
        catch (OrderRequestException ex)
        {
            return StatusCode(ex.Status, new { error = ex.Message });
        }
    }

    [HttpPost("estimate")]
    [Authorize]
    public async Task<IActionResult> Estimate(string gameId, [FromBody] EstimateOrderRequest req, [FromQuery] string? lang = null)
    {
        var lng = OrderTexts.Norm(lang);
        var nationId = await ResolveScopeNation(gameId, req.CharacterId);
        if (nationId == null)
            return StatusCode(403, new { error = OrderTexts.Get(lng, "err.not-a-player-in-this-game") });
        var blocked = await GameAcceptingOrders(gameId, lng);
        if (blocked != null) return blocked;
        try
        {
            return Ok(await new OrderEstimateService(_db).EstimateAsync(gameId, req, lng, nationId));
        }
        catch (OrderRequestException ex)
        {
            return StatusCode(ex.Status, new { error = ex.Message });
        }
    }


    private async Task<string?> GetPlayerNationId(string gameId)
    {
        var userId = User.GetUserId();
        var player = await _db.Players
            .FirstOrDefaultAsync(p => p.UserId == userId && p.GameId == gameId);
        return player?.NationId;
    }

    private async Task<bool> IsStaff(string gameId, string userId) =>
        User.IsTestAdmin() || await _db.GameAdmins.AnyAsync(ga => ga.GameId == gameId && ga.UserId == userId);

    // Nación sobre la que se opera: la propia si eres jugador; si eres staff
    // (test_admin o game-admin), la del personaje indicado (para operar PNJs).
    private async Task<string?> ResolveScopeNation(string gameId, string? characterId = null)
    {
        var userId = User.GetUserId();
        var playerNation = await GetPlayerNationId(gameId);
        if (playerNation != null) return playerNation;
        if (!await IsStaff(gameId, userId) || characterId == null) return null;
        var charNation = await _db.Characters
            .Where(c => c.Id == characterId).Select(c => c.NationId).FirstOrDefaultAsync();
        if (charNation == null) return null;
        return await _db.Nations.AnyAsync(n => n.Id == charNation && n.GameId == gameId) ? charNation : null;
    }

    // Scope para listados: siempre UNA nación (nunca mezcla). Si se pide
    // ?nationId= y el que llama es miembro (jugador o staff) se usa esa;
    // si no, la propia del jugador; staff sin nación cae a la primera.
    private async Task<string?> ResolveListScope(string gameId, string? nationId)
    {
        var userId = User.GetUserId();
        var isStaff = await IsStaff(gameId, userId);
        var playerNation = await GetPlayerNationId(gameId);
        if (playerNation == null && !isStaff) return null;
        if (nationId != null)
        {
            var belongs = await _db.Nations.AnyAsync(n => n.Id == nationId && n.GameId == gameId);
            if (!belongs) return null;
            return nationId;
        }
        if (playerNation != null) return playerNation;
        return await _db.Nations.Where(n => n.GameId == gameId)
            .OrderBy(n => n.Name).Select(n => n.Id).FirstOrDefaultAsync();
    }

    private static bool IsValidOrderCode(int code) =>
        OrderDefinitions.Orders.Any(o => o.Code == code);

    // Las órdenes solo viven en partidas activas: en pausa/cancelada el turno
    // abierto queda congelado (jobs y process-turn ya solo miran "active").
    private async Task<IActionResult?> GameAcceptingOrders(string gameId, string lng)
    {
        var status = await _db.Games.Where(g => g.Id == gameId).Select(g => g.Status).FirstOrDefaultAsync();
        if (status != null && status != "active")
            return BadRequest(new { error = OrderTexts.Get(lng, "err.game-not-accepting-orders") });
        return null;
    }
}

