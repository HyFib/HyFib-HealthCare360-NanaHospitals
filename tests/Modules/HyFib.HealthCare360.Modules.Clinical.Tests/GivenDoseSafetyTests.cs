using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// A medicine typed in on the chart with no order is checked against the same medicine already given in the 24 hours before it
/// (SRS revision 2.7): each given dose counts once, so several typed-in doses cannot add up past the maximum a day.
/// </summary>
public sealed class GivenDoseSafetyTests
{
    private static readonly SafetyDoseLimit[] Limits = [new("paracetamol", 4000m, "oral"), new("ibuprofen", 2400m, "oral")];

    private static WardMedicine Ward(string name, string generic, string strength, string dose, string frequency = "STAT") =>
        new(Guid.CreateVersion7(), null, name, generic, strength, "Oral", dose, frequency);

    private static SafetyCheckResult Check(WardMedicine typed, params WardMedicine[] given)
    {
        var input = new SafetyCheckInput(
            [PrescriptionSafetyService.ToSafetyDrug(typed)], [], [], [], Limits,
            GivenDoses: [.. given.Select(g => PrescriptionSafetyService.ToSafetyDrug(g, isCurrent: true) with { IsGiven = true })]);
        return PrescriptionSafetyChecker.Check(input);
    }

    [Fact]
    public void Doses_that_pass_alone_but_together_pass_the_maximum_are_blocked()
    {
        var alert = Check(Ward("Paracetamol 500", "Paracetamol", "500 mg", "2500 mg"), Ward("Paracetamol 500", "Paracetamol", "500 mg", "2500 mg"))
            .Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.MaxDose);
        alert.IsBlocking.ShouldBeTrue();
        alert.Message.ShouldContain("5000 mg/day");
        alert.Detail.ShouldNotBeNull().ShouldContain("a dose already given");
    }

    [Fact]
    public void A_dose_alone_under_the_maximum_has_no_alert() =>
        Check(Ward("Paracetamol 500", "Paracetamol", "500 mg", "2500 mg")).Alerts.ShouldBeEmpty();

    [Fact]
    public void A_dose_of_another_medicine_does_not_count() =>
        Check(Ward("Paracetamol 500", "Paracetamol", "500 mg", "2500 mg"), Ward("Brufen 400", "Ibuprofen", "400 mg", "2400 mg")).Alerts.ShouldBeEmpty();

    [Fact]
    public void Several_given_doses_each_count_once()
    {
        var one = Ward("Paracetamol 500", "Paracetamol", "500 mg", "1000 mg");

        Check(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1000 mg"), one, one, one).Alerts.ShouldBeEmpty();
        Check(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1500 mg"), one, one, one).Alerts
            .ShouldContain(a => a.Kind == SafetyAlertKind.MaxDose && a.IsBlocking);
    }

    [Fact]
    public void A_given_dose_that_cannot_be_read_is_not_counted_and_the_typed_dose_is_still_judged_alone() =>
        Check(Ward("Paracetamol 500", "Paracetamol", "500 mg", "2500 mg"), Ward("Paracetamol 500", "Paracetamol", "500 mg", "one sachet")).Alerts.ShouldBeEmpty();

    [Fact]
    public void A_typed_dose_that_cannot_be_read_stays_not_verified_and_does_not_block()
    {
        var alert = Check(Ward("Paracetamol syrup", "Paracetamol", "500 mg", "one spoon"), Ward("Paracetamol 500", "Paracetamol", "500 mg", "2500 mg"))
            .Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.DoseUnverified);
        alert.IsBlocking.ShouldBeFalse();
    }

    [Fact]
    public void A_given_dose_of_a_combination_brand_counts_for_each_ingredient() =>
        Check(Ward("Combiflam", "Ibuprofen + Paracetamol", "400 mg + 325 mg", "1 tab"), Ward("Paracetamol 1000", "Paracetamol", "1000 mg", "3800 mg"))
            .Alerts.ShouldContain(a => a.Kind == SafetyAlertKind.MaxDose && a.IsBlocking);
}
