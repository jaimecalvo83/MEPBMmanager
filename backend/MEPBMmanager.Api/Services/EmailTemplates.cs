namespace MEPBMmanager.Api.Services;

public static class EmailTemplates
{
    // setupDeadlineUtc se muestra en negrita (hora Madrid) cuando viene informado.
    public static (string Subject, string Html) GameInviteRegistered(string gameName, string module, int maxTurns, string creatorName, string appUrl, bool isAdmin, string lang, DateTime? setupDeadlineUtc = null)
    {
        var isEs = lang == "es";
        var adminTag = isAdmin ? (isEs ? " como Admin" : " as Admin") : "";
        var inviteVerb = isEs ? "te ha invitado a una nueva partida:" : "has invited you to a new game:";
        var moduleWord = isEs ? "Módulo" : "Module";
        var turnsWord = isEs ? "turnos" : "turns";
        var btnText = isEs ? "Entrar" : "Join Game";
        var adminNotice = isAdmin ? GetAdminNoticeHtml(isEs) : "";
        var deadlineHtml = DeadlineHtml(setupDeadlineUtc, isEs);

        var subject = isEs
            ? $"🎮 MEPBM: Has sido invitado{adminTag} a \"{gameName}\""
            : $"🎮 MEPBM: You've been invited{adminTag} to \"{gameName}\"";

        var html = $"""
            <html><body style="font-family:system-ui,sans-serif;max-width:480px;margin:auto;padding:2rem;background:#f5f5f5;">
            <div style="background:#fff;padding:2rem;border-radius:8px;box-shadow:0 2px 8px rgba(0,0,0,0.1);">
            <h2 style="color:#c9a227;margin-top:0;">MEPBM Manager</h2>
            <p><strong>{HtmlEsc(creatorName)}</strong> {inviteVerb}</p>
            <div style="background:#1a1a2e;color:#e0e0e0;padding:1rem;border-radius:8px;border-left:4px solid #c9a227;">
                <p style="margin:0;font-size:1.2rem;font-weight:bold;">{HtmlEsc(gameName)}</p>
                <p style="margin:0.5rem 0 0;color:#999;">{moduleWord} {HtmlEsc(module)} &middot; {maxTurns} {turnsWord}</p>
            </div>
            {deadlineHtml}
            {adminNotice}
            <p style="margin-top:1.5rem;">
                <a href="{HtmlEsc(appUrl)}/login" style="display:inline-block;background:#c9a227;color:#1a1a2e;padding:0.75rem 1.5rem;text-decoration:none;border-radius:4px;font-weight:bold;">{btnText}</a>
            </p>
            </div></body></html>
            """;
        return (subject, html);
    }

    public static (string Subject, string Html) GameInviteUnregistered(string gameName, string module, int maxTurns, string creatorName, string appUrl, bool isAdmin, string lang, DateTime? setupDeadlineUtc = null)
    {
        var isEs = lang == "es";
        var adminTag = isAdmin ? (isEs ? "Admin " : "Admin ") : "";
        var inviteVerb = isEs ? "te ha invitado a una nueva partida:" : "has invited you to a new game:";
        var moduleWord = isEs ? "Módulo" : "Module";
        var turnsWord = isEs ? "turnos" : "turns";
        var needText = isEs ? "Necesitas" : "You need to";
        var createText = isEs ? "crear una cuenta" : "create an account";
        var acceptText = isEs ? "para aceptar esta invitación." : "to accept this invitation.";
        var adminNotice = isAdmin ? GetAdminNoticeHtml(isEs) : "";
        var btnText = isEs ? "Registrarse" : "Register Now";
        var deadlineHtml = DeadlineHtml(setupDeadlineUtc, isEs);

        var subject = isEs
            ? $"🎮 MEPBM: Invitación de admin - Regístrate para unirte a \"{gameName}\""
            : $"🎮 MEPBM: {adminTag}Invitation – Register to join \"{gameName}\"";

        var html = $"""
            <html><body style="font-family:system-ui,sans-serif;max-width:480px;margin:auto;padding:2rem;background:#f5f5f5;">
            <div style="background:#fff;padding:2rem;border-radius:8px;box-shadow:0 2px 8px rgba(0,0,0,0.1);">
            <h2 style="color:#c9a227;margin-top:0;">MEPBM Manager</h2>
            <p><strong>{HtmlEsc(creatorName)}</strong> {inviteVerb}</p>
            <div style="background:#1a1a2e;color:#e0e0e0;padding:1rem;border-radius:8px;border-left:4px solid #c9a227;">
                <p style="margin:0;font-size:1.2rem;font-weight:bold;">{HtmlEsc(gameName)}</p>
                <p style="margin:0.5rem 0 0;color:#999;">{moduleWord} {HtmlEsc(module)} &middot; {maxTurns} {turnsWord}</p>
            </div>
            {deadlineHtml}
            <p>{needText} <a href="{HtmlEsc(appUrl)}/register" style="color:#c9a227;">{createText}</a> {acceptText}</p>
            {adminNotice}
            <p style="margin-top:1.5rem;">
                <a href="{HtmlEsc(appUrl)}/register" style="display:inline-block;background:#c9a227;color:#1a1a2e;padding:0.75rem 1.5rem;text-decoration:none;border-radius:4px;font-weight:bold;">{btnText}</a>
            </p>
            </div></body></html>
            """;
        return (subject, html);
    }

