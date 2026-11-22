using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// What the pharmacy hands over without a new e-prescription, a refill or a counter sale, is checked as an e-prescription's
/// lines are at signing (<see cref="DispensingMedicationSafety"/>): against the patient's allergies and current medicines and
/// each other, or for a walk-in customer line against line only. The pharmacy is given the allergies, the interactions and
/// duplicate therapy; a sale has no dose or route to check. Here the checks run on the medicines as the service hands them to
/// them; the service's reading of the database runs end to end (PharmacyDispensingSafetyTests).
/// </summary>
public sealed class DispensingMedicationSafetyTests
{
    private static MedicineHandedOver Medicine(string drug, string? generic, string? strength = null, string? form = null) =>
        new(Guid.CreateVersion7(), null, drug, generic, strength, form);

    private static SafetyDrug Drug(MedicineHandedOver medicine) => DispensingMedicationSafety.ToSafetyDrug(medicine);

    private static readonly SafetyInteractionRule TramadolAlprazolam = new("tramadol", "alprazolam", InteractionSeverity.Major,
        "Opioid plus benzodiazepine: additive CNS and respiratory depression.", "Avoid.");

    private static readonly SafetyInteractionRule WarfarinAspirin = new("warfarin", "aspirin", InteractionSeverity.Major, "Additive bleeding risk.", "Avoid.");

    [Fact]
    public void A_refill_of_amoxicillin_for_a_patient_found_allergic_to_penicillin_since_is_blocked()
    {
        var amoxicillin = Drug(Medicine("Amoxicillin 500 mg Capsule", "Amoxicillin", "500 mg", "Capsule"));

        var found = DispensingMedicationSafety.Findings(new SafetyCheckInput(
            [amoxicillin], [], [new SafetyAllergy("Penicillin", AllergyType.Drug, AllergySeverity.Severe, "Urticaria")], [], []));

        var alert = found.Alerts.ShouldHaveSingleItem();
        (alert.Kind, alert.Severity, alert.IsBlocking, found.IsBlocked).ShouldBe(("ClassAllergy", "Major", true, true));
        alert.Message.ShouldContain("Penicillin");
    }

    [Fact]
    public void Two_lines_of_one_sale_to_a_walk_in_customer_are_checked_against_each_other()
    {
        var tramadol = Drug(Medicine("Tramadol 50 mg Capsule", "Tramadol"));
        var alprazolam = Drug(Medicine("Alprazolam 0.25 mg Tablet", "Alprazolam"));

        // Nothing is on record of a walk-in customer: no allergies, no current medicines; line against line.
        var found = DispensingMedicationSafety.Findings(new SafetyCheckInput([tramadol, alprazolam], [], [], [TramadolAlprazolam], []));

        var alert = found.Alerts.ShouldHaveSingleItem();
        (alert.Kind, alert.IsBlocking).ShouldBe(("Interaction", true));
        alert.Message.ShouldContain("Tramadol 50 mg Capsule + Alprazolam 0.25 mg Tablet");
    }

    [Fact]
    public void A_line_sold_to_a_registered_patient_is_checked_against_their_current_medicines()
    {
        var aspirin = Drug(Medicine("Aspirin 75 mg Tablet", "Acetylsalicylic acid, aspirin"));
        var warfarin = new SafetyDrug(Guid.CreateVersion7(), "Tab. Warfarin 5 mg", "Warfarin", "5 mg", "Oral", "1 tab", DoseFrequency.OD, null, null, false,
            IsCurrentMedication: true, PrescriptionNumber: "NHRX26000042");

        var found = DispensingMedicationSafety.Findings(new SafetyCheckInput([aspirin], [warfarin], [], [WarfarinAspirin], []));

        var alert = found.Alerts.ShouldHaveSingleItem();
        (alert.Kind, alert.IsBlocking).ShouldBe(("Interaction", true));
        alert.Message.ShouldContain("Tab. Warfarin 5 mg (already prescribed on NHRX26000042)");
    }

