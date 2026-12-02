namespace MEPBMmanager.Api.Services;

// Fechas de jobs: todo gira sobre las 11:00 de Madrid (Europe/Madrid).
// Setup: deadline = próxima 11:00 + 7 días ("una semana más el tiempo hasta las 11:00").
// Turno: deadline = próxima 11:00 + (intervalo - 1) días (1 día -> mañana 11:00).
public static class GameScheduling
{
    public static TimeZoneInfo MadridTz
    {
        get
        {
            foreach (var id in new[] { "Europe/Madrid", "Romance Standard Time" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
            }
            return TimeZoneInfo.Utc;
        }
    }

    // Próxima 11:00 Madrid expresada en UTC.
    public static DateTime NextElevenAmUtc(DateTime utcNow)
    {
        var madridNow = TimeZoneInfo.ConvertTimeFromUtc(utcNow, MadridTz);
        var elevenToday = new DateTime(madridNow.Year, madridNow.Month, madridNow.Day, 11, 0, 0, DateTimeKind.Unspecified);
        var target = madridNow < elevenToday ? elevenToday : elevenToday.AddDays(1);
        return TimeZoneInfo.ConvertTimeToUtc(target, MadridTz);
    }

    public static DateTime SetupDeadlineUtc(DateTime utcNow) =>
        NextElevenAmUtc(utcNow).AddDays(7);

    public static DateTime TurnDeadlineUtc(DateTime utcNow, int intervalDays) =>
        NextElevenAmUtc(utcNow).AddDays(Math.Max(1, intervalDays) - 1);

    // Días 40%/80% para avisos. 14 -> (5,11); 7 -> (2,5); 1 día -> (0,0) = sin avisos.
    public static (int Day40, int Day80) ReminderDays(int intervalDays)
    {
        if (intervalDays <= 1) return (0, 0);
        return ((int)Math.Floor(intervalDays * 0.4), (int)Math.Floor(intervalDays * 0.8));
    }

    public static bool IsValidTurnInterval(int v) => v == 1 || v == 7 || v == 14;

    public static string FormatMadrid(DateTime utc, string lang)
    {
        var madrid = TimeZoneInfo.ConvertTimeFromUtc(
            utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc), MadridTz);
        return lang == "es"
            ? madrid.ToString("dd/MM/yyyy HH:mm") + " (hora Madrid)"
            : madrid.ToString("yyyy-MM-dd HH:mm") + " (Madrid time)";
    }
}
