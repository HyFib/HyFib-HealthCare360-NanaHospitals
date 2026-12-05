using System.Text.Json;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Document templates on every generated document (SRS TPL-01 to TPL-07): the bounded options a template holds and the
/// rules they keep to, the kinds and finer types of document with their statutory sections, which variant a document
/// prints with, the copies a print makes and their labels, and how a document prints them.
/// </summary>
public sealed class DocumentTemplateTests
{
    private static readonly PrintTemplateDefinition OpBills = PrintTemplateCatalog.Find(PrintTemplateCatalog.OpBill)!;
    private static readonly PrintTemplateDefinition PharmacyInvoices = PrintTemplateCatalog.Find(PrintTemplateCatalog.PharmacyInvoice)!;
    private static readonly PrintTemplateDefinition Receipts = PrintTemplateCatalog.Find(PrintTemplateCatalog.PaymentReceipt)!;
    private static readonly PrintTemplateDefinition LabReports = PrintTemplateCatalog.Find(PrintTemplateCatalog.LabReport)!;
    private static readonly PrintTemplateDefinition Prescriptions = PrintTemplateCatalog.Find(PrintTemplateCatalog.Prescription)!;

    [Fact]
    public void Every_type_has_its_own_slot_and_falls_back_to_a_kind()
    {
        PrintTemplateCatalog.Everything.Select(d => d.Key).ShouldBeUnique();
        PrintTemplateCatalog.All.ShouldAllBe(d => d.IsKind);
        PrintTemplateCatalog.Types.ShouldAllBe(d => d.Kind != null && PrintTemplateCatalog.Find(d.Kind)!.IsKind, "a type falls back to a kind");
        PrintTemplateCatalog.Types.ShouldAllBe(d => d.Name.Length > 0 && d.Covers.EndsWith('.'));
        PrintTemplateCatalog.KindOf(OpBills).Key.ShouldBe(PrintTemplateCatalog.Bill);
        PrintTemplateCatalog.KindOf(PrintTemplateCatalog.Find(PrintTemplateCatalog.Bill)!).Key.ShouldBe(PrintTemplateCatalog.Bill);

        // The types the hospital asked for, each with its own slot.
        string[] asked =
        [
            PrintTemplateCatalog.OpBill, PrintTemplateCatalog.IpBill, PrintTemplateCatalog.InterimBill, PrintTemplateCatalog.PaymentReceipt,
            PrintTemplateCatalog.RefundVoucher, PrintTemplateCatalog.PharmacyInvoice, PrintTemplateCatalog.CreditNote, PrintTemplateCatalog.GoodsReceipt,
            PrintTemplateCatalog.Prescription, PrintTemplateCatalog.DischargeSummary, PrintTemplateCatalog.LabReport, PrintTemplateCatalog.RadiologyReport,
            PrintTemplateCatalog.ClinicalNote, PrintTemplateCatalog.BirthReport, PrintTemplateCatalog.DeathReport, PrintTemplateCatalog.MedicalCertificate,
            PrintTemplateCatalog.FitnessCertificate, PrintTemplateCatalog.MlcCertificate, PrintTemplateCatalog.WoundCertificate, PrintTemplateCatalog.MtpForm,
            PrintTemplateCatalog.FormF, PrintTemplateCatalog.MisReport, PrintTemplateCatalog.Other,
        ];
        asked.ShouldAllBe(key => PrintTemplateCatalog.Find(key) != null);
    }

