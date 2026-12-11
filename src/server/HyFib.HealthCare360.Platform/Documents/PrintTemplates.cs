using System.Text.Json;
using System.Text.Json.Serialization;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Platform.Documents;

/// <summary>What is at the top of each page: the hospital's letterhead, blank space because the paper has it printed, or nothing.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PrintLetterhead>))]
public enum PrintLetterhead
{
    /// <summary>HC360 prints the letterhead: logo, name, address and the rest.</summary>
    Printed = 0,

    /// <summary>The paper is the hospital's pre-printed stationery, so the space its letterhead takes is left blank.</summary>
    Preprinted,

    /// <summary>
    /// Plain paper with no letterhead and no space kept for one (an office copy). What the law asks a document to carry
    /// (GSTIN and PAN on a tax invoice, a doctor's block) still prints, as on pre-printed stationery.
    /// </summary>
    None,
}

/// <summary>Someone who signs a document, as a template names them: "Authorised signatory", "Pathologist" (TPL-02).</summary>
/// <param name="Label">What the line under the signature says.</param>
/// <param name="Name">Who signs, when it is always the same person; blank leaves the line for a hand to fill.</param>
/// <param name="Designation">Their designation or qualification, printed under the name.</param>
public sealed record TemplateSignatory(string Label, string? Name = null, string? Designation = null);

/// <summary>
/// How the hospital wants one kind of document printed (SRS HMS-04, UX-09, TPL-02): the letterhead, pre-printed stationery or
/// none, margins, the logo, header lines and footer text, a closing note, the paper and its orientation, the text size,
/// which optional sections print, signatories, copies and their labels, and the word printed across a reprint. It is the
/// content of one version of a template variant (<see cref="DocumentTemplateVersion"/>). Every option is a bounded, typed
/// value; the layout itself stays in the code (ADR-012): nothing here can add markup or styles to a document.
/// </summary>
public sealed record PrintTemplate
{
    public const int MaxSpaceMm = 80;
    public const int MaxClosingNoteLength = 500;
    public const int MinMarginMm = 5;
    public const int MaxMarginMm = 40;
    public const int MaxHeaderLines = 3;
    public const int MaxHeaderLineLength = 120;
    public const int MaxFooterTextLength = 200;
    public const int MinFontSizePt = 8;
    public const int MaxFontSizePt = 14;
    public const int MaxSignatories = 4;
    public const int MaxSignatoryLabelLength = 60;
    public const int MaxSignatoryTextLength = 100;
    public const int MaxCopies = 3;
    public const int MaxCopyLabelLength = 60;
    public const int MaxWatermarkLength = 30;

    /// <summary>The text size the house style prints at, in points.</summary>
    public const int HouseFontSizePt = 10;

    /// <summary>The word printed across a reprint when the template names none.</summary>
    public const string DefaultReprintWatermark = "DUPLICATE";

    public static PrintTemplate Default { get; } = new();

    public PrintLetterhead Letterhead { get; init; }

    /// <summary>Blank space at the top of every page for the stationery's letterhead, in millimetres. Pre-printed paper only.</summary>
    public int TopSpaceMm { get; init; }

    /// <summary>Blank space at the foot of every page for the stationery's own footer, in millimetres. Pre-printed paper only.</summary>
    public int BottomSpaceMm { get; init; }

    public bool ShowLogo { get; init; } = true;

    /// <summary>Plain text printed at the end of the document, such as terms or a thank-you line. Line breaks are kept.</summary>
    public string? ClosingNote { get; init; }

    /// <summary>The paper, where the document offers a choice (<see cref="PrintTemplateDefinition.Papers"/>); null for its usual one.</summary>
    public DocumentPageSize? Paper { get; init; }

    /// <summary>True for landscape, false for portrait; null keeps the document's own orientation.</summary>
    public bool? Landscape { get; init; }

    /// <summary>The page margins in millimetres, each null for the document's usual one.</summary>
    public int? MarginTopMm { get; init; }

    public int? MarginSideMm { get; init; }

    public int? MarginBottomMm { get; init; }

    /// <summary>Plain-text lines printed under the letterhead ("24-hour emergency: 044 2345 6789"), at most three.</summary>
    public IReadOnlyList<string>? HeaderLines { get; init; }

    /// <summary>Plain text printed at the foot of every page ("Regd. office: …").</summary>
    public string? FooterText { get; init; }

    /// <summary>The text size in points (8 to 14); null for the house style's 10 pt. The whole page scales with it.</summary>
    public int? BaseFontSizePt { get; init; }

    /// <summary>
    /// The optional sections of the document left out (<see cref="PrintTemplateDefinition.Sections"/>). A section the law
    /// asks for is never left out, whatever is stored here.
    /// </summary>
    public IReadOnlyList<string>? HiddenSections { get; init; }

    /// <summary>Signature blocks printed at the end of the document, at most four.</summary>
    public IReadOnlyList<TemplateSignatory>? Signatories { get; init; }

