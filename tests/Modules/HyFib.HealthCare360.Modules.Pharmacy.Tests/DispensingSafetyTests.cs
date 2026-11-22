using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;
using HyFib.HealthCare360.Platform.Auditing;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

/// <summary>
/// A refill (when it is queued and again when it is dispensed), an e-prescription dispensed more than a day after it was
/// signed and a counter sale get the allergy and interaction check of an e-prescription (<see cref="DispensingSafety"/>): a
/// blocking finding refuses the hand-over until the pharmacist gives the clinical reason for going ahead, which is audited at
/// Critical; warnings do not stop it, and are carried with it and recorded as shown. What the check finds is Clinical's
/// (DispensingMedicationSafetyTests); here, what the pharmacy does with it, and what it asks the check about.
/// </summary>
public sealed class DispensingSafetyTests
{
    private static readonly MedicationSafetyAlert PenicillinAllergy = new(
        "class-allergy:penicillins:x", "ClassAllergy", "Major", IsBlocking: true,
        "ALLERGY: Amoxicillin 500 mg Capsule belongs to Penicillins; the patient is allergic to Penicillins (ANAPHYLAXIS).", null);

    private static readonly MedicationSafetyAlert DuplicateParacetamol = new(
        "duplicate:paracetamol:x:y", "DuplicateTherapy", "Moderate", IsBlocking: false, "Duplicate therapy: paracetamol is in both A and B.", null);

    private static readonly MedicationSafetyAlert CephalosporinCrossSensitivity = new(
        "cross-sensitivity:penicillin:z", "CrossSensitivity", "Moderate", IsBlocking: false,
        "Possible cross-sensitivity: Cefalexin 500 mg Capsule (Cephalosporins) for a patient allergic to Penicillin (rash; moderate).", null);

    [Fact]
    public void A_blocking_finding_refuses_the_hand_over_until_the_pharmacist_gives_a_clinical_reason()
    {
        var found = new MedicationSafetyResult([PenicillinAllergy, DuplicateParacetamol]);

        // Refused by default, with every finding for the screen to show.
        var refused = DispensingSafety.Clear(found, null).Error;
        (refused?.Code).ShouldBe(DispensingSafety.BlockCode, "a penicillin allergy did not stop the hand-over");
        refused.ShouldNotBeNull().Data.ShouldBe(found.Alerts);
        refused.Message.ShouldContain("ANAPHYLAXIS");
        DispensingSafety.Clear(found, "   ").Error!.Code.ShouldBe(DispensingSafety.BlockCode);

        // A reason too short to say anything is not a clinical reason.
        DispensingSafety.Clear(found, "Checked").Error!.Fields!.Keys.ShouldBe(["safetyOverrideReason"]);

        // With one, the pharmacist goes ahead, and the reason is kept for the audit trail with what was found.
        var cleared = DispensingSafety.Clear(found, "  Tolerated amoxicillin last month under Dr. Rao; rash only  ").Value;
        (cleared.IsOverride, cleared.OverrideReason, cleared.Safety).ShouldBe((true, "Tolerated amoxicillin last month under Dr. Rao; rash only", found));
        cleared.Warnings.ShouldBe([DuplicateParacetamol]);
    }

