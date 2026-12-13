using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// The codes the insurance desk adds to a pre-authorisation or a claim are refused as Medical records' coding would refuse
/// them (MRD-02), so that a claim's primary code can match the discharge summary's (check C7 of
/// <c>docs/design/insurance-claim-documents.md</c>, gap G15).
/// </summary>
public sealed class InsuranceCodeCheckTests
{
    private static readonly IReadOnlyDictionary<string, CataloguedDiagnosis> Icd = new[]
    {
        new CataloguedDiagnosis("L03", "Cellulitis", IsActive: true, IsBillable: false, IsAsterisk: false),
        new CataloguedDiagnosis("L03.1", "Cellulitis of other parts of limb", IsActive: true, IsBillable: true, IsAsterisk: false),
        new CataloguedDiagnosis("K35.8", "Acute appendicitis, other and unspecified", IsActive: true, IsBillable: true, IsAsterisk: false),
        new CataloguedDiagnosis("I10", "Essential (primary) hypertension", IsActive: true, IsBillable: true, IsAsterisk: false),
        new CataloguedDiagnosis("E11", "Type 2 diabetes mellitus", IsActive: true, IsBillable: false, IsAsterisk: false),
        new CataloguedDiagnosis("A15.0", "Tuberculosis of lung, confirmed by sputum microscopy", IsActive: false, IsBillable: true, IsAsterisk: false),
        new CataloguedDiagnosis("A39.0", "Meningococcal meningitis", IsActive: true, IsBillable: true, IsAsterisk: false),
        new CataloguedDiagnosis("G01", "Meningitis in bacterial diseases classified elsewhere", IsActive: true, IsBillable: true, IsAsterisk: true),
        new CataloguedDiagnosis("K80", "Cholelithiasis", IsActive: true, IsBillable: false, IsAsterisk: false),
    }.ToDictionary(c => c.Code, StringComparer.Ordinal);

