using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The nightly attendance run computes the two days before today, and catches up after nights it did not run (the server
/// was off, the run failed): from the day after the last day computed for the facility, at most the 62 days a computation
/// covers.
/// </summary>
public sealed class AttendanceWindowTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);

    [Fact]
    public void A_night_after_a_normal_run_computes_the_two_days_before_today() =>
        AttendanceComputationJob.WindowStart(Today, lastComputed: new DateOnly(2026, 12, 1)).ShouldBe(new DateOnly(2026, 11, 30));

    [Fact]
    public void After_nights_without_a_run_it_starts_from_the_day_after_the_last_day_computed() =>
        AttendanceComputationJob.WindowStart(Today, lastComputed: new DateOnly(2026, 11, 24)).ShouldBe(new DateOnly(2026, 11, 25));

    [Fact]
    public void It_goes_back_no_further_than_one_computation_covers() =>
        AttendanceComputationJob.WindowStart(Today, lastComputed: new DateOnly(2026, 1, 5)).ShouldBe(Today.AddDays(-62));

    [Fact]
    public void A_facility_with_nothing_computed_yet_starts_two_days_back() =>
        AttendanceComputationJob.WindowStart(Today, lastComputed: null).ShouldBe(new DateOnly(2026, 11, 30));
}