    /// <summary>
    /// The label printed on each copy ("Patient copy", "Office copy"). A document whose copies the law names (a tax
    /// invoice: rule 48 of the CGST Rules) prints the law's labels instead.
    /// </summary>
    public IReadOnlyList<string>? CopyLabels { get; init; }

    /// <summary>How many copies one print makes, 1 to 3.</summary>
    public int Copies { get; init; } = 1;

    /// <summary>The word printed across a reprint, so it is never taken for the original; null for "DUPLICATE".</summary>
    public string? ReprintWatermark { get; init; }

    [JsonIgnore]
    public bool PrintsLetterhead => Letterhead == PrintLetterhead.Printed;

    /// <summary>Pre-printed stationery: the blank spaces are kept for its letterhead and footer.</summary>
    [JsonIgnore]
    public bool ReservesStationery => Letterhead == PrintLetterhead.Preprinted;

    /// <summary>Whether the optional section <paramref name="section"/> prints (it does unless the template leaves it out).</summary>
    public bool Shows(string section) => HiddenSections is null || !HiddenSections.Contains(section, StringComparer.Ordinal);

    /// <summary>The word printed across a reprint.</summary>
    [JsonIgnore]
    public string Watermark => string.IsNullOrWhiteSpace(ReprintWatermark) ? DefaultReprintWatermark : ReprintWatermark.Trim();

    public bool Equals(PrintTemplate? other) =>
        other is not null
        && Letterhead == other.Letterhead && TopSpaceMm == other.TopSpaceMm && BottomSpaceMm == other.BottomSpaceMm && ShowLogo == other.ShowLogo
        && string.Equals(ClosingNote, other.ClosingNote, StringComparison.Ordinal) && Paper == other.Paper && Landscape == other.Landscape
        && MarginTopMm == other.MarginTopMm && MarginSideMm == other.MarginSideMm && MarginBottomMm == other.MarginBottomMm
        && Same(HeaderLines, other.HeaderLines) && string.Equals(FooterText, other.FooterText, StringComparison.Ordinal)
        && BaseFontSizePt == other.BaseFontSizePt && Same(HiddenSections, other.HiddenSections) && Same(Signatories, other.Signatories)
        && Same(CopyLabels, other.CopyLabels) && Copies == other.Copies && string.Equals(ReprintWatermark, other.ReprintWatermark, StringComparison.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Letterhead);
        hash.Add(TopSpaceMm);
        hash.Add(BottomSpaceMm);
        hash.Add(ShowLogo);
        hash.Add(ClosingNote);
        hash.Add(Paper);
        hash.Add(Landscape);
        hash.Add(BaseFontSizePt);
        hash.Add(Copies);
        hash.Add(FooterText);
        return hash.ToHashCode();
    }

    // Lists compare by their items: a template read back from JSON equals the one saved.
    private static bool Same<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        (left is null || left.Count == 0) ? right is null || right.Count == 0 : right is not null && left.SequenceEqual(right);
}

/// <summary>An optional part of a document that a template may leave out, or (statutory) may not.</summary>
/// <param name="Key">Stable key, kept in <see cref="PrintTemplate.HiddenSections"/>.</param>
/// <param name="Name">What staff call it.</param>
/// <param name="Statutory">
/// It always prints: the law or a standard the hospital is held to asks for it, or it is what the document proves (a
/// signature, a notice).
/// </param>
public sealed record DocumentSection(string Key, string Name, bool Statutory = false);

/// <summary>Which copies the law names for a document (rule 48 of the CGST Rules).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StatutoryCopies>))]
public enum StatutoryCopies
{
    /// <summary>The template's own copy labels, if any.</summary>
    None = 0,

    /// <summary>A supply of services, in duplicate: original for the recipient, duplicate for the supplier.</summary>
    Services,

    /// <summary>A supply of goods, in triplicate: original for the recipient, duplicate for the transporter, triplicate for the supplier.</summary>
    Goods,
}

/// <summary>A kind or type of document whose printing an administrator can set up (TPL-07).</summary>
/// <param name="Key">Stable key: the staff app asks for the same key, and templates are kept under it.</param>
/// <param name="Name">What staff call these documents: "Bills", "OP bills".</param>
/// <param name="Area">The part of the system that prints them, as the staff app's menu names it.</param>
/// <param name="Covers">Which documents follow this template, in a sentence.</param>
public sealed record PrintTemplateDefinition(string Key, string Name, string Area, string Covers)
{
    /// <summary>The papers to choose from, the usual one first. Empty when the paper is fixed, or set per counter as receipts are.</summary>
    public IReadOnlyList<DocumentPageSize> Papers { get; init; } = [];

    /// <summary>False for documents printed only on 80 mm rolls, which are never pre-printed.</summary>
    public bool AllowsPreprinted { get; init; } = true;

    /// <summary>
    /// The kind (one of <see cref="PrintTemplateCatalog.All"/>) whose template a type prints with when it has none of its
    /// own; null for a kind itself, which falls back to the built-in defaults.
    /// </summary>
    public string? Kind { get; init; }

