using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Billing.Tests;

/// <summary>
/// The codes in a pre-authorisation's or claim's codes text (MB-03), read as HC360 writes them and as the desk types them:
/// a code and its description per entry, entries apart by a semicolon, a line break, or a comma before another code.
/// </summary>
public sealed class InsuranceCodeTextTests
{
    private static string[] Diagnoses(string? text) => [.. InsuranceCodeText.Entries(text, InsuranceCodeKind.Diagnosis).Select(e => e.Code)];

    private static string[] Procedures(string? text) => [.. InsuranceCodeText.Entries(text, InsuranceCodeKind.Procedure).Select(e => e.Code)];

    [Fact]
    public void Reads_the_codes_as_medical_records_verified_coding_writes_them()
    {
        var coding = VerifiedEpisodeCoding.AsText(
            [new CodedEntry("L03.1", "Cellulitis of other parts of limb", true), new CodedEntry("I10", "Essential (primary) hypertension", false)], 1000);

        Diagnoses(coding).ShouldBe(["L03.1", "I10"]);
        InsuranceCodeText.Entries(coding, InsuranceCodeKind.Diagnosis)[1].Text.ShouldBe("I10 Essential (primary) hypertension");
    }

    [Fact]
    public void Reads_the_procedures_a_pre_authorisation_hands_a_claim_with_or_without_their_names()
    {
        var preAuth = new PreAuthorization
        {
            Procedures =
            [
                new() { LineNumber = 1, System = PreAuthProcedureSystem.Hbp, Code = "SG039A", Name = "Cholecystectomy" },
                new() { LineNumber = 2, System = PreAuthProcedureSystem.Icd10Pcs, Code = "0FT44ZZ", Name = "Laparoscopic cholecystectomy" },
            ],
        };

        Procedures(preAuth.ProcedureText(1000)).ShouldBe(["SG039A", "0FT44ZZ"]);
        Procedures(preAuth.ProcedureText(16)).ShouldBe(["SG039A", "0FT44ZZ"]);
    }

    [Theory]
    [InlineData("J18.9 Pneumonia, unspecified organism", new[] { "J18.9" })]
    [InlineData("D51.0 Vitamin B12 deficiency anaemia", new[] { "D51.0" })]
    [InlineData("K35.8, I10", new[] { "K35.8", "I10" })]
    [InlineData("K35.8 Acute appendicitis, I10 Hypertension", new[] { "K35.8", "I10" })]
    [InlineData("K35.8 Acute appendicitis;I10\nE11.9 Type 2 diabetes", new[] { "K35.8", "I10", "E11.9" })]
    public void An_entry_ends_at_a_semicolon_a_line_break_or_a_comma_before_another_code(string text, string[] codes) =>
        Diagnoses(text).ShouldBe(codes);

    [Fact]
    public void A_bullet_or_number_before_an_entry_is_not_part_of_it() =>
        Diagnoses("1. K35.8 Acute appendicitis\r\n2) I10 Hypertension\n- E11.9 Type 2 diabetes\n• N63").ShouldBe(["K35.8", "I10", "E11.9", "N63"]);

    [Fact]
    public void Codes_are_read_in_upper_case_without_a_dagger_or_asterisk_mark() =>
        Diagnoses("g01* Meningitis in bacterial diseases; a39.0† Meningococcal meningitis; k35.8.").ShouldBe(["G01", "A39.0", "K35.8"]);

    [Fact]
    public void A_code_of_another_edition_still_reads_as_a_code_for_the_catalogue_to_refuse() =>
        Diagnoses("L03.115 Cellulitis of right upper limb; K358; S82.201A; 1A00 Cholera").ShouldBe(["L03.115", "K358", "S82.201A", "1A00"]);