    [Fact]
    public void Warnings_alone_do_not_stop_the_hand_over_need_no_reason_and_are_carried_with_it()
    {
        var found = new MedicationSafetyResult([CephalosporinCrossSensitivity, DuplicateParacetamol]);

        var cleared = DispensingSafety.Clear(found, null).Value;
        (cleared.IsOverride, cleared.Warnings.Count).ShouldBe((false, 2), "the warnings were dropped");
        cleared.Safety.Alerts.ShouldBe(found.Alerts);
        DispensingSafety.Clear(found, "Not needed, nothing blocks it").Value.ShouldSatisfyAllConditions(
            c => c.IsOverride.ShouldBeFalse(), c => c.OverrideReason.ShouldBeNull());
        DispensingSafety.Clear(new MedicationSafetyResult([]), null).Value.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public void Warnings_shown_are_recorded_in_the_hand_overs_audit_entry_and_an_override_at_critical_with_them()
    {
        var sale = Guid.CreateVersion7();
        var patient = Guid.CreateVersion7();

        // Warnings only: recorded as shown, with each of them; no reason was asked.
        var shown = PharmacyLookups.SafetyAudit(patient, nameof(PharmacySale), sale, "Counter sale NHPS260000515",
            DispensingSafety.Clear(new MedicationSafetyResult([CephalosporinCrossSensitivity]), null).Value).ShouldNotBeNull();
        (shown.Action, shown.Severity, shown.PatientId, shown.EntityId).ShouldBe(("pharmacy.safety_warnings_shown", AuditSeverity.Warning, (Guid?)patient, sale.ToString()));
        shown.Summary.ShouldNotBeNull().ShouldContain("Possible cross-sensitivity: Cefalexin");

        // Over a blocking finding: Critical, with the reason, what was overridden and the warnings shown with it.
        const string reason = "Tolerated amoxicillin last month under Dr. Rao; rash only";
        var overridden = PharmacyLookups.SafetyAudit(patient, nameof(PharmacySale), sale, "Refill NHRX26000042 dispensed",
            DispensingSafety.Clear(new MedicationSafetyResult([PenicillinAllergy, DuplicateParacetamol]), reason).Value).ShouldNotBeNull();
        (overridden.Action, overridden.Severity).ShouldBe(("pharmacy.safety_override", AuditSeverity.Critical));
        overridden.Summary.ShouldNotBeNull().ShouldContain(reason);
        overridden.Details.ShouldNotBeNull().GetType().GetProperty("WarningsShown")!.GetValue(overridden.Details).ShouldBe(new[] { DuplicateParacetamol });

        // Nothing found: nothing to record.
        PharmacyLookups.SafetyAudit(patient, nameof(PharmacySale), sale, "Counter sale", DispensingSafety.Clear(new MedicationSafetyResult([]), null).Value)
            .ShouldBeNull();
    }

    [Fact]
    public void A_refill_is_checked_whenever_it_is_dispensed_and_an_e_prescription_after_a_day()
    {
        var signed = QueueEntryTests.Prescription();
        var entry = PharmacyQueueEntry.FromPrescription(signed, QueueEntryTests.Now);
        var refill = PharmacyQueueEntry.FromPrescription(signed, QueueEntryTests.Now);
        refill.RefillOfEntryId = entry.Id;
        var inpatient = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(inpatient: true), QueueEntryTests.Now);

        // Signed fifteen minutes before Now: not checked again within the day, checked once the day is over.
        DispensingSafety.ChecksAtDispensing(entry, signed.SignedAt.AddHours(23)).ShouldBeFalse();
        DispensingSafety.ChecksAtDispensing(entry, signed.SignedAt.AddHours(24)).ShouldBeFalse();
        DispensingSafety.ChecksAtDispensing(entry, signed.SignedAt.AddHours(24).AddMinutes(1)).ShouldBeTrue("an e-prescription dispensed after a day was not checked again");
        DispensingSafety.ChecksAtDispensing(refill, signed.SignedAt.AddMinutes(1)).ShouldBeTrue();
        DispensingSafety.ChecksAtDispensing(inpatient, signed.SignedAt.AddDays(3)).ShouldBeFalse("an in-patient prescription is issued to the ward");

        // What its prescriber overrode at signing counts as acknowledged for the e-prescription; a refill is checked as signed today.
        DispensingSafety.SigningOverridesAcknowledged(entry).ShouldBeTrue();
        DispensingSafety.SigningOverridesAcknowledged(refill).ShouldBeFalse();
    }

    [Fact]
    public void A_refill_is_checked_as_its_prescription_was_written_each_medicine_once()
    {
        var entry = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(), QueueEntryTests.Now);
        entry.Lines.Add(entry.Lines[0].CopyForRefill(entry.Id));

        var medicines = DispensingSafety.AsPrescribed(entry.Lines);