    /// <summary>The optional sections a template may leave out, and the statutory ones it may not.</summary>
    public IReadOnlyList<DocumentSection> Sections { get; init; } = [];

    /// <summary>The copies the law names for these documents; their labels replace the template's.</summary>
    public StatutoryCopies StatutoryCopies { get; init; }

    /// <summary>
    /// A financial document (bill, receipt, invoice, credit note, refund voucher): each one's first print is recorded as
    /// the original in the issued-document register, and every later print is marked as a reprint (TPL-03).
    /// </summary>
    public bool Registered { get; init; }

    /// <summary>Printed by the staff app itself (80 mm slips, receipts, store documents) rather than made by the server.</summary>
    public bool PrintedByStaffApp { get; init; }

    [JsonIgnore]
    public bool IsKind => Kind is null;
}

/// <summary>The kinds and types of document an administrator can set up, with the rules their templates must keep to.</summary>
public static class PrintTemplateCatalog
{
    // The kinds (HMS-04): every type falls back to one of these.
    public const string Bill = "bill";
    public const string Receipt = "receipt";
    public const string SalesInvoice = "sales-invoice";
    public const string Report = "report";
    public const string Prescription = "prescription";
    public const string ClinicalNote = "clinical-note";
    public const string Purchase = "purchase";
    public const string Other = "other";

    // The types each generated document prints as (TPL-07).
    public const string OpBill = "bill.op";
    public const string IpBill = "bill.ip";
    public const string InterimBill = "bill.interim";
    public const string ProvisionalBill = "bill.provisional";
    public const string CreditNote = "credit-note";
    public const string PaymentReceipt = "receipt.payment";
    public const string RefundVoucher = "receipt.refund";
    public const string PharmacyInvoice = "invoice.pharmacy";
    public const string PurchaseOrder = "purchase.order";
    public const string GoodsReceipt = "purchase.grn";
    public const string LabReport = "report.lab";
    public const string RadiologyReport = "report.radiology";
    public const string CardiologyReport = "report.cardiology";
    public const string CheckupReport = "report.checkup";
    public const string DischargeSummary = "clinical.discharge-summary";
    public const string MedicalCertificate = "certificate.medical";
    public const string FitnessCertificate = "certificate.fitness";
    public const string MlcCertificate = "certificate.mlc";
    public const string WoundCertificate = "certificate.wound";
    public const string CourtReport = "certificate.court";
    public const string BirthReport = "certificate.birth";
    public const string DeathReport = "certificate.death";
    public const string RecordCopyCertificate = "certificate.record-copy";
    public const string MtpForm = "form.mtp";
    public const string FormF = "form.f";
    public const string MisReport = "report.mis";
    public const string AdrReport = "report.adr";
    public const string MvpiReport = "report.mvpi";
    public const string BodyReleaseSlip = "slip.body-release";
    public const string RateList = "rate-list";

    public const string SettingPrefix = "print.";

    // Sections. Statutory ones always print.
    public const string SectionTaxIds = "tax-ids";
    public const string SectionRecipient = "recipient";
    public const string SectionHsnSac = "hsn-sac";
    public const string SectionTaxBreakup = "tax-breakup";
    public const string SectionDeviceDetails = "device-details";
    public const string SectionPayments = "payments";
    public const string SectionAmountInWords = "amount-in-words";
    public const string SectionNotes = "notes";
    public const string SectionSignatureLines = "signature-lines";
    public const string SectionTariff = "tariff";
    public const string SectionScheduleWarnings = "schedule-warnings";
    public const string SectionDoctorSignature = "doctor-signature";
    public const string SectionReportSignatories = "report-signatories";
    public const string SectionReportNotes = "report-notes";
    public const string SectionEndLine = "end-line";

    private static readonly DocumentPageSize[] Office = [DocumentPageSize.A4, DocumentPageSize.Letter];
    private static readonly DocumentPageSize[] Rolls = [DocumentPageSize.Receipt80, DocumentPageSize.A4, DocumentPageSize.A5];

    private static readonly DocumentSection[] InvoiceSections =
    [
        new(SectionTaxIds, "GSTIN and PAN of the hospital", Statutory: true),
        new(SectionRecipient, "Recipient, state and place of supply", Statutory: true),
        new(SectionHsnSac, "HSN/SAC codes", Statutory: true),
        new(SectionTaxBreakup, "GST breakup (CGST, SGST, IGST)", Statutory: true),
        new(SectionDeviceDetails, "Stent and implant details (NPPA)", Statutory: true),
        new(SectionPayments, "Payments received"),
        new(SectionAmountInWords, "Amount in words"),
        new(SectionTariff, "Tariff, package and co-pay"),
        new(SectionNotes, "Notes on the bill"),
        new(SectionSignatureLines, "Signature lines"),
    ];

    // A credit note is signed (CGST rule 53).
    private static readonly DocumentSection[] CreditNoteSections =
    [
        new(SectionTaxIds, "GSTIN and PAN of the hospital", Statutory: true),
        new(SectionRecipient, "Recipient and place of supply", Statutory: true),
        new(SectionTaxBreakup, "GST breakup", Statutory: true),
        new(SectionSignatureLines, "Authorised signatory", Statutory: true),
    ];