    [Fact]
    public void A_sale_is_not_held_for_a_dose_or_route_it_does_not_have_and_duplicate_therapy_only_warns()
    {
        // A counter sale names neither dose nor route: the route check, which blocks a prescription line without one, and the
        // dose check are not the pharmacy's. The same medicine twice is a warning, which does not stop the sale.
        var paracetamol = Drug(Medicine("Paracetamol 500 mg Tablet", "Paracetamol", "500 mg", "Tablet"));
        var combination = Drug(Medicine("Ibuprofen + Paracetamol Tablet", "Ibuprofen + Paracetamol", "400 mg + 325 mg", "Tablet"));

        var found = DispensingMedicationSafety.Findings(new SafetyCheckInput([paracetamol, combination], [], [], [],
            [new SafetyDoseLimit("paracetamol", 4000m, "oral")]));

        found.IsBlocked.ShouldBeFalse();
        found.Alerts.Select(a => a.Kind).ShouldBe(["DuplicateTherapy"]);
    }

    [Fact]
    public void A_medicine_of_the_drug_master_is_named_and_its_form_read_as_the_master_has_them()
    {
        var mox = new MedicineHandedOver(Guid.CreateVersion7(), Guid.CreateVersion7(), "Mox 500", null, "500 mg", null);

        var drug = DispensingMedicationSafety.ToSafetyDrug(mox, genericName: " Amoxicillin ", dosageForm: "Capsule");

        (drug.GenericName, drug.DosageForm, drug.Route, drug.IsControlledDrug).ShouldBe(("Amoxicillin", "Capsule", (string?)null, false));
        drug.Components.ShouldContain("amoxicillin");
        DispensingMedicationSafety.ToSafetyDrug(mox).GenericName.ShouldBeNull();
    }

    // ------------------------------------------------------------------ what the patient is actually taking (M7, round 2)

    [Fact]
    public void A_medicine_the_pharmacy_dispensed_lately_counts_among_the_patients_current_medicines()
    {
        // Warfarin's prescription ran its course months ago; the patient has kept taking it on monthly refills. A counter sale of
        // aspirin is checked against the refill the pharmacy dispensed, named as dispensed on its invoice.
        var aspirin = Drug(Medicine("Ecosprin 75 mg Tablet", "Aspirin"));
        var refilled = DispensingMedicationSafety.ToSafetyDrug(new MedicineDispensed(Guid.CreateVersion7(), Guid.CreateVersion7(), "Warf 5 mg Tablet", "Warfarin", "NHPS260000412"));

        var current = DispensingMedicationSafety.WithDispensed([], [refilled]);
        var found = DispensingMedicationSafety.Findings(new SafetyCheckInput([aspirin], current, [], [WarfarinAspirin], []));

        var alert = found.Alerts.ShouldHaveSingleItem();
        (alert.Kind, alert.IsBlocking).ShouldBe(("Interaction", true));
        alert.Message.ShouldContain("Warf 5 mg Tablet (already dispensed on NHPS260000412)");
    }

    [Fact]
    public void A_medicine_dispensed_lately_that_is_already_counted_is_counted_once()
    {
        // Warfarin is on a prescription still running, and the pharmacy dispensed it twice this month: one interaction, named
        // with the prescription.
        var aspirin = Drug(Medicine("Ecosprin 75 mg Tablet", "Aspirin"));
        var prescribed = new SafetyDrug(Guid.CreateVersion7(), "Tab. Warfarin 5 mg", "Warfarin", "5 mg", "Oral", "1 tab", DoseFrequency.OD, null, null, false,
            IsCurrentMedication: true, PrescriptionNumber: "NHRX26000042");
        var dispensed = new[] { "NHPS260000400", "NHPS260000412" }
            .Select(invoice => DispensingMedicationSafety.ToSafetyDrug(new MedicineDispensed(Guid.CreateVersion7(), null, "Warf 5", "Warfarin sodium", invoice)));
        var other = DispensingMedicationSafety.ToSafetyDrug(new MedicineDispensed(Guid.CreateVersion7(), null, "Pan 40", "Pantoprazole", "NHPS260000400"));

        var current = DispensingMedicationSafety.WithDispensed([prescribed], [.. dispensed, other]);

        current.Select(c => c.DrugName).ShouldBe(["Tab. Warfarin 5 mg", "Pan 40"]);
        var alert = DispensingMedicationSafety.Findings(new SafetyCheckInput([aspirin], current, [], [WarfarinAspirin], [])).Alerts.ShouldHaveSingleItem();
        alert.Message.ShouldContain("(already prescribed on NHRX26000042)");
    }

