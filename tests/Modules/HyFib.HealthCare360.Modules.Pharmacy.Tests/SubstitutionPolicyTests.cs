using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Services;

namespace HyFib.HealthCare360.Modules.Pharmacy.Tests;

public sealed class SubstitutionPolicyTests
{
    private static readonly Guid Prescribed = Guid.CreateVersion7();
    private static readonly Guid Other = Guid.CreateVersion7();

    private static readonly MedicinePresentation Tablet = MedicinePresentation.Of("Tablet", "Pantoprazole 40 mg Tablet");

    private static Result<SubstitutionOutcome> Evaluate(
        Guid? prescribedItem, string? prescribedGeneric, string? prescribedStrength, Guid dispensedItem, string? dispensedGeneric, string? dispensedStrength,
        string? reason = null, bool consent = false, MedicinePresentation? prescribed = null, MedicinePresentation? dispensed = null, string? formOverride = null) =>
        SubstitutionPolicy.Evaluate(new SubstitutionCheck(
            prescribedItem, prescribedGeneric, prescribedStrength, prescribed ?? Tablet, dispensedItem, dispensedGeneric, dispensedStrength, dispensed ?? Tablet,
            reason, consent, formOverride));

    /// <summary>Why the line was refused, or null when it may be handed over.</summary>
    private static string? Code(Result<SubstitutionOutcome> result) => result.Error?.Code;

    [Fact]
    public void Dispensing_the_prescribed_item_is_not_a_substitution()
    {
        Evaluate(Prescribed, "Paracetamol", "500 mg", Prescribed, "Paracetamol", "500 mg").Value.IsSubstitution.ShouldBeFalse();
    }

    [Fact]
    public void Any_brand_of_a_generically_prescribed_drug_is_not_a_substitution()
    {
        Evaluate(null, "Paracetamol", "500 mg", Other, "PARACETAMOL", "500mg").Value.IsSubstitution.ShouldBeFalse();
    }

    [Fact]
    public void A_generic_equivalent_needs_a_reason_and_the_prescribers_consent()
    {
        Evaluate(Prescribed, "Pantoprazole", "40 mg", Other, "Pantoprazole", "40 mg").Error!.Code.ShouldBe("validation");
        Evaluate(Prescribed, "Pantoprazole", "40 mg", Other, "Pantoprazole", "40 mg", "Prescribed brand out of stock").Error!.Code
            .ShouldBe("pharmacy.substitution_consent");
        var substituted = Evaluate(Prescribed, "Pantoprazole", "40 mg", Other, "Pantoprazole", "40 mg", "Prescribed brand out of stock", consent: true).Value;
        (substituted.IsSubstitution, substituted.FormOverrideReason).ShouldBe((true, (string?)null));
    }

    [Theory]
    [InlineData("Pantoprazole", "40 mg", "Rabeprazole", "20 mg")]
    [InlineData("Paracetamol", "500 mg", "Paracetamol", "650 mg")]
    public void Non_equivalents_are_never_substituted(string prescribedGeneric, string prescribedStrength, string dispensedGeneric, string dispensedStrength)
    {
        Evaluate(Prescribed, prescribedGeneric, prescribedStrength, Other, dispensedGeneric, dispensedStrength, "patient preference", consent: true,
                formOverride: "Patient cannot swallow tablets")
            .Error!.Code.ShouldBe("pharmacy.substitution_not_equivalent");
    }

    [Fact]
    public void An_unverifiable_free_text_drug_is_treated_as_a_substitution()
    {
        Evaluate(null, null, null, Other, "Ondansetron", "4 mg").Error!.Code.ShouldBe("validation");
        Evaluate(null, null, null, Other, "Ondansetron", "4 mg", "Mapped from handwritten name", consent: true).Value.IsSubstitution.ShouldBeTrue();
    }