    private static readonly DocumentSection[] ReceiptSections =
    [
        new(SectionTaxIds, "GSTIN and PAN of the hospital", Statutory: true),
        new(SectionAmountInWords, "Amount in words"),
        new(SectionNotes, "Notes on the receipt"),
        new(SectionSignatureLines, "Signature lines (A4)"),
    ];

    // The patient's signature is the hospital's proof that the money was handed back.
    private static readonly DocumentSection[] RefundSections =
    [
        new(SectionTaxIds, "GSTIN and PAN of the hospital", Statutory: true),
        new(SectionAmountInWords, "Amount in words"),
        new(SectionSignatureLines, "Signatures of the patient and the cashier", Statutory: true),
    ];

    // A sale of a Schedule H, H1 or X medicine records its prescriber and prescription (Drugs and Cosmetics Rules).
    private static readonly DocumentSection[] PharmacySections =
    [
        new(SectionTaxIds, "GSTIN and PAN of the hospital", Statutory: true),
        new(SectionRecipient, "Buyer and place of supply", Statutory: true),
        new(SectionHsnSac, "HSN codes", Statutory: true),
        new(SectionTaxBreakup, "GST breakup", Statutory: true),
        new(SectionScheduleWarnings, "Prescriber and prescription of Schedule H, H1 and X medicines", Statutory: true),
        new(SectionPayments, "Payments received"),
    ];

    // The doctor's advice and follow-up, and the QR code that proves the prescription genuine, always print.
    private static readonly DocumentSection[] PrescriptionSections =
    [
        new(SectionScheduleWarnings, "Schedule H1 and X tags", Statutory: true),
        new(SectionDoctorSignature, "Prescriber's signature", Statutory: true),
    ];

    // What a report is worth always prints: its signatories, the QR code that proves it genuine (LIS-07), and its notices
    // (a partial, amended or auto-verified report says so, as NABL asks).
    private static readonly DocumentSection[] ReportSections =
    [
        new(SectionReportSignatories, "Signatories of the report", Statutory: true),
        new(SectionReportNotes, "Notices: a partial, amended or auto-verified report", Statutory: true),
        new(SectionEndLine, "End-of-report line"),
    ];

    /// <summary>The kinds (HMS-04): the templates the staff app's own prints and every type fall back to.</summary>
    public static IReadOnlyList<PrintTemplateDefinition> All { get; } =
    [
        new(Bill, "Bills", "Billing", "Tax invoices and bills of supply, the 80 mm counter bill and the IP running bill.")
        {
            Papers = Office, Sections = InvoiceSections,
        },
        new(Receipt, "Receipts and refund vouchers", "Billing", "Payment and advance receipts, on 80 mm or A4 as each counter is set up, and refund vouchers."),
        new(SalesInvoice, "Pharmacy and canteen bills", "Pharmacy", "The 80 mm bills of the pharmacy and canteen counters.") { AllowsPreprinted = false },
        new(Report, "Reports", "Diagnostics", "Laboratory, radiology, cardiology and health check-up reports.") { Papers = Office, Sections = ReportSections },
        new(Prescription, "Prescriptions", "Clinical", "Prescriptions, on A5 or A4.")
        {
            Papers = [DocumentPageSize.A5, DocumentPageSize.A4, DocumentPageSize.Letter], Sections = PrescriptionSections,
        },
        new(ClinicalNote, "Clinical notes", "Clinical", "Discharge summaries, consultation summaries and operation notes.") { Papers = Office },
        new(Purchase, "Purchase orders and goods receipts", "Purchase", "Purchase orders sent to suppliers, and goods receipt notes."),
        new(Other, "Other documents", "Hospital",
            "Everything else the staff app prints: day-end and other reports, ward, store and CSSD slips, admission and appointment slips, visitor passes, lists and statements."),
    ];