    // Recordatorio días 3 y 5 a pendientes de aceptar.
    public static (string Subject, string Html) SetupReminder(string gameName, string appUrl, bool isAdmin, string lang, int day, DateTime? setupDeadlineUtc)
    {
        var isEs = lang == "es";
        var subject = isEs
            ? $"⏰ MEPBM: Recordatorio (día {day}) — acepta \"{gameName}\""
            : $"⏰ MEPBM: Reminder (day {day}) — accept \"{gameName}\"";
        var body = isEs
            ? $"Aún no has aceptado la partida <strong>{HtmlEsc(gameName)}</strong>. Hazlo cuanto antes para no quedarte fuera."
            : $"You still haven't accepted the game <strong>{HtmlEsc(gameName)}</strong>. Please accept soon so you don't miss out.";
        var btnText = isEs ? "Aceptar partida" : "Accept game";
        var adminNotice = isAdmin ? GetAdminNoticeHtml(isEs) : "";
        var deadlineHtml = DeadlineHtml(setupDeadlineUtc, isEs);
        var html = Card(subject, body, $"{HtmlEsc(appUrl)}/login", btnText, adminNotice, deadlineHtml);
        return (subject, html);
    }

    // Reporte diario a admins: quién aceptó (con fecha) y quién falta.
    public static (string Subject, string Html) SetupAdminReport(
        string gameName, string lang, DateTime? setupDeadlineUtc,
        IReadOnlyList<(string Name, string Email, string AcceptedAt)> accepted,
        IReadOnlyList<(string Name, string Email)> pending)
    {
        var isEs = lang == "es";
        var subject = isEs ? $"📋 MEPBM: Aceptaciones de \"{gameName}\"" : $"📋 MEPBM: Acceptances for \"{gameName}\"";
        string Row(string n, string e, string d) =>
            $"<tr><td style=\"padding:4px 8px;border-bottom:1px solid #eee;\">{HtmlEsc(n)}</td><td style=\"padding:4px 8px;border-bottom:1px solid #eee;\">{HtmlEsc(e)}</td><td style=\"padding:4px 8px;border-bottom:1px solid #eee;\">{HtmlEsc(d)}</td></tr>";
        var accRows = accepted.Count == 0
            ? (isEs ? "<p>Nadie ha aceptado aún.</p>" : "<p>Nobody has accepted yet.</p>")
            : "<table style=\"width:100%;border-collapse:collapse;\">" +
              (isEs ? "<tr><th>Jugador</th><th>Email</th><th>Aceptó</th></tr>" : "<tr><th>Player</th><th>Email</th><th>Accepted</th></tr>") +
              string.Concat(accepted.Select(a => Row(a.Name, a.Email, a.AcceptedAt))) + "</table>";
        var pendRows = pending.Count == 0
            ? (isEs ? "<p>Todos han aceptado. ✅</p>" : "<p>Everyone accepted. ✅</p>")
            : "<ul>" + string.Concat(pending.Select(p => $"<li>{HtmlEsc(p.Name)} &lt;{HtmlEsc(p.Email)}&gt;</li>")) + "</ul>";
        var body = (isEs ? "<p><strong>Aceptaron:</strong></p>" : "<p><strong>Accepted:</strong></p>") + accRows +
                   (isEs ? "<p><strong>Pendientes:</strong></p>" : "<p><strong>Pending:</strong></p>") + pendRows;
        var html = Card(subject, body, null, "", "", DeadlineHtml(setupDeadlineUtc, isEs));
        return (subject, html);
    }