    [Fact]
    public void Names_and_strengths_are_compared_ignoring_case_spaces_and_punctuation()
    {
        SubstitutionPolicy.Normalize("500 mg").ShouldBe(SubstitutionPolicy.Normalize("500MG"));
        SubstitutionPolicy.Normalize("Amoxicillin + Clavulanic acid").ShouldBe(SubstitutionPolicy.Normalize("amoxicillin clavulanic-acid"));
    }

    // ------------------------------------------------------------------ dosage form and release (M8)

    private static readonly MedicinePresentation MetforminSr = MedicinePresentation.Of("Tablet (SR)", "Glycomet SR 500 mg Tablet");
    private static readonly MedicinePresentation MetforminSrOtherBrand = MedicinePresentation.Of("Tablet", "Metformin 500 mg SR Tablet");
    private static readonly MedicinePresentation MetforminIr = MedicinePresentation.Of("Tablet", "Metformin 500 mg Tablet");

    [Fact]
    public void A_substitute_of_the_same_dosage_form_and_release_is_given_as_before()
    {
        // A brand of the generic prescribed, in the form and release prescribed: no substitution at all.
        Evaluate(null, "Metformin", "500 mg", Other, "Metformin", "500 mg", prescribed: MetforminSr, dispensed: MetforminSrOtherBrand)
            .Value.IsSubstitution.ShouldBeFalse();

        // Another brand for a brand prescribed: a substitution, with the reason and consent, and no override to give.
        var substituted = Evaluate(Prescribed, "Metformin", "500 mg", Other, "Metformin", "500 mg", "Prescribed brand out of stock", consent: true,
            prescribed: MetforminSr, dispensed: MetforminSrOtherBrand).Value;
        (substituted.IsSubstitution, substituted.FormOverrideReason).ShouldBe((true, (string?)null));
    }

    [Fact]
    public void A_tablet_with_no_release_marker_is_not_given_for_a_sustained_release_one_without_a_clinical_reason()
    {
        // Refused by default, the refusal naming both and the line, so the screen asks about it.
        var line = Guid.CreateVersion7();
        var refused = SubstitutionPolicy.Evaluate(new SubstitutionCheck(Prescribed, "Metformin", "500 mg", MetforminSr, Other, "Metformin", "500 mg", MetforminIr,
            "Prescribed brand out of stock", true, QueueLineId: line)).Error;
        (refused?.Code).ShouldBe(SubstitutionPolicy.FormMismatchCode, "a tablet with no release marker was accepted for a sustained-release one");
        refused.ShouldNotBeNull().Data.ShouldBe(new FormMismatch(line, "tablet (SR)", "tablet (no release marker)"));

        // A reason too short to say anything is refused; a clinical reason lets the pharmacist go ahead, kept for the audit.
        Evaluate(Prescribed, "Metformin", "500 mg", Other, "Metformin", "500 mg", "Out of stock", true, MetforminSr, MetforminIr, formOverride: "Asked")
            .Error!.Fields!.Keys.ShouldBe(["formOverrideReason"]);
        const string reason = "Dr. Rao advised IR twice daily until SR is back in stock";
        var gone = Evaluate(Prescribed, "Metformin", "500 mg", Other, "Metformin", "500 mg", "Out of stock", true, MetforminSr, MetforminIr, reason).Value;
        (gone.IsSubstitution, gone.FormOverrideReason).ShouldBe((true, reason));

        // Gone ahead with, it is still a substitution: the reason and the prescriber's consent are needed as for any.
        Code(Evaluate(Prescribed, "Metformin", "500 mg", Other, "Metformin", "500 mg", null, false, MetforminSr, MetforminIr, reason)).ShouldBe("validation");
    }

    [Fact]
    public void A_generically_prescribed_line_is_not_given_in_another_release_without_a_clinical_reason()
    {
        Code(Evaluate(null, "Metformin", "500 mg", Other, "Metformin", "500 mg", prescribed: MetforminIr, dispensed: MetforminSr))
            .ShouldBe(SubstitutionPolicy.FormMismatchCode);

        // Gone ahead with, it becomes a substitution: the reason and the prescriber's consent too.
        Code(Evaluate(null, "Metformin", "500 mg", Other, "Metformin", "500 mg", prescribed: MetforminIr, dispensed: MetforminSr,
            formOverride: "Patient already takes the SR form at home")).ShouldBe("validation");
        Evaluate(null, "Metformin", "500 mg", Other, "Metformin", "500 mg", "Only SR in stock", true, MetforminIr, MetforminSr,
            "Patient already takes the SR form at home").Value.IsSubstitution.ShouldBeTrue();
    }