    /// <summary>The types each generated document prints as (TPL-07). Each falls back to its kind's template.</summary>
    public static IReadOnlyList<PrintTemplateDefinition> Types { get; } =
    [
        new(OpBill, "OP bills", "Billing", "Outpatient tax invoices and bills of supply, on A4.")
        {
            Kind = Bill, Papers = Office, Sections = InvoiceSections, StatutoryCopies = StatutoryCopies.Services, Registered = true,
        },
        new(IpBill, "IP final bills", "Billing", "Inpatient final bills, on A4.")
        {
            Kind = Bill, Papers = Office, Sections = InvoiceSections, StatutoryCopies = StatutoryCopies.Services, Registered = true,
        },
        new(InterimBill, "IP interim and running bills", "Billing", "Inpatient interim bills, and the running bill (an interim statement) the staff app prints.")
        {
            Kind = Bill, Papers = Office, Sections = InvoiceSections, StatutoryCopies = StatutoryCopies.Services, Registered = true,
        },
        new(ProvisionalBill, "IP provisional bills", "Billing", "The statement of a stay's charges sent to its insurer or TPA for an enhancement or final authorisation: not a bill.")
        {
            Kind = Bill, Papers = Office,
        },
        new(CreditNote, "Credit notes and sales returns", "Billing", "Credit notes against bills, with their IRN once registered.")
        {
            Kind = Bill, Papers = Office, Sections = CreditNoteSections, Registered = true,
        },
        new(PaymentReceipt, "Payment and advance receipts", "Billing", "Payment, advance and settlement receipts, on 80 mm or A4.")
        {
            Kind = Receipt, Papers = Rolls, Sections = ReceiptSections, Registered = true, PrintedByStaffApp = true,
        },
        new(RefundVoucher, "Refund vouchers", "Billing", "The voucher a patient signs when money is handed back.")
        {
            Kind = Receipt, Papers = Office, Sections = RefundSections, Registered = true, PrintedByStaffApp = true,
        },
        new(PharmacyInvoice, "Pharmacy sales invoices", "Pharmacy", "The pharmacy's tax invoices for OP dispensing and counter sales, on 80 mm rolls.")
        {
            Kind = SalesInvoice, AllowsPreprinted = false, Sections = PharmacySections, StatutoryCopies = StatutoryCopies.Goods, Registered = true,
            PrintedByStaffApp = true,
        },
        new(PurchaseOrder, "Purchase orders", "Purchase", "Purchase orders sent to suppliers.") { Kind = Purchase, Papers = Office, PrintedByStaffApp = true },
        new(GoodsReceipt, "Goods receipt notes", "Purchase", "Goods receipt notes for stock received.") { Kind = Purchase, Papers = Office, PrintedByStaffApp = true },
        new(LabReport, "Laboratory reports", "Diagnostics", "Laboratory reports, printed, downloaded and sent to the patient.")
        {
            Kind = Report, Papers = Office, Sections = ReportSections,
        },
        new(RadiologyReport, "Radiology reports", "Diagnostics", "Radiology reports.") { Kind = Report, Papers = Office, Sections = ReportSections },
        new(CardiologyReport, "Cardiology reports", "Diagnostics", "ECG, echo and other cardiology reports.") { Kind = Report, Papers = Office, Sections = ReportSections },
        new(CheckupReport, "Health check-up reports", "Diagnostics", "The full report of a health check-up.") { Kind = Report, Papers = Office },
        new(DischargeSummary, "Discharge summaries", "Clinical", "Discharge summaries.") { Kind = ClinicalNote, Papers = Office },
        new(MedicalCertificate, "Medical certificates", "Clinical", "Medical certificates the doctors issue.") { Kind = ClinicalNote, Papers = Office },
        new(FitnessCertificate, "Fitness certificates", "Clinical", "Fitness certificates the doctors issue.") { Kind = ClinicalNote, Papers = Office },
        new(MlcCertificate, "Medico-legal case records", "Emergency", "The medico-legal case (MLC) record and its intimation.") { Kind = ClinicalNote, Papers = Office },
        new(WoundCertificate, "Wound certificates", "Emergency", "Injury (wound) certificates of medico-legal cases.") { Kind = ClinicalNote, Papers = Office },
        new(CourtReport, "Reports to the police and court", "Emergency", "Medico-legal reports for the police or a court.") { Kind = ClinicalNote, Papers = Office },
        new(BirthReport, "Birth reports", "Medical records", "Form 1 and Form 3 birth and still-birth reports.") { Kind = Other, Papers = Office },
        new(DeathReport, "Death reports", "Medical records", "Form 4 medical certificate of the cause of death.") { Kind = Other, Papers = Office },
        new(RecordCopyCertificate, "Record copy certificates", "Medical records", "The certificate issued with a copy of the medical record.") { Kind = Other, Papers = Office },
        new(MtpForm, "MTP forms", "Specialty care", "The statutory forms of a medical termination of pregnancy.") { Kind = Other, Papers = Office },
        new(FormF, "Form F (PCPNDT)", "Radiology", "Form F of an obstetric ultrasound (PC&PNDT Act).") { Kind = Other, Papers = Office },
        new(MisReport, "Report PDFs", "Reports", "The PDF of every MIS report, pharmacy and front-office reports included.") { Kind = Other, Papers = Office },
        new(AdrReport, "Adverse drug reaction reports", "Pharmacy", "The suspected adverse drug reaction (PvPI) form.") { Kind = Other, Papers = Office },
        new(MvpiReport, "Device adverse event reports", "Quality", "The medical device adverse event (MvPI) form.") { Kind = Other, Papers = Office },
        new(BodyReleaseSlip, "Body release slips", "Mortuary", "The slip a body is released with.") { Kind = Other, Papers = Office },
        new(RateList, "Rate lists", "Billing", "The published rate list of services.") { Kind = Other, Papers = Office },
    ];

    /// <summary>Every kind and type, kinds first.</summary>
    public static IReadOnlyList<PrintTemplateDefinition> Everything { get; } = [.. All, .. Types];

