using HyFib.HealthCare360.Modules.Pharmacy.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// How long a batch issued to the ward must last (review finding PH-3): the course of the prescription line it is issued
/// for, up to a week, and at least to the end of tomorrow, for the doses the MAR charts from the issue; a line with no
/// course lasts to the end of tomorrow.
/// </summary>
public sealed class WardShelfLifeTests
{
    [Theory]
    [InlineData(3, 3)]
    [InlineData(7, 7)]
    [InlineData(14, 7)]
    [InlineData(0, 1)]
    [InlineData(null, 1)]
    public void A_batch_issued_to_the_ward_lasts_the_course_up_to_a_week_and_at_least_to_the_end_of_tomorrow(int? courseDays, int days) =>
        InpatientPharmacyService.WardShelfLifeDays(courseDays).ShouldBe(days);
}