    [Fact]
    public void A_syrup_is_not_given_for_a_tablet_without_a_clinical_reason()
    {
        // The doctor wrote paracetamol tablets with no strength; the pharmacist reaches for the suspension of the same generic.
        var tablets = MedicinePresentation.Of("Tablet", "Paracetamol Tablet");
        var syrup = MedicinePresentation.Of("Oral suspension", "Paracetamol 120 mg/5 ml Suspension");

        Code(Evaluate(null, "Paracetamol", null, Other, "Paracetamol", "120 mg/5 ml", "Out of stock", true, tablets, syrup))
            .ShouldBe(SubstitutionPolicy.FormMismatchCode);
        Evaluate(null, "Paracetamol", null, Other, "Paracetamol", "120 mg/5 ml", "Child cannot swallow tablets", true, tablets, syrup,
            "Child of four cannot swallow tablets; dose checked by weight").Value.FormOverrideReason.ShouldNotBeNull();
    }

    [Fact]
    public void A_form_or_release_that_cannot_be_read_is_no_match()
    {
        // Nothing on the line says what form it is: the release cannot be read either.
        var unknown = MedicinePresentation.Of(null, "Pantoprazole 40 mg");

        Code(Evaluate(null, "Pantoprazole", "40 mg", Other, "Pantoprazole", "40 mg", prescribed: unknown, dispensed: Tablet))
            .ShouldBe(SubstitutionPolicy.FormMismatchCode);
        Code(Evaluate(null, "Pantoprazole", "40 mg", Other, "Pantoprazole", "40 mg", prescribed: unknown, dispensed: unknown))
            .ShouldBe(SubstitutionPolicy.FormMismatchCode);
        unknown.Matches(unknown).ShouldBeFalse();
    }