    private static readonly Dictionary<string, PrintTemplateDefinition> ByKey = Everything.ToDictionary(d => d.Key, StringComparer.Ordinal);

    public static PrintTemplateDefinition? Find(string? key) => key is null ? null : ByKey.GetValueOrDefault(key);

    /// <summary>The kind <paramref name="definition"/> belongs to: its own kind, or itself for a kind.</summary>
    public static PrintTemplateDefinition KindOf(PrintTemplateDefinition definition) =>
        definition.Kind is { } kind ? ByKey[kind] : definition;

    /// <summary>The setting a kind's template was kept in before templates had versions (read once, by the upgrade).</summary>
    public static string SettingKey(string key) => SettingPrefix + key;

    /// <summary>
    /// Why the setting <paramref name="key"/> may not be saved in Administration › Settings any more, or null: a template
    /// kept as <c>print.{key}</c> would not be read, since templates became variants with versions.
    /// </summary>
    public static string? SettingProblem(string key) =>
        key.StartsWith(SettingPrefix, StringComparison.OrdinalIgnoreCase) && Find(key[SettingPrefix.Length..].ToLowerInvariant()) is not null
            ? "Print templates are set in Hospital setup › Print templates, where each change is kept as a version."
            : null;
}

/// <summary>The rules a template keeps to: what an administrator may save, and what a stored value is read as.</summary>
public static class PrintTemplateRules
{
    /// <summary>What is wrong with <paramref name="template"/> for <paramref name="definition"/>, by field; empty when it may be saved.</summary>
    public static IReadOnlyList<(string Field, string Message)> Problems(PrintTemplateDefinition definition, PrintTemplate template)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(template);
        var problems = new List<(string, string)>();
        if (!Enum.IsDefined(template.Letterhead))
        {
            problems.Add(("letterhead", "Choose the letterhead, pre-printed paper or no letterhead."));
        }
        else if (template.ReservesStationery && !definition.AllowsPreprinted)
        {
            problems.Add(("letterhead", "These documents print on 80 mm rolls, which are never pre-printed."));
        }

        if (template.TopSpaceMm is < 0 or > PrintTemplate.MaxSpaceMm)
        {
            problems.Add(("topSpaceMm", $"Enter between 0 and {PrintTemplate.MaxSpaceMm} mm."));
        }

        if (template.BottomSpaceMm is < 0 or > PrintTemplate.MaxSpaceMm)
        {
            problems.Add(("bottomSpaceMm", $"Enter between 0 and {PrintTemplate.MaxSpaceMm} mm."));
        }

        foreach (var (field, margin) in new[] { ("marginTopMm", template.MarginTopMm), ("marginSideMm", template.MarginSideMm), ("marginBottomMm", template.MarginBottomMm) })
        {
            if (margin is < PrintTemplate.MinMarginMm or > PrintTemplate.MaxMarginMm)
            {
                problems.Add((field, $"Enter between {PrintTemplate.MinMarginMm} and {PrintTemplate.MaxMarginMm} mm, or leave it blank."));
            }
        }

        TextProblem(problems, "closingNote", template.ClosingNote, PrintTemplate.MaxClosingNoteLength, "The closing note", lineBreaks: true);
        TextProblem(problems, "footerText", template.FooterText, PrintTemplate.MaxFooterTextLength, "The footer", lineBreaks: false);
        if (template.HeaderLines is { } lines)
        {
            if (lines.Count > PrintTemplate.MaxHeaderLines)
            {
                problems.Add(("headerLines", $"Keep to {PrintTemplate.MaxHeaderLines} header lines."));
            }

            foreach (var line in lines)
            {
                TextProblem(problems, "headerLines", line, PrintTemplate.MaxHeaderLineLength, "A header line", lineBreaks: false);
            }
        }

        if (template.Paper is { } paper && !definition.Papers.Contains(paper))
        {
            problems.Add(("paper", definition.Papers.Count == 0
                ? "The paper of these documents is fixed."
                : $"Choose {string.Join(" or ", definition.Papers)}."));
        }

        if (template.Landscape == true && (template.Paper ?? definition.Papers.FirstOrDefault()) == DocumentPageSize.Receipt80)
        {
            problems.Add(("landscape", "An 80 mm roll prints upright."));
        }

        if (template.BaseFontSizePt is < PrintTemplate.MinFontSizePt or > PrintTemplate.MaxFontSizePt)
        {
            problems.Add(("baseFontSizePt", $"Enter between {PrintTemplate.MinFontSizePt} and {PrintTemplate.MaxFontSizePt} points, or leave it blank."));
        }