    // ------------------------------------------------------------------ a prescription dispensed late (M7, round 2)

    [Fact]
    public void A_finding_the_prescriber_overrode_at_signing_is_acknowledged_and_a_new_one_blocks()
    {
        // Signed over a known interaction between the two lines; since then the patient was found allergic to tramadol.
        var tramadol = Drug(Medicine("Tramadol 50 mg Capsule", "Tramadol"));
        var alprazolam = Drug(Medicine("Alprazolam 0.25 mg Tablet", "Alprazolam"));
        var signing = PrescriptionSafetyChecker.Check(new SafetyCheckInput([tramadol, alprazolam], [], [], [TramadolAlprazolam], []));
        var overridden = signing.BlockingAlerts.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var allergy = new SafetyAllergy("Tramadol", AllergyType.Drug, AllergySeverity.Severe, "Seizure");

        var found = DispensingMedicationSafety.Findings(
            new SafetyCheckInput([tramadol, alprazolam], [], [allergy], [TramadolAlprazolam], []), overridden);

        found.IsBlocked.ShouldBeTrue("the allergy recorded since signing was not overridden by anyone");
        found.Alerts.Select(a => (a.Kind, a.IsBlocking, a.AcknowledgedAtSigning)).ShouldBe([("Allergy", true, false), ("Interaction", false, true)]);
    }

