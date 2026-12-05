using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Safety;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

public sealed class PrescriptionSafetyCheckerTests
{
    private static readonly SafetyInteractionRule[] Rules =
    [
        new("warfarin", "aspirin", InteractionSeverity.Major, "Bleeding risk", "Avoid"),
        new("simvastatin", "clarithromycin", InteractionSeverity.Major, "Rhabdomyolysis", "Pause simvastatin"),
        new("clopidogrel", "omeprazole", InteractionSeverity.Moderate, "Reduced antiplatelet effect", "Use pantoprazole"),
        new("paracetamol", "warfarin", InteractionSeverity.Minor, "INR may rise", "Monitor INR"),
    ];

    private static readonly SafetyDoseLimit[] Limits =
    [
        new("paracetamol", 4000m, "oral"),
        new("ibuprofen", 2400m, "oral"),
    ];

    private static SafetyDrug Drug(
        string name,
        string? generic,
        string? strength,
        string dose,
        DoseFrequency frequency = DoseFrequency.OD,
        string? custom = null,
        bool controlled = false,
        bool current = false) =>
        new(Guid.CreateVersion7(), name, generic, strength, "Oral", dose, frequency, custom, null, controlled, current, current ? "NHRX260000001" : null);

    private static SafetyCheckResult Check(
        IReadOnlyList<SafetyDrug> items,
        IReadOnlyList<SafetyAllergy>? allergies = null,
        IReadOnlyList<SafetyDrug>? current = null,
        PatientWeight? weight = null) =>
        PrescriptionSafetyChecker.Check(new SafetyCheckInput(items, current ?? [], allergies ?? [], Rules, Limits, weight));

    /// <summary>A child's weight, recorded on 5 December 2026.</summary>
    private static readonly PatientWeight TwentyKilograms = new(20m, new DateOnly(2026, 12, 5));

    private static SafetyAllergy DrugAllergy(string allergen, AllergySeverity severity = AllergySeverity.Moderate) =>
        new(allergen, AllergyType.Drug, severity, "rash");

    [Fact]
    public void Clean_prescription_has_no_alerts()
    {
        var result = Check([Drug("Paracetamol 500", "Paracetamol", "500 mg", "1 tab", DoseFrequency.TDS)]);

        result.Alerts.ShouldBeEmpty();
        result.IsBlocked.ShouldBeFalse();
    }