    [Theory]
    [InlineData("Tablet", "Metformin 500 mg Tablet", "tablet (no release marker)")]
    [InlineData("Film-coated tablet", "Atorvastatin 10 mg", "tablet (no release marker)")]
    [InlineData("Tablet (SR)", "Glycomet SR 500", "tablet (SR)")]
    [InlineData(null, "Metformin SR500 Tablet", "tablet (SR)")]
    [InlineData("Extended-release tablet", "Metformin 500 mg", "tablet (ER)")]
    [InlineData("Tablet", "Glyciphage XR 500", "tablet (XR)")]
    [InlineData("Tablet", "Prolomet-XL 50", "tablet (XL)")]
    [InlineData("Capsule (CR)", "Tamsulosin 0.4 mg", "capsule (CR)")]
    [InlineData("Tablet (gastro-resistant)", "Pantoprazole 40 mg Tablet", "tablet (EC)")]
    [InlineData("Tablet (enteric-coated)", "Diclofenac 50 mg Tablet", "tablet (EC)")]
    [InlineData("Tablet", "Encorate Chrono 500", "tablet (Chrono)")]
    [InlineData("Tablet", "MST Continus 10 mg", "tablet (Continus)")]
    [InlineData("Tablet", "Dilzem Retard 90", "tablet (Retard)")]
    [InlineData("Capsule", "Diltiazem CD 120", "capsule (CD)")]
    [InlineData("Tablet", "Nitroglycerin TR 2.6 mg", "tablet (TR)")]
    [InlineData("Tablet", "Metoprolol Prolonged Release 50 mg", "tablet (PR)")]
    [InlineData("Tablet", "Sodium valproate controlled-release 300 mg", "tablet (CR)")]
    [InlineData("Tablet", "Gliclazide Modified Release 60 mg", "tablet (MR)")]
    [InlineData("Capsule", "Omeprazole Delayed-release 20 mg", "capsule (DR)")]
    [InlineData("Injection", "Haloperidol Depot 50 mg/ml", "injection (Depot)")]
    [InlineData("Tablet", "Paracetamol 500 mg for chronic pain", "tablet (no release marker)")]
    [InlineData("Soft gelatin capsule", "Cholecalciferol 60000 IU Capsule", "capsule (no release marker)")]
    [InlineData("Orally disintegrating tablet", "Ondansetron 4 mg Tablet", "orodispersible tablet (no release marker)")]
    [InlineData("Oral suspension", "Paracetamol 120 mg/5 ml Suspension", "oral liquid (no release marker)")]
    [InlineData("Syrup", "Cetirizine 5 mg/5 ml", "oral liquid (no release marker)")]
    [InlineData("Powder for oral suspension", "Amoxicillin 125 mg/5 ml Dry Syrup", "oral liquid (no release marker)")]
    [InlineData("Powder for injection", "Ceftriaxone 1 g Injection", "injection (no release marker)")]
    [InlineData("Metered-dose inhaler", "Salbutamol 100 mcg Inhaler", "inhaler (no release marker)")]
    [InlineData("Nebuliser suspension", "Budesonide 0.5 mg Respules", "nebuliser solution (no release marker)")]
    [InlineData("Solution", "Povidone-Iodine 5% Solution", "solution (no release marker)")]
    [InlineData("Sustained-release tablet", "Metformin 500 mg", "tablet (SR)")]
    [InlineData(null, "Inj. Ceftriaxone 1 g", "injection (no release marker)")]
    [InlineData(null, "Pantoprazole 40 mg", "unknown form")]
    [InlineData(null, null, "unknown form")]
    public void The_form_and_release_are_read_from_the_dosage_form_and_the_name(string? dosageForm, string? name, string words) =>
        MedicinePresentation.Of(dosageForm, name).Words.ShouldBe(words);

    [Theory]
    [InlineData("Tablet (SR)", "Glycomet SR 500", "Tablet", "Metformin SR 500 mg", true)]
    [InlineData("Sustained-release tablet", "Glycomet 500", "Tablet", "Metformin SR 500 mg", true)]
    [InlineData("Extended-release tablet", "Glumet 500", "Tablet", "Metformin ER 500 mg", true)]
    [InlineData("Tablet", "Dolo 650", "Tablet", "Calpol 650 mg", true)]
    [InlineData("Tablet", "Glyciphage XR 500", "Extended-release tablet", "Metformin 500 mg", false)]
    [InlineData("Tablet", "Encorate Chrono 500", "Tablet", "Valparin 500", false)]
    [InlineData("Tablet", "MST Continus 10 mg", "Tablet", "Morphine Sulphate 10 mg", false)]
    [InlineData("Tablet", "Betaloc 50", "Tablet", "Metoprolol Succinate 50 mg XL", false)]
    [InlineData("Syrup", "Paracetamol 120 mg/5 ml", "Oral suspension", "Paracetamol 120 mg/5 ml", true)]
    [InlineData("Tablet (SR)", "Glycomet SR 500", "Tablet", "Metformin 500 mg", false)]
    [InlineData("Tablet (SR)", "Nifedipine Retard 20", "Tablet", "Nifedipine XL 20", false)]
    [InlineData("Tablet", "Amoxicillin 500 mg", "Capsule", "Amoxicillin 500 mg", false)]
    [InlineData("Tablet", "Paracetamol 500 mg", "Oral suspension", "Paracetamol 500 mg/5 ml", false)]
    [InlineData("Tablet (gastro-resistant)", "Pantoprazole 40 mg", "Tablet", "Pantoprazole 40 mg", false)]
    [InlineData("Tablet", "Ondansetron 4 mg", "Orally disintegrating tablet", "Ondansetron 4 mg", false)]
    public void A_substitute_matches_only_in_the_same_dosage_form_and_release(string form, string name, string otherForm, string otherName, bool matches) =>
        MedicinePresentation.Of(form, name).Matches(MedicinePresentation.Of(otherForm, otherName)).ShouldBe(matches);