    [Fact]
    public void The_lines_are_compared_in_the_order_they_were_signed_in_so_a_finding_between_two_of_them_is_known_again()
    {
        var tramadol = Drug(Medicine("Tramadol 50 mg Capsule", "Tramadol"));
        var alprazolam = Drug(Medicine("Alprazolam 0.25 mg Tablet", "Alprazolam"));
        var overridden = PrescriptionSafetyChecker.Check(new SafetyCheckInput([tramadol, alprazolam], [], [], [TramadolAlprazolam], []))
            .BlockingAlerts.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var signed = new Dictionary<Guid, int> { [tramadol.Id] = 1, [alprazolam.Id] = 2 };

        // Handed over in the other order, an interaction is the same finding (matched by its ingredient pair, not by the order of its lines).
        DispensingMedicationSafety.Findings(new SafetyCheckInput([alprazolam, tramadol], [], [], [TramadolAlprazolam], []), overridden).IsBlocked.ShouldBeFalse();
        var reordered = DispensingMedicationSafety.InSigningOrder([alprazolam, tramadol], signed);
        reordered.ShouldBe([tramadol, alprazolam]);
        DispensingMedicationSafety.Findings(new SafetyCheckInput(reordered, [], [], [TramadolAlprazolam], []), overridden).IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public void The_findings_overridden_at_signing_are_the_blocking_ones_of_a_prescription_signed_over_them()
    {
        // As PrescriptionService keeps them: web JSON, enums as their names.
        const string alerts = """
            [{"key":"class-allergy:penicillins:0192a000","kind":"ClassAllergy","severity":"Major","isBlocking":true,"message":"ALLERGY","detail":null,"itemIds":[]},
             {"key":"duplicate:paracetamol:a:b","kind":"DuplicateTherapy","severity":"Moderate","isBlocking":false,"message":"Duplicate","detail":null,"itemIds":[]}]
            """;

        DispensingMedicationSafety.OverriddenAtSigning("Tolerated a course last year", alerts).ShouldBe(["class-allergy:penicillins:0192a000"]);
        DispensingMedicationSafety.OverriddenAtSigning(null, alerts).ShouldBeEmpty("signed without an override: nothing was overridden");
        DispensingMedicationSafety.OverriddenAtSigning("Tolerated a course last year", "not json").ShouldBeEmpty();
        DispensingMedicationSafety.OverriddenAtSigning("Tolerated a course last year", null).ShouldBeEmpty();
    }

    [Fact]
    public void The_sales_of_the_prescription_a_refill_prescription_repeats_are_not_among_what_the_patient_takes()
    {
        var source = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var dispensed = new[]
        {
            new MedicineDispensed(Guid.CreateVersion7(), null, "Warf 5", "Warfarin", "NHPS1", source),
            new MedicineDispensed(Guid.CreateVersion7(), null, "Ecosprin 75", "Aspirin", "NHPS2", other),
            new MedicineDispensed(Guid.CreateVersion7(), null, "Dolo 650", "Paracetamol", "NHPS3"),
        };

        DispensingMedicationSafety.WithoutSource(dispensed, source).Select(d => d.Reference).ShouldBe(["NHPS2", "NHPS3"]);
        DispensingMedicationSafety.WithoutSource(dispensed, null).Count.ShouldBe(3);
    }

    [Fact]
    public void A_finding_overridden_at_signing_against_an_earlier_refill_is_known_again_when_met_under_the_id_of_a_sale_of_it()
    {
        // R2 (a refill of S, after R1) was signed over warfarin + aspirin, both still running on R1 as current medicines then.
        var warfarin = new SafetyDrug(Guid.CreateVersion7(), "Tab. Warfarin 5 mg", "Warfarin", "5 mg", "Oral", "1", DoseFrequency.OD, null, null, false);
        var aspirin = new SafetyDrug(Guid.CreateVersion7(), "Tab. Aspirin 75 mg", "Aspirin", "75 mg", "Oral", "1", DoseFrequency.OD, null, null, false);
        SafetyDrug OnR1(string name, string generic) => new(Guid.CreateVersion7(), name, generic, null, "Oral", "1", DoseFrequency.OD, null, null, false,
            IsCurrentMedication: true, PrescriptionNumber: "NHRX1");
        var signing = PrescriptionSafetyChecker.Check(new SafetyCheckInput(
            [warfarin, aspirin], [OnR1("Tab. Warfarin 5 mg", "Warfarin"), OnR1("Tab. Aspirin 75 mg", "Aspirin")], [], [WarfarinAspirin], []));
        signing.BlockingAlerts.Count.ShouldBeGreaterThan(1, "against each other and against R1's lines");
        var json = System.Text.Json.JsonSerializer.Serialize(signing.Alerts, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var overridden = DispensingMedicationSafety.OverriddenAtSigning("Mechanical valve: both are needed", json);

        // Collected two days later, R1's course over but its sale within 30 days: the same medicines under the ids of the sale's items.
        Guid sale() => Guid.CreateVersion7();
        var sold = new[]
        {
            DispensingMedicationSafety.ToSafetyDrug(new MedicineDispensed(sale(), null, "Warf 5", "Warfarin", "NHPS1")),
            DispensingMedicationSafety.ToSafetyDrug(new MedicineDispensed(sale(), null, "Ecosprin 75", "Aspirin", "NHPS1")),
        };
        var again = new SafetyCheckInput([warfarin, aspirin], sold, [], [WarfarinAspirin], []);
        PrescriptionSafetyChecker.Check(again).BlockingAlerts.Any(a => !signing.BlockingAlerts.Any(b => b.Key == a.Key)).ShouldBeTrue("re-keyed under the sale ids");

        var found = DispensingMedicationSafety.Findings(again, overridden);

        found.IsBlocked.ShouldBeFalse();
        found.Alerts.ShouldAllBe(a => a.Kind != "Interaction" || a.AcknowledgedAtSigning);
        // Another ingredient pair is not covered by it.
        var rule = new SafetyInteractionRule("warfarin", "ibuprofen", InteractionSeverity.Major, "Bleeding.", null);
        var ibuprofen = Drug(Medicine("Ibugesic 400 mg", "Ibuprofen"));
        DispensingMedicationSafety.Findings(new SafetyCheckInput([warfarin, ibuprofen], [], [], [rule], []), overridden).IsBlocked.ShouldBeTrue();
        DispensingMedicationSafety.PairKey("interaction:warfarin|aspirin:" + Guid.NewGuid() + ":" + Guid.NewGuid()).ShouldBe("interaction:warfarin|aspirin");
        DispensingMedicationSafety.PairKey("allergy:penicillin:" + Guid.NewGuid()).ShouldStartWith("allergy:penicillin:");
    }
}
