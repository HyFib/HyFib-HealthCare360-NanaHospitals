using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// A medicine typed in on the chart with no order is checked against the same medicine already given in the 24 hours before it
/// (SRS revision 2.7): each given dose counts once, so several typed-in doses cannot add up past the maximum a day. A dose given
/// under an order or prescription line among the current medicines is in that medicine's day total already; once that is no
/// longer current (the course ended, the order stopped), the dose counts as itself.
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

    private static SafetyDrug Current(Guid id, string dose, string frequency) =>
        PrescriptionSafetyService.ToSafetyDrug(new WardMedicine(id, null, "Paracetamol 500", "Paracetamol", "500 mg", "Oral", dose, frequency), isCurrent: true);

    private static SafetyCheckResult CheckWith(WardMedicine typed, IReadOnlyList<SafetyDrug> current, params GivenDose[] given) =>
        PrescriptionSafetyChecker.Check(new SafetyCheckInput(
            [PrescriptionSafetyService.ToSafetyDrug(typed)], current, [], [], Limits, GivenDoses: WardMedicationSafety.GivenDosesToAdd(current, given)));

    [Fact]
    public void Only_doses_given_under_no_current_medicine_are_added()
    {
        Guid order = Guid.CreateVersion7(), line = Guid.CreateVersion7(), stopped = Guid.CreateVersion7(), ended = Guid.CreateVersion7();
        var typedIn = new GivenDose(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1000 mg"));
        var underOrder = new GivenDose(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1000 mg"), order);
        var underLine = new GivenDose(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1000 mg"), stopped, line);
        var underEnded = new GivenDose(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1000 mg"), ended);

        var added = WardMedicationSafety.GivenDosesToAdd([Current(order, "1000 mg", "BD"), Current(line, "1000 mg", "BD")], [typedIn, underOrder, underLine, underEnded]);

        added.Select(d => d.Id).ShouldBe([typedIn.Medicine.Id, underEnded.Medicine.Id]);
        added.ShouldAllBe(d => d.IsGiven);
    }

    [Fact]
    public void A_dose_given_under_a_current_medicine_counts_once_in_its_day_total()
    {
        var order = Guid.CreateVersion7();

        // 2000 mg/day ordered, of which 1000 mg already given, and 1500 mg typed in: 3500 mg, not 4500 mg.
        CheckWith(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1500 mg"), [Current(order, "1000 mg", "BD")],
                new GivenDose(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1000 mg"), order))
            .Alerts.ShouldNotContain(a => a.Kind == SafetyAlertKind.MaxDose);
    }

    [Fact]
    public void Doses_given_under_an_order_no_longer_current_count()
    {
        var ended = Guid.CreateVersion7();
        var dose = new GivenDose(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1500 mg"), ended);

        CheckWith(Ward("Paracetamol 500", "Paracetamol", "500 mg", "1500 mg"), [], dose, dose with { Medicine = dose.Medicine with { Id = Guid.CreateVersion7() } })
            .Alerts.ShouldContain(a => a.Kind == SafetyAlertKind.MaxDose && a.IsBlocking && a.Message.Contains("4500 mg/day"));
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