    // Aviso de fin de setup (deadline cumplida, pendiente arranque manual del admin).
    public static (string Subject, string Html) SetupExpired(string gameName, string appUrl, string lang, int acceptedCount)
    {
        var isEs = lang == "es";
        var subject = isEs ? $"⌛ MEPBM: Plazo de aceptación terminado en \"{gameName}\"" : $"⌛ MEPBM: Acceptance deadline reached for \"{gameName}\"";
        var body = isEs
            ? $"El plazo de una semana ha terminado con <strong>{acceptedCount}</strong> aceptaciones. Si eres admin, arranca la partida cuando quieras desde el lobby."
            : $"The one-week deadline ended with <strong>{acceptedCount}</strong> acceptances. If you are an admin, start the game from the lobby whenever ready.";
        return (subject, Card(subject, body, $"{HtmlEsc(appUrl)}/login", isEs ? "Ir al lobby" : "Go to lobby", "", ""));
    }

    // Mail de inicio con link al turno.
    public static (string Subject, string Html) GameStarted(string gameName, string appUrl, string gameId, int turnNumber, string lang)
    {
        var isEs = lang == "es";
        var subject = isEs ? $"🚀 MEPBM: \"{gameName}\" ha comenzado (turno {turnNumber})" : $"🚀 MEPBM: \"{gameName}\" has started (turn {turnNumber})";
        var body = isEs
            ? $"La partida <strong>{HtmlEsc(gameName)}</strong> ha comenzado. Tienes disponible el turno {turnNumber}."
            : $"The game <strong>{HtmlEsc(gameName)}</strong> has started. Turn {turnNumber} is now available.";
        return (subject, Card(subject, body, $"{HtmlEsc(appUrl)}/game/{HtmlEsc(gameId)}", isEs ? "Ver mi turno" : "View my turn", "", ""));
    }

    // Aviso de turno pendiente (40%/80%). Solo a quienes no tienen órdenes.
    public static (string Subject, string Html) TurnReminder(string gameName, string appUrl, string gameId, int turnNumber, int percent, DateTime turnDeadlineUtc, string lang)
    {
        var isEs = lang == "es";
        var subject = isEs
            ? $"⏰ MEPBM: Turno {turnNumber} de \"{gameName}\" sin órdenes ({percent}% del plazo)"
            : $"⏰ MEPBM: Turn {turnNumber} of \"{gameName}\" without orders ({percent}% elapsed)";
        var body = isEs
            ? $"Aún no has dado órdenes en el turno <strong>{turnNumber}</strong>. Fecha límite: <strong>{HtmlEsc(GameScheduling.FormatMadrid(turnDeadlineUtc, lang))}</strong>."
            : $"You haven't submitted orders for turn <strong>{turnNumber}</strong> yet. Deadline: <strong>{HtmlEsc(GameScheduling.FormatMadrid(turnDeadlineUtc, lang))}</strong>.";
        return (subject, Card(subject, body, $"{HtmlEsc(appUrl)}/game/{HtmlEsc(gameId)}", isEs ? "Dar órdenes" : "Submit orders", "", ""));
    }

    // Turno procesado con link a los datos.
    public static (string Subject, string Html) TurnProcessed(string gameName, string appUrl, string gameId, int turnNumber, string lang)
    {
        var isEs = lang == "es";
        var subject = isEs ? $"📜 MEPBM: Turno {turnNumber} de \"{gameName}\" procesado" : $"📜 MEPBM: Turn {turnNumber} of \"{gameName}\" processed";
        var body = isEs
            ? $"El turno <strong>{turnNumber}</strong> ya está procesado. Consulta aquí tus resultados."
            : $"Turn <strong>{turnNumber}</strong> has been processed. Check your results here.";
        return (subject, Card(subject, body, $"{HtmlEsc(appUrl)}/game/{HtmlEsc(gameId)}", isEs ? "Ver resultados" : "View results", "", ""));
    }

