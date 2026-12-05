using HyFib.HealthCare360.Modules.Diagnostics.Documents;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Files;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.Caching.Memory;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Documents;

public sealed class LabReportDocumentTests
{
    private static readonly DateTimeOffset Ordered = new(2026, 9, 25, 4, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_released_copy_prints_verified_values_and_never_unverified_ones()
    {
        var body = LabReportDocument.Body(Report(), releasedOnly: true).ToString();

        body.ShouldContain("<h2>Haematology</h2>");
        body.ShouldContain("<span class=\"crit\">5.1</span>");
        body.ShouldContain("title=\"Critically low\"><span class=\"dir\" aria-hidden=\"true\">↓</span> LL</span>");
        body.ShouldContain("Awaited");
        body.ShouldNotContain("13.9");
        body.ShouldContain("Organism isolated: <strong>E. coli</strong> · Colony count 100000 CFU/mL");
        body.ShouldContain("Resistant (R)");
        body.ShouldContain("<strong>Interpretation:</strong> Low haemoglobin");
        body.ShouldContain("Whole blood · Method: Flow cytometry · Tested at Metro Labs");
    }

    /// <summary>An arterial blood gas (N8) names its specimen on the report as arterial blood.</summary>
    [Fact]
    public void An_arterial_blood_gas_names_its_specimen_arterial_blood()
    {
        var abg = Report().Sections[0].Tests[0] with
        {
            Code = "LAB-ABG",
            Name = "Arterial blood gas (ABG)",
            SpecimenType = SpecimenType.ArterialBlood,
            Method = null,
            ReferralLabName = null,
        };
        var report = Report() with { Sections = [new LabReportSection(LabSection.Biochemistry, [abg])] };

        LabReportDocument.Body(report, releasedOnly: true).ToString().ShouldContain("Arterial blood");
    }

    /// <summary>
    /// Nana Hospitals reads high and low results by an arrow (L7): ↑ beside H and HH, ↓ beside L and LL. The letter and its
    /// words stay, so the meaning never rests on the arrow, and the report brings the arrows' font.
    /// </summary>
    [Fact]
    public async Task High_and_low_flags_carry_an_arrow_beside_their_letter_and_the_report_brings_its_font()
    {
        LabReportResultLine Line(string name, string value, ResultFlag flag) =>
            new(Guid.NewGuid(), name, null, value, "mmol/L", flag, "3.5 – 5.1", LabResultStatus.Verified, false, null, null, null, [], null, null);
        var test = Report().Sections[0].Tests[0] with
        {
            Results =
            [
                Line("Potassium", "5.6", ResultFlag.High),
                Line("Potassium, repeat", "6.9", ResultFlag.CriticalHigh),
                Line("Sodium", "131", ResultFlag.Low),
                Line("Sodium, repeat", "118", ResultFlag.CriticalLow),
                Line("Chloride", "101", ResultFlag.Normal),
                Line("Haemolysis", "Present", ResultFlag.Abnormal),
            ],
        };
        var report = Report() with { Sections = [new LabReportSection(LabSection.Biochemistry, [test])] };

        var body = LabReportDocument.Body(report, releasedOnly: true).ToString();

        body.ShouldContain("<span class=\"flag\" title=\"High\"><span class=\"dir\" aria-hidden=\"true\">↑</span> H</span>");
        body.ShouldContain("<span class=\"crit\" title=\"Critically high\"><span class=\"dir\" aria-hidden=\"true\">↑</span> HH</span>");
        body.ShouldContain("<span class=\"flag\" title=\"Low\"><span class=\"dir\" aria-hidden=\"true\">↓</span> L</span>");
        body.ShouldContain("<span class=\"crit\" title=\"Critically low\"><span class=\"dir\" aria-hidden=\"true\">↓</span> LL</span>");
        body.ShouldContain("<span class=\"flag\" title=\"Abnormal\">A</span>", Case.Sensitive, "an abnormal answer has no direction");
        body.ShouldContain("<td>Chloride</td><td><span class=\"\">101</span></td><td></td>", Case.Sensitive, "a normal result has no flag");

        var html = (await LabReportDocument.BuildAsync(report, releasedOnly: true, Frame(), DocumentText.English, Ct)).ToHtml();
        html.ShouldContain("@font-face { font-family: \"HC360 Arrows\"");
        html.ShouldContain(".dir { font-family: \"" + DocumentFonts.Arrows + "\"", Case.Sensitive, "the arrows' own font comes first");
    }

    [Fact]
    public async Task A_report_with_no_high_or_low_result_carries_no_arrow_or_arrow_font()
    {
        var test = Report().Sections[0].Tests[0] with
        {
            Results =
            [
                new LabReportResultLine(Guid.NewGuid(), "Haemoglobin", null, "13.1", "g/dL", ResultFlag.Normal, "12.0 – 15.0",
                    LabResultStatus.Verified, false, null, null, null, [], null, null),
            ],
        };

        var html = (await LabReportDocument.BuildAsync(Report() with { Sections = [new LabReportSection(LabSection.Hematology, [test])] },
            releasedOnly: true, Frame(), DocumentText.English, Ct)).ToHtml();

        html.ShouldNotContain("↑");
        html.ShouldNotContain("↓");
        html.ShouldNotContain("@font-face { font-family: \"HC360 Arrows\"");
    }

    [Theory]
    [InlineData(ResultFlag.High, "↑")]
    [InlineData(ResultFlag.CriticalHigh, "↑")]
    [InlineData(ResultFlag.Low, "↓")]
    [InlineData(ResultFlag.CriticalLow, "↓")]
    [InlineData(ResultFlag.Abnormal, null)]
    [InlineData(ResultFlag.Critical, null)]
    [InlineData(ResultFlag.Normal, null)]
    [InlineData(null, null)]
    public void Only_a_result_above_or_below_its_interval_has_an_arrow(ResultFlag? flag, string? arrow) =>
        LabReportDocument.Arrow(flag).ShouldBe(arrow);

    [Fact]
    public void The_laboratory_copy_shows_work_in_progress_as_not_verified()
    {
        var body = LabReportDocument.Body(Report(), releasedOnly: false).ToString();

        body.ShouldContain("13.9</span> <span class=\"small\">(not verified)</span>");
    }

    [Theory]
    [InlineData(0, "NHLAB2600012")]
    [InlineData(1, "NHLAB2600012 (revision 1)")]
    [InlineData(2, "NHLAB2600012 (revision 2)")]
    public void The_original_prints_its_number_alone_and_every_amendment_prints_its_revision(int revision, string printed)
    {
        var rows = LabReportDocument.PatientRows(Report() with { Revision = revision }).ToDictionary(r => r.Label, r => r.Value);

        rows["Report no."].ShouldBe(printed);
    }

    [Fact]
    public void The_patient_block_shows_the_revision_the_referrer_and_the_first_collection()
    {
        var rows = LabReportDocument.PatientRows(Report() with { Revision = 2, ReferredBy = null }).ToDictionary(r => r.Label, r => r.Value);

        rows["Report no."].ShouldBe("NHLAB2600012 (revision 2)");
        rows["Referred by"].ShouldBe("Self");
        rows["Age / sex"].ShouldBe("34 y / F");
        rows["Collected"].ShouldBe("25 Sep 2026, 11:00 am");
        rows["Released"].ShouldBe("25 Sep 2026, 5:30 pm");
    }

    [Fact]
    public void Notes_explain_partial_auto_verified_and_amended_reports()
    {
        var notes = LabReportDocument.Notes(Report() with { IsPartial = true, HasAutoValidatedResults = true, Status = LabReportStatus.Amended });

        notes.Count.ShouldBe(3);
        notes[0].ShouldStartWith("Partial report");
        notes[1].ShouldStartWith("* Verified automatically");
        notes[2].ShouldContain("amended after release");
    }

    [Fact]
    public async Task An_amended_report_names_its_revision_in_the_title_and_on_every_page_footer()
    {
        var document = await LabReportDocument.BuildAsync(Report() with { Revision = 1 }, releasedOnly: true, Frame(), DocumentText.English, Ct);

        document.Title.ShouldBe("Lab report NHLAB2600012 (revision 1)");
        document.Footer.ShouldBe("Asha <Rao> · UHID NH-000123 · Lab report NHLAB2600012 (revision 1)");
        document.FileName.ShouldBe("lab-report-NHLAB2600012");
    }

    [Fact]
    public async Task The_document_carries_the_letterhead_the_qr_code_and_a_footer_on_every_page()
    {
        var document = await LabReportDocument.BuildAsync(Report() with { Revision = 0 }, releasedOnly: true, Frame(), DocumentText.English, Ct);
        var html = document.ToHtml();

        document.FileName.ShouldBe("lab-report-NHLAB2600012");
        document.Title.ShouldBe("Lab report NHLAB2600012");
        document.Footer.ShouldBe("Asha <Rao> · UHID NH-000123 · Lab report NHLAB2600012");
        html.ShouldContain("Nana Hospitals");
        html.ShouldContain("NABH accreditation H-2021-0456");
        html.ShouldContain("src=\"data:image/svg+xml;base64,");
        html.ShouldContain("https://portal.nana.in/portal/verify/lab/K7Q2M9X4");
        html.ShouldContain("Dr Meera Shah");
        html.ShouldContain("Reg. no. MMC-55821");
        html.ShouldContain("— End of report —");
        html.ShouldNotContain("Preliminary copy");
        html.ShouldNotContain("<Rao>");
    }

    [Fact]
    public async Task Without_a_portal_address_the_code_is_printed_without_a_qr_code()
    {
        var html = (await LabReportDocument.BuildAsync(Report() with { VerificationUrl = null }, releasedOnly: true, Frame(), DocumentText.English, Ct)).ToHtml();

        html.ShouldContain("Verification code K7Q2M9X4");
        html.ShouldNotContain("data:image/svg+xml");
    }

    [Fact]
    public async Task An_unreleased_copy_says_so_across_the_page()
    {
        var html = (await LabReportDocument.BuildAsync(Report() with { Status = LabReportStatus.Verified }, releasedOnly: false, Frame(), DocumentText.English, Ct)).ToHtml();

        html.ShouldContain("Preliminary copy for the laboratory: not released");
    }

    [Fact]
    public async Task The_facility_s_reports_template_hides_the_logo_and_ends_the_report_with_its_note()
    {
        var facility = Guid.NewGuid();
        var logo = Guid.NewGuid();
        var files = Substitute.For<IFileStore>();
        files.ReadAsync(logo, Arg.Any<CancellationToken>())
            .Returns(Result<(StoredFile File, byte[] Content)>.Ok((new StoredFile { ContentType = "image/png" }, [1, 2, 3])));
        // A lab report asks for the lab reports template, which is the reports one until lab reports have their own (TPL-07).
        var templates = Substitute.For<IPrintTemplates>();
        templates.GetAsync(PrintTemplateCatalog.LabReport, facility, Arg.Any<CancellationToken>())
            .Returns(PrintTemplate.Default with { ShowLogo = false, ClosingNote = "Read the results with the clinical findings." });
        var report = Report() with { Letterhead = Report().Letterhead with { LogoFileId = logo, FacilityId = facility } };

        var html = (await LabReportDocument.BuildAsync(report, releasedOnly: true, new ReportDocumentFrame(Assets(files, templates)), DocumentText.English, Ct)).ToHtml();

        html.ShouldContain("<div class=\"facility\">Nana Hospitals</div>");
        html.ShouldNotContain("<img class=\"logo\"");
        html.ShouldContain("<div class=\"closing-note\">Read the results with the clinical findings.</div>");
    }

    [Fact]
    public async Task A_template_leaves_out_the_end_line_but_never_the_notices_the_signatories_or_the_qr_code()
    {
        // Even a template that asks for the notices to be left out (the rules refuse it) prints that the report is partial.
        var facility = Guid.NewGuid();
        var templates = Substitute.For<IPrintTemplates>();
        templates.GetAsync(PrintTemplateCatalog.LabReport, facility, Arg.Any<CancellationToken>())
            .Returns(PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionReportNotes, PrintTemplateCatalog.SectionEndLine] });
        var report = Report() with { IsPartial = true, Letterhead = Report().Letterhead with { FacilityId = facility } };