    [Fact]
    public void Financial_documents_are_registered_and_the_law_names_the_copies_of_tax_invoices()
    {
        new[] { PrintTemplateCatalog.OpBill, PrintTemplateCatalog.IpBill, PrintTemplateCatalog.CreditNote, PrintTemplateCatalog.PaymentReceipt, PrintTemplateCatalog.RefundVoucher, PrintTemplateCatalog.PharmacyInvoice }
            .ShouldAllBe(key => PrintTemplateCatalog.Find(key)!.Registered);
        LabReports.Registered.ShouldBeFalse();
        OpBills.StatutoryCopies.ShouldBe(StatutoryCopies.Services, "hospital services: rule 48, in duplicate");
        PharmacyInvoices.StatutoryCopies.ShouldBe(StatutoryCopies.Goods, "medicines: rule 48, in triplicate");

        // The particulars rule 46 asks for, and the schedule warnings, are statutory sections.
        OpBills.Sections.Where(s => s.Statutory).Select(s => s.Key).ShouldBe(
            [PrintTemplateCatalog.SectionTaxIds, PrintTemplateCatalog.SectionRecipient, PrintTemplateCatalog.SectionHsnSac, PrintTemplateCatalog.SectionTaxBreakup, PrintTemplateCatalog.SectionDeviceDetails],
            ignoreOrder: true);
        PharmacyInvoices.Sections.ShouldContain(s => s.Key == PrintTemplateCatalog.SectionScheduleWarnings && s.Statutory);
        Prescriptions.Sections.ShouldContain(s => s.Key == PrintTemplateCatalog.SectionScheduleWarnings && s.Statutory);
    }

    [Fact]
    public void A_template_within_the_bounds_of_every_option_may_be_saved()
    {
        var full = new PrintTemplate
        {
            Letterhead = PrintLetterhead.None,
            Paper = DocumentPageSize.Letter,
            Landscape = true,
            MarginTopMm = 10,
            MarginSideMm = 15,
            MarginBottomMm = 20,
            HeaderLines = ["24-hour emergency: 020 2345 6789", "NABH accredited"],
            FooterText = "Regd. office: 12 MG Road, Pune",
            BaseFontSizePt = 11,
            HiddenSections = [PrintTemplateCatalog.SectionPayments, PrintTemplateCatalog.SectionAmountInWords],
            Signatories = [new TemplateSignatory("Authorised signatory"), new TemplateSignatory("Cashier", "R. Kumar", "Billing executive")],
            Copies = 2,
            ReprintWatermark = "COPY",
        };

        PrintTemplateRules.Problems(OpBills, full).ShouldBeEmpty();
        PrintTemplateRules.Problems(Receipts, PrintTemplate.Default with { Paper = DocumentPageSize.Receipt80, CopyLabels = ["Patient copy", "Office copy"], Copies = 2 })
            .ShouldBeEmpty();
    }

    [Fact]
    public void An_option_out_of_bounds_is_refused_with_its_field()
    {
        Fields(OpBills, PrintTemplate.Default with { MarginTopMm = 4, MarginSideMm = 41 }).ShouldBe(["marginTopMm", "marginSideMm"]);
        Fields(OpBills, PrintTemplate.Default with { HeaderLines = ["a", "b", "c", "d"] }).ShouldBe(["headerLines"]);
        Fields(OpBills, PrintTemplate.Default with { HeaderLines = [new string('x', PrintTemplate.MaxHeaderLineLength + 1)] }).ShouldBe(["headerLines"]);
        Fields(OpBills, PrintTemplate.Default with { FooterText = "Two\nlines" }).ShouldBe(["footerText"], "a footer is one line of text");
        Fields(OpBills, PrintTemplate.Default with { BaseFontSizePt = 20 }).ShouldBe(["baseFontSizePt"]);
        Fields(OpBills, PrintTemplate.Default with { Signatories = [new TemplateSignatory(" ")] }).ShouldBe(["signatories"]);
        Fields(OpBills, PrintTemplate.Default with { Copies = 3 }).ShouldBe(["copies"], "a tax invoice for services is made in duplicate");
        Fields(LabReports, PrintTemplate.Default with { Copies = 4 }).ShouldBe(["copies"]);
        Fields(OpBills, PrintTemplate.Default with { CopyLabels = ["Patient copy"] }).ShouldBe(["copyLabels"], "the law names a tax invoice's copies");
        Fields(OpBills, PrintTemplate.Default with { ReprintWatermark = "ORIGINAL" }).ShouldBe(["reprintWatermark"], "a reprint never says it is the original");
        Fields(Receipts, PrintTemplate.Default with { Paper = DocumentPageSize.Receipt80, Landscape = true }).ShouldBe(["landscape"]);
        Fields(LabReports, PrintTemplate.Default with { Paper = DocumentPageSize.Receipt80 }).ShouldBe(["paper"]);
    }

