using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// A half-yearly professional tax (Tamil Nadu: April–September and October–March, collected in September and March) on the
/// employee's own time on the rolls in the half-year: a joiner's income is not projected over six months, fewer than sixty
/// days in the half-year pay none, and a leaver pays in their last month, before the collection month they will not be paid in.
/// </summary>
public sealed class ProfessionalTaxHalfYearServiceTests
{
    private static readonly ProfessionalTaxSchedule TamilNadu = new("TN", ProfessionalTaxFrequency.HalfYearly, [9, 3],
    [
        new ProfessionalTaxBand(0, 0), new ProfessionalTaxBand(21_001, 180), new ProfessionalTaxBand(30_001, 430),
        new ProfessionalTaxBand(45_001, 930), new ProfessionalTaxBand(60_001, 1_025), new ProfessionalTaxBand(75_001, 1_250),
    ]);

    [Fact]
    public void A_joiner_with_no_earlier_payslip_is_projected_over_the_months_served_not_six()
    {
        // Joined 1 Aug 2026 and first paid by HC360 in September, ₹15,000 a month: the half-year's income is August and
        // September, ₹30,000 (₹180), not ₹15,000 × 6 = ₹90,000 (₹1,250).
        var service = HalfYearService.Of(2026, 9, new DateOnly(2026, 8, 1), null);

        (service.Months, service.Days, service.LeavesThisMonth).ShouldBe((2, 61, false));
        ProfessionalTaxCalculator.Compute(TamilNadu, 9, 15_000, null, service).ShouldBe(180m);
    }

    [Fact]
    public void Fewer_than_sixty_days_on_the_rolls_in_the_half_year_pay_no_half_yearly_tax()
    {
        // Joined 15 Aug 2026: 47 days to 30 September, so none for April–September, whatever was earned.
        var service = HalfYearService.Of(2026, 9, new DateOnly(2026, 8, 15), null);

        service.Days.ShouldBe(47);
        ProfessionalTaxCalculator.Compute(TamilNadu, 9, 40_000, 60_000, service).ShouldBe(0m);
    }

    [Fact]
    public void A_leaver_pays_in_the_last_month_on_the_half_years_income_so_far()
    {
        // On the rolls since 2020, last working day 31 July 2026: April to June paid ₹1,20,000 and July ₹40,000, so ₹1,60,000
        // (₹1,250) is deducted in July. Before, nothing: July is not a collection month and the employee is gone by September.
        var service = HalfYearService.Of(2026, 7, new DateOnly(2020, 6, 1), new DateOnly(2026, 7, 31));

        (service.Months, service.Days, service.LeavesThisMonth).ShouldBe((4, 122, true));
        ProfessionalTaxCalculator.Compute(TamilNadu, 7, 40_000, 160_000, service).ShouldBe(1_250m);
    }

    [Fact]
    public void A_leaver_with_fewer_than_sixty_days_in_the_half_year_pays_none()
    {
        // Last working day 20 May 2026: 50 days from 1 April.
        var service = HalfYearService.Of(2026, 5, new DateOnly(2019, 1, 1), new DateOnly(2026, 5, 20));

        service.Days.ShouldBe(50);
        ProfessionalTaxCalculator.Compute(TamilNadu, 5, 30_000, 60_000, service).ShouldBe(0m);
    }

    [Fact]
    public void A_leaver_after_the_half_years_collection_month_is_not_charged_twice()
    {
        // A schedule collecting in June and December: leaving in August, the half-year's tax was taken in June already.
        var midYear = TamilNadu with { DeductionMonths = [6, 12] };
        var service = HalfYearService.Of(2026, 8, new DateOnly(2020, 1, 1), new DateOnly(2026, 8, 31));

        ProfessionalTaxCalculator.Compute(midYear, 8, 40_000, 200_000, service).ShouldBe(0m);
    }

    [Fact]
    public void Someone_on_the_rolls_all_half_year_is_charged_as_before()
    {
        // October 2026 to March 2027: 182 days, six months. With history, the half-year's income decides (₹50,000: ₹930);
        // with none (HC360 live from March), the month is projected over the six months (₹6,000 × 6 = ₹36,000: ₹430).
        var service = HalfYearService.Of(2027, 3, new DateOnly(2020, 1, 1), null);

        (service.Months, service.Days, service.LeavesThisMonth).ShouldBe((6, 182, false));
        ProfessionalTaxCalculator.Compute(TamilNadu, 3, 10_000, 50_000, service).ShouldBe(930m);
        ProfessionalTaxCalculator.Compute(TamilNadu, 3, 6_000, null, service).ShouldBe(430m);
        ProfessionalTaxCalculator.Compute(TamilNadu, 2, 6_000, 50_000, service with { LeavesThisMonth = false }).ShouldBe(0m);
    }
}
