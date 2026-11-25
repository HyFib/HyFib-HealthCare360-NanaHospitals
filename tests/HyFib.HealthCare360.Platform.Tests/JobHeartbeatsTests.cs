using HyFib.HealthCare360.Platform.Hosting;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// A background job that stops finishing its work (gap review P2: there was no alert for it): one that has not finished a
/// pass for twice its interval and ten minutes more is named in a critical System health warning, which tells IT on-call.
/// </summary>
public sealed class JobHeartbeatsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 25, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_job_that_keeps_finishing_its_passes_is_not_stalled()
    {
        var clock = new Clock(Start);
        var beats = new JobHeartbeats(clock);
        beats.Expect("ReminderJob", TimeSpan.FromMinutes(5));
        for (var i = 0; i < 12; i++)
        {
            clock.Now += TimeSpan.FromMinutes(5);
            beats.Beat("ReminderJob");
        }

        beats.Warning(clock.Now).ShouldBeNull();
    }

    [Fact]
    public void A_job_that_stops_finishing_its_passes_is_named_after_twice_its_interval_and_ten_minutes()
    {
        var clock = new Clock(Start);
        var beats = new JobHeartbeats(clock);
        beats.Expect("ReminderJob", TimeSpan.FromMinutes(5));
        beats.Expect("NightlyJob", TimeSpan.FromDays(1));
        beats.Beat("ReminderJob");
        beats.Beat("NightlyJob");

        // 20 minutes since its last pass: the five-minute job is not yet late (10 + 10).
        clock.Now += TimeSpan.FromMinutes(20);
        beats.Stalled(clock.Now).ShouldBeEmpty();

        // 21 minutes: it is. The nightly job, which ran, is not.
        clock.Now += TimeSpan.FromMinutes(1);
        beats.Stalled(clock.Now).ShouldBe(["ReminderJob"]);
        var warning = beats.Warning(clock.Now).ShouldNotBeNull();
        (warning.Code, warning.Severity).ShouldBe((JobHeartbeats.StalledCode, "critical"));
        warning.Message.ShouldContain("A background job has stopped finishing its work: ReminderJob.");
    }

    [Fact]
    public void A_job_that_never_finishes_a_pass_is_stalled_from_when_it_started()
    {
        var clock = new Clock(Start);
        var beats = new JobHeartbeats(clock);
        beats.Expect("ReminderJob", TimeSpan.FromMinutes(5));

        clock.Now += TimeSpan.FromMinutes(21);
        beats.Stalled(clock.Now).ShouldBe(["ReminderJob"]);
    }

    [Fact]
    public void A_job_started_again_is_timed_from_its_new_start_not_its_last_pass_before()
    {
        // The server let the jobs go to another and took them back hours later: the job is not stalled on starting.
        var clock = new Clock(Start);
        var beats = new JobHeartbeats(clock);
        beats.Expect("ReminderJob", TimeSpan.FromMinutes(5));
        beats.Beat("ReminderJob");

        clock.Now += TimeSpan.FromHours(3);
        beats.Expect("ReminderJob", TimeSpan.FromMinutes(5));
        beats.Stalled(clock.Now).ShouldBeEmpty();
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
