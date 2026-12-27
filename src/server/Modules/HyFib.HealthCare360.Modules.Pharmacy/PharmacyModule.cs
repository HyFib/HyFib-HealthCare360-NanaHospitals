using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Adr;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Dashboard;
using HyFib.HealthCare360.Modules.Pharmacy.Features.GstRegistration;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Ndps;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Refills;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Registers;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Platform.Numbering;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HyFib.HealthCare360.Modules.Pharmacy;

public static class PharmacyPermissions
{
    public const string QueueRead = "pharmacy.queue.read";
    public const string Dispense = "pharmacy.dispense";
    public const string Sales = "pharmacy.sales";
    public const string Returns = "pharmacy.returns";
    public const string IpIssue = "pharmacy.ip.issue";

    /// <summary>
    /// Ask for a cash refund at the IP pharmacy counter of medicine returned from the ward that the patient was billed for
    /// and paid.
    /// </summary>
    public const string IpReturnRefund = "pharmacy.ip.refund";

    /// <summary>
    /// Approve a cash refund at the IP pharmacy counter that a pharmacist asked for. The hospital wants only its
    /// administrator to (Nana Hospitals, 22 Dec 2026).
    /// </summary>
    public const string IpReturnRefundApprove = "pharmacy.ip.refund.approve";

    /// <summary>Nurses raise ward indents for their admitted patients.</summary>
    public const string IpIndent = "pharmacy.ip.indent";

    public const string Registers = "pharmacy.registers";
    public const string Refills = "pharmacy.refills";

    /// <summary>Count the NDPS drugs at a change of shift, and witness another's count.</summary>
    public const string NdpsCount = "pharmacy.ndps.count";

    /// <summary>Report a suspected adverse drug reaction (PvPI), and correct one's own report until it is sent.</summary>
    public const string AdrReport = "pharmacy.adr.report";

    /// <summary>Pharmacovigilance: every report, the causality assessment and sending it to the ADR monitoring centre.</summary>
    public const string AdrManage = "pharmacy.adr.manage";

    /// <summary>
    /// Billing's permission to approve refunds, credit notes and write-offs (accountants and hospital administrators by
    /// default). It approves the pharmacy's cancellations and the returns that pay money out or write stock off too, so
    /// every refund waits in one inbox for the same people. Named here because the pharmacy does not reference Billing.
    /// </summary>
    public const string RefundsApprove = "billing.refunds.approve";

    /// <summary>Set the pharmacy's own GST registration: its GSTIN, legal name and the day it sells under it from.</summary>
    public const string GstConfigure = "pharmacy.gst.configure";

    /// <summary>Record medical camps and issue medicines to them free of cost, take back what comes home unused, and close them.</summary>
    public const string Camps = "pharmacy.camps";

    /// <summary>
    /// Record the people seen at a medical camp: name, age, phone numbers and vital signs. The administration alone, by default.
    /// A permission of its own, so a hospital can give a role the entering alone: it opens nobody's record, and of the camps it
    /// shows only which are open, to choose one.
    /// </summary>
    public const string CampRecordsEnter = "camps.records.enter";

    /// <summary>
    /// See the people recorded at every camp, search them, correct them and upload them from the hospital's Excel format. The
    /// administration alone, by default.
    /// </summary>
    public const string CampRecordsManage = "camps.records.manage";

    /// <summary>Anyone working a pharmacy counter (stock pickers, queue, batch lists).</summary>
    internal static readonly string[] CounterStaff = [QueueRead, Dispense, Sales, IpIssue];

