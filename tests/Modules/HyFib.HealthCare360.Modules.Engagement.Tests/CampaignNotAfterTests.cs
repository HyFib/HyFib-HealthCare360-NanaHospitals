using HyFib.HealthCare360.Modules.Engagement.Domain;
using HyFib.HealthCare360.Modules.Engagement.Services;

namespace HyFib.HealthCare360.Modules.Engagement.Tests;

/// <summary>
/// Campaign messages go only inside the TRAI window, 10:00 to 21:00 IST, when they are sent and not only when they are
/// queued (FO-8): each lives until the window closes that day, and no batch starts in its last 15 minutes.
/// </summary>
public sealed class CampaignNotAfterTests
{
    [Theory]
    [InlineData(10, 0, 11 * 60)]
    [InlineData(20, 30, 30)]
    [InlineData(20, 59, 1)]
    public void A_message_queued_in_the_window_lives_until_it_closes_that_day(int hour, int minute, int minutesLeft)
    {
        CampaignSendWindow.TimeLeft(new DateTime(2026, 12, 2, hour, minute, 0)).ShouldBe(TimeSpan.FromMinutes(minutesLeft));
    }

    [Theory]
    [InlineData(9, 59)]
    [InlineData(21, 0)]
    [InlineData(23, 30)]
    [InlineData(2, 0)]
    public void Outside_the_window_no_time_is_left(int hour, int minute)
    {
        CampaignSendWindow.TimeLeft(new DateTime(2026, 12, 2, hour, minute, 0)).ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void A_message_queued_late_in_the_window_is_dropped_when_it_closes()
    {
        // Before FO-8 a campaign message lived two days: queued at 20:55 during an internet outage, it went out at 23:00
        // once the link came back. Now it lives five minutes, and the outbox drops it at 21:00.
        var queued = new DateTime(2026, 12, 2, 20, 55, 0);

        (queued + CampaignSendWindow.TimeLeft(queued)).ShouldBe(new DateTime(2026, 12, 2, 21, 0, 0));
    }

    [Theory]
    [InlineData(15, 29, false)] // 20:59 IST: the outbox may still send it
    [InlineData(15, 44, false)] // 21:14 IST: one being sent at 21:00 has not had its say yet
    [InlineData(15, 45, true)] // 21:15 IST
    [InlineData(23, 0, true)] // 04:30 IST the next day
    public void A_message_still_queued_after_the_window_closed_that_day_is_marked_not_sent(int utcHour, int utcMinute, bool expired)
    {
        // Queued at 20:55 IST (15:25 UTC); the outbox dropped it at 21:00, so its log must not say "queued" for ever.
        var queued = new DateTimeOffset(2026, 12, 2, 15, 25, 0, TimeSpan.Zero);

        CampaignService.HasExpired(queued, new DateTimeOffset(2026, 12, 2, utcHour, utcMinute, 0, TimeSpan.Zero)).ShouldBe(expired);
    }

    [Theory]
    [InlineData(4, 30, true)] // 10:00 IST
    [InlineData(15, 14, true)] // 20:44 IST: 16 minutes left
    [InlineData(15, 15, true)] // 20:45 IST: 15 minutes left
    [InlineData(15, 16, false)] // 20:46 IST: too late to start a batch
    [InlineData(15, 30, false)] // 21:00 IST
    [InlineData(4, 29, false)] // 09:59 IST
    public void A_batch_starts_only_with_enough_of_the_window_left(int utcHour, int utcMinute, bool starts)
    {
        CampaignDispatcher.MayStartBatch(new DateTimeOffset(2026, 12, 2, utcHour, utcMinute, 0, TimeSpan.Zero)).ShouldBe(starts);
    }
}
