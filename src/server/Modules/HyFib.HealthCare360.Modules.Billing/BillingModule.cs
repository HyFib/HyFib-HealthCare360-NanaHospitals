using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.DoctorFees;
using HyFib.HealthCare360.Modules.Billing.Features.EInvoices;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Features.Hbp;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Billing.Features.Packages;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Portal;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Features.Tally;
using HyFib.HealthCare360.Modules.Billing.Features.Tariffs;
using HyFib.HealthCare360.Modules.Billing.Features.VisitPayer;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Billing.Services.EventHandlers;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace HyFib.HealthCare360.Modules.Billing;

/// <summary>
/// Tariffs, charge capture, OP/IP billing, payments (counter, POS, payment gateway), cashier shifts, insurance/TPA,
/// claim coding, doctor fee accounting and the Tally day book (SRS MB-01..06, OPB-01..07, IPB-01..08, INS-01..07,
/// DFA-01..05, INT-PG/INT-POS/INT-TALLY). Implements the Platform billing contracts other modules depend on.
/// </summary>
public sealed class BillingModule : IModule
{
    public string Name => "billing";

    public IEnumerable<PermissionDefinition> Permissions => BillingPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => BillingNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<BillParticularsSource>();
        services.AddScoped<TariffService>();
        services.AddScoped<TariffApprovals>();
        services.AddScoped<PayerApprovals>();
        services.AddScoped<StayPlanApprovals>();
        services.AddScoped<VisitPayerChanges>();
        services.AddScoped<PackageApprovals>();
        services.AddScoped<PackageChoiceApprovals>();
        services.AddScoped<ShareRuleApprovals>();
        services.AddScoped<NonPayableApprovals>();
        services.AddScoped<RateListService>();
        services.AddSingleton<PublicRateListPdf>();
        services.AddScoped<ChargeService>();

        // The consultation bill of an out-patient visit's journey (SRS OPW-06).
        services.AddScoped<IOutpatientJourneySource, BillingJourneySource>();
        services.AddScoped<ChargeRefusals>();
        services.AddScoped<IHealthWarningSource, ChargeRefusalWarnings>();
        services.AddScoped<PayerCoverageService>();
        services.AddScoped<BillService>();
        services.AddScoped<DiscountService>();
        services.AddScoped<ReceiptService>();
        services.AddSingleton(new DowntimeNumberSeries(DowntimeNumberKind.OpBill, BillingNumberSeries.OpBill, BackEntryRecord.Bill, "OP bill"));
        services.AddSingleton(new DowntimeNumberSeries(DowntimeNumberKind.IpBill, BillingNumberSeries.IpBill, BackEntryRecord.Bill, "IP bill"));
        services.AddSingleton(new DowntimeNumberSeries(DowntimeNumberKind.Receipt, BillingNumberSeries.Receipt, BackEntryRecord.Receipt, "receipt"));
        services.AddScoped<RefundService>();
        services.AddScoped<ReversalService>();
        services.AddScoped<AdvanceService>();
        services.AddScoped<ShiftService>();
        services.AddScoped<PosService>();
        services.AddScoped<CounterTerminalService>();
        services.AddScoped<PaymentGatewayService>();
        services.AddScoped<IpBillingService>();
        services.AddScoped<ProvisionalBillService>();
        services.AddScoped<PolicyService>();
        services.AddScoped<InsuranceCodeCheck>();
        services.AddScoped<PreAuthService>();
        services.AddScoped<ClaimService>();
        services.AddScoped<DoctorFeeService>();
        services.AddScoped<DoctorTaxService>();
        services.AddScoped<TallyService>();
        services.AddScoped<LateEntryQueue>();
        services.AddScoped<EInvoiceService>();
        services.AddScoped<IEInvoiceSource, BillEInvoiceSource>();
        services.AddScoped<IEInvoiceSource, CreditNoteEInvoiceSource>();
        services.AddScoped<IEInvoiceSource, DebitNoteEInvoiceSource>();
        services.AddScoped<DebitNoteService>();
        services.AddScoped<ReturnCreditService>();
        services.AddScoped<GstReturnService>();
        services.AddScoped<GstFilingService>();
        services.AddScoped<IGstReturnSource, BillingGstReturnSource>();
        services.AddScoped<IEInvoiceRegister, EInvoiceRegisterLookup>();
        services.AddScoped<IEInvoiceQueue, EInvoiceQueue>();
        services.AddScoped<ICashReceiptSource, BillingCashReceipts>();
        services.AddScoped<TallyReconciliationService>();

