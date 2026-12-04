using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The nightly attendance run computes the two days before today, and catches up after nights it did not run (the server
/// was off, the run failed): from the first day someone has no attendance on, at most the 62 days a computation covers.
/// </summary>
public sealed class AttendanceWindowTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);

    [Fact]
    public void A_night_after_a_normal_run_computes_the_two_days_before_today() =>
        AttendanceComputationJob.WindowStart(Today, firstUncomputed: null).ShouldBe(new DateOnly(2026, 11, 30));

    [Fact]
    public void After_nights_without_a_run_it_starts_from_the_first_day_someone_has_no_attendance_on() =>
        AttendanceComputationJob.WindowStart(Today, firstUncomputed: new DateOnly(2026, 11, 25)).ShouldBe(new DateOnly(2026, 11, 25));

    [Fact]
    public void It_goes_back_no_further_than_one_computation_covers() =>
        AttendanceComputationJob.WindowStart(Today, firstUncomputed: new DateOnly(2026, 1, 5)).ShouldBe(Today.AddDays(-62));

    [Fact]
    public void A_day_missing_within_the_two_days_it_computes_anyway_changes_nothing() =>
        AttendanceComputationJob.WindowStart(Today, firstUncomputed: new DateOnly(2026, 12, 1)).ShouldBe(new DateOnly(2026, 11, 30));
}
