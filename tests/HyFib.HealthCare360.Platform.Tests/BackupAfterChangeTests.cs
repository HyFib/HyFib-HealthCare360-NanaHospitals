using HyFib.HealthCare360.Platform.Jobs;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// SRS DED-16, DED-20: a backup is taken at once, not at the next night's, after a failover (the promoted server has none
/// of its own) and after the data encryption key is rotated (a standby or new hardware reads data encrypted with the new
/// key only once a backup has carried it there). Only a backup that succeeded, and reached the second copy when there is
/// one, settles the change: one that failed leaves the new key on this server's disk alone, so another is tried an hour
/// later, and System health says so meanwhile.
/// </summary>
public sealed class BackupAfterChangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Nothing_is_due_with_the_original_data_key_and_no_failover()
    {
        BackupAfterChange.Reason(Now.AddHours(-8), Now.AddHours(-8), dataKeySince: null, promotedAt: null, Now).ShouldBeNull();
        BackupAfterChange.Reason(null, null, dataKeySince: null, promotedAt: null, Now).ShouldBeNull("a new installation waits for its nightly schedule");
    }

    [Fact]
    public void A_backup_is_due_after_a_data_key_rotation_until_one_succeeds()
    {
        var rotated = Now.AddMinutes(-5);
        BackupAfterChange.Reason(Now.AddHours(-8), Now.AddHours(-8), rotated, promotedAt: null, Now).ShouldNotBeNull().ShouldContain("rotated");
        BackupAfterChange.Reason(Now.AddMinutes(-1), Now.AddMinutes(-1), rotated, promotedAt: null, Now).ShouldBeNull("a backup carried the new key");
        BackupAfterChange.Reason(null, null, rotated, promotedAt: null, Now).ShouldNotBeNull();
    }

    [Fact]
    public void A_backup_that_failed_after_a_rotation_settles_nothing_and_another_is_tried_an_hour_later()
    {
        var rotated = Now.AddHours(-3);
        var failedAt = Now.AddMinutes(-20);

        BackupAfterChange.Reason(failedAt, Now.AddHours(-8), rotated, promotedAt: null, Now)
            .ShouldBeNull("not every five minutes: a backup that fails for good would run all day");
        BackupAfterChange.Reason(failedAt, Now.AddHours(-8), rotated, promotedAt: null, failedAt + BackupAfterChange.RetryAfter)
            .ShouldNotBeNull("an hour after the failure, the new key is still on this server's disk alone").ShouldContain("rotated");
        BackupAfterChange.Unsettled(Now.AddHours(-8), rotated, promotedAt: null).ShouldNotBeNull().Since.ShouldBe(rotated);
        BackupAfterChange.Unsettled(Now.AddMinutes(-1), rotated, promotedAt: null).ShouldBeNull();
    }

    [Fact]
    public void A_backup_is_due_after_a_failover_until_one_succeeds_on_the_promoted_server()
    {
        // The backup history came over with the database: the old primary's last backup is from before the failover.
        var promoted = Now.AddMinutes(-20);
        BackupAfterChange.Reason(Now.AddHours(-8), Now.AddHours(-8), dataKeySince: null, promoted, Now).ShouldNotBeNull().ShouldContain("promoted");
        BackupAfterChange.Reason(Now.AddMinutes(-10), Now.AddMinutes(-10), dataKeySince: null, promoted, Now).ShouldBeNull();
        BackupAfterChange.Reason(promoted, promoted, dataKeySince: null, promoted, Now).ShouldBeNull("tried at the moment of the change, and it succeeded");
        BackupAfterChange.Reason(Now.AddMinutes(-10), Now.AddHours(-8), dataKeySince: null, promoted, Now)
            .ShouldBeNull("it failed ten minutes ago: tried again within the hour");
        BackupAfterChange.Reason(Now.AddMinutes(-10), Now.AddHours(-8), dataKeySince: null, promoted, Now.AddMinutes(50)).ShouldNotBeNull();
    }

    [Fact]
    public void System_health_is_critical_while_no_backup_carries_the_rotated_key_away()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
        var rotated = new DateTimeOffset(2026, 11, 14, 4, 30, 0, TimeSpan.Zero);

        BackupKeyWarnings.Warning(rotated, carried: false, secondary: true, rotated.AddMinutes(10), zone)
            .ShouldBeNull("the catch-up backup is given its time first");
        var warning = BackupKeyWarnings.Warning(rotated, carried: false, secondary: true, rotated + BackupKeyWarnings.Grace, zone).ShouldNotBeNull();
        warning.Code.ShouldBe(BackupKeyWarnings.Code);
        warning.Severity.ShouldBe("critical");
        warning.Message.ShouldContain("rotated on 14 Nov 2026 10:00");
        warning.Message.ShouldContain("no backup copied to the second disk or NAS carries it yet");
        warning.Message.ShouldContain("could not be read");
        BackupKeyWarnings.Warning(rotated, carried: false, secondary: false, Now, zone).ShouldNotBeNull().Message.ShouldContain("no backup carries it yet");
        BackupKeyWarnings.Warning(rotated, carried: true, secondary: true, Now, zone).ShouldBeNull();
    }
}
