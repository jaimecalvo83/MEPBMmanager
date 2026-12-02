namespace MEPBMmanager.Api.Auth;

// Roles globales (columna Users.RoleId + claim ClaimTypes.Role).
// test_admin = super-admin global (ve y opera todo).
// game_admin = etiqueta histórica en Users, pero el permiso real por partida
// vive en la tabla GameAdmins y NO se puede expresar con [Authorize(Roles=...)].
public static class Roles
{
    public const string TestAdmin = "test_admin";
    public const string GameAdmin = "game_admin";
    public const string GameUser = "game_user";
    public const string TestUser = "test_user";
}
