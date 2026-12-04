using HyFib.HealthCare360.Modules.Billing.Services;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// A doctor's payout is credited (Form 26Q's date) when it is approved, and its TDS was worked out, with that financial
/// year's rates and fees, when it was prepared: approved in another financial year, it is refused, to be prepared again.
/// </summary>
public sealed class DoctorPayoutYearTests
{
    [Fact]
    public void A_payout_prepared_and_approved_in_one_financial_year_is_credited()
    {
        DoctorTaxService.CreditYearMatches("NHDP2600012", new DateOnly(2026, 4, 1), new DateOnly(2027, 3, 31)).IsSuccess.ShouldBeTrue();
        DoctorTaxService.CreditYearMatches("NHDP2600012", new DateOnly(2026, 6, 30), new DateOnly(2026, 7, 1)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_payout_prepared_on_31_march_and_approved_on_1_april_is_refused()
    {
        var refused = DoctorTaxService.CreditYearMatches("NHDP2600012", new DateOnly(2026, 3, 31), new DateOnly(2026, 4, 1));

        refused.Error!.Code.ShouldBe("doctorfees.payout_other_year");
        refused.Error.Message.ShouldBe(
            "Payout NHDP2600012 was prepared in financial year 2025-26, and its TDS worked out with that year's rates and fees. Approved now, it would be credited in financial year 2026-27. " +
            "Discard it and prepare it again, so its tax is worked out for the year it is credited in.");
    }
}
