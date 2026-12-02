using MEPBMmanager.Api.Services;

namespace MEPBMmanager.Tests;

public class SchedulingTests
{
    [Theory]
    [InlineData(14, 5, 11)]
    [InlineData(7, 2, 5)]
    [InlineData(1, 0, 0)]
    public void ReminderDays_MatchSpec(int interval, int day40, int day80)
    {
        Assert.Equal((day40, day80), GameScheduling.ReminderDays(interval));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(7, true)]
    [InlineData(14, true)]
    [InlineData(2, false)]
    [InlineData(30, false)]
    public void IsValidTurnInterval_Only1_7_14(int value, bool expected)
    {
        Assert.Equal(expected, GameScheduling.IsValidTurnInterval(value));
    }

    [Fact]
    public void NextElevenAmUtc_LandsOnMadrid11AndWithin24h()
    {
        var morning = new DateTime(2026, 9, 18, 8, 0, 0, DateTimeKind.Utc);
        var next = GameScheduling.NextElevenAmUtc(morning);
        Assert.Equal(11, TimeZoneInfo.ConvertTimeFromUtc(next, GameScheduling.MadridTz).Hour);
        Assert.True(next > morning && next - morning <= TimeSpan.FromHours(24));

        var afternoon = new DateTime(2026, 9, 18, 12, 0, 0, DateTimeKind.Utc);
        var nextDay = GameScheduling.NextElevenAmUtc(afternoon);
        Assert.Equal(11, TimeZoneInfo.ConvertTimeFromUtc(nextDay, GameScheduling.MadridTz).Hour);
        Assert.Equal(
            TimeZoneInfo.ConvertTimeFromUtc(morning, GameScheduling.MadridTz).Date.AddDays(1),
            TimeZoneInfo.ConvertTimeFromUtc(nextDay, GameScheduling.MadridTz).Date);
    }

    [Fact]
    public void SetupDeadline_IsNextElevenPlus7Days()
    {
        var now = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(GameScheduling.NextElevenAmUtc(now).AddDays(7), GameScheduling.SetupDeadlineUtc(now));
    }

    [Fact]
    public void TurnDeadline_1Day_IsNextEleven()
    {
        var now = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(GameScheduling.NextElevenAmUtc(now), GameScheduling.TurnDeadlineUtc(now, 1));
    }

    [Fact]
    public void InviteMail_WithDeadline_ShowsBoldDeadline()
    {
        var deadline = new DateTime(2026, 9, 26, 9, 0, 0, DateTimeKind.Utc);
        var (_, htmlEs) = EmailTemplates.GameInviteRegistered("P", "2950", 200, "Admin", "http://x", false, "es", deadline);
        Assert.Contains("<strong>", htmlEs);
        Assert.Contains(GameScheduling.FormatMadrid(deadline, "es"), htmlEs);
        var (_, htmlNoDeadline) = EmailTemplates.GameInviteRegistered("P", "2950", 200, "Admin", "http://x", false, "es");
        Assert.DoesNotContain("⏳", htmlNoDeadline);
    }

    [Fact]
    public void SetupReminder_MentionsDay()
    {
        var (subject, _) = EmailTemplates.SetupReminder("P", "http://x", false, "es", 3, null);
        Assert.Contains("3", subject);
    }
}