    [Fact]
    public void Direct_allergy_blocks_signing()
    {
        var item = Drug("Mox 500", "Amoxicillin", "500 mg", "1 cap", DoseFrequency.TDS);

        var alert = Check([item], [DrugAllergy("Amoxicillin", AllergySeverity.Anaphylaxis)]).Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.Allergy);
        alert.Severity.ShouldBe(SafetyAlertSeverity.Major);
        alert.IsBlocking.ShouldBeTrue();
        alert.Message.ShouldContain("ANAPHYLAXIS");
        alert.ItemIds.ShouldBe([item.Id]);
    }

    [Fact]
    public void Penicillin_allergy_blocks_an_amoxicillin_combination()
    {
        var alert = Check([Drug("Augmentin 625", "Amoxycillin + Potassium Clavulanate", "500 mg + 125 mg", "1 tab", DoseFrequency.BD)],
            [DrugAllergy("Penicillin")]).Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.ClassAllergy);
        alert.IsBlocking.ShouldBeTrue();
        alert.Message.ShouldContain("Penicillins");
    }

    [Fact]
    public void Aspirin_allergy_covers_other_nsaids() =>
        Check([Drug("Brufen 400", "Ibuprofen", "400 mg", "1 tab", DoseFrequency.TDS)], [DrugAllergy("Aspirin")])
            .Alerts.ShouldHaveSingleItem().Kind.ShouldBe(SafetyAlertKind.ClassAllergy);

    [Fact]
    public void Penicillin_allergy_warns_about_cephalosporins_without_blocking()
    {
        var result = Check([Drug("Taxim-O 200", "Cefixime", "200 mg", "1 tab", DoseFrequency.BD)], [DrugAllergy("Penicillin")]);

        var alert = result.Alerts.ShouldHaveSingleItem();
        alert.Kind.ShouldBe(SafetyAlertKind.CrossSensitivity);
        alert.Severity.ShouldBe(SafetyAlertSeverity.Moderate);
        alert.IsBlocking.ShouldBeFalse();
        result.Warnings.ShouldHaveSingleItem();
    }

    [Fact]
    public void Food_and_environmental_allergies_are_not_matched_to_medicines() =>
        Check([Drug("Arachis oil", "Peanut oil", null, "5 ml")], [new SafetyAllergy("Peanut", AllergyType.Food, AllergySeverity.Severe, null)])
            .Alerts.ShouldBeEmpty();

    [Fact]
    public void Major_interaction_between_new_lines_blocks_signing()
    {
        var warfarin = Drug("Warf 5", "Warfarin Sodium", "5 mg", "1 tab");
        var aspirin = Drug("Ecosprin 75", "Aspirin", "75 mg", "1 tab");

        var alert = Check([warfarin, aspirin]).Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.Interaction);
        alert.IsBlocking.ShouldBeTrue();
        alert.ItemIds.ShouldBe([warfarin.Id, aspirin.Id]);
        alert.Detail.ShouldBe("Avoid");
    }

    [Fact]
    public void Interactions_with_current_medicines_are_checked()
    {
        var simvastatin = Drug("Zocor 20", "Simvastatin", "20 mg", "1 tab");
        var clarithromycin = Drug("Claribid 500", "Clarithromycin", "500 mg", "1 tab", DoseFrequency.BD, current: true);

        var alert = Check([simvastatin], current: [clarithromycin]).Alerts.ShouldHaveSingleItem();

        alert.IsBlocking.ShouldBeTrue();
        alert.ItemIds.ShouldBe([simvastatin.Id]);
        alert.Message.ShouldContain("already prescribed on NHRX260000001");
    }

    [Fact]
    public void Moderate_interaction_is_a_warning() =>
        Check([Drug("Clopilet 75", "Clopidogrel", "75 mg", "1 tab"), Drug("Omez 20", "Omeprazole", "20 mg", "1 cap")])
            .Alerts.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                a => a.Severity.ShouldBe(SafetyAlertSeverity.Moderate),
                a => a.IsBlocking.ShouldBeFalse());

    [Fact]
    public void Interaction_terms_match_synonyms()
    {
        var result = Check([Drug("Tylenol", "Acetaminophen", "500 mg", "1 tab")], current: [Drug("Warf 5", "Warfarin", "5 mg", "1 tab", current: true)]);

        var alert = result.Alerts.ShouldHaveSingleItem();
        alert.Severity.ShouldBe(SafetyAlertSeverity.Minor);
        alert.IsBlocking.ShouldBeFalse();
    }

    [Fact]
    public void Same_ingredient_in_two_products_is_duplicate_therapy()
    {
        var result = Check(
        [
            Drug("Dolo 650", "Paracetamol", "650 mg", "1 tab", DoseFrequency.TDS),
            Drug("Combiflam", "Ibuprofen + Paracetamol", "400 mg + 325 mg", "1 tab", DoseFrequency.TDS),
        ]);

        var alert = result.Alerts.ShouldHaveSingleItem();
        alert.Kind.ShouldBe(SafetyAlertKind.DuplicateTherapy);
        alert.Message.ShouldContain("paracetamol");
        alert.IsBlocking.ShouldBeFalse();
    }

    [Fact]
    public void Two_nsaids_are_flagged() =>
        Check([Drug("Brufen 400", "Ibuprofen", "400 mg", "1 tab", DoseFrequency.TDS), Drug("Voveran 50", "Diclofenac Sodium", "50 mg", "1 tab", DoseFrequency.BD)])
            .Alerts.ShouldHaveSingleItem().Message.ShouldStartWith("Two NSAIDs");

    [Fact]
    public void Daily_dose_is_summed_across_products_and_blocks_above_the_maximum()
    {
        var result = Check(
        [
            Drug("Paracetamol 1000", "Paracetamol", "1000 mg", "1 tab", DoseFrequency.QID),
            Drug("Combiflam", "Ibuprofen + Paracetamol", "400 mg + 325 mg", "1 tab", DoseFrequency.TDS),
        ]);

        var maxDose = result.Alerts.Single(a => a.Kind == SafetyAlertKind.MaxDose);
        maxDose.IsBlocking.ShouldBeTrue();
        maxDose.Message.ShouldContain("4975 mg/day");
        result.Alerts.ShouldContain(a => a.Kind == SafetyAlertKind.DuplicateTherapy);
        result.Alerts.First().IsBlocking.ShouldBeTrue();
    }

    [Fact]
    public void Current_medicines_count_towards_the_daily_total()
    {
        var result = Check([Drug("Dolo 650", "Paracetamol", "650 mg", "1 tab", DoseFrequency.TDS)],
            current: [Drug("Paracetamol 1000", "Paracetamol", "1000 mg", "1 tab", DoseFrequency.TDS, current: true)]);

        result.Alerts.Single(a => a.Kind == SafetyAlertKind.MaxDose).Message.ShouldContain("4950 mg/day");
    }

    [Fact]
    public void Doses_within_the_limit_pass()
    {
        Check([Drug("Crocin 500", "Paracetamol", "500 mg", "2 tab", DoseFrequency.TDS)]).Alerts.ShouldBeEmpty();
        Check([Drug("Calpol syrup", "Paracetamol", "250 mg/5 ml", "10 ml", DoseFrequency.QID)]).Alerts.ShouldBeEmpty();
    }

    [Fact]
    public void Unverifiable_dose_of_a_limited_drug_is_reported_not_skipped()
    {
        var alert = Check([Drug("Paracetamol syrup", "Paracetamol", "250 mg", "5 ml", DoseFrequency.TDS)]).Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.DoseUnverified);
        alert.IsBlocking.ShouldBeFalse();
    }

    [Fact]
    public void A_thousands_separated_overdose_is_blocked()
    {
        // "1,500 mg" QID is 6000 mg/day; it used to be read as 1 tablet of 500 mg (2000 mg/day) and passed.
        Check([Drug("Paracetamol 500", "Paracetamol", "500 mg", "1,500 mg", DoseFrequency.QID)])
            .Alerts.Single(a => a.Kind == SafetyAlertKind.MaxDose).Message.ShouldContain("6000 mg/day");
    }

    [Fact]
    public void A_weight_based_dose_is_reported_unverified_not_passed()
    {
        // "15 mg/kg" used to be read as 15 mg, so a 60 kg patient's 3600 mg/day passed as 60 mg/day.
        var alert = Check([Drug("Paracetamol 500", "Paracetamol", "500 mg", "15 mg/kg", DoseFrequency.QID)]).Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.DoseUnverified);
    }

    [Fact]
    public void An_sos_line_with_only_a_least_interval_is_checked_against_the_maximum_daily_dose()
    {
        // Paracetamol 1 g "SOS, at least 2 h apart" may be given 12 times a day: 12 g, three times the maximum. It used to be
        // reported unverified, because the check never read the least interval (medication-safety-2).
        var often = Drug("Dolo 1000", "Paracetamol", "1000 mg", "1 tab", DoseFrequency.SOS) with { MinIntervalHours = 2m };
        var alert = Check([often]).Alerts.ShouldHaveSingleItem();
        alert.Kind.ShouldBe(SafetyAlertKind.MaxDose);
        alert.IsBlocking.ShouldBeTrue();
        alert.Message.ShouldContain("12000 mg/day");

        Check([often with { MinIntervalHours = 6m }]).Alerts.ShouldBeEmpty();
        Check([often with { DosesPerDay = 3m }]).Alerts.ShouldBeEmpty();
    }

    [Fact]
    public void An_sos_ward_order_is_counted_at_the_most_its_limits_allow()
    {
        var ward = new WardMedicine(Guid.CreateVersion7(), null, "Dolo 1000", "Paracetamol", "1000 mg", "Oral", "1 tab", "SOS", MinIntervalHours: 2m);
        var alert = Check([PrescriptionSafetyService.ToSafetyDrug(ward)]).Alerts.ShouldHaveSingleItem();
        alert.Kind.ShouldBe(SafetyAlertKind.MaxDose);

        // "At most 3 in 24 hours" keeps it at 3 g.
        Check([PrescriptionSafetyService.ToSafetyDrug(ward with { MaxDosesPer24Hours = 3 })]).Alerts.ShouldBeEmpty();

        // Already on the chart, it counts towards a new paracetamol line's total.
        var current = PrescriptionSafetyService.ToSafetyDrug(ward with { MinIntervalHours = 6m }, isCurrent: true);
        Check([Drug("Calpol 500", "Paracetamol", "500 mg", "1 tab", DoseFrequency.TDS)], current: [current]).Alerts
            .ShouldContain(a => a.Kind == SafetyAlertKind.MaxDose && a.IsBlocking && a.Message.Contains("5500 mg/day"));
    }

    [Fact]
    public void Daily_methotrexate_is_blocked_but_weekly_is_allowed()
    {
        var daily = Check([Drug("Folitrax 7.5", "Methotrexate", "7.5 mg", "1 tab", DoseFrequency.OD)]).Alerts.ShouldHaveSingleItem();
        daily.Kind.ShouldBe(SafetyAlertKind.HighAlertMedication);
        daily.IsBlocking.ShouldBeTrue();

        Check([Drug("Folitrax 7.5", "Methotrexate", "7.5 mg", "1 tab", DoseFrequency.Weekly)]).Alerts.ShouldBeEmpty();
        Check([Drug("Folitrax 7.5", "Methotrexate", "7.5 mg", "1 tab", DoseFrequency.Custom, "once weekly")]).Alerts.ShouldBeEmpty();
    }

    [Fact]
    public void Controlled_drugs_are_announced_but_confirmed_separately()
    {
        var result = Check([Drug("Alprax 0.25", "Alprazolam", "0.25 mg", "1 tab", DoseFrequency.HS, controlled: true)]);

        var alert = result.Alerts.ShouldHaveSingleItem();
        alert.Kind.ShouldBe(SafetyAlertKind.ControlledDrug);
        alert.Severity.ShouldBe(SafetyAlertSeverity.Info);
        result.Warnings.ShouldBeEmpty();
        result.IsBlocked.ShouldBeFalse();
    }

    [Theory]
    [InlineData("H1", "Ceftriaxone 1 g Injection is a Schedule H1 medicine")]
    [InlineData("X", "Ceftriaxone 1 g Injection is a Schedule X medicine")]
    [InlineData(null, "Ceftriaxone 1 g Injection is a Schedule H1 medicine")]
    public void A_controlled_medicine_is_named_by_its_own_schedule(string? schedule, string expected)
    {
        // As in the production-style run: ceftriaxone, an H1 antibiotic, was announced as "narcotic/psychotropic".
        var line = Line("Ceftriaxone 1 g Injection", "Powder for injection", "IV") with { IsControlledDrug = true, ControlledSchedule = schedule };

        var alert = Check([line]).Alerts.ShouldHaveSingleItem();

        alert.Message.ShouldStartWith(expected);
        alert.Message.ShouldNotContain("narcotic");
    }

    private static SafetyDrug Line(string name, string? dosageForm, string? route) =>
        new(Guid.CreateVersion7(), name, "Ceftriaxone", "1 g", route, "1 g", DoseFrequency.BD, null, null, false, DosageForm: dosageForm);

    [Fact]
    public void An_injection_with_no_route_or_given_by_mouth_blocks_signing()
    {
        // As in the production-style run: the drug master's ceftriaxone (powder for injection) was signed as oral.
        var oral = Check([Line("Ceftriaxone 1 g Injection", "Powder for injection", "Oral")]).Alerts.Single(a => a.Kind == SafetyAlertKind.Route);
        oral.IsBlocking.ShouldBeTrue();
        oral.Severity.ShouldBe(SafetyAlertSeverity.Major);
        oral.Message.ShouldBe("Ceftriaxone 1 g Injection is an injection, but its route is Oral.");

        Check([Line("Ceftriaxone 1 g Injection", "Powder for injection", null)]).Alerts.Single(a => a.Kind == SafetyAlertKind.Route).Message
            .ShouldBe("Ceftriaxone 1 g Injection is an injection: choose how it is given (IV, IM or SC).");

        // The form says injection though the name does not.
        Check([Line("Cefotaxime 1 g", "Injection", "Oral")]).IsBlocked.ShouldBeTrue();
        foreach (var route in new[] { "IV", "IM", "SC", "Other" })
        {
            Check([Line("Ceftriaxone 1 g Injection", "Powder for injection", route)]).Alerts.ShouldNotContain(a => a.Kind == SafetyAlertKind.Route, route);
        }
    }

    [Fact]
    public void A_medicine_taken_by_mouth_given_by_needle_blocks_signing_and_a_name_stands_in_for_a_missing_form()
    {
        Check([Line("Paracetamol 500 mg Tablet", null, "IV")]).Alerts.Single(a => a.Kind == SafetyAlertKind.Route).Message
            .ShouldBe("Paracetamol 500 mg Tablet is taken by mouth, but its route is IV.");
        Check([Line("Inj. Pantoprazole 40", null, "Oral")]).IsBlocked.ShouldBeTrue();

        // Neither the form nor the name says how it is given: the route is the prescriber's.
        Check([Line("Pan 40", null, "IV")]).Alerts.ShouldNotContain(a => a.Kind == SafetyAlertKind.Route);
        Check([Line("Normal saline 0.9%", "Solution", "Oral")]).Alerts.ShouldNotContain(a => a.Kind == SafetyAlertKind.Route);
    }

    [Theory]
    [InlineData("Paracetamol 500 mg Tablet", "Tablet", null)]
    [InlineData("Ciprofloxacin 0.3% drops", "Drops", "")]
    [InlineData("Normal saline 0.9%", null, " ")]
    public void A_line_without_a_route_blocks_signing_whatever_its_form(string name, string? form, string? route)
    {
        var alert = Check([Line(name, form, route)]).Alerts.Single(a => a.Kind == SafetyAlertKind.Route);

        alert.IsBlocking.ShouldBeTrue();
        alert.Message.ShouldBe($"{name} has no route: choose how it is given.");
    }

    [Theory]
    [InlineData("Tablet", DosageFormKind.Oral)]
    [InlineData("Tablet (enteric-coated)", DosageFormKind.Oral)]
    [InlineData("Soft gelatin capsule", DosageFormKind.Oral)]
    [InlineData("Powder for oral suspension", DosageFormKind.Oral)]
    [InlineData("Oral solution", DosageFormKind.Oral)]
    [InlineData("Injection", DosageFormKind.Injection)]
    [InlineData("Powder for injection", DosageFormKind.Injection)]
    [InlineData("IV infusion", DosageFormKind.Injection)]
    [InlineData("Metered-dose inhaler", DosageFormKind.Local)]
    [InlineData("Nebuliser suspension", DosageFormKind.Local)]
    [InlineData("Cream", DosageFormKind.Local)]
    [InlineData("Jelly", DosageFormKind.Local)]
    [InlineData("Solution", DosageFormKind.Unknown)]
    [InlineData("", DosageFormKind.Unknown)]
    public void The_dosage_forms_of_the_drug_master_are_read_as_they_are_given(string form, DosageFormKind kind) =>
        DosageForms.Classify(form).ShouldBe(kind);

    [Fact]
    public void Medication_safety_1_a_grouped_dose_over_the_maximum_is_not_passed_without_an_alert() =>
        Check([Drug("Tab. Paracetamol 500 mg", "Paracetamol", "500 mg", "1,500 mg", DoseFrequency.QID)])
            .Alerts.ShouldContain(a => a.Kind == SafetyAlertKind.MaxDose || a.Kind == SafetyAlertKind.DoseUnverified);

    [Fact]
    public void Medication_safety_1_a_dose_per_kilogram_is_worked_out_from_the_patients_weight()
    {
        // 100 mg/kg four times a day for a 20 kg child is 8000 mg a day: twice paracetamol's maximum.
        var result = Check([Drug("Paracetamol syrup", "Paracetamol", "250 mg/5 ml", "100 mg/kg", DoseFrequency.QID)], weight: TwentyKilograms);

        var maxDose = result.Alerts.ShouldHaveSingleItem();
        maxDose.Kind.ShouldBe(SafetyAlertKind.MaxDose);
        maxDose.IsBlocking.ShouldBeTrue();
        maxDose.Message.ShouldContain("8000 mg/day");
        maxDose.Detail.ShouldBe("Paracetamol syrup: 8000 mg/day (100 mg/kg × 20 kg, weighed on 5 Dec 2026)");
    }

    [Fact]
    public void Medication_safety_1_a_dose_per_kilogram_within_the_maximum_for_the_patients_weight_passes() =>
        // 15 mg/kg four times a day for a 20 kg child is 1200 mg a day.
        Check([Drug("Paracetamol syrup", "Paracetamol", "250 mg/5 ml", "15 mg/kg/dose", DoseFrequency.QID)], weight: TwentyKilograms)
            .Alerts.ShouldBeEmpty();

    [Fact]
    public void Medication_safety_1_a_dose_per_kilogram_with_no_weight_recorded_is_not_verified_and_asks_for_the_weight()
    {
        var alert = Check([Drug("Paracetamol syrup", "Paracetamol", "250 mg/5 ml", "15 mg/kg", DoseFrequency.QID)]).Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.DoseUnverified);
        alert.Message.ShouldContain("written per kilogram, and no weight is recorded for the patient");
        alert.Detail.ShouldBe("Record the patient's weight with their vitals, then check again.");
    }

    [Theory]
    [InlineData("30 mg/kg/day")]
    [InlineData("15 mg/kg x 2")]
    public void Medication_safety_1_a_daily_total_per_kilogram_is_not_verified_even_with_a_weight(string dose)
    {
        var alert = Check([Drug("Paracetamol syrup", "Paracetamol", "250 mg/5 ml", dose, DoseFrequency.TDS)], weight: TwentyKilograms)
            .Alerts.ShouldHaveSingleItem();

        alert.Kind.ShouldBe(SafetyAlertKind.DoseUnverified);
        alert.Message.ShouldNotContain("no weight is recorded");
    }

    [Fact]
    public void Medication_safety_1_a_dose_per_kilogram_of_a_combination_is_not_verified() =>
        // "15 mg/kg" of ibuprofen and paracetamol together says the dose of neither.
        Check([Drug("Combiflam syrup", "Ibuprofen + Paracetamol", "100 mg + 162.5 mg", "15 mg/kg", DoseFrequency.TDS)], weight: TwentyKilograms)
            .Alerts.Where(a => a.Kind == SafetyAlertKind.DoseUnverified).Count().ShouldBe(2);

    [Fact]
    public void Medication_safety_1_a_current_dose_per_kilogram_counts_towards_the_daily_total()
    {
        // 50 mg/kg three times a day for 20 kg is 3000 mg a day, and 500 mg three times a day more makes 4500.
        var result = Check([Drug("Crocin 500", "Paracetamol", "500 mg", "1 tab", DoseFrequency.TDS)],
            current: [Drug("Paracetamol syrup", "Paracetamol", "250 mg/5 ml", "50 mg/kg", DoseFrequency.TDS, current: true)],
            weight: TwentyKilograms);

        var maxDose = result.Alerts.Single(a => a.Kind == SafetyAlertKind.MaxDose);
        maxDose.Message.ShouldContain("4500 mg/day");
        maxDose.Detail.ShouldNotBeNull().ShouldContain("3000 mg/day (50 mg/kg × 20 kg, weighed on 5 Dec 2026)");
    }

    [Fact]
    public void Medication_safety_2_a_sos_line_with_only_a_minimum_interval_is_checked_against_the_maximum_daily_dose()
    {
        var item = new PrescriptionItem
        {
            DrugName = "Tab. Paracetamol 500 mg",
            GenericName = "Paracetamol",
            Strength = "500 mg",
            Route = "Oral",
            Dose = "1000 mg",
            Frequency = DoseFrequency.SOS,
            MinIntervalHours = 2,
            DosesPerDay = null,
        };

        Check([PrescriptionSafetyService.ToSafetyDrug(item)]).Alerts.ShouldContain(a => a.Kind == SafetyAlertKind.MaxDose && a.IsBlocking);
    }
}