    // ------------------------------------------------------------------ release markers of Indian brand names (M8, round 2)

    [Theory]
    [InlineData("Encorate Chrono 500", "Sodium Valproate", "500 mg", "Valparin 500", "tablet (Chrono)")]
    [InlineData("MST Continus 10", "Morphine", "10 mg", "Morphine Sulphate 10 mg Tablet", "tablet (Continus)")]
    public void A_modified_release_brand_and_a_plain_tablet_of_its_generic_are_not_swapped_without_a_clinical_reason(
        string brand, string generic, string strength, string plain, string words)
    {
        // The drug master records the dosage form of both only as "Tablet": the release is in the brand's name alone.
        var modified = MedicinePresentation.Of("Tablet", brand, generic, strength);
        var immediate = MedicinePresentation.Of("Tablet", plain, generic, strength);

        // The plain tablet given for the brand prescribed: refused, naming both, until the pharmacist gives the clinical reason.
        var refused = SubstitutionPolicy.Evaluate(new SubstitutionCheck(
            Prescribed, generic, strength, modified, Other, generic, strength, immediate, "Prescribed brand out of stock", true)).Error;
        (refused?.Code).ShouldBe(SubstitutionPolicy.FormMismatchCode, $"{plain} was accepted for {brand}");
        refused.ShouldNotBeNull().Data.ShouldBe(new FormMismatch(null, words, "tablet (no release marker)"));
        Evaluate(Prescribed, generic, strength, Other, generic, strength, "Prescribed brand out of stock", true, modified, immediate,
            "Palliative team agreed to the plain tablet four-hourly").Value.FormOverrideReason.ShouldNotBeNull();

        // Nor the brand for a generic line of the plain tablet.
        Code(Evaluate(null, generic, strength, Other, generic, strength, prescribed: immediate, dispensed: modified)).ShouldBe(SubstitutionPolicy.FormMismatchCode);
    }

    [Fact]
    public void Two_tablets_with_no_release_marker_match()
    {
        var dolo = MedicinePresentation.Of("Tablet", "Dolo 650", "Paracetamol", "650 mg");
        var calpol = MedicinePresentation.Of("Tablet", "Calpol 650 mg Tablet", "Paracetamol", "650 mg");

        dolo.Matches(calpol).ShouldBeTrue();
        Evaluate(null, "Paracetamol", "650 mg", Other, "Paracetamol", "650 mg", prescribed: dolo, dispensed: calpol).Value.IsSubstitution.ShouldBeFalse();
        var substituted = Evaluate(Prescribed, "Paracetamol", "650 mg", Other, "Paracetamol", "650 mg", "Dolo out of stock", true, dolo, calpol).Value;
        (substituted.IsSubstitution, substituted.FormOverrideReason).ShouldBe((true, (string?)null));
    }

    [Fact]
    public void A_release_written_in_the_strength_or_the_generic_name_of_a_line_is_read()
    {
        // The doctor picked no item: the line says "500 mg SR" in its strength; the brand in stock has no marker anywhere.
        var line = new PharmacyQueueLine { DrugName = "Metformin", GenericName = "Metformin", Strength = "500 mg SR", DosageForm = "Tablet" };
        var plain = Item("Glyciphage 500", "Metformin", "500 mg", "Tablet");

        PharmacyLookups.Prescribed(line, null).Words.ShouldBe("tablet (SR)");
        PharmacyLookups.HandedOver(plain).Words.ShouldBe("tablet (no release marker)");
        PharmacyLookups.Prescribed(new PharmacyQueueLine { DrugName = "Valprol 300", GenericName = "Sodium valproate (CR)", Strength = "300 mg", DosageForm = "Tablet" }, null)
            .Words.ShouldBe("tablet (CR)");

        // An item's own strength and generic name are read the same way.
        PharmacyLookups.HandedOver(Item("Valprol", "Sodium valproate", "300 mg CR", "Tablet")).Words.ShouldBe("tablet (CR)");
    }

