using HyFib.HealthCare360.Platform.Persistence;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// SRS DED-20, the hospital's decision of 1 December 2026: with replication strict, saving pauses while no standby confirms
/// saves, and only then; System health says why, how many saves are on the primary alone, and when replication should be
/// strict and is not; and a statement that writes rows is told from one that only reads. The integration tests run the
/// whole of it on a real PostgreSQL whose standby never connects (StandbyModeTests there).
/// </summary>
public sealed class StandbyModeTests
{
    private const string Names = "FIRST 1 (hc360_standby)";

    private static readonly DateTimeOffset Start = new(2026, 12, 1, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Saving_pauses_only_while_saves_wait_for_a_standby_that_does_not_confirm_them()
    {
        Strict(confirming: true).SavingPaused.ShouldBeFalse("a standby confirms saves");
        Strict(confirming: false).SavingPaused.ShouldBeTrue("none confirms them: every save would wait");
        Strict(confirming: true, waiting: true).SavingPaused.ShouldBeTrue("saves wait though PostgreSQL still counts the standby (its network cut)");
        Strict(confirming: null).SavingPaused.ShouldBeFalse("HC360 cannot tell, and saves do not wait yet");
        Strict(confirming: null, waiting: true).SavingPaused.ShouldBeTrue("HC360 cannot tell, but saves wait");
        new StrictReplication(Strict: false, Intended: false, Confirming: false, Streaming: false, Waiting: false, "").SavingPaused
            .ShouldBeFalse("replication is not strict: nothing waits for the standby");
    }

    [Fact]
    public void Strict_replication_suspended_or_unmeasured_is_told_apart()
    {
        new StrictReplication(Strict: false, Intended: true, Confirming: null, Streaming: null, Waiting: false, "").Suspended.ShouldBeTrue();
        Strict(confirming: true).Suspended.ShouldBeFalse();
        Strict(confirming: null).Unmeasured.ShouldBeTrue();
        Strict(confirming: false).Unmeasured.ShouldBeFalse();
    }

    [Fact]
    public void It_says_when_saving_has_just_paused_and_since_when_until_a_standby_confirms_saves_again()
    {
        var clock = new Clock(Start);
        var mode = new StandbyMode(clock);
        mode.Update(Strict(confirming: true)).ShouldBeFalse();
        mode.SavingPaused.ShouldBeFalse();

        clock.Now = Start.AddMinutes(1);
        mode.Update(Strict(confirming: false)).ShouldBeTrue("saving has just paused");
        mode.SavingPaused.ShouldBeTrue();
        mode.PausedSince.ShouldBe(Start.AddMinutes(1));

        clock.Now = Start.AddMinutes(2);
        mode.Update(Strict(confirming: false)).ShouldBeFalse("it was paused already: told once");
        mode.PausedSince.ShouldBe(Start.AddMinutes(1));

        mode.Update(Strict(confirming: true)).ShouldBeFalse();
        mode.SavingPaused.ShouldBeFalse();
        mode.PausedSince.ShouldBeNull();
    }

    [Fact]
    public void Saves_on_the_primary_alone_are_counted_until_a_standby_has_them()
    {
        var clock = new Clock(Start);
        var mode = new StandbyMode(clock);
        mode.Update(Strict(confirming: false));
        mode.RecordSavedHereOnly();
        clock.Now = Start.AddSeconds(30);
        mode.RecordSavedHereOnly();
        mode.SavedHereOnly.ShouldBe((2, Start));

        mode.Update(new StrictReplication(Strict: false, Intended: true, Confirming: false, Streaming: false, Waiting: false, ""));
        mode.SavedHereOnly.Count.ShouldBe(2, "strict replication suspended, with no standby streaming: none has them yet");

        mode.Update(new StrictReplication(Strict: false, Intended: true, Confirming: false, Streaming: true, Waiting: false, ""));
        mode.SavedHereOnly.ShouldBe((0, null), "a standby streams again, and saves no longer wait for it: it has them");

        mode.RecordSavedHereOnly();
        mode.Update(Strict(confirming: true));
        mode.SavedHereOnly.Count.ShouldBe(0, "a standby confirms saves again: it has caught up");
    }

    [Fact]
    public void System_health_says_why_saving_is_paused_and_what_to_do()
    {
        var clock = new Clock(Start);
        var mode = new StandbyMode(clock);
        mode.Warnings(Start).ShouldBeEmpty("nothing is known before the first read");
        mode.Update(Strict(confirming: true));
        mode.Warnings(Start).ShouldBeEmpty("a standby confirms saves");

        mode.Update(Strict(confirming: false, streaming: false));
        var paused = mode.Warnings(Start.AddMinutes(3)).ShouldHaveSingleItem();
        (paused.Code, paused.Severity).ShouldBe(("replication.saving_paused", "critical"));
        paused.Message.ShouldContain("it is not connected");
        paused.Message.ShouldContain(Names);
        paused.Message.ShouldContain("Enable-HC360Replication.ps1 -Asynchronous");

        mode.Update(Strict(confirming: false, streaming: true));
        mode.Warnings(Start).ShouldHaveSingleItem().Message.ShouldContain("still catching up");
        mode.Update(Strict(confirming: true, waiting: true));
        mode.Warnings(Start).ShouldHaveSingleItem().Message.ShouldContain("its network may be cut");

        mode.RecordSavedHereOnly();
        mode.Warnings(Start).ShouldContain(w => w.Code == "replication.saved_here_only" && w.Severity == "critical" && w.Message.StartsWith("1 save(s)", StringComparison.Ordinal));
    }

    [Fact]
    public void System_health_warns_while_replication_should_be_strict_and_is_not_or_cannot_be_measured()
    {
        var mode = new StandbyMode(new Clock(Start));
        mode.Update(new StrictReplication(Strict: false, Intended: true, Confirming: null, Streaming: true, Waiting: false, ""));
        var suspended = mode.Warnings(Start).ShouldHaveSingleItem();
        (suspended.Code, suspended.Severity).ShouldBe(("replication.strict_suspended", "warning"));
        suspended.Message.ShouldContain("-Synchronous");

        mode.Update(Strict(confirming: null));
        var unmeasured = mode.Warnings(Start).ShouldHaveSingleItem();
        (unmeasured.Code, unmeasured.Severity).ShouldBe(("replication.strict_unmeasured", "warning"));

        mode.Update(new StrictReplication(Strict: false, Intended: false, Confirming: null, Streaming: null, Waiting: false, ""));
        mode.Warnings(Start).ShouldBeEmpty("never strict: nothing to say");
    }

    [Theory]
    [InlineData("INSERT INTO patients.patients (id) VALUES (@p0)", true)]
    [InlineData("  update platform.number_series SET current_value = current_value + 1 RETURNING current_value", true)]
    [InlineData("DELETE FROM platform.server_nodes WHERE node = @p0", true)]
    [InlineData("MERGE INTO x USING y ON true WHEN MATCHED THEN DO NOTHING", true)]
    [InlineData("TRUNCATE platform.cache", true)]
    [InlineData("-- tagged by EF\nUPDATE x SET y = 1", true)]
    [InlineData("/* a comment */ INSERT INTO x DEFAULT VALUES", true)]
    [InlineData("SELECT * FROM patients.patients", false)]
    [InlineData("SELECT id FROM identity.users LIMIT 1 FOR UPDATE", false)]
    [InlineData("SELECT pg_advisory_xact_lock(1)", false)]
    [InlineData("WITH recent AS (SELECT 1) SELECT * FROM recent", false)]
    [InlineData("SET synchronous_commit = local", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_statement_that_writes_rows_is_told_from_one_that_reads(string? sql, bool writes)
    {
        StandbyModeInterceptor.Writes(sql).ShouldBe(writes);
    }

    private static StrictReplication Strict(bool? confirming, bool waiting = false, bool? streaming = null) =>
        new(Strict: true, Intended: true, confirming, streaming ?? confirming, waiting, Names);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
