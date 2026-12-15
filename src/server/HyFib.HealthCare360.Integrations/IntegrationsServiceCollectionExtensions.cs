using HyFib.HealthCare360.Integrations.Aadhaar;
using HyFib.HealthCare360.Integrations.Biometric;
using HyFib.HealthCare360.Integrations.Email;
using HyFib.HealthCare360.Integrations.Features.Admin;
using HyFib.HealthCare360.Integrations.Features.Labels;
using HyFib.HealthCare360.Integrations.Features.Webhooks;
using HyFib.HealthCare360.Integrations.Icd;
using HyFib.HealthCare360.Integrations.Irp;
using HyFib.HealthCare360.Integrations.Labels;
using HyFib.HealthCare360.Integrations.Laboratory;
using HyFib.HealthCare360.Integrations.Laboratory.Orders;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Integrations.Laboratory.Relay;
using HyFib.HealthCare360.Integrations.Features.LabConnections;
using HyFib.HealthCare360.Integrations.Pacs;
using HyFib.HealthCare360.Integrations.Pacs.Worklist;
using HyFib.HealthCare360.Integrations.Payments;
using HyFib.HealthCare360.Integrations.Pdf;
using HyFib.HealthCare360.Integrations.Pos;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Integrations.Simulator;
using HyFib.HealthCare360.Integrations.Sms;
using HyFib.HealthCare360.Integrations.Tally;
using HyFib.HealthCare360.Integrations.WhatsApp;
using HyFib.HealthCare360.Integrations.WhatsApp.Web;

namespace HyFib.HealthCare360.Integrations;

/// <summary>
/// Registers every adapter. Platform contracts are added with plain <c>Add*</c>: the platform registers its
/// "unconfigured" channel fallbacks with <c>TryAdd*</c> after the modules, so these win. Each contract resolves to a
/// router that picks the facility's configured provider on every call.
/// </summary>
internal static class IntegrationsServiceCollectionExtensions
{
    // Cloud APIs answer in seconds, and the outbox gives a delivery handler 30 s in total, so calls give up well before. A
    // connection that does not open within 5 s (IntegrationHttp.ConnectTimeout) fails sooner still: on an internet link
    // that drops packets, an SMS fails in 5 s rather than 15, and three such failures in a row let its provider cool down
    // in the outbox (OutboxCoolDowns) while the other providers, and every alert inside the hospital, carry on.
    private static readonly TimeSpan CloudAttempt = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CloudTotal = TimeSpan.FromSeconds(20);

    // Tally imports large voucher batches slowly on the accounts PC, but a post attempt runs as an outbox message with
    // 30 s in all, and stops calling Tally after 24 s (TallyService.CallDeadline): one call must fit well inside that.
    private static readonly TimeSpan TallyTimeout = TimeSpan.FromSeconds(20);

    // Sending a DICOM file to the PACS (STOW-RS) moves up to 25 MB, so it gets longer than a search, which must fail fast.
    private static readonly TimeSpan PacsStowTimeout = TimeSpan.FromMinutes(2);

    // An Aadhaar authentication waits on UIDAI through the ASA while the person stands at the counter.
    private static readonly TimeSpan AadhaarTimeout = TimeSpan.FromSeconds(60);

    public static IServiceCollection AddIntegrations(this IServiceCollection services)
    {
        services.AddScoped<IntegrationSettingsReader>();
        services.AddScoped<SimulatorInbox>();

        AddMessaging(services);
        AddPayments(services);
        AddAccountingAndImaging(services);
        AddLaboratory(services);

        services.AddSingleton<ILabelPrinterService, LabelPrinterService>();
        services.AddScoped<LabelJobs>();
        services.AddSingleton<IPdfRenderer, EdgePdfRenderer>();
        services.AddScoped<NotificationLogUpdater>();
        services.AddScoped<WhatsAppInboundStore>();
        services.AddScoped<IntegrationStatusService>();
        services.AddScoped<IIntegrationHealthSource, IntegrationHealthSource>();
        services.AddScoped<IntegrationTestService>();
        return services;
    }

