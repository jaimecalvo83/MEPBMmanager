using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Constants;
using MEPBMmanager.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Api.Orders;

/// <summary>
/// Hides orders that could never be filled right now (empty target lists).
/// Mirrors the option sources in <see cref="RequiresFor"/>: if the select
/// would come out empty, the order is not offered.
/// </summary>
public sealed partial class OrderEstimateService
{
    public async Task<(bool Ok, string Reason)> CheckFillableAsync(
        Character ch, OrderDefinition def, Game game, Nation nation, string? lang = null)
    {
        var hex = ch.LocationHex;
        bool FoesAtHex() => game.Nations.SelectMany(n => n.Characters)
            .Any(c => c.NationId != nation.Id && !c.IsDead && c.LocationHex == hex);

        switch (def.Code)
        {
            case 210 or 615 or 620:
                if (!FoesAtHex())
                    return (false, OrderTexts.Get(lang, "reason.no-foreigners-here"));
                break;
            case 285 or 290:
                // Espejo de la validación: sin encuentro abierto y sin
                // movimiento pendiente (que puede generarlo), no se ofrece.
                var mayMeet = await _db.Orders.AnyAsync(o => o.GameId == game.Id && o.CharacterId == ch.Id
                    && o.Status == "pending" && MoveCodes.Contains(o.Code));
                var hasEncounter = await _db.Encounters.AnyAsync(e => e.GameId == game.Id && !e.IsResolved
                    && e.LocationHex == hex && (e.CharacterId == ch.Id || e.CharacterId == null));
                if (!mayMeet && !hasEncounter)
                    return (false, OrderTexts.Get(lang, "reason.no-encounters-here"));
                break;
            case 500:
                if (!game.Nations.SelectMany(n => n.Characters)
                    .Any(c => c.NationId != nation.Id && !c.IsDead && (c.EmissarySkill > 0 || c.AgentSkill > 0)))
                    return (false, OrderTexts.Get(lang, "reason.no-foreigners-here"));
                break;
            case 949:
                if (!game.Nations.SelectMany(n => n.Characters)
                    .Any(c => c.NationId != nation.Id && !c.IsDead && c.EmissarySkill > 0))
                    return (false, OrderTexts.Get(lang, "reason.no-foreigners-here"));
                break;
            case 660:
                if (!game.Nations.SelectMany(n => n.Characters).Any(c => c.IsKidnapped && !c.IsDead))
                    return (false, OrderTexts.Get(lang, "reason.no-hostages"));
                break;
            case 755:
                if (!game.Nations.SelectMany(n => n.Characters).Any(c => c.CompanyId != null && !c.IsDead))
                    return (false, OrderTexts.Get(lang, "reason.no-company-commanders"));
                break;
            case 765:
                if (!game.Nations.SelectMany(n => n.Characters)
                    .Any(c => c.NationId == nation.Id && c.CommandSkill > 0 && !c.IsDead))
                    return (false, OrderTexts.Get(lang, "reason.no-commanders-available"));
                break;
            case 796 or 805 or 935 or 945:
                if (!ch.Artifacts.Any(a => a.HeldByCharacterId == ch.Id))
                    return (false, OrderTexts.Get(lang, "reason.no-artifact-held"));
                break;
            case 700:
                if (!ch.Spells.Any(s => s.IsKnown && !s.IsLost))
                    return (false, OrderTexts.Get(lang, "reason.no-spells-to-forget"));
                break;
            case 705:
                if (!SpellCatalog.All.Any(s => !ch.Spells.Any(x => x.SpellId == s.Id && x.IsKnown && !x.IsLost)
                    && (!s.IsLost || NationAbilities.CanLearnLostSpell(nation.Name, s.Id))))
                    return (false, OrderTexts.Get(lang, "reason.no-spells-to-research"));
                break;
            case 798:
                if (!nation.Navies.Any(v => v.CommanderId == null))
                    return (false, OrderTexts.Get(lang, "reason.no-uncommanded-navy"));
                break;
            case 357:
                if (nation.Navies.Count == 0)
                    return (false, OrderTexts.Get(lang, "reason.no-navy-available"));
                break;
            case 685:
                if (!await _db.Artifacts.AnyAsync(a => (a.HeldByCharacterId != null && a.HeldByCharacterId != ch.Id)
                    || (a.HeldByCharacterId == null && a.LocationHex == hex)))
                    return (false, OrderTexts.Get(lang, "reason.no-artifacts-to-steal"));
                break;
        }
        return (true, "");
    }
}
