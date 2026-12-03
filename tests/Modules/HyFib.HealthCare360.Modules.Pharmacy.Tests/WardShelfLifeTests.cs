using HyFib.HealthCare360.Modules.Pharmacy.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// How long a batch issued to the ward must last (review finding PH-3): what the issue supplies. Against the in-patient
/// prescription, the days its quantity covers of the line's course, the whole course when it supplies the whole course, up
/// to a week and at least to the end of tomorrow; an indent (daily or STAT) and a direct issue supply the doses due now and
/// last to the end of tomorrow.
/// </summary>
public sealed class WardShelfLifeTests
{
    [Theory]
    [InlineData(3, 9, 9, 3)] // the whole 3-day course
    [InlineData(7, 21, 21, 7)] // the whole week
    [InlineData(14, 28, 28, 7)] // a fortnight's course: a week at most
    [InlineData(7, 21, 3, 1)] // a day of a week's course
    [InlineData(7, 21, 10, 4)] // 3⅓ days of it: the 4th day's doses come from it too
    [InlineData(5, 10, 40, 5)] // more than the course: the course
    [InlineData(0, 10, 10, 1)] // no course
    [InlineData(3, 0, 5, 1)] // no quantity prescribed
    public void A_batch_issued_against_the_prescription_lasts_the_days_the_issue_covers_up_to_a_week_and_at_least_to_the_end_of_tomorrow(
        int courseDays, int courseQuantity, int issued, int days) =>
        InpatientPharmacyService.WardShelfLifeDays(courseDays, courseQuantity, issued).ShouldBe(days);

    [Fact]
    public void An_indent_or_a_direct_issue_lasts_to_the_end_of_tomorrow() =>
        InpatientPharmacyService.WardMinShelfLifeDays.ShouldBe(1);
}