        // Gateway reconciliation (INT-PG): settlements, exceptions, follow-up of payments and refunds.
        services.AddScoped<TallyCorrections>();
        services.AddScoped<GatewayDiscrepancyService>();
        services.AddScoped<GatewayDiscrepancyActions>();
        services.AddScoped<GatewaySettlementService>();
        services.AddScoped<GatewayRefundTracker>();
        services.AddScoped<PrepaymentChecker>();
        services.AddScoped<GatewayReconciliationRunner>();
        services.AddScoped<PosRecheckRunner>();
        services.AddScoped<GatewayWebhookLog>();
        services.AddScoped<PosSettlementService>();
        services.AddScoped<PaymentDisputeService>();
        services.AddScoped<HbpService>();
        services.AddScoped<BillSharing>();
        services.AddScoped<AdvanceMessageService>();
        services.AddScoped<INotificationDocumentSource, BillDocumentSource>();

        // Replace the Platform's "billing not installed" fallbacks; ChargeService is shared so a request has one unit of work.
        services.Replace(ServiceDescriptor.Scoped<IChargePoster>(sp => sp.GetRequiredService<ChargeService>()));
        services.Replace(ServiceDescriptor.Scoped<IBillingStatusProvider, BillingStatusProvider>());
        services.Replace(ServiceDescriptor.Scoped<IPayerDirectory, PayerDirectory>());
        services.Replace(ServiceDescriptor.Scoped<IStayCoverSource, StayCoverSource>());
        services.Replace(ServiceDescriptor.Scoped<IReturnRefunds, ReturnRefundService>());
        services.Replace(ServiceDescriptor.Scoped<ICounterTerminal>(sp => sp.GetRequiredService<CounterTerminalService>()));

        services.AddHostedService<TallyDayBookScheduler>();
        services.AddHostedService<EInvoiceReminderJob>();
        services.AddHostedService<AdvanceMessageReminderJob>();
        services.AddHostedService<GatewayReconciliationJob>();
        services.AddHostedService<PosRecheckJob>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        TariffEndpoints.Map(endpoints);
        RateListEndpoints.Map(endpoints);
        PublicRateListEndpoints.Map(endpoints);
        PackageEndpoints.Map(endpoints);
        HbpEndpoints.Map(endpoints);
        ChargeEndpoints.Map(endpoints);
        BillEndpoints.Map(endpoints);
        DiscountEndpoints.Map(endpoints);
        PaymentEndpoints.Map(endpoints);
        GatewayEndpoints.Map(endpoints);
        ReconciliationEndpoints.Map(endpoints);
        PosSettlementEndpoints.Map(endpoints);
        PaymentDisputeEndpoints.Map(endpoints);
        ShiftEndpoints.Map(endpoints);
        IpEndpoints.Map(endpoints);
        IpAdvanceEndpoints.Map(endpoints);
        IpAdvanceMessageEndpoints.Map(endpoints);
        PayerEndpoints.Map(endpoints);
        PreAuthEndpoints.Map(endpoints);
        VisitPayerEndpoints.Map(endpoints);
        ClaimEndpoints.Map(endpoints);
        DoctorFeeEndpoints.Map(endpoints);
        TallyEndpoints.Map(endpoints);
        EInvoiceEndpoints.Map(endpoints);
        GstReturnEndpoints.Map(endpoints);
        PortalBillEndpoints.Map(endpoints);
        PortalReceiptEndpoints.Map(endpoints);
        PortalPaymentEndpoints.Map(endpoints);
    }
}