    /// <summary>The hospital's procedure catalogue: ICD-10-PCS, and a code of another system Medical records added.</summary>
    private static readonly IReadOnlyDictionary<string, CataloguedProcedure> ProcedureCatalogue = new[]
    {
        new CataloguedProcedure("0FT44ZZ", "Resection of Gallbladder, Percutaneous Endoscopic Approach", IsActive: true),
        new CataloguedProcedure("0DTJ4ZZ", "Resection of Appendix, Percutaneous Endoscopic Approach", IsActive: true),
        new CataloguedProcedure("0HBU0ZZ", "Excision of Left Breast, Open Approach", IsActive: false),
        new CataloguedProcedure("51.23", "Laparoscopic cholecystectomy (ICD-9-CM)", IsActive: true),
        new CataloguedProcedure("SG040A", "Appendicectomy (switched off)", IsActive: false),
    }.ToDictionary(c => c.Code, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, CataloguedProcedure> Hbp = new[]
    {
        new CataloguedProcedure("SG039A", "Cholecystectomy", IsActive: true),
        new CataloguedProcedure("SG001A", "Old appendicectomy package", IsActive: false),
        new CataloguedProcedure("SG040A", "Appendicectomy", IsActive: true),
    }.ToDictionary(c => c.Code, StringComparer.Ordinal);

    /// <summary>The text read and checked as <see cref="InsuranceCodeCheck.DiagnosesAsync"/> does, against <see cref="Icd"/>.</summary>
    private static Result Diagnoses(string text, string? saved = null, string? verified = null)
    {
        var kept = InsuranceCodeCheck.KeptCodes.Of(InsuranceCodeKind.Diagnosis, saved, verified);
        var read = InsuranceCodeText.Read(text, InsuranceCodeKind.Diagnosis, InsuranceCodeCheck.DiagnosisField, kept.Uncoded);
        return read.IsFailure ? read.Error! : InsuranceCodeCheck.CheckDiagnoses(read.Value, kept, Icd);
    }

    /// <summary>The text read and checked as <see cref="InsuranceCodeCheck.ProceduresAsync"/> does.</summary>
    private static Result Procedures(string text, string? saved = null, string? verified = null)
    {
        var kept = InsuranceCodeCheck.KeptCodes.Of(InsuranceCodeKind.Procedure, saved, verified);
        var read = InsuranceCodeText.Read(text, InsuranceCodeKind.Procedure, InsuranceCodeCheck.ProcedureField, kept.Uncoded);
        return read.IsFailure ? read.Error! : InsuranceCodeCheck.CheckProcedures(read.Value, kept, ProcedureCatalogue, Hbp);
    }

    private static string Refusal(Result result, string field)
    {
        var error = result.Error.ShouldNotBeNull();
        var fields = error.Fields.ShouldNotBeNull();
        fields.Keys.ShouldBe([field]);
        fields[field].ShouldBe([error.Message]);
        return error.Message;
    }

    [Theory]
    [InlineData("L03.1 Cellulitis of other parts of limb (left leg)")]
    [InlineData("L03.1 Cellulitis of other parts of limb; I10 Essential (primary) hypertension")]
    [InlineData("k35.8 acute appendicitis, I10")]
    [InlineData("A39.0† Meningococcal meningitis; G01* Meningitis in bacterial diseases classified elsewhere")]
    public void Codes_of_the_hospital_ICD_catalogue_are_accepted(string text) => Diagnoses(text).IsSuccess.ShouldBeTrue();

    [Fact]
    public void A_US_ICD_10_CM_code_is_refused_with_the_WHO_code_medical_records_would_use()
    {
        var message = Refusal(Diagnoses("L03.115 Cellulitis of right lower limb"), "diagnosisCodes");

        message.ShouldBe("L03.115 is not in the hospital's ICD catalogue. Did you mean L03.1 Cellulitis of other parts of limb?");
    }

    [Fact]
    public void A_code_typed_without_its_dot_is_refused_with_the_code_it_stands_for()
    {
        Refusal(Diagnoses("K358 Acute appendicitis"), "diagnosisCodes")
            .ShouldBe("K358 is not in the hospital's ICD catalogue. Did you mean K35.8 Acute appendicitis, other and unspecified?");
    }

    [Fact]
    public void A_code_whose_parents_are_only_categories_is_refused_without_a_suggestion()
    {
        Refusal(Diagnoses("K80.20 Calculus of gallbladder without cholecystitis"), "diagnosisCodes")
            .ShouldBe("K80.20 is not in the hospital's ICD catalogue. Use the WHO ICD-10 code medical records would use.");
    }

    [Fact]
    public void The_refusal_names_the_first_code_that_is_not_in_the_catalogue()
    {
        Refusal(Diagnoses("L03.1 Cellulitis of other parts of limb; S82.201A Fracture of shaft of right tibia"), "diagnosisCodes")
            .ShouldStartWith("S82.201A is not in the hospital's ICD catalogue.");
    }

    [Fact]
    public void A_category_with_subdivisions_is_refused()
    {
        Refusal(Diagnoses("E11 Type 2 diabetes mellitus"), "diagnosisCodes")
            .ShouldBe("E11 is a category with subdivisions; choose the specific code.");
    }

    [Fact]
    public void A_withdrawn_code_is_refused_unless_the_record_already_carries_it()
    {
        Refusal(Diagnoses("A15.0 Tuberculosis of lung"), "diagnosisCodes")
            .ShouldBe("A15.0 is no longer in use in the ICD catalogue. Choose a current code.");

        Diagnoses("A15.0 Tuberculosis of lung; I10 Hypertension", saved: "A15.0 Tuberculosis of lung").IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_asterisk_code_cannot_be_the_primary_diagnosis()
    {
        Refusal(Diagnoses("G01 Meningitis in bacterial diseases classified elsewhere; A39.0 Meningococcal meningitis"), "diagnosisCodes")
            .ShouldBe("G01* is an asterisk code: it records how a disease shows in an organ. Put the underlying disease (its dagger code) first, as the primary diagnosis, and G01 after it.");
    }

    [Fact]
    public void An_asterisk_code_the_record_already_has_as_its_primary_diagnosis_stays()
    {
        Diagnoses("G01 Meningitis; I10 Hypertension", saved: "G01 Meningitis").IsSuccess.ShouldBeTrue();

        Refusal(Diagnoses("G01 Meningitis; A39.0 Meningococcal meningitis", saved: "A39.0 Meningococcal meningitis; G01 Meningitis"), "diagnosisCodes")
            .ShouldStartWith("G01* is an asterisk code");
    }

    [Fact]
    public void Codes_a_record_saved_before_the_check_carries_stay_but_new_codes_are_checked()
    {
        const string saved = "L03.115 Cellulitis of right lower limb";

        Diagnoses("L03.115 Cellulitis of right lower limb; I10 Hypertension", saved).IsSuccess.ShouldBeTrue();
        Refusal(Diagnoses("L03.115 Cellulitis of right lower limb; L03.116 Cellulitis of left lower limb", saved), "diagnosisCodes")
            .ShouldStartWith("L03.116 is not in the hospital's ICD catalogue. Did you mean L03.1");
    }

    [Fact]
    public void Codes_of_medical_records_verified_coding_pass_as_they_are_though_an_import_withdrew_one_since()
    {
        // As the claim screen's "Use these codes" copies them over the codes the claim took from its pre-authorisation.
        const string verified = "A15.0 Tuberculosis of lung, confirmed by sputum microscopy; I10 Essential (primary) hypertension";

        Diagnoses(verified, saved: "L03.1 Cellulitis of other parts of limb", verified).IsSuccess.ShouldBeTrue();
        Procedures("0HBU0ZZ Excision of Left Breast, Open Approach", saved: "SG039A Cholecystectomy", verified: "0HBU0ZZ Excision of Left Breast, Open Approach")
            .IsSuccess.ShouldBeTrue();

        // Typed without that coding, they are refused.
        Refusal(Diagnoses(verified, saved: "L03.1 Cellulitis of other parts of limb"), "diagnosisCodes").ShouldStartWith("A15.0 is no longer in use");
    }

    [Fact]
    public void The_rest_of_a_title_cut_at_its_semicolon_passes_with_the_coding_or_the_record_that_has_it()
    {
        // Medical records gave a title a semicolon: their verified coding's text cuts it into an entry with no code.
        const string verified = "I10 Essential (primary) hypertension; unspecified";
        const string procedures = "0FT44ZZ Resection of gallbladder; percutaneous endoscopic";

        Diagnoses(verified, saved: "L03.1 Cellulitis of other parts of limb", verified).IsSuccess.ShouldBeTrue();
        Diagnoses($"{verified}; K35.8 Acute appendicitis", saved: verified).IsSuccess.ShouldBeTrue();
        Procedures(procedures, saved: "SG039A Cholecystectomy", procedures).IsSuccess.ShouldBeTrue();

        // An entry with no code that neither has is the desk's own, and refused.
        Refusal(Diagnoses($"{verified}; Obesity", saved: verified), "diagnosisCodes").ShouldStartWith("\"Obesity\" does not start with an ICD-10 code.");
        Refusal(Diagnoses(verified, saved: "L03.1 Cellulitis of other parts of limb"), "diagnosisCodes")
            .ShouldStartWith("\"unspecified\" does not start with an ICD-10 code.");
        Refusal(Procedures(procedures, saved: "SG039A Cholecystectomy"), "procedureCodes")
            .ShouldStartWith("\"percutaneous endoscopic\" does not start with a procedure code.");
    }

    [Theory]
    [InlineData("L03.115", "L03.11 L03.1 L03")]
    [InlineData("L03.1", "L03")]
    [InlineData("K358", "K35.8 K35")]
    [InlineData("S82201A", "S82.201A S82.201 S82.20 S82.2 S82")]
    [InlineData("L03", "")]
    [InlineData("1A00", "")]
    [InlineData("BA00.Z", "")]
    public void The_WHO_codes_a_code_could_stand_for_are_its_parents_nearest_first(string code, string parents) =>
        InsuranceCodeCheck.WhoParents(code).ShouldBe(parents.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    [Theory]
    [InlineData("0FT44ZZ Laparoscopic cholecystectomy")]
    [InlineData("SG039A Cholecystectomy; 0FT44ZZ Laparoscopic cholecystectomy")]
    [InlineData("0dtj4zz, sg039a")]
    [InlineData("51.23 Laparoscopic cholecystectomy")]
    [InlineData("0FT44ZZ Resection of gallbladder, 51.23 Laparoscopic cholecystectomy")]
    [InlineData("SG040A Appendicectomy")]
    public void Procedures_of_the_hospital_catalogue_or_the_HBP_master_are_accepted(string text) =>
        Procedures(text).IsSuccess.ShouldBeTrue();

    [Fact]
    public void A_procedure_in_neither_is_refused_naming_the_code()
    {
        Refusal(Procedures("0FT44ZZ Laparoscopic cholecystectomy; 47562 Laparoscopic cholecystectomy"), "procedureCodes")
            .ShouldBe("47562 is not in the hospital's procedure catalogue or the PM-JAY HBP master.");

        // Listed after a comma, it is read as a code all the same, not passed as part of the description before it.
        Refusal(Procedures("0FT44ZZ Laparoscopic cholecystectomy, 47562"), "procedureCodes")
            .ShouldBe("47562 is not in the hospital's procedure catalogue or the PM-JAY HBP master.");
    }

    [Fact]
    public void A_procedure_no_longer_in_use_in_the_catalogue_or_retired_from_the_HBP_master_is_refused()
    {
        Refusal(Procedures("0HBU0ZZ Excision of left breast"), "procedureCodes")
            .ShouldBe("0HBU0ZZ is no longer in use in the procedure catalogue. Choose a current code.");
        Refusal(Procedures("SG001A Appendicectomy"), "procedureCodes")
            .ShouldBe("SG001A was retired from the HBP master; choose the procedure that replaced it.");
    }

    [Fact]
    public void Procedures_a_claim_already_carries_stay_but_new_ones_are_checked()
    {
        const string saved = "0HBU0ZZ Excision of left breast; 47562 Laparoscopic cholecystectomy";

        Procedures("0HBU0ZZ Excision of left breast; 47562 Laparoscopic cholecystectomy; SG039A Cholecystectomy", saved).IsSuccess.ShouldBeTrue();
        Refusal(Procedures("0HBU0ZZ Excision of left breast; 0FT4ZZZ Resection of gallbladder", saved), "procedureCodes")
            .ShouldStartWith("0FT4ZZZ is not in the hospital's procedure catalogue");
    }
}
