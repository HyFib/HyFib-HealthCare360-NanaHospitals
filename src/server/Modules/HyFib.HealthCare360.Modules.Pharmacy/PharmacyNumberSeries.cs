using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.Pharmacy;

/// <summary>The numbers the Pharmacy module issues (administrators set their formats under Hospital setup).</summary>
public static class PharmacyNumberSeries
{
    public static NumberSeriesDefinition Invoice { get; } =
        new("pharmacy.invoice", "Pharmacy invoice", "Pharmacy", "{FAC}PH{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24) { GstDocument = true };

    /// <summary>
    /// The tax invoices the pharmacy issues under its own GSTIN: OP dispensing, counter sales and issues to the wards, one
    /// series of their own from the day its registration applies (rule 46: consecutive, and unique to the registration), so
    /// neither the numbers issued under the hospital's GSTIN nor the ward issues' go on in it.
    /// </summary>
    public static NumberSeriesDefinition TaxInvoice { get; } =
        new("pharmacy.tax_invoice", "Pharmacy tax invoice (own GSTIN)", "Pharmacy", "{FAC}PT{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24) { GstDocument = true };

    public static NumberSeriesDefinition SaleReturn { get; } =
        new("pharmacy.return", "Sale return", "Pharmacy", "{FAC}SR{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24) { GstDocument = true };

    public static NumberSeriesDefinition RefillRequest { get; } =
        new("pharmacy.refill", "Refill request", "Pharmacy", "{FAC}RF{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24);

    public static NumberSeriesDefinition WardIndent { get; } =
        new("pharmacy.ward_indent", "Ward indent", "Pharmacy", "{FAC}WI{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24);

    public static NumberSeriesDefinition WardIssue { get; } =
        new("pharmacy.ip_issue", "Ward issue", "Pharmacy", "{FAC}IPI{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24);

    public static NumberSeriesDefinition WardReturn { get; } =
        new("pharmacy.ward_return", "Ward return", "Pharmacy", "{FAC}WR{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24);

    /// <summary>A suspected adverse drug reaction report (PvPI).</summary>
    public static NumberSeriesDefinition AdrReport { get; } =
        new("pharmacy.adr", "Adverse drug reaction report", "Pharmacy", "{FAC}ADR{YY}{SEQ:5}", NumberResetPolicy.Yearly, MaxLength: 24);

    /// <summary>A medical camp the pharmacy gives medicines free of cost at.</summary>
    public static NumberSeriesDefinition MedicalCamp { get; } =
        new("pharmacy.camp", "Medical camp", "Pharmacy", "{FAC}MC{YY}{SEQ:4}", NumberResetPolicy.Yearly, MaxLength: 24);

    /// <summary>Medicines sent free of cost to a medical camp.</summary>
    public static NumberSeriesDefinition CampIssue { get; } =
        new("pharmacy.camp_issue", "Camp issue", "Pharmacy", "{FAC}CI{YY}{SEQ:6}", NumberResetPolicy.Yearly, MaxLength: 24);

    internal static IEnumerable<NumberSeriesDefinition> All { get; } = [Invoice, TaxInvoice, SaleReturn, RefillRequest, WardIndent, WardIssue, WardReturn, AdrReport, MedicalCamp, CampIssue];

    /// <summary>The series of an invoice at the counter issued by <paramref name="seller"/>; null is the hospital.</summary>
    internal static NumberSeriesDefinition InvoiceOf(PharmacySeller? seller) => seller is null ? Invoice : TaxInvoice;

    /// <summary>The series of an issue to a ward: the pharmacy's tax invoice under its own GSTIN, else part of the hospital's care.</summary>
    internal static NumberSeriesDefinition WardIssueOf(PharmacySeller? seller) => seller is null ? WardIssue : TaxInvoice;
}