    // ------------------------------------------------------------------ oral liquids without a strength (M8, round 2)

    [Theory]
    [InlineData("Paracetamol drops", "Oral drops", null, "Paracetamol 100 mg/ml Drops", "Oral drops", "100 mg/ml")]
    [InlineData("Paracetamol syrup", "Syrup", null, "Paracetamol 100 mg/ml Paediatric Drops", "Oral drops", "100 mg/ml")]
    [InlineData("Paracetamol 125 mg/5 ml syrup", "Syrup", "125 mg/5 ml", "Paracetamol Suspension", "Oral suspension", null)]
    public void An_oral_liquid_whose_strength_is_missing_on_either_side_is_no_match(
        string prescribedName, string prescribedForm, string? prescribedStrength, string givenName, string givenForm, string? givenStrength)
    {
        var prescribed = MedicinePresentation.Of(prescribedForm, prescribedName, "Paracetamol", prescribedStrength);
        var given = MedicinePresentation.Of(givenForm, givenName, "Paracetamol", givenStrength);
        prescribed.Matches(given).ShouldBeTrue("both are oral liquids: the form alone does not tell them apart");

        // A brand for the generic line: refused, as the concentration cannot be checked, with the strengths in words.
        var refused = SubstitutionPolicy.Evaluate(new SubstitutionCheck(
            null, "Paracetamol", prescribedStrength, prescribed, Other, "Paracetamol", givenStrength, given, null, false, QueueLineId: Prescribed)).Error;
        (refused?.Code).ShouldBe(SubstitutionPolicy.FormMismatchCode, "an oral liquid of unknown concentration was accepted");
        var data = refused.ShouldNotBeNull().Data.ShouldBeOfType<FormMismatch>();
        data.QueueLineId.ShouldBe(Prescribed);
        data.Prescribed.ShouldEndWith(prescribedStrength ?? "strength not given");
        data.Dispensed.ShouldEndWith(givenStrength ?? "strength not given");
        refused.Message.ShouldContain("concentration");

        // The pharmacist overrides with a clinical reason; it is then a substitution, with the reason and the consent as for any.
        const string why = "Dose worked out by weight in ml for this concentration, mother shown the dropper";
        Code(Evaluate(null, "Paracetamol", prescribedStrength, Other, "Paracetamol", givenStrength, prescribed: prescribed, dispensed: given, formOverride: why))
            .ShouldBe("validation");
        var overridden = Evaluate(null, "Paracetamol", prescribedStrength, Other, "Paracetamol", givenStrength, "Only drops in stock", true, prescribed, given, why).Value;
        (overridden.IsSubstitution, overridden.FormOverrideReason).ShouldBe((true, why));
    }

    [Fact]
    public void An_oral_liquid_of_the_strength_prescribed_is_given_as_before()
    {
        var syrup = MedicinePresentation.Of("Syrup", "Paracetamol 125 mg/5 ml Syrup", "Paracetamol", "125 mg/5 ml");
        var suspension = MedicinePresentation.Of("Oral suspension", "Calpol 125 mg/5 ml Suspension", "Paracetamol", "125 mg/5 ml");

        Evaluate(null, "Paracetamol", "125 mg/5 ml", Other, "Paracetamol", "125 mg/5 ml", prescribed: syrup, dispensed: suspension).Value.IsSubstitution.ShouldBeFalse();

        // A tablet is not an oral liquid: a missing strength there is judged as before (any brand of the generic).
        Evaluate(null, "Paracetamol", null, Other, "Paracetamol", "500 mg", prescribed: Tablet, dispensed: Tablet).Value.IsSubstitution.ShouldBeFalse();
    }

    private static ItemSummary Item(string name, string? generic, string? strength, string? form) => new(
        Guid.CreateVersion7(), "IT-" + name.Length, name, generic, null, strength, form, ItemType.Drug, DrugSchedule.H, false, false, "TAB", "300490", 5m, true,
        null, null, null);
}
