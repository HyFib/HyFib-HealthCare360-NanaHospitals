using HyFib.HealthCare360.Platform.Persistence;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Code review 2026-12-02, DL-12: the saves PostgreSQL committed on the primary alone (System health's critical
/// <c>replication.saved_here_only</c>) were counted until a standby confirmed saves, which HC360 cannot see through the
/// status function Enable-HC360Replication.ps1 made before 1 December 2026 (no <c>sync_state</c>): there the warning never
/// cleared. Now the count clears once a standby streams, which that function shows too, and no save waits for it; and not
/// while saves wait, as with the network between the servers cut, when PostgreSQL still counts the standby as streaming.
/// </summary>
public sealed class StandbySavedHereOnlyTests
{
    private const string Names = "FIRST 1 (hc360_standby)";

    private static readonly DateTimeOffset Start = new(2026, 12, 2, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public void With_a_status_function_that_does_not_say_whether_the_standby_confirms_a_standby_that_streams_has_the_saves()
    {
        var mode = new StandbyMode(new Clock(Start));
        mode.Update(State(confirming: null, streaming: false, waiting: true));
        mode.RecordSavedHereOnly();

        mode.Update(State(confirming: null, streaming: false, waiting: false));
        mode.SavedHereOnly.Count.ShouldBe(1, "no standby streams: none has them");
        mode.Warnings(Start).ShouldContain(w => w.Code == "replication.saved_here_only");

        mode.Update(State(confirming: null, streaming: true, waiting: false));
        mode.SavedHereOnly.ShouldBe((0, null), "a standby streams, caught up with the primary: it has them");
        mode.Warnings(Start).ShouldNotContain(w => w.Code == "replication.saved_here_only");
    }

    [Fact]
    public void While_saves_wait_a_standby_postgresql_still_counts_as_streaming_has_not_got_them()
    {
        var mode = new StandbyMode(new Clock(Start));
        mode.Update(State(confirming: true, streaming: true, waiting: true));
        mode.RecordSavedHereOnly();

        mode.Update(State(confirming: true, streaming: true, waiting: true));
        mode.SavedHereOnly.Count.ShouldBe(1, "its network is cut: PostgreSQL counts it as confirming until it gives up on it");

        mode.Update(State(confirming: true, streaming: true, waiting: false));
        mode.SavedHereOnly.Count.ShouldBe(0, "no save waits for it: it has them");
    }

    [Theory]
    [InlineData("TABLE(application_name text, state text, replay_lag_seconds double precision, flush_lag_seconds double precision, replay_behind_bytes bigint, reply_time timestamp with time zone)", "state", true)]
    [InlineData("TABLE(application_name text, state text, replay_lag_seconds double precision, flush_lag_seconds double precision, replay_behind_bytes bigint, reply_time timestamp with time zone)", "sync_state", false)]
    [InlineData("TABLE(application_name text, state text, replay_lag_seconds double precision, flush_lag_seconds double precision, replay_behind_bytes bigint, reply_time timestamp with time zone, sync_state text)", "sync_state", true)]
    [InlineData("TABLE(application_name text, sync_state text)", "state", false)]
    [InlineData(null, "state", false)]
    public void The_status_functions_columns_are_read_from_its_result(string? result, string column, bool returns)
    {
        StrictReplication.Returns(result, column).ShouldBe(returns);
    }

    private static StrictReplication State(bool? confirming, bool? streaming, bool waiting) =>
        new(Strict: true, Intended: true, confirming, streaming, waiting, Names);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