    /// <summary>Medical records' catalogue screens take codes of letters, digits and dots, and "&amp;" or "/" in an ICD-11 cluster.</summary>
    [Fact]
    public void Every_form_of_code_the_catalogues_hold_reads_as_a_code()
    {
        Diagnoses("2C25.0&XH4846 Adenocarcinoma of bronchus or lung; BA00.Z Essential hypertension, unspecified").ShouldBe(["2C25.0&XH4846", "BA00.Z"]);
        Procedures("51.23 Laparoscopic cholecystectomy; KDE.JA.AA Excision of lesion of skin; GZFZZZZ Electroconvulsive therapy")
            .ShouldBe(["51.23", "KDE.JA.AA", "GZFZZZZ"]);
        Procedures("1. 51.23 Laparoscopic cholecystectomy\n2. 0FT44ZZ Resection of gallbladder").ShouldBe(["51.23", "0FT44ZZ"]);
    }

    [Theory]
    [InlineData("Hypertension")]
    [InlineData("e.g. diabetes")]
    [InlineData("Closed reduction")]
    public void A_word_is_not_a_code(string text)
    {
        Diagnoses(text).ShouldBeEmpty();
        Procedures(text).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("0QSG04Z Fixation of the right tibia, plaster cast", new[] { "0QSG04Z" })]
    [InlineData("0SG00A0 Lumbar fusion, L4L5", new[] { "0SG00A0" })]
    [InlineData("0FT44ZZ, SG039A", new[] { "0FT44ZZ", "SG039A" })]
    [InlineData("0FT44ZZ Resection of gallbladder, 51.23 Laparoscopic cholecystectomy", new[] { "0FT44ZZ", "51.23" })]
    [InlineData("0FT44ZZ, 47562", new[] { "0FT44ZZ", "47562" })]
    [InlineData("0FT44ZZ, 0042T", new[] { "0FT44ZZ", "0042T" })]
    public void A_procedure_entry_ends_at_a_comma_only_before_a_procedure_code(string text, string[] codes) =>
        Procedures(text).ShouldBe(codes);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ;\n ; ")]
    public void An_empty_text_has_no_codes(string? text)
    {
        Diagnoses(text).ShouldBeEmpty();
        InsuranceCodeText.Read(text, InsuranceCodeKind.Diagnosis, "diagnosisCodes").Value.ShouldBeEmpty();
    }

    [Fact]
    public void An_entry_that_does_not_start_with_a_code_is_refused_quoted()
    {
        var read = InsuranceCodeText.Read("K35.8 Acute appendicitis; Hypertension", InsuranceCodeKind.Diagnosis, "diagnosisCodes");

        var error = read.Error.ShouldNotBeNull();
        error.Fields.ShouldNotBeNull().Keys.ShouldBe(["diagnosisCodes"]);
        error.Message.ShouldStartWith("\"Hypertension\" does not start with an ICD-10 code.");
    }

    [Theory]
    [InlineData("I10 Essential (primary) hypertension; unspecified; K35.8 Acute appendicitis")]
    [InlineData("I10 Essential (primary) hypertension\n- unspecified\nK35.8 Acute appendicitis")]
    public void An_entry_without_a_code_that_is_kept_is_left_out(string text)
    {
        // The rest of a title cut at a semicolon or line break of its own, as Medical records' verified coding writes it.
        InsuranceCodeText.Uncoded(text, InsuranceCodeKind.Diagnosis).ShouldBe(["unspecified"]);
        InsuranceCodeText.Read(text, InsuranceCodeKind.Diagnosis, "diagnosisCodes", new HashSet<string>(["unspecified"], StringComparer.Ordinal))
            .Value.Select(e => e.Code).ShouldBe(["I10", "K35.8"]);
        InsuranceCodeText.Read(text, InsuranceCodeKind.Diagnosis, "diagnosisCodes").Error.ShouldNotBeNull().Message
            .ShouldStartWith("\"unspecified\" does not start with an ICD-10 code.");
    }

    [Fact]
    public void Procedures_typed_before_procedures_were_coded_have_no_codes()
    {
        const string legacy = "Closed reduction and plaster cast of the right leg";

        Procedures(legacy).ShouldBeEmpty();
        InsuranceCodeText.Read(legacy, InsuranceCodeKind.Procedure, "procedureCodes").Error.ShouldNotBeNull().Message
            .ShouldStartWith("\"Closed reduction and plaster cast of th…\" does not start with a procedure code.");
    }
}