    private static void AddMessaging(IServiceCollection services)
    {
        services.AddIntegrationHttpClient<Msg91SmsProvider>(CloudAttempt, CloudTotal);
        services.AddIntegrationHttpClient<TwilioSmsProvider>(CloudAttempt, CloudTotal);
        services.AddIntegrationHttpClient<GenericHttpSmsProvider>(CloudAttempt, CloudTotal);
        services.AddScoped<ISmsProvider>(sp => sp.GetRequiredService<Msg91SmsProvider>());
        services.AddScoped<ISmsProvider>(sp => sp.GetRequiredService<TwilioSmsProvider>());
        services.AddScoped<ISmsProvider>(sp => sp.GetRequiredService<GenericHttpSmsProvider>());
        services.AddScoped<ISmsProvider, SimulatorSmsProvider>();
        services.AddScoped<ISmsTemplateCatalog, SmsTemplateCatalog>();
        services.AddScoped<ISmsSender, SmsRouter>();

        services.AddIntegrationHttpClient<MetaWhatsAppProvider>(CloudAttempt, CloudTotal);
        services.AddScoped<IWhatsAppProvider>(sp => sp.GetRequiredService<MetaWhatsAppProvider>());
        services.AddScoped<IWhatsAppProvider, SimulatorWhatsAppProvider>();
        services.AddScoped<IWhatsAppSender, WhatsAppRouter>();
        AddWhatsAppWeb(services);

        services.AddScoped<IEmailProvider, SmtpEmailProvider>();
        services.AddScoped<IEmailProvider, SimulatorEmailProvider>();
        services.AddScoped<IEmailSender, EmailRouter>();
    }

    /// <summary>
    /// The WhatsApp Web provider (WAW-01): its session runs as a job, on the server that runs the background jobs; its
    /// ledger and state live in the database, so every server can show them.
    /// </summary>
    private static void AddWhatsAppWeb(IServiceCollection services)
    {
        services.AddOptions<WhatsAppWebOptions>().BindConfiguration(WhatsAppWebOptions.SectionName);
        services.AddSingleton<WhatsAppWebSession>();
        services.AddSingleton<IWhatsAppWebSession>(sp => sp.GetRequiredService<WhatsAppWebSession>());
        services.AddSingleton<IWhatsAppWebLedger, WhatsAppWebLedger>();
        services.AddSingleton<WhatsAppWebStatusBoard>();
        services.AddScoped<IWhatsAppWebAcknowledgements, WhatsAppWebAcknowledgements>();
        services.AddScoped<WhatsAppWebCommands>();
        services.AddScoped<WhatsAppWebSender>();
        services.AddScoped<IWhatsAppProvider, WhatsAppWebProvider>();
        services.AddScoped<IHealthWarningSource, WhatsAppWebHealthWarnings>();
        services.AddHostedService<WhatsAppWebHost>();
    }

    private static void AddPayments(IServiceCollection services)
    {
        services.AddSingleton<SimulatorSigningKey>();
        services.AddIntegrationHttpClient<RazorpayGateway>(CloudAttempt, CloudTotal);
        services.AddScoped<IPaymentProvider>(sp => sp.GetRequiredService<RazorpayGateway>());
        services.AddIntegrationHttpClient<CashfreeGateway>(CloudAttempt, CloudTotal);
        services.AddScoped<IPaymentProvider>(sp => sp.GetRequiredService<CashfreeGateway>());
        services.AddScoped<IPaymentProvider, SimulatorPaymentGateway>();
        services.AddScoped<IPaymentGateway, PaymentGatewayRouter>();

        services.AddIntegrationHttpClient<PineLabsPosTerminal>(CloudAttempt, CloudTotal);
        services.AddScoped<IPosProvider>(sp => sp.GetRequiredService<PineLabsPosTerminal>());
        services.AddScoped<IPosProvider, SimulatorPosTerminal>();
        services.AddScoped<IPosTerminal, PosTerminalRouter>();

        services.AddScoped<IAttendanceTerminalProvider, ZkTecoTerminal>();
        services.AddScoped<IAttendanceTerminalProvider, SimulatorAttendanceTerminal>();
        services.AddScoped<IAttendanceTerminalClient, AttendanceTerminalRouter>();

        // The provider gives UIDAI the facility's own time limit (5 to 60 s); this is only the backstop.
        services.AddIntegrationHttpClient<UidaiAadhaarAuthenticator>(AadhaarTimeout, AadhaarTimeout);
        services.AddScoped<IAadhaarAuthProvider>(sp => sp.GetRequiredService<UidaiAadhaarAuthenticator>());
        services.AddScoped<IAadhaarAuthProvider, SimulatorAadhaarAuthenticator>();
        services.AddScoped<IAadhaarAuthenticator, AadhaarAuthRouter>();
    }