    // Reanudación/cancelación avisadas por el admin (a jugadores y admins).
    public static (string Subject, string Html) GameResumed(string gameName, string appUrl, string gameId, string lang)
    {
        var isEs = lang == "es";
        var subject = isEs ? $"▶️ MEPBM: \"{gameName}\" reanudada" : $"▶️ MEPBM: \"{gameName}\" resumed";
        var body = isEs
            ? $"La partida <strong>{HtmlEsc(gameName)}</strong> vuelve a estar en marcha (los plazos se han desplazado por el tiempo en pausa)."
            : $"The game <strong>{HtmlEsc(gameName)}</strong> is running again (deadlines were shifted by the paused time).";
        return (subject, Card(subject, body, $"{HtmlEsc(appUrl)}/game/{HtmlEsc(gameId)}", isEs ? "Ver partida" : "View game", "", ""));
    }

    public static (string Subject, string Html) GameCancelled(string gameName, string appUrl, string gameId, string lang)
    {
        var isEs = lang == "es";
        var subject = isEs ? $"🚫 MEPBM: \"{gameName}\" cancelada" : $"🚫 MEPBM: \"{gameName}\" cancelled";
        var body = isEs
            ? $"La partida <strong>{HtmlEsc(gameName)}</strong> ha sido cancelada por su administración. Gracias por jugar."
            : $"The game <strong>{HtmlEsc(gameName)}</strong> was cancelled by its administration. Thanks for playing.";
        return (subject, Card(subject, body, $"{HtmlEsc(appUrl)}/game/{HtmlEsc(gameId)}", isEs ? "Ver partida" : "View game", "", ""));
    }

    private static string DeadlineHtml(DateTime? setupDeadlineUtc, bool isEs)
    {
        if (setupDeadlineUtc == null) return "";
        var txt = GameScheduling.FormatMadrid(setupDeadlineUtc.Value, isEs ? "es" : "en");
        return isEs
            ? $"<p>⏳ Tienes de plazo para aceptar hasta el <strong>{HtmlEsc(txt)}</strong>.</p>"
            : $"<p>⏳ You have until <strong>{HtmlEsc(txt)}</strong> to accept.</p>";
    }

    private static string Card(string title, string bodyHtml, string? url, string btnText, string extraTop, string extraBottom) => $"""
        <html><body style="font-family:system-ui,sans-serif;max-width:480px;margin:auto;padding:2rem;background:#f5f5f5;">
        <div style="background:#fff;padding:2rem;border-radius:8px;box-shadow:0 2px 8px rgba(0,0,0,0.1);">
        <h2 style="color:#c9a227;margin-top:0;">MEPBM Manager</h2>
        {extraTop}{extraBottom}
        <p>{bodyHtml}</p>
        {(url == null ? "" : $"<p style=\"margin-top:1.5rem;\"><a href=\"{url}\" style=\"display:inline-block;background:#c9a227;color:#1a1a2e;padding:0.75rem 1.5rem;text-decoration:none;border-radius:4px;font-weight:bold;\">{HtmlEsc(btnText)}</a></p>")}
        </div></body></html>
        """;

    private static string GetAdminNoticeHtml(bool isEs) => isEs
        ? """<p style="background:#2d1f3d;color:#e0b0ff;padding:0.75rem;border-radius:4px;margin-top:1rem;">&#128081; <strong>Rol de Admin:</strong> Gestionarás el procesamiento de turnos, resolverás disputas y supervisarás la configuración de la partida. Acepta tu rol de admin en el lobby.</p>"""
        : """<p style="background:#2d1f3d;color:#e0b0ff;padding:0.75rem;border-radius:4px;margin-top:1rem;">&#128081; <strong>Admin role:</strong> You will manage turn processing, resolve disputes, and oversee game setup. Please accept your admin role in the game lobby.</p>""";

    private static string HtmlEsc(string s) => System.Net.WebUtility.HtmlEncode(s ?? "");
}