        if (template.HiddenSections is { } hidden)
        {
            foreach (var key in hidden)
            {
                var section = definition.Sections.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));
                if (section is null)
                {
                    problems.Add(("hiddenSections", $"These documents have no section \"{Shorten(key)}\" to leave out."));
                }
                else if (section.Statutory)
                {
                    problems.Add(("hiddenSections", $"{section.Name} must print on these documents."));
                }
            }
        }

        if (template.Signatories is { } signatories)
        {
            if (signatories.Count > PrintTemplate.MaxSignatories)
            {
                problems.Add(("signatories", $"Keep to {PrintTemplate.MaxSignatories} signatories."));
            }

            foreach (var signatory in signatories)
            {
                if (signatory is null || string.IsNullOrWhiteSpace(signatory.Label))
                {
                    problems.Add(("signatories", "Give each signatory a label, such as \"Authorised signatory\"."));
                    continue;
                }

                TextProblem(problems, "signatories", signatory.Label, PrintTemplate.MaxSignatoryLabelLength, "A signatory's label", lineBreaks: false);
                TextProblem(problems, "signatories", signatory.Name, PrintTemplate.MaxSignatoryTextLength, "A signatory's name", lineBreaks: false);
                TextProblem(problems, "signatories", signatory.Designation, PrintTemplate.MaxSignatoryTextLength, "A signatory's designation", lineBreaks: false);
            }
        }

        if (template.Copies is < 1 or > PrintTemplate.MaxCopies)
        {
            problems.Add(("copies", $"Print between 1 and {PrintTemplate.MaxCopies} copies."));
        }
        else if (definition.StatutoryCopies == StatutoryCopies.Services && template.Copies > 2)
        {
            problems.Add(("copies", "A tax invoice for services is made in duplicate: print 1 or 2 copies."));
        }

        if (template.CopyLabels is { } labels)
        {
            if (definition.StatutoryCopies != StatutoryCopies.None && labels.Count > 0)
            {
                problems.Add(("copyLabels", "The law names the copies of these documents; their labels cannot be changed."));
            }
            else if (labels.Count > PrintTemplate.MaxCopies)
            {
                problems.Add(("copyLabels", $"Keep to {PrintTemplate.MaxCopies} copy labels."));
            }

            foreach (var label in labels)
            {
                TextProblem(problems, "copyLabels", label, PrintTemplate.MaxCopyLabelLength, "A copy label", lineBreaks: false);
            }
        }

        TextProblem(problems, "reprintWatermark", template.ReprintWatermark, PrintTemplate.MaxWatermarkLength, "The reprint mark", lineBreaks: false);
        if (template.ReprintWatermark is { } mark && mark.Contains("ORIGINAL", StringComparison.OrdinalIgnoreCase))
        {
            problems.Add(("reprintWatermark", "A reprint must not say it is the original."));
        }

        return problems;
    }

    /// <summary>
    /// The template as documents use it: within the limits, the blank spaces only on pre-printed paper, texts trimmed (null
    /// when empty), a paper the document cannot use dropped, statutory sections never hidden, and lists cut to their
    /// limits. A value set by hand that breaks a rule prints as near to it as the rules allow, never as a broken document.
    /// </summary>
    public static PrintTemplate Normalize(PrintTemplateDefinition definition, PrintTemplate template)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(template);
        var letterhead = Enum.IsDefined(template.Letterhead) ? template.Letterhead : PrintLetterhead.Printed;
        if (letterhead == PrintLetterhead.Preprinted && !definition.AllowsPreprinted)
        {
            letterhead = PrintLetterhead.Printed;
        }

        var preprinted = letterhead == PrintLetterhead.Preprinted;
        var paper = template.Paper is { } chosen && definition.Papers.Contains(chosen) ? chosen : (DocumentPageSize?)null;
        var maxCopies = definition.StatutoryCopies == StatutoryCopies.Services ? 2 : PrintTemplate.MaxCopies;
        var statutory = definition.Sections.Where(s => s.Statutory).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var optional = definition.Sections.Where(s => !s.Statutory).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var watermark = Text(template.ReprintWatermark, PrintTemplate.MaxWatermarkLength, lineBreaks: false);
        return template with
        {
            Letterhead = letterhead,
            TopSpaceMm = preprinted ? Math.Clamp(template.TopSpaceMm, 0, PrintTemplate.MaxSpaceMm) : 0,
            BottomSpaceMm = preprinted ? Math.Clamp(template.BottomSpaceMm, 0, PrintTemplate.MaxSpaceMm) : 0,
            ClosingNote = Text(template.ClosingNote, PrintTemplate.MaxClosingNoteLength, lineBreaks: true),
            Paper = paper,
            Landscape = paper == DocumentPageSize.Receipt80 ? null : template.Landscape,
            MarginTopMm = Margin(template.MarginTopMm),
            MarginSideMm = Margin(template.MarginSideMm),
            MarginBottomMm = Margin(template.MarginBottomMm),
            HeaderLines = List(template.HeaderLines?.Select(l => Text(l, PrintTemplate.MaxHeaderLineLength, lineBreaks: false)), PrintTemplate.MaxHeaderLines),
            FooterText = Text(template.FooterText, PrintTemplate.MaxFooterTextLength, lineBreaks: false),
            BaseFontSizePt = template.BaseFontSizePt is { } size ? Math.Clamp(size, PrintTemplate.MinFontSizePt, PrintTemplate.MaxFontSizePt) : null,
            HiddenSections = List(template.HiddenSections?.Where(s => s is not null && optional.Contains(s) && !statutory.Contains(s)).Distinct(StringComparer.Ordinal), int.MaxValue),
            Signatories = Signatories(template.Signatories),
            CopyLabels = definition.StatutoryCopies == StatutoryCopies.None
                ? List(template.CopyLabels?.Select(l => Text(l, PrintTemplate.MaxCopyLabelLength, lineBreaks: false)), PrintTemplate.MaxCopies)
                : null,
            Copies = Math.Clamp(template.Copies, 1, maxCopies),
            ReprintWatermark = watermark is not null && watermark.Contains("ORIGINAL", StringComparison.OrdinalIgnoreCase) ? null : watermark,
        };
    }

    /// <summary>The template read from its stored JSON within the rules; the defaults when it is not a template at all.</summary>
    public static PrintTemplate Read(PrintTemplateDefinition definition, string? json)
    {
        ArgumentNullException.ThrowIfNull(definition);
        PrintTemplate? stored = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                stored = JsonSerializer.Deserialize<PrintTemplate>(json, JsonOptions);
            }
            catch (JsonException)
            {
                // Set by hand in a shape that is not a template: the defaults print.
            }
        }

        return Normalize(definition, stored ?? PrintTemplate.Default);
    }

    /// <summary>The template as stored: JSON in words (<c>{"letterhead":"Preprinted",…}</c>).</summary>
    public static string Write(PrintTemplate template) => JsonSerializer.Serialize(template, JsonOptions);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static void TextProblem(List<(string, string)> problems, string field, string? text, int max, string what, bool lineBreaks)
    {
        if (text is null)
        {
            return;
        }

        if (text.Trim().Length > max)
        {
            problems.Add((field, $"Keep {what.ToLowerInvariant()} to {max} characters."));
        }
        else if (text.Any(c => char.IsControl(c) && !(lineBreaks && c is '\n' or '\r')))
        {
            problems.Add((field, lineBreaks ? $"{what} can hold text and line breaks only." : $"{what} can hold text only, on one line."));
        }
    }

    private static string? Text(string? text, int max, bool lineBreaks)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var kept = new string(trimmed.Where(c => !char.IsControl(c) || (lineBreaks && c is '\n')).Take(max).ToArray()).Trim();
        return kept.Length == 0 ? null : kept;
    }

    private static int? Margin(int? margin) => margin is { } value ? Math.Clamp(value, PrintTemplate.MinMarginMm, PrintTemplate.MaxMarginMm) : null;

    private static IReadOnlyList<string>? List(IEnumerable<string?>? items, int max)
    {
        var kept = items?.Where(i => i is not null).Select(i => i!).Take(max).ToList();
        return kept is { Count: > 0 } ? kept : null;
    }

    private static IReadOnlyList<TemplateSignatory>? Signatories(IReadOnlyList<TemplateSignatory>? signatories)
    {
        var kept = signatories?
            .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Label))
            .Select(s => new TemplateSignatory(
                Text(s.Label, PrintTemplate.MaxSignatoryLabelLength, lineBreaks: false)!,
                Text(s.Name, PrintTemplate.MaxSignatoryTextLength, lineBreaks: false),
                Text(s.Designation, PrintTemplate.MaxSignatoryTextLength, lineBreaks: false)))
            .Take(PrintTemplate.MaxSignatories)
            .ToList();
        return kept is { Count: > 0 } ? kept : null;
    }

    private static string Shorten(string? text) => text is null ? "" : text.Length > 40 ? text[..40] : text;
}