    private static void AddAccountingAndImaging(IServiceCollection services)
    {
        services.AddIntegrationHttpClient<TallyPrimeExporter>(TallyTimeout, TallyTimeout);
        services.AddScoped<IAccountingProvider>(sp => sp.GetRequiredService<TallyPrimeExporter>());
        services.AddScoped<SimulatedTallyCompany>();
        services.AddScoped<IAccountingProvider, SimulatorAccountingExporter>();
        services.AddScoped<IAccountingExporter, AccountingExporterRouter>();

        services.AddIntegrationHttpClient<DicomWebPacsProvider>(CloudAttempt, CloudTotal);
        services.AddIntegrationHttpClient<PacsStowHttp>(PacsStowTimeout, PacsStowTimeout);
        services.AddScoped<IPacsProvider>(sp => sp.GetRequiredService<DicomWebPacsProvider>());
        services.AddScoped<IPacsProvider, SimulatorPacsProvider>();
        services.AddScoped<IPacsClient, PacsClientRouter>();
        services.AddModalityWorklist();

        services.AddSingleton<IcdTokenCache>();
        services.AddSingleton<IcdSearchCache>();
        services.AddIntegrationHttpClient<WhoIcdApiClient>(CloudAttempt, CloudTotal);
        services.AddScoped<IIcdLookup, IcdLookupRouter>();

        services.AddSingleton<SimulatorIrpLedger>();
        services.AddIntegrationHttpClient<NicIrpClient>(CloudAttempt, CloudTotal);
        services.AddScoped<IIrpProvider>(sp => sp.GetRequiredService<NicIrpClient>());
        services.AddScoped<IIrpProvider, SimulatorIrp>();
        services.AddScoped<IInvoiceRegistrationPortal, IrpRouter>();
    }

    private static void AddLaboratory(IServiceCollection services)
    {
        services.AddScoped<LabTrainingAnalyser>();
        services.AddSingleton<LabGatewayState>();
        services.AddSingleton<ILabMessageProcessor, LabMessageProcessor>();
        // Messages an analyser was told were received and the LIS could not store, kept until they are.
        services.AddSingleton<LabMessageSpool>();
        services.AddScoped<IHealthWarningSource, LabMessageSpoolWarnings>();
        // Analyser connections authenticate the device before a message is read (mutual TLS uses the LAN certificate).
        services.AddSingleton(sp => new Laboratory.Devices.LabDeviceGate(
            sp.GetRequiredService<IServiceScopeFactory>(),
            () => sp.GetService<HyFib.HealthCare360.Platform.Networking.LanCertificateManager>()?.ServerCertificate,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<Laboratory.Devices.LabDeviceGate>>()));
        services.AddScoped<Laboratory.Devices.LabDeviceService>();
        services.AddHostedService<LabGatewayHostedService>();

        // Orders sent to analysers unasked, serial analysers relayed by lab agents, and their set-up in Lab setup.
        services.AddScoped<LabOrderQueue>();
        services.AddSingleton<LabRelayRegistry>();

        // With several servers, each one's part of the analysers' status, for the others to read.
        services.AddSingleton<LabStatusBoard>();
        services.AddHostedService<LabStatusSharing>();
        services.AddScoped<LabAgentAuthenticator>();
        services.AddScoped<LabConnectionService>();

        // Network analysers with no IP pinned, and devices refused on their ports, on System health (ASVS V13.2.1).
        services.AddScoped<IHealthWarningSource, LabConnectionHealthWarnings>();
    }
}