        medicines.Count.ShouldBe(entry.Lines.Count - 1);
        medicines.Select(m => (m.DrugItemId, m.DrugName, m.GenericName, m.Strength, m.DosageForm))
            .ShouldBe(entry.Lines.Take(entry.Lines.Count - 1).Select(l => (l.DrugItemId, l.DrugName, l.GenericName, l.Strength, l.DosageForm)));
    }

    [Fact]
    public void What_is_dispensed_is_checked_by_its_prescription_line_once_each_named_as_the_drug_master_names_it()
    {
        var entry = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(), QueueEntryTests.Now);
        var metformin = entry.Lines[0];
        var telmisartan = entry.Lines[1];
        var glycomet = Item("Glycomet 500 Tablet", "Metformin");
        var unnamed = Item("House brand telmisartan 40", null);
        telmisartan.GenericName = "Telmisartan";

        // Metformin given from two batches is one medicine; a medicine the master has no generic name for takes the line's.
        var medicines = DispensingSafety.HandedOver([(metformin, glycomet), (metformin, glycomet), (telmisartan, unnamed)]);

        medicines.Select(m => (m.Id, m.DrugItemId, m.DrugName, m.GenericName)).ShouldBe([
            (metformin.PrescriptionLineId, (Guid?)glycomet.Id, "Glycomet 500 Tablet", "Metformin"),
            (telmisartan.PrescriptionLineId, (Guid?)unnamed.Id, "House brand telmisartan 40", "Telmisartan"),
        ]);
    }

    [Fact]
    public void What_is_sold_at_the_counter_is_checked_once_each_named_as_the_drug_master_names_it()
    {
        var amoxicillin = Item("Mox 500 Capsule", "Amoxicillin");
        var unnamed = Item("House brand 500", null);

        var medicines = DispensingSafety.HandedOver([amoxicillin, amoxicillin, unnamed]);

        medicines.Select(m => (m.Id, m.DrugItemId, m.DrugName, m.GenericName)).ShouldBe([
            (amoxicillin.Id, (Guid?)amoxicillin.Id, "Mox 500 Capsule", "Amoxicillin"),
            (unnamed.Id, (Guid?)unnamed.Id, "House brand 500", (string?)null),
        ]);
    }

    [Fact]
    public void What_the_pharmacy_dispensed_lately_is_the_newest_of_each_item_not_returned()
    {
        // Warfarin refilled twice this month (the newest invoice names it), aspirin sold and returned whole, paracetamol half returned.
        var warfarin = Guid.CreateVersion7();
        var aspirin = Guid.CreateVersion7();
        var paracetamol = Guid.CreateVersion7();
        var now = QueueEntryTests.Now;
        RecentSaleLine Line(Guid item, string name, string invoice, int daysAgo, decimal quantity, decimal returned) =>
            new(Guid.CreateVersion7(), item, name, null, invoice, now.AddDays(-daysAgo), quantity, returned);

        var lately = DispensingSafety.Lately([
            Line(warfarin, "Warf 5", "NHPS260000400", 28, 30, 0),
            Line(aspirin, "Ecosprin 75", "NHPS260000405", 10, 10, 10),
            Line(warfarin, "Warf 5", "NHPS260000412", 2, 30, 0),
            Line(paracetamol, "Dolo 650", "NHPS260000410", 5, 10, 5),
        ]);

        lately.Select(m => (m.DrugItemId, m.Reference)).ShouldBe([((Guid?)warfarin, "NHPS260000412"), ((Guid?)paracetamol, "NHPS260000410")]);
        DispensingSafety.RecentDays.ShouldBe(30);
    }

    [Fact]
    public void Only_medicines_are_checked_a_consumable_handed_over_or_dispensed_lately_is_left_out()
    {
        var entry = PharmacyQueueEntry.FromPrescription(QueueEntryTests.Prescription(), QueueEntryTests.Now);
        var gloves = Item("Surgical gloves", null) with { Type = ItemType.Consumable };
        var amoxicillin = Item("Mox 500 Capsule", "Amoxicillin");

        DispensingSafety.HandedOver([gloves, amoxicillin, gloves]).Select(m => m.DrugItemId).ShouldBe([(Guid?)amoxicillin.Id]);
        DispensingSafety.HandedOver([(entry.Lines[0], gloves), (entry.Lines[1], amoxicillin)]).Select(m => m.DrugItemId).ShouldBe([(Guid?)amoxicillin.Id]);
    }

    [Fact]
    public void What_was_dispensed_for_a_prescription_is_known_by_it_so_its_refill_can_leave_it_out()
    {
        var item = Guid.CreateVersion7();
        var source = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var now = QueueEntryTests.Now;
        RecentSaleLine Line(string invoice, int daysAgo, Guid? prescription) =>
            new(Guid.CreateVersion7(), item, "Warf 5", null, invoice, now.AddDays(-daysAgo), 30, 0, prescription);

        // The newest sale of the item went out for the source; an older one, for another prescription, is not lost behind it.
        var lately = DispensingSafety.Lately([Line("NHPS1", 2, source), Line("NHPS2", 9, other), Line("NHPS3", 12, other)]);

        lately.Select(m => (m.Reference, m.PrescriptionId)).ShouldBe([("NHPS1", (Guid?)source), ("NHPS2", (Guid?)other)]);
    }

    private static ItemSummary Item(string name, string? generic) => new(
        Guid.CreateVersion7(), "IT-" + name.Length, name, generic, null, "500 mg", "Capsule", ItemType.Drug, DrugSchedule.H, false, false, "CAP", "300490", 5m,
        true, null, null, null);
}