    [Fact]
    public void A_section_the_law_asks_for_cannot_be_hidden()
    {
        Fields(OpBills, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionTaxBreakup] }).ShouldBe(["hiddenSections"]);
        Fields(OpBills, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionHsnSac] }).ShouldBe(["hiddenSections"]);
        Fields(OpBills, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionTaxIds] }).ShouldBe(["hiddenSections"]);
        Fields(PharmacyInvoices, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionScheduleWarnings] }).ShouldBe(["hiddenSections"]);
        Fields(Prescriptions, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionScheduleWarnings] }).ShouldBe(["hiddenSections"]);
        Fields(OpBills, PrintTemplate.Default with { HiddenSections = ["no-such-section"] }).ShouldBe(["hiddenSections"]);

        // Set by hand, or saved for the kind before a type marked it statutory, it still prints.
        var printed = PrintTemplateRules.Normalize(OpBills, PrintTemplate.Default with
        {
            HiddenSections = [PrintTemplateCatalog.SectionTaxBreakup, PrintTemplateCatalog.SectionPayments, "no-such-section"],
        });
        printed.HiddenSections.ShouldBe([PrintTemplateCatalog.SectionPayments]);
        printed.Shows(PrintTemplateCatalog.SectionTaxBreakup).ShouldBeTrue();
        printed.Shows(PrintTemplateCatalog.SectionPayments).ShouldBeFalse();
    }

    [Fact]
    public void A_document_can_ask_for_its_letterhead_only_with_its_type_so_it_prints_with_its_template()
    {
        // TPL-06: no document builds its letterhead around the templates; each names the type it prints as.
        var overloads = typeof(DocumentAssets).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(m => m.Name == nameof(DocumentAssets.LetterheadAsync))
            .ToList();

        overloads.ShouldNotBeEmpty();
        overloads.ShouldAllBe(m => m.GetParameters().Any(p => p.Name == "templateKey" && p.ParameterType == typeof(string)));
    }

    [Fact]
    public void What_proves_a_document_genuine_or_was_signed_for_is_no_section_a_template_may_leave_out()
    {
        // A prescription's advice, follow-up and QR code, and a report's QR code, always print: none is a section to hide.
        Prescriptions.Sections.ShouldAllBe(s => s.Statutory);
        LabReports.Sections.Where(s => !s.Statutory).Select(s => s.Key).ShouldBe([PrintTemplateCatalog.SectionEndLine]);
        Fields(Prescriptions, PrintTemplate.Default with { HiddenSections = ["advice"] }).ShouldBe(["hiddenSections"]);
        Fields(LabReports, PrintTemplate.Default with { HiddenSections = ["verification"] }).ShouldBe(["hiddenSections"]);

        // A partial, amended or auto-verified report says so.
        Fields(LabReports, PrintTemplate.Default with { HiddenSections = [PrintTemplateCatalog.SectionReportNotes] }).ShouldBe(["hiddenSections"]);

        // A refund voucher is signed by whoever took the money back, and a credit note by the hospital.
        foreach (var key in new[] { PrintTemplateCatalog.RefundVoucher, PrintTemplateCatalog.CreditNote })
        {
            PrintTemplateCatalog.Find(key)!.Sections.ShouldContain(s => s.Key == PrintTemplateCatalog.SectionSignatureLines && s.Statutory);
        }

        Receipts.Sections.ShouldContain(s => s.Key == PrintTemplateCatalog.SectionSignatureLines && !s.Statutory);
    }

    [Fact]
    public void Documents_read_every_option_as_near_to_what_was_set_as_the_rules_allow()
    {
        var read = PrintTemplateRules.Normalize(OpBills, new PrintTemplate
        {
            MarginTopMm = 100,
            BaseFontSizePt = 2,
            HeaderLines = [" One ", "  ", "Two", "Three", "Four"],
            FooterText = "  Footer\u0007 ",
            Signatories = [new TemplateSignatory(" Cashier ", " ", null), new TemplateSignatory(""), new TemplateSignatory("A"), new TemplateSignatory("B"), new TemplateSignatory("C"), new TemplateSignatory("D")],
            CopyLabels = ["Ignored"],
            Copies = 9,
            ReprintWatermark = "Not the ORIGINAL",
            Landscape = true,
        });

        read.MarginTopMm.ShouldBe(PrintTemplate.MaxMarginMm);
        read.BaseFontSizePt.ShouldBe(PrintTemplate.MinFontSizePt);
        read.HeaderLines.ShouldBe(["One", "Two", "Three"]);
        read.FooterText.ShouldBe("Footer");
        read.Signatories!.Count.ShouldBe(PrintTemplate.MaxSignatories);
        read.Signatories[0].ShouldBe(new TemplateSignatory("Cashier"));
        read.CopyLabels.ShouldBeNull("the law names a tax invoice's copies");
        read.Copies.ShouldBe(2);
        read.ReprintWatermark.ShouldBeNull();
        read.Watermark.ShouldBe(PrintTemplate.DefaultReprintWatermark);
        read.Landscape.ShouldBe(true);

        PrintTemplateRules.Normalize(Receipts, PrintTemplate.Default with { Paper = DocumentPageSize.Receipt80, Landscape = true }).Landscape.ShouldBeNull();
        PrintTemplateRules.Read(OpBills, "not json").ShouldBe(PrintTemplate.Default);
        PrintTemplateRules.Read(OpBills, null).ShouldBe(PrintTemplate.Default);
    }

    [Fact]
    public void A_template_with_lists_reads_back_as_it_was_saved()
    {
        var saved = PrintTemplateRules.Normalize(OpBills, new PrintTemplate
        {
            HeaderLines = ["24-hour emergency"],
            HiddenSections = [PrintTemplateCatalog.SectionPayments],
            Signatories = [new TemplateSignatory("Cashier", "R. Kumar")],
            Copies = 2,
        });

        var json = PrintTemplateRules.Write(saved);

        json.ShouldContain("\"hiddenSections\":[\"payments\"]");
        json.ShouldContain("\"signatories\":[{\"label\":\"Cashier\",\"name\":\"R. Kumar\"");
        PrintTemplateRules.Read(OpBills, json).ShouldBe(saved);
        JsonSerializer.Deserialize<PrintTemplate>("{\"letterhead\":\"None\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Letterhead.ShouldBe(PrintLetterhead.None);
        (saved with { HeaderLines = ["24-hour emergency"] }).ShouldBe(saved, "lists compare by their items");
        (saved with { HeaderLines = ["Another"] }).ShouldNotBe(saved);
    }

    [Fact]
    public void A_type_prints_with_its_own_default_then_its_kind_s_the_facility_s_own_first()
    {
        var facility = Guid.NewGuid();
        var other = Guid.NewGuid();
        var kindEverywhere = Variant(PrintTemplateCatalog.Bill, null, isDefault: true);
        var kindHere = Variant(PrintTemplateCatalog.Bill, facility, isDefault: true);
        var typeEverywhere = Variant(PrintTemplateCatalog.OpBill, null, isDefault: true);
        var typeHere = Variant(PrintTemplateCatalog.OpBill, facility, isDefault: true);
        var elsewhere = Variant(PrintTemplateCatalog.OpBill, other, isDefault: true);
        var notDefault = Variant(PrintTemplateCatalog.OpBill, facility, isDefault: false);
        var inactive = Variant(PrintTemplateCatalog.OpBill, facility, isDefault: false, isActive: false);

        TemplateResolution.Default(OpBills, facility, [kindEverywhere, kindHere, typeEverywhere, typeHere, elsewhere, notDefault]).ShouldBe(typeHere);
        TemplateResolution.Default(OpBills, facility, [kindEverywhere, kindHere, typeEverywhere, elsewhere]).ShouldBe(typeEverywhere);
        TemplateResolution.Default(OpBills, facility, [kindEverywhere, kindHere, elsewhere]).ShouldBe(kindHere);
        TemplateResolution.Default(OpBills, facility, [kindEverywhere, elsewhere, notDefault]).ShouldBe(kindEverywhere);
        TemplateResolution.Default(OpBills, facility, [elsewhere, notDefault, inactive]).ShouldBeNull("the built-in defaults print");
        TemplateResolution.Default(LabReports, facility, [kindEverywhere, typeHere]).ShouldBeNull("bills' templates are not a report's");

        TemplateResolution.Applies(OpBills, facility, notDefault).ShouldBeTrue("staff may choose a variant that is not the default");
        TemplateResolution.Applies(OpBills, facility, kindHere).ShouldBeTrue("or one of its kind");
        TemplateResolution.Applies(OpBills, facility, elsewhere).ShouldBeFalse("not another facility's");
        TemplateResolution.Applies(OpBills, facility, inactive).ShouldBeFalse("not one out of use");
        TemplateResolution.Applies(PrintTemplateCatalog.Find(PrintTemplateCatalog.Bill)!, facility, typeHere).ShouldBeFalse("a kind does not print with a type's");

        TemplateResolution.Applicable(OpBills, facility, [kindEverywhere, notDefault, typeHere, elsewhere, inactive])
            .ShouldBe([typeHere, notDefault, kindEverywhere], "the default first, then the type's own before its kind's");
    }

    [Fact]
    public void A_tax_invoice_prints_the_copies_rule_48_names()
    {
        var services = DocumentCopies.Available(OpBills, PrintTemplate.Default);
        services.Select(c => (c.Key, c.Label)).ShouldBe([("recipient", "ORIGINAL FOR RECIPIENT"), ("supplier", "DUPLICATE FOR SUPPLIER")]);
        DocumentCopies.Available(PharmacyInvoices, PrintTemplate.Default).Select(c => c.Label)
            .ShouldBe(["ORIGINAL FOR RECIPIENT", "DUPLICATE FOR TRANSPORTER", "TRIPLICATE FOR SUPPLIER"]);

        var one = DocumentCopies.Choose(OpBills, PrintTemplate.Default, copy: null).Value;
        DocumentCopies.Labels(one, CopyStatus.Original, PrintTemplate.Default).ShouldBe(["ORIGINAL FOR RECIPIENT"]);
        var both = DocumentCopies.Choose(OpBills, PrintTemplate.Default with { Copies = 2 }, copy: null).Value;
        DocumentCopies.Labels(both, CopyStatus.Original, PrintTemplate.Default).ShouldBe(["ORIGINAL FOR RECIPIENT", "DUPLICATE FOR SUPPLIER"]);
        DocumentCopies.Labels(DocumentCopies.Choose(OpBills, PrintTemplate.Default, "supplier").Value, CopyStatus.Original, PrintTemplate.Default)
            .ShouldBe(["DUPLICATE FOR SUPPLIER"]);
        DocumentCopies.Choose(PharmacyInvoices, PrintTemplate.Default, "all").Value.Count.ShouldBe(3);
        DocumentCopies.Labels(both, CopyStatus.Unregistered, PrintTemplate.Default).ShouldBe([null, null], "an estimate is no copy of a tax invoice");

        var refused = DocumentCopies.Choose(OpBills, PrintTemplate.Default, "transporter");
        refused.IsFailure.ShouldBeTrue("services have no transporter's copy");
        refused.Error!.Code.ShouldBe("document.copy_unknown");
    }

    [Fact]
    public void A_reprint_never_says_it_is_the_original()
    {
        var reprint = DocumentCopies.Labels(DocumentCopies.Choose(OpBills, PrintTemplate.Default, "all").Value, CopyStatus.Reprint, PrintTemplate.Default);
        reprint.ShouldBe(["DUPLICATE FOR RECIPIENT", "DUPLICATE FOR SUPPLIER"]);
        reprint.ShouldAllBe(label => !label!.Contains("ORIGINAL", StringComparison.Ordinal));

        var receipt = PrintTemplate.Default with { CopyLabels = ["Patient copy", "Office copy"], Copies = 2, ReprintWatermark = "REPRINT" };
        var copies = DocumentCopies.Choose(Receipts, receipt, copy: null).Value;
        DocumentCopies.Labels(copies, CopyStatus.Original, receipt).ShouldBe(["ORIGINAL · Patient copy", "Office copy"]);
        DocumentCopies.Labels(copies, CopyStatus.Reprint, receipt).ShouldBe(["REPRINT · Patient copy", "REPRINT · Office copy"]);
        DocumentCopies.Labels(copies, CopyStatus.Unregistered, receipt).ShouldBe(["Patient copy", "Office copy"]);
        DocumentCopies.Labels(DocumentCopies.Choose(Receipts, PrintTemplate.Default, null).Value, CopyStatus.Original, PrintTemplate.Default).ShouldBe(["ORIGINAL"]);
        DocumentCopies.Labels(DocumentCopies.Choose(LabReports, PrintTemplate.Default, null).Value, CopyStatus.Unregistered, PrintTemplate.Default).ShouldBe([null]);
    }

    [Fact]
    public void A_document_prints_each_copy_on_its_own_pages_and_a_reprint_is_marked_on_every_page()
    {
        var document = new PrintableDocument
        {
            Title = "Tax invoice",
            FileName = "bill",
            Body = Html.Of($"<p>Lines</p>"),
            Template = PrintTemplate.Default with { ClosingNote = "Thank you." },
            Copies = ["DUPLICATE FOR RECIPIENT", "DUPLICATE FOR SUPPLIER"],
            Reprint = new DocumentReprint(2, new DateTimeOffset(2026, 12, 1, 4, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero), "DUPLICATE", "Ravi <K>"),
        };

        var html = document.ToHtml();

        html.Split("<p>Lines</p>").Length.ShouldBe(3, "the body once for each copy");
        html.Split("class=\"closing-note\"").Length.ShouldBe(3, "and the closing note ends each copy");
        html.ShouldContain("<section class=\"tpl-copy tpl-next\"><div class=\"tpl-copy-label\">DUPLICATE FOR SUPPLIER</div>");
        html.ShouldContain("<div class=\"tpl-watermark\" aria-hidden=\"true\">DUPLICATE</div>");
        html.ShouldContain("REPRINT 2 of a document first issued on 01 Dec 2026, 10:00 am · printed on 05 Dec 2026, 2:30 pm by Ravi &lt;K&gt;. This is not the original.");
        html.ShouldNotContain("ORIGINAL", Case.Sensitive);

        var original = (document with { Reprint = null, Copies = ["ORIGINAL FOR RECIPIENT"] }).ToHtml();
        original.ShouldNotContain("tpl-watermark\"");
        original.ShouldNotContain("tpl-reprint\"");
        original.ShouldContain("<div class=\"tpl-copy-label\">ORIGINAL FOR RECIPIENT</div>");
    }

    [Fact]
    public void A_document_prints_on_the_template_s_paper_margins_size_footer_and_signatories()
    {
        var template = new PrintTemplate
        {
            Paper = DocumentPageSize.Letter,
            Landscape = true,
            MarginTopMm = 20,
            MarginSideMm = 8,
            BaseFontSizePt = 12,
            FooterText = "Regd. office: Pune",
            Signatories = [new TemplateSignatory("Authorised signatory", "Dr <A> Rao", "Medical superintendent")],
        };
        var document = new PrintableDocument { Title = "Report", FileName = "report", Body = Html.Of($"<p>Body</p>"), Footer = "Asha Rao · UHID NH0001", Template = template };

        var html = document.ToHtml();

        html.ShouldContain("@page { size: letter landscape; margin: 20mm 8mm 16mm;");
        html.ShouldContain("@bottom-left { content: \"Regd. office: Pune\\A Asha Rao · UHID NH0001\"; white-space: pre-wrap;");
        html.ShouldContain("body { zoom: 1.2; }");
        html.ShouldContain("<div class=\"tpl-sign-label\">Authorised signatory</div><div class=\"tpl-sign-name\">Dr &lt;A&gt; Rao</div><div class=\"muted\">Medical superintendent</div>");
        document.ToDto().PageSize.ShouldBe("Letter");
        document.ToDto().Landscape.ShouldBeTrue();

        var receipt = (document with { Template = template with { Paper = DocumentPageSize.Receipt80 } }).ToHtml();
        receipt.ShouldContain("@page { size: 80mm 297mm; margin: 20mm 8mm 6mm;", Case.Sensitive, "an 80 mm roll prints upright");

        var plain = new PrintableDocument { Title = "Report", FileName = "report", Body = Html.Of($"<p>Body</p>") }.ToHtml();
        plain.ShouldNotContain("zoom");
        plain.ShouldNotContain("class=\"tpl-copy");
        plain.ShouldContain("<body>\n<p>Body</p>\n</body>", Case.Sensitive, "a document with no template prints as it did");
    }

    [Fact]
    public void The_letterhead_carries_the_template_s_header_lines_also_on_plain_paper()
    {
        var letterhead = new DocumentLetterhead("Nana Hospitals", null, "12 MG Road, Pune", null, null, null, null, null, null, null, null, null)
        {
            Template = PrintTemplate.Default with { HeaderLines = ["24-hour emergency: 020 2345 6789"] },
        };

        DocumentParts.Letterhead(letterhead).ToString().ShouldContain("<div class=\"tpl-lines\"><div>24-hour emergency: 020 2345 6789</div></div>");
        var none = DocumentParts.Letterhead(letterhead with { Template = letterhead.Template with { Letterhead = PrintLetterhead.None } }).ToString();
        none.ShouldNotContain("Nana Hospitals");
        none.ShouldContain("24-hour emergency");
        DocumentParts.HeaderLines(null).IsEmpty.ShouldBeTrue();

        var margin = new PrintableDocument
        {
            Title = "Bill",
            FileName = "bill",
            Body = Html.Empty,
            Template = PrintTemplate.Default with { Letterhead = PrintLetterhead.None, TopSpaceMm = 30 },
        }.ToHtml();
        margin.ShouldContain("margin: 12mm 12mm 16mm;", Case.Sensitive, "plain paper keeps no space for a letterhead");
    }

    [Fact]
    public void Print_templates_are_set_in_their_own_screen_not_in_settings()
    {
        PrintTemplateCatalog.SettingProblem("print.bill").ShouldNotBeNull();
        PrintTemplateCatalog.SettingProblem("PRINT.receipt").ShouldNotBeNull();
        PrintTemplateCatalog.SettingProblem("print.bill.op").ShouldNotBeNull();
        PrintTemplateCatalog.SettingProblem("printer.default").ShouldBeNull();
        PrintTemplateCatalog.SettingProblem("print.counter-printer").ShouldBeNull("only a template's key is kept elsewhere now");
    }

    private static TemplateVariant Variant(string type, Guid? facility, bool isDefault, bool isActive = true) =>
        new(Guid.NewGuid(), type, facility, $"{type} {facility}", isDefault, isActive, Guid.NewGuid());

    private static string[] Fields(PrintTemplateDefinition definition, PrintTemplate template) =>
        PrintTemplateRules.Problems(definition, template).Select(p => p.Field).Distinct().ToArray();
}