    private static readonly string[] Pharmacy = [SystemRoles.Pharmacist, SystemRoles.HospitalAdmin];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(QueueRead, "Pharmacy", "View the e-prescription queue and pharmacy stock", Pharmacy),
        new(Dispense, "Pharmacy", "Dispense prescriptions (FEFO batches, substitution, counselling)", Pharmacy),
        new(Sales, "Pharmacy", "Counter sales, GST invoices and collection of dues", Pharmacy),
        new(Returns, "Pharmacy", "Sales returns and same-day invoice cancellation (a cancellation, and a return paying money out or writing stock off, waits for someone who approves refunds)", Pharmacy),
        new(IpIssue, "Pharmacy", "Issue medicines to admitted patients, accept ward returns, and approve another pharmacist's ward return not restocked", Pharmacy),
        new(IpReturnRefund, "Pharmacy", "Ask for a cash refund at the IP pharmacy counter of paid medicine returned from the ward", Pharmacy),
        new(IpReturnRefundApprove, "Pharmacy", "Approve a cash refund at the IP pharmacy counter that a pharmacist asked for", [SystemRoles.HospitalAdmin]),
        new(IpIndent, "Pharmacy", "Raise ward indents for admitted patients", [.. Pharmacy, SystemRoles.Nurse]),
        new(Registers, "Pharmacy", "View and export the Schedule H/H1/X and narcotic registers", Pharmacy),
        new(Refills, "Pharmacy", "Authorise, approve and reject prescription refills", Pharmacy),
        new(NdpsCount, "Pharmacy", "Count the narcotic drugs at a change of shift, and witness another's count",
            [SystemRoles.Pharmacist, SystemRoles.Nurse]),
        new(AdrReport, "Pharmacy", "Report suspected adverse drug reactions (PvPI)", [SystemRoles.Pharmacist, SystemRoles.Doctor, SystemRoles.Nurse]),
        new(AdrManage, "Pharmacy", "Pharmacovigilance: assess suspected adverse drug reactions and send them to the ADR monitoring centre",
            [SystemRoles.Pharmacist, SystemRoles.QualityManager, SystemRoles.HospitalAdmin]),
        new(Camps, "Pharmacy", "Record medical camps, issue medicines to them free of cost (no bill) and take back what comes back unused", Pharmacy),
        new(CampRecordsEnter, "Camp records", "Record the people seen at medical camps (name, age, phone numbers, vital signs), without opening those already saved",
            [SystemRoles.HospitalAdmin]),
        new(CampRecordsManage, "Camp records", "See, search, correct and upload from Excel the people recorded at medical camps, with their phone numbers and vital signs", [SystemRoles.HospitalAdmin]),
        new(GstConfigure, "Pharmacy", "Set the pharmacy's own GSTIN, its legal name and the day the pharmacy bills under it from", [SystemRoles.HospitalAdmin]),
    ];
}

/// <summary>OP and IP pharmacy: e-prescription queue, dispensing, counter sales, returns, refills and controlled-drug registers (SRS PH-01..06).</summary>
public sealed class PharmacyModule : IModule
{
    public string Name => "pharmacy";

    public IEnumerable<PermissionDefinition> Permissions => PharmacyPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => PharmacyNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        PharmacyRealtimeTopics.Register(services);
        services.AddScoped<DispensingService>();

        // The pharmacy and the pharmacy bill of an out-patient visit's journey (SRS OPW-05, OPW-06).
        services.AddScoped<IOutpatientJourneySource, PharmacyJourneySource>();

        // Pharmacy sales written on paper during a downtime take their numbers from the invoice series, reserved ahead in
        // blocks (the Patients module issues, prints and checks them like the visit, bill and receipt numbers).
        services.AddSingleton(new DowntimeNumberSeries(DowntimeNumberKind.PharmacySale, PharmacyNumberSeries.Invoice, BackEntryRecord.PharmacySale, "pharmacy sale"));
        services.AddScoped<IDowntimeSeriesChoice, PharmacyDowntimeSeries>();
        services.AddScoped<SaleAdjustmentService>();
        services.AddScoped<InpatientPharmacyService>();
        services.AddScoped<IpReturnRefundService>();
        services.AddScoped<IDischargeHoldSource, MedicineReturnDischargeHolds>();
        services.TryAddScoped<IAntimicrobialStewardship, NoAntimicrobialStewardship>();
        services.AddScoped<ControlledDrugRegisterService>();
        services.AddScoped<RefillService>();
        services.AddScoped<NdpsService>();
        services.AddScoped<AdrService>();
        services.AddScoped<AdrAccess>();
        services.AddScoped<MedicalCampService>();
        services.AddScoped<CampVisitorService>();
        services.AddScoped<PharmacyRealtime>();

        // The pharmacy counter's day for Billing's Tally day book, summed and invoice by invoice (Billing reads them without
        // referencing this module).
        services.AddScoped<ICounterSalesSource, PharmacyDayBookSource>();
        services.AddScoped<ICounterInvoiceSource, PharmacyDayBookSource>();
        services.AddScoped<IEInvoiceSource, PharmacyEInvoiceSource>();
        services.AddScoped<IEInvoiceSource, PharmacyReturnEInvoiceSource>();
        services.AddScoped<IGstReturnSource, PharmacyGstReturnSource>();

        // The cash the counter takes, for the cash limit (s.269ST) that Billing's counters keep too.
        services.AddScoped<ICashReceiptSource, PharmacyCashReceipts>();
        services.Replace(ServiceDescriptor.Scoped<ICounterCreditSource, CounterCreditSource>());
        services.AddHostedService<RefillReminderJob>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        QueueEndpoints.Map(endpoints);
        SaleEndpoints.Map(endpoints);
        InpatientEndpoints.Map(endpoints);
        RegisterEndpoints.Map(endpoints);
        RecallTraceEndpoints.Map(endpoints);
        NdpsEndpoints.Map(endpoints);
        AdrEndpoints.Map(endpoints);
        RefillEndpoints.Map(endpoints);
        DashboardEndpoints.Map(endpoints);
        GstRegistrationEndpoints.Map(endpoints);
        CampEndpoints.Map(endpoints);
        CampRecordEndpoints.Map(endpoints);
    }
}