        var full = (await LabReportDocument.BuildAsync(report, releasedOnly: true, Frame(), DocumentText.English, Ct)).ToHtml();
        var html = (await LabReportDocument.BuildAsync(report, releasedOnly: true, new ReportDocumentFrame(Assets(Substitute.For<IFileStore>(), templates)), DocumentText.English, Ct)).ToHtml();

        full.ShouldContain("Partial report");
        full.ShouldContain("— End of report —");
        html.ShouldContain("Partial report");
        html.ShouldNotContain("— End of report —");
        html.ShouldContain("Dr Meera Shah");
        html.ShouldContain("https://portal.nana.in/portal/verify/lab/K7Q2M9X4");
    }

    [Fact]
    public async Task A_report_for_a_patient_who_reads_hindi_has_hindi_headings_and_keeps_results_and_names_as_they_are()
    {
        var document = await LabReportDocument.BuildAsync(Report(), releasedOnly: true, Frame(), DocumentText.Hindi, Ct);
        var html = document.ToHtml();

        document.Language.ShouldBe("hi");
        document.Title.ShouldBe("लैब रिपोर्ट NHLAB2600012 (संशोधन 1)");
        document.FileName.ShouldBe("lab-report-NHLAB2600012");
        html.ShouldContain("<html lang=\"hi\">");
        html.ShouldContain("<h1 class=\"doc-title\">प्रयोगशाला रिपोर्ट</h1>");
        html.ShouldContain("<span class=\"label\">रोगी</span>");
        html.ShouldContain("<span class=\"label\">रिपोर्ट सं.</span>");
        html.ShouldContain("<th style=\"width:34%\">जाँच</th><th style=\"width:22%\">परिणाम</th><th style=\"width:7%\">संकेत</th>");
        html.ShouldContain("<th>संदर्भ सीमा</th>");
        html.ShouldContain("title=\"गंभीर रूप से कम\"><span class=\"dir\" aria-hidden=\"true\">↓</span> LL</span>");
        html.ShouldContain("पृथक किया गया सूक्ष्मजीव: <strong>E. coli</strong>");
        html.ShouldContain("इस रिपोर्ट की जाँच के लिए स्कैन करें");
        html.ShouldContain("सत्यापन कोड K7Q2M9X4");
        html.ShouldContain("पंजीकरण सं. MMC-55821");
        html.ShouldContain("— रिपोर्ट समाप्त —");
        html.ShouldContain("@font-face { font-family: \"HC360 Devanagari\"");

        // Test names, values, units and reference intervals are printed as they are.
        html.ShouldContain("<td>Haemoglobin</td><td><span class=\"crit\">5.1</span>");
        html.ShouldContain("<td>g/dL</td><td>12.0 – 15.0</td>");
        html.ShouldNotContain("Investigation");
    }

    // The frame reads images only for the file ids it is given; this report has none.
    private static ReportDocumentFrame Frame() => new(Assets(Substitute.For<IFileStore>(), null));

    private static DocumentAssets Assets(IFileStore files, IPrintTemplates? templates) =>
        new(null!, files, new MemoryCache(new MemoryCacheOptions()), templates);

    private static LabReportView Report()
    {
        LabReportResultLine Line(string name, string? value, LabResultStatus status, ResultFlag? flag = null, string? organism = null) =>
            new(Guid.NewGuid(), name, null, value, "g/dL", flag, "12.0 – 15.0", status, false, null, organism, organism is null ? null : "100000 CFU/mL",
                organism is null ? [] : [new SusceptibilityDto("Ciprofloxacin", SusceptibilityInterpretation.Resistant, "4")], null, null);

        var cbc = new LabReportTest(
            Guid.NewGuid(), "CBC", "Complete blood count", LabOrderItemStatus.Released, SpecimenType.WholeBlood, "Flow cytometry", "Low haemoglobin",
            "Metro Labs", Ordered.AddHours(1.5), Ordered.AddHours(2), Ordered.AddHours(6), Ordered.AddHours(8),
            [
                Line("Haemoglobin", "5.1", LabResultStatus.Verified, ResultFlag.CriticalLow),
                Line("WBC", "13.9", LabResultStatus.Entered, ResultFlag.High),
                Line("Urine culture", "Growth", LabResultStatus.Verified, organism: "E. coli"),
            ]);

        return new LabReportView(
            Guid.NewGuid(), Guid.NewGuid(), "NHLAB2600012", LabReportStatus.Released, false, 1,
            new ReportLetterhead("Nana Hospitals", "12 MG Road, Pune", "020 4000 1000", "lab@nana.in", "H-2021-0456", null, null),
            new ReportPatient(Guid.NewGuid(), "NH-000123", "Asha <Rao>", Gender.Female, "34 y", null),
            PatientClass.OutPatient, "Dr Kumar", null, Ordered, Ordered.AddHours(8), Ordered.AddHours(8),
            [new LabReportSection(LabSection.Hematology, [cbc])],
            [new ReportSignatory(Guid.NewGuid(), "Dr Meera Shah", "MD Pathology", "MMC-55821", null)],
            false, [], "K7Q2M9X4", "/api/v1/lab/reports/verify/K7Q2M9X4", "https://portal.nana.in/portal/verify/lab/K7Q2M9X4");
    }
}
