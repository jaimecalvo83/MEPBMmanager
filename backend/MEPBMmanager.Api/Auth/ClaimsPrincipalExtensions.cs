using System.Security.Claims;

namespace MEPBMmanager.Api.Auth;

public static class ClaimsPrincipalExtensions
{
    // Chequeo robusto de super-admin: IsInRole respeta RoleClaimType,
    // más fallback a los dos nombres de claim que circulan en JWT
    // ("role" corto y ClaimTypes.Role largo) para no romper con
    // MapInboundClaims ni con tokens antiguos.
    public static bool IsTestAdmin(this ClaimsPrincipal user)
    {
        if (user.IsInRole(Roles.TestAdmin))
            return true;
        var role = user.FindFirstValue(ClaimTypes.Role) ?? user.FindFirstValue("role");
        return string.Equals(role, Roles.TestAdmin, StringComparison.Ordinal);
    }

    public static string GetUserId(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier)!;
}
