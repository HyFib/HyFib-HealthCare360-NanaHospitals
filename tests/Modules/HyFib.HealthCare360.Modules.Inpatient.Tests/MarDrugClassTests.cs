using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// Every way a medicine reaches the in-patient chart takes its class from the drug master (<see cref="MarRules.DrugClass"/>):
/// a ward order, a signed e-prescription line and a medicine the pharmacy issued with no line on the chart. A medicine the
/// master cannot class, typed in by hand or naming an item the master no longer has, is high-alert, as a ward order typed
/// in always was, so one nurse alone never gives it (<see cref="MarRules.RequiresWitness"/>). MarService builds each line
/// through the factories these call (MedicationOrder.FromPrescriptionLine, FromPharmacyIssue); MarWitnessTests (integration tests) chart them end to end.
/// </summary>
public sealed class MarDrugClassTests
{
    private static readonly Guid Insulin = Guid.Parse("0192a000-0000-7000-8000-00000000c601");
    private static readonly Guid Paracetamol = Guid.Parse("0192a000-0000-7000-8000-00000000c602");
    private static readonly Guid Morphine = Guid.Parse("0192a000-0000-7000-8000-00000000c603");

    /// <summary>An item the master no longer has (removed since the line was written).</summary>
    private static readonly Guid Removed = Guid.Parse("0192a000-0000-7000-8000-00000000c604");

    /// <summary>The classes of the items found in the drug master, as MarService reads them: (controlled, high-alert).</summary>
    private static readonly Dictionary<Guid, (bool Controlled, bool HighAlert)> Master = new()
    {
        [Insulin] = (false, true),
        [Paracetamol] = (false, false),
        [Morphine] = (true, false),
    };

    [Fact]
    public void A_prescription_line_typed_in_by_hand_is_charted_high_alert_and_one_nurse_does_not_give_it()
    {
        // "Inj. KCl 15% 10 ml in 500 ml NS over 4 h", typed in on the e-prescription with no drug of the master, not marked controlled.
        var line = Prescribed(itemId: null, controlledAtSigning: false);

        (line.IsControlledDrug, line.IsHighAlert).ShouldBe((false, true), "what it is cannot be known, so it is handled as the worst");
        MarRules.RequiresWitness(line).ShouldBeTrue();
    }

    [Fact]
    public void A_prescription_line_naming_an_item_the_master_no_longer_has_is_charted_high_alert()
    {
        var line = Prescribed(itemId: Removed, controlledAtSigning: false);

        line.IsHighAlert.ShouldBeTrue();
        MarRules.RequiresWitness(line).ShouldBeTrue();
    }

    [Fact]
    public void A_prescription_line_of_a_high_alert_drug_of_the_master_is_charted_high_alert()
    {
        var line = Prescribed(itemId: Insulin, controlledAtSigning: false);

        (line.IsControlledDrug, line.IsHighAlert).ShouldBe((false, true));
        MarRules.RequiresWitness(line).ShouldBeTrue();
    }

    [Fact]
    public void A_prescription_line_of_an_ordinary_drug_of_the_master_keeps_the_masters_class_and_needs_no_witness()
    {
        var line = Prescribed(itemId: Paracetamol, controlledAtSigning: false);

        (line.IsControlledDrug, line.IsHighAlert).ShouldBe((false, false));
        MarRules.RequiresWitness(line).ShouldBeFalse();
    }

    [Fact]
    public void A_prescription_line_stays_controlled_as_the_signing_check_found_it()
    {
        // Clinical reads the master again at signing: a typed-in narcotic marked controlled stays so, and is high-alert too.
        Prescribed(itemId: null, controlledAtSigning: true).IsControlledDrug.ShouldBeTrue();
        Prescribed(itemId: Morphine, controlledAtSigning: true).IsControlledDrug.ShouldBeTrue();
    }

    [Fact]
    public void A_medicine_the_pharmacy_issued_with_no_line_takes_the_masters_class_and_an_unknown_one_is_high_alert()
    {
        var morphine = Issued(Morphine);
        (morphine.IsControlledDrug, morphine.IsHighAlert).ShouldBe((true, false));
        MarRules.RequiresWitness(morphine).ShouldBeTrue();

        var paracetamol = Issued(Paracetamol);
        (paracetamol.IsControlledDrug, paracetamol.IsHighAlert).ShouldBe((false, false));
        MarRules.RequiresWitness(paracetamol).ShouldBeFalse();

        var removed = Issued(Removed);
        (removed.IsControlledDrug, removed.IsHighAlert).ShouldBe((false, true), "an item the master no longer has cannot be classed");
        MarRules.RequiresWitness(removed).ShouldBeTrue();
    }

    [Fact]
    public void A_ward_order_typed_in_is_high_alert_as_it_always_was_and_one_of_the_master_takes_its_class()
    {
        MarRules.DrugClass(null, Master).ShouldBe(MarRules.Unclassified);
        MarRules.Unclassified.ShouldBe((false, true));
        MarRules.DrugClass(Insulin, Master).ShouldBe((false, true));
        MarRules.DrugClass(Paracetamol, Master).ShouldBe((false, false));
        MarRules.DrugClass(Morphine, Master).ShouldBe((true, false));
    }

    private static readonly Guid FacilityId = Guid.Parse("0192a000-0000-7000-8000-00000000c6f1");
    private static readonly Guid AdmissionId = Guid.Parse("0192a000-0000-7000-8000-00000000c6a1");
    private static readonly Guid PatientId = Guid.Parse("0192a000-0000-7000-8000-00000000c6b1");

    /// <summary>The chart line a signed e-prescription line becomes: MarService.ChartPrescriptionAsync calls this factory.</summary>
    private static MedicationOrder Prescribed(Guid? itemId, bool controlledAtSigning)
    {
        var line = new PrescriptionLine(
            Guid.CreateVersion7(), itemId, "Inj. Potassium chloride 15%", null, null, null, "IV", "10 ml", "OD", 1, 1m, null, controlledAtSigning);
        var signed = new PrescriptionSigned(
            Guid.CreateVersion7(), "ERX-1", PatientId, null, AdmissionId, FacilityId, Guid.CreateVersion7(), true, [line],
            new DateTimeOffset(2026, 11, 22, 4, 0, 0, TimeSpan.Zero));
        return MedicationOrder.FromPrescriptionLine(signed, line, FacilityId, AdmissionId, PatientId, Master);
    }

    /// <summary>The line made for a medicine the pharmacy issued with no line on the chart: MarService.ChartDispenseAsync calls this factory.</summary>
    private static MedicationOrder Issued(Guid itemId)
    {
        var line = new DispensedLine(null, itemId, "Issued medicine", "B1", 1m);
        var dispensed = new MedicationDispensed(
            Guid.CreateVersion7(), PatientId, AdmissionId, null, [line], new DateTimeOffset(2026, 11, 22, 4, 0, 0, TimeSpan.Zero));
        return MedicationOrder.FromPharmacyIssue(dispensed, line, FacilityId, AdmissionId, PatientId, Master);
    }
}
