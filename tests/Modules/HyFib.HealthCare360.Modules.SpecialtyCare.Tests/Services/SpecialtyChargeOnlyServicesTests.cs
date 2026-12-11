using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Services;

/// <summary>
/// What the specialty units charge by themselves, which the EMR neither offers nor takes as an order: asked together, as the
/// EMR asks every module's list, each says why it is not ordered, and what a doctor does order stays orderable.
/// </summary>
public sealed class SpecialtyChargeOnlyServicesTests
{
    private static readonly ChargeOnlyServices ChargeOnly =
        new([new DialysisChargeOnlyServices(), new OtChargeOnlyServices(), new BloodBankChargeOnlyServices()]);

    [Fact]
    public void The_theatres_tariff_and_the_cross_match_say_why_they_are_not_ordered()
    {
        ChargeOnly.WhyNotOrdered(OtServiceCodes.MajorTheatreHour)
            .ShouldBe("the operation theatre charges its time with each operation, from the time the patient spends in theatre");
        ChargeOnly.WhyNotOrdered(OtServiceCodes.SurgeonFee).ShouldBe("the operation theatre charges it with each operation, for the surgeon who operates");
        ChargeOnly.WhyNotOrdered(BloodBankServiceCodes.CrossMatch)
            .ShouldBe("the blood bank charges it for each unit it cross-matches for a blood order; order the blood component instead");
        ChargeOnly.WhyNotOrdered(DialysisServiceCodes.Dialyzer).ShouldBe("the dialysis unit charges a new dialyzer at its first use");
        ChargeOnly.Codes.Count.ShouldBe(8, "the theatre's six codes, the cross-match and a new dialyzer, none listed twice");
    }

    [Theory]
    [InlineData("PROC-HERNIA")]
    [InlineData("BB-PRBC")]
    [InlineData("BB-FFP")]
    [InlineData(DialysisServiceCodes.Session)]
    [InlineData("PHY-SESSION")]
    public void What_a_doctor_orders_stays_orderable(string code) => ChargeOnly.WhyNotOrdered(code).ShouldBeNull();

    [Fact]
    public void Every_reason_reads_on_from_the_service_name()
    {
        // The EMR says "<service> cannot be ordered from the EMR: <why>.", so each reason starts in lower case and has no full stop.
        var reasons = ChargeOnly.Codes.Select(code => ChargeOnly.WhyNotOrdered(code)!).ToList();

        reasons.ShouldAllBe(why => char.IsLower(why[0]) && !why.EndsWith('.'));
    }
}