/// <summary>The template a document prints with.</summary>
public interface IPrintTemplates
{
    /// <summary>
    /// The template <paramref name="key"/> (a kind or a type) prints with at the facility: its default variant there,
    /// else its hospital-wide default, else (for a type) its kind's, else the defaults; always within the rules.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not in <see cref="PrintTemplateCatalog"/>.</exception>
    Task<PrintTemplate> GetAsync(string key, Guid? facilityId, CancellationToken cancellationToken);
}

/// <summary>
/// The templates as they were kept before they had variants and versions: the setting <c>print.{key}</c> of each kind,
/// hospital-wide or for one facility (the facility's own winning), within the rules. Read once, by the upgrade that makes
/// each of them the first version of its kind's default variant (<see cref="DocumentTemplateSeeder"/>).
/// </summary>
internal sealed class PrintTemplates(ISettingsService settings)
{
    public async Task<PrintTemplate> GetAsync(string key, Guid? facilityId, CancellationToken cancellationToken)
    {
        var definition = PrintTemplateCatalog.Find(key) ?? throw new ArgumentException($"There is no print template '{key}'.", nameof(key));
        PrintTemplate? stored;
        try
        {
            stored = await settings.GetAsync<PrintTemplate>(PrintTemplateCatalog.SettingKey(key), facilityId, cancellationToken);
        }
        catch (JsonException)
        {
            // Set by hand in Administration › Settings in a shape that is not a template: the defaults print.
            stored = null;
        }

        return PrintTemplateRules.Normalize(definition, stored ?? PrintTemplate.Default);
    }
}
