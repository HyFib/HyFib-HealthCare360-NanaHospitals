using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// A repeat or refill goes on its source's visit only while that visit still goes on (C-1, review of 2 December 2026): an
/// open one, and an out-patient or telehealth visit only on the day, in India, it began. Those two can stay open for good
/// (a teleconsultation's visit is never completed; an out-patient one is closed only at the queue or the desk), so one left
/// open from an earlier day is over. An in-patient stay's visit goes on until the discharge, however long the stay.
/// </summary>
public sealed class RepeatVisitTests
{
    /// <summary>2 December 2026, 10:00 in India.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 4, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(VisitType.OutPatient, VisitStatus.InProgress, 0, true)]
    [InlineData(VisitType.OutPatient, VisitStatus.Open, -2, true)]
    [InlineData(VisitType.OutPatient, VisitStatus.InProgress, -24, false)]
    [InlineData(VisitType.OutPatient, VisitStatus.Open, -24 * 90, false)]
    [InlineData(VisitType.Telehealth, VisitStatus.InProgress, -1, true)]
    [InlineData(VisitType.Telehealth, VisitStatus.InProgress, -24 * 90, false)]
    [InlineData(VisitType.InPatient, VisitStatus.InProgress, -24 * 10, true)]
    [InlineData(VisitType.Emergency, VisitStatus.InProgress, -12, true)]
    [InlineData(VisitType.OutPatient, VisitStatus.Completed, 0, false)]
    [InlineData(VisitType.InPatient, VisitStatus.Cancelled, -5, false)]
    public void A_repeat_goes_on_the_visit_only_while_it_goes_on(VisitType type, VisitStatus status, int hoursAgo, bool carried) =>
        PrescriptionService.CarriesVisit(type, status, Now.AddHours(hoursAgo), Now).ShouldBe(carried);

    [Fact]
    public void The_day_is_the_hospitals_in_India()
    {
        // 23:50 on 1 December and 00:10 on 2 December in India: twenty minutes apart, on two days.
        var lateEvening = new DateTimeOffset(2026, 12, 1, 18, 20, 0, TimeSpan.Zero);

        PrescriptionService.CarriesVisit(VisitType.OutPatient, VisitStatus.InProgress, lateEvening, lateEvening.AddMinutes(20)).ShouldBeFalse();
        PrescriptionService.CarriesVisit(VisitType.OutPatient, VisitStatus.InProgress, lateEvening.AddHours(-12), lateEvening).ShouldBeTrue();
    }
}
