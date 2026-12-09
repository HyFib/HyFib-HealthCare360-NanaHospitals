using HyFib.HealthCare360.Platform.Features;

namespace HyFib.HealthCare360.ArchitectureTests;

public sealed partial class DepartmentSwitchTests
{
    /// <summary>How many groups wait for their switch: only ever fewer (<see cref="NotYetSwitched"/>).</summary>
    private const int StillToSwitch = 245;

    // ---------------------------------------------------------------- why a group stays on

    private const string HealthChecks = "The server's health checks: every workstation asks /health/live every 15 seconds.";

    private const string EventsHub =
        "Live updates for every screen. Each message is about a department's record, and only the screens that show it listen.";

    private const string TelehealthHub =
        "Every join checks video consultations for the consultation's facility (TelehealthHub, FeatureSwitchTests): guests and "
        + "patients connect without a facility, so a switch on the hub could read only the hospital-wide one.";

    private const string UnknownApiAddress = "The 404 for an API address that does not exist (ServerComposition).";

    private const string ClosingAConsultation =
        "Ending or cancelling a consultation that is open, so that it can be closed while video is off (FeatureSwitchTests). "
        + "The rest of the group is in a group of its own, under video consultations.";

    private const string SignIn = "Sign-in (MODULE-ROLLOUT-PLAN.md, section 3.2).";

    private const string SignInWithThePortals =
        SignIn + " The portal's own sign-in endpoints in it stop with the patient portal, each by itself (FeatureSwitchTests).";

    private const string Challenge =
        "The proof of work asked before a sign-in code is sent or feedback is taken from a QR poster: it gives nothing away, "
        + "and what it is asked for has its own switch.";

    private const string Desktop =
        "Sign-in from HC360 Desktop (section 3.2): enrolling a workstation, its heartbeat and the administrators' list.";

    private const string UsersAndRoles = "Users and roles (section 3.2).";

    private const string Masters = "Masters (section 3.2).";

    private const string NumberFormats = "Number formats (section 3.2).";

    private const string PrintTemplates = "Print templates (section 3.2).";

    private const string Printers =
        "Printers (section 3.2): labels for every department's printers, and changes to a workstation's printers and scanner.";

    private const string Approvals = "Approvals (section 3.2).";

    private const string AuditTrail = "The audit trail (section 3.2).";

    private const string Backups = "Backups (section 3.2).";

    private const string SystemHealth = "System health (section 3.2).";

    private const string PatientRegister = "The patient register (section 3.2).";

    private const string ConsentsAndDocuments = "The patient's consents and documents: the patient register and privacy (section 3.2).";

    private const string PrivacyUnderDpdp = "Privacy under the DPDP Act, which applies from the first patient record (section 3.2).";

    private const string HospitalSetup = "Hospital setup: every department's settings, the switches' among them.";

    private const string SettingsBeforeSignIn = "The settings the apps read before anyone signs in (FeatureSwitchTests).";

    private const string TheSwitches = "The Features screen: the switches themselves.";

    private const string DesktopUpdates = "HC360 Desktop's own updates, which every workstation takes, whatever its departments.";

    private const string Downtime =
        "The downtime kit, with the downtime UHIDs that section 3.2 keeps on: visit, bill and receipt numbers issued ahead for "
        + "paper, the forms pack, and the back-entry afterwards.";

    private const string Messaging =
        "Hospital setup: the SMS, WhatsApp and e-mail providers every department sends through, with their log and a test message.";

    private const string Documents =
        "Documents of every department, each kept under its module: the screens that show them have their own switches.";

    private const string Notifications = "Each user's notifications, and the message templates every department sends with.";

    private const string TaskLists = "The task lists every department's work lands in, by role (TSK-04).";

    private const string MessageCallbacks = "A provider's reports on messages already sent, whichever department sent them (FeatureSwitchTests).";

    private const string PaymentCallbacks =
        "The payment gateway's callbacks: money already taken is recorded, whatever is switched off (FeatureSwitchTests).";

    private const string QrCheck =
        "The QR code on a printed report or prescription: anyone can check it, whatever is switched off (FeatureSwitchTests).";

    /// <summary>
    /// Route groups that stay on whatever is switched off, each with why: what the rollout plan keeps on, what every
    /// department uses, and what is reached from outside by something sent or printed before.
    /// </summary>
    private static readonly Dictionary<string, string> AlwaysOn = new(StringComparer.Ordinal)
    {
        // Not a department
        ["- ANY /health/live"] = HealthChecks,
        ["- ANY /health/ready"] = HealthChecks,
        ["- ANY /hubs/events"] = EventsHub,
        ["- ANY /hubs/events/negotiate"] = EventsHub,
        ["- ANY /hubs/telehealth"] = TelehealthHub,
        ["- ANY /hubs/telehealth/negotiate"] = TelehealthHub,
        ["Server.ServerComposition ANY /api/{**rest}"] = UnknownApiAddress,
        ["VirtualCare.TelehealthEndpoints /api/v1/telehealth"] = ClosingAConsultation,

        // What MODULE-ROLLOUT-PLAN.md, section 3.2, keeps on
        ["Platform.AuthEndpoints /api/v1/auth"] = SignInWithThePortals,
        ["Platform.AuthEndpoints POST /api/v1/admin/sessions/end-all"] = SignIn,
        ["Platform.AntiAutomationEndpoints POST /api/v1/public/challenge"] = Challenge,
        ["Platform.DeviceEndpoints /api/v1/admin/devices"] = Desktop,
        ["Platform.DeviceEndpoints /api/v1/devices"] = Desktop,
        ["Platform.AccessAdminEndpoints /api/v1/admin/roles"] = UsersAndRoles,
        ["Platform.AccessAdminEndpoints /api/v1/admin/users"] = UsersAndRoles,
        ["Platform.AccessAdminEndpoints GET /api/v1/admin/permissions"] = UsersAndRoles,
        ["Platform.OrganizationEndpoints /api/v1/masters/lookups"] = Masters,
        ["Platform.OrganizationEndpoints+Platform.PractitionerHprEndpoints /api/v1/masters"] = Masters,
        ["Platform.NumberSeriesEndpoints /api/v1/admin/number-series"] = NumberFormats,
        ["Platform.DocumentTemplateEndpoints /api/v1/admin/document-templates"] = PrintTemplates,
        ["Platform.DocumentTemplateEndpoints GET /api/v1/print/templates/{type}"] = PrintTemplates,
        ["Platform.PrintTemplateEndpoints /api/v1/admin/print-templates"] = PrintTemplates,
        ["Platform.PrintTemplateEndpoints GET /api/v1/print/letterhead"] = PrintTemplates,
        ["Integrations.LabelEndpoints /api/v1/integrations/labels"] = Printers,
        ["Integrations.LabelEndpoints /api/v1/integrations/printers/changes"] = Printers,
        ["Integrations.LabelEndpoints /api/v1/integrations/scanners/changes"] = Printers,
        ["Platform.ApprovalEndpoints /api/v1/approvals"] = Approvals,
        ["Platform.AuditEndpoints /api/v1/admin/audit"] = AuditTrail,
        ["Platform.AuditRetentionEndpoints /api/v1/admin/audit/retention"] = AuditTrail,
        ["Platform.RecordHistoryEndpoints /api/v1/history"] = AuditTrail,
        ["Platform.BackupEndpoints /api/v1/admin/backups"] = Backups,
        ["Platform.BackupWitnessEndpoints GET /api/v1/admin/backups/synced"] = Backups,
        ["Platform.BackupWitnessEndpoints POST /api/v1/devices/backup-witness"] = Backups,
        ["Platform.HospitalCaEndpoints+Platform.SystemEndpoints /api/v1/system"] = SystemHealth,
        ["Platform.OutboxHoldEndpoints POST /api/v1/admin/system/outbox/release"] = SystemHealth,
        ["Platform.SystemEndpoints /api/v1/admin/system"] = SystemHealth,
        ["Patients.DowntimeUhidEndpoints /api/v1/patients/downtime-blocks"] = PatientRegister,
        ["Patients.IdentityCheckEndpoints /api/v1/patients"] = PatientRegister,
        ["Patients.PatientEndpoints /api/v1/patients"] = PatientRegister,
        ["Patients.PatientPhoneChangeEndpoints /api/v1/patients"] = PatientRegister,
        ["Patients.PatientPhoneVerificationEndpoints /api/v1/patients"] = PatientRegister,
        ["Patients.FrontOfficeEndpoints /api/v1/patients"] = ConsentsAndDocuments,
        ["Privacy.BreachEndpoints /api/v1/privacy/breaches"] = PrivacyUnderDpdp,
        ["Privacy.DpdpEndpoints /api/v1/privacy/consent-managers"] = PrivacyUnderDpdp,
        ["Privacy.DpdpEndpoints /api/v1/privacy/erasure-ledger"] = PrivacyUnderDpdp,
        ["Privacy.DpdpEndpoints /api/v1/privacy/patients/{patientId:guid}/guardian-consent"] = PrivacyUnderDpdp,
        ["Privacy.DpdpEndpoints /api/v1/privacy/sdf"] = PrivacyUnderDpdp,
        ["Privacy.DpdpEndpoints GET /api/v1/privacy/patients/{patientId:guid}/consent-artefacts"] = PrivacyUnderDpdp,
        ["Privacy.DpdpEndpoints POST /api/v1/consent-managers/{code}/events"] = PrivacyUnderDpdp,
        ["Privacy.DpdpEndpoints POST /api/v1/privacy/consent-artefacts/{id:guid}/withdraw"] = PrivacyUnderDpdp,
        ["Privacy.PrivacySettingsEndpoints /api/v1/privacy/settings"] = PrivacyUnderDpdp,
        ["Privacy.PrivacySettingsEndpoints GET /api/v1/public/privacy"] = PrivacyUnderDpdp,
        ["Privacy.RequestEndpoints /api/v1/privacy"] = PrivacyUnderDpdp,
        ["Privacy.RetentionEndpoints /api/v1/privacy/retention"] = PrivacyUnderDpdp,

        // What every department uses
        ["Platform.SettingsEndpoints /api/v1/admin/settings"] = HospitalSetup,
        ["Platform.SettingsEndpoints GET /api/v1/settings/public"] = SettingsBeforeSignIn,
        ["Platform.FeatureEndpoints /api/v1/admin/features"] = TheSwitches,
        ["Platform.DesktopUpdateEndpoints GET /api/v1/admin/devices/desktop-update"] = DesktopUpdates,
        ["Platform.DesktopUpdateEndpoints GET /api/v1/devices/desktop-update"] = DesktopUpdates,
        ["Platform.DesktopUpdateEndpoints GET /api/v1/devices/desktop-update/package"] = DesktopUpdates,
        ["Patients.DowntimeNumberEndpoints /api/v1/downtime/back-entry"] = Downtime,
        ["Patients.DowntimeNumberEndpoints /api/v1/downtime/number-blocks"] = Downtime,
        ["Patients.DowntimeNumberEndpoints /api/v1/downtime/pack"] = Downtime,
        ["Integrations.IntegrationAdminEndpoints /api/v1/admin/integrations"] = Messaging,
        ["Integrations.WhatsAppWebEndpoints /api/v1/admin/integrations/whatsapp-web"] = Messaging,
        ["Platform.FileEndpoints /api/v1/files"] = Documents,
        ["Platform.NotificationEndpoints /api/v1/admin"] = Notifications,
        ["Platform.NotificationEndpoints /api/v1/notifications"] = Notifications,
        ["Tasks.TaskEndpoints /api/v1/tasks"] = TaskLists,

        // Reached from outside, by what was sent or printed before (FeatureSwitchTests)
        ["Integrations.SmsWebhookEndpoints /api/v1/integrations/webhooks/sms"] = MessageCallbacks,
        ["Integrations.WhatsAppWebhookEndpoints /api/v1/integrations/webhooks/whatsapp"] = MessageCallbacks,
        ["Billing.GatewayEndpoints POST /api/v1/billing/webhooks/cashfree"] = PaymentCallbacks,
        ["Billing.GatewayEndpoints POST /api/v1/billing/webhooks/payment-gateway"] = PaymentCallbacks,
        ["Clinical.PrescriptionVerificationEndpoints GET /api/v1/public/prescriptions/verify/{token}"] = QrCheck,
        ["Clinical.PrescriptionVerificationEndpoints GET /api/v1/public/prescriptions/verify/{token}/signature.p7s"] = QrCheck,
        ["Diagnostics.ReportVerificationEndpoints GET /api/v1/cardiology/reports/verify/{code}"] = QrCheck,
        ["Diagnostics.ReportVerificationEndpoints GET /api/v1/lab/reports/verify/{code}"] = QrCheck,
        ["Diagnostics.ReportVerificationEndpoints GET /api/v1/radiology/reports/verify/{code}"] = QrCheck,
    };

    /// <summary>
    /// The baseline: route groups that belong to a department and are not under its switch yet, each with the switch it
    /// is to be put under. A group comes off the list when it gets its switch, and <see cref="StillToSwitch"/> goes down
    /// with it. A new group never goes here: it gets its switch, or a reason in <see cref="AlwaysOn"/>.
    /// </summary>
    private static readonly Dictionary<string, string> NotYetSwitched = new(StringComparer.Ordinal)
    {
        // Where patients are in the hospital: mapped by Analytics, but the front office's board
        // (modules/front-office/journeys.ts).
        ["Analytics.JourneyEndpoints GET /api/v1/journeys/in-hospital"] = FeatureKeys.FrontOffice,
        ["Analytics.JourneyEndpoints GET /api/v1/patients/{patientId:guid}/journey"] = FeatureKeys.FrontOffice,
        ["Patients.FrontOfficeEndpoints /api/v1/front-office"] = FeatureKeys.FrontOffice,
        ["Patients.QueueEndpoints /api/v1/queue"] = FeatureKeys.FrontOffice,
        ["Patients.VisitEndpoints /api/v1/visits"] = FeatureKeys.FrontOffice,
        ["Patients.VisitEndpoints GET /api/v1/patients/{patientId:guid}/payer"] = FeatureKeys.FrontOffice,
        ["Patients.VisitEndpoints GET /api/v1/patients/{patientId:guid}/visits"] = FeatureKeys.FrontOffice,

        ["Scheduling.AppointmentEndpoints /api/v1/scheduling/appointments"] = FeatureKeys.Appointments,
        ["Scheduling.AvailabilityEndpoints /api/v1/scheduling"] = FeatureKeys.Appointments,
        ["Scheduling.ScheduleEndpoints /api/v1/scheduling"] = FeatureKeys.Appointments,
        ["Scheduling.WaitlistEndpoints /api/v1/scheduling/waitlist"] = FeatureKeys.Appointments,

        ["Clinical.BookingEndpoints /api/v1/health-checkups"] = FeatureKeys.HealthCheckups,
        ["Clinical.PackageEndpoints /api/v1/health-checkups/packages"] = FeatureKeys.HealthCheckups,
        ["Diagnostics.HealthCheckupReportEndpoints /api/v1/health-checkups/bookings"] = FeatureKeys.HealthCheckups,

        ["SupplyChain.AdjustmentEndpoints /api/v1/inventory/adjustments"] = FeatureKeys.Stores,
        ["SupplyChain.AdjustmentEndpoints /api/v1/inventory/counts"] = FeatureKeys.Stores,
        ["SupplyChain.ColdChainEndpoints /api/v1/inventory/cold-chain"] = FeatureKeys.Stores,
        ["SupplyChain.ColdChainEndpoints POST /api/v1/inventory/cold-chain/logger/readings"] = FeatureKeys.Stores,
        ["SupplyChain.GoodsReceiptEndpoints /api/v1/purchase/grns"] = FeatureKeys.Stores,
        ["SupplyChain.IndentEndpoints /api/v1/inventory/indents"] = FeatureKeys.Stores,
        ["SupplyChain.InventoryReportEndpoints /api/v1/inventory/reports"] = FeatureKeys.Stores,
        ["SupplyChain.ItemEndpoints /api/v1/inventory"] = FeatureKeys.Stores,
        ["SupplyChain.PurchaseEndpoints /api/v1/purchase"] = FeatureKeys.Stores,
        ["SupplyChain.StockEndpoints /api/v1/inventory/stock"] = FeatureKeys.Stores,
        ["SupplyChain.StoreEndpoints /api/v1/inventory/stores"] = FeatureKeys.Stores,
        ["SupplyChain.StoreLevelEndpoints /api/v1/inventory/stores/{storeId:guid}/levels"] = FeatureKeys.Stores,
        ["SupplyChain.TransferEndpoints /api/v1/inventory/transfers"] = FeatureKeys.Stores,
        ["SupplyChain.VendorAccountEndpoints /api/v1/purchase/debit-notes"] = FeatureKeys.Stores,
        ["SupplyChain.VendorAccountEndpoints /api/v1/purchase/payable-adjustments"] = FeatureKeys.Stores,
        ["SupplyChain.VendorEndpoints /api/v1/purchase/vendors"] = FeatureKeys.Stores,
        ["SupplyChain.VendorPaymentEndpoints /api/v1/purchase/opening-balances"] = FeatureKeys.Stores,
        ["SupplyChain.VendorPaymentEndpoints /api/v1/purchase/payments"] = FeatureKeys.Stores,
        ["SupplyChain.VendorPaymentEndpoints /api/v1/purchase/vendors/{vendorId:guid}"] = FeatureKeys.Stores,

        ["Pharmacy.AdrEndpoints /api/v1/pharmacy/adr"] = FeatureKeys.Pharmacy,
        ["Pharmacy.DashboardEndpoints GET /api/v1/pharmacy/dashboard"] = FeatureKeys.Pharmacy,
        ["Pharmacy.InpatientEndpoints /api/v1/pharmacy"] = FeatureKeys.Pharmacy,
        ["Pharmacy.NdpsEndpoints /api/v1/pharmacy/ndps"] = FeatureKeys.Pharmacy,
        ["Pharmacy.QueueEndpoints /api/v1/pharmacy/queue"] = FeatureKeys.Pharmacy,
        ["Pharmacy.RecallTraceEndpoints GET /api/v1/pharmacy/recalls/trace"] = FeatureKeys.Pharmacy,
        ["Pharmacy.RefillEndpoints /api/v1/pharmacy/refills"] = FeatureKeys.Pharmacy,
        ["Pharmacy.RegisterEndpoints /api/v1/pharmacy/registers"] = FeatureKeys.Pharmacy,
        ["Pharmacy.SaleEndpoints /api/v1/pharmacy"] = FeatureKeys.Pharmacy,
        // The counter's card or UPI terminal, mapped by Platform for the pharmacy.
        ["Platform.CounterTerminalEndpoints /api/v1/pharmacy/terminal-sales"] = FeatureKeys.Pharmacy,

        ["SupplyChain.AssetEndpoints /api/v1/assets"] = FeatureKeys.Assets,
        ["SupplyChain.MaintenanceEndpoints /api/v1/assets"] = FeatureKeys.Assets,

        ["Billing.BillEndpoints /api/v1/billing/bills"] = FeatureKeys.Billing,
        ["Billing.ChargeEndpoints /api/v1/billing/charges"] = FeatureKeys.Billing,
        ["Billing.DiscountEndpoints /api/v1/billing/discount-approvals"] = FeatureKeys.Billing,
        ["Billing.DiscountEndpoints /api/v1/billing/discount-limits"] = FeatureKeys.Billing,
        ["Billing.EInvoiceEndpoints /api/v1/billing/einvoices"] = FeatureKeys.Billing,
        ["Billing.GatewayEndpoints /api/v1/billing/payment-links"] = FeatureKeys.Billing,
        ["Billing.GatewayEndpoints /api/v1/billing/pos/sales"] = FeatureKeys.Billing,
        ["Billing.GstReturnEndpoints /api/v1/billing/gst-returns"] = FeatureKeys.Billing,
        ["Billing.IpEndpoints /api/v1/billing/ip-accounts"] = FeatureKeys.Billing,
        ["Billing.PackageEndpoints /api/v1/billing/packages"] = FeatureKeys.Billing,
        ["Billing.PaymentDisputeEndpoints /api/v1/billing/disputes"] = FeatureKeys.Billing,
        ["Billing.PaymentEndpoints /api/v1/billing/receipts"] = FeatureKeys.Billing,
        ["Billing.PaymentEndpoints /api/v1/billing/refunds"] = FeatureKeys.Billing,
        ["Billing.PaymentEndpoints GET /api/v1/billing/patients/{patientId:guid}/advances"] = FeatureKeys.Billing,
        ["Billing.PaymentEndpoints GET /api/v1/billing/patients/{patientId:guid}/dues"] = FeatureKeys.Billing,
        ["Billing.PaymentEndpoints POST /api/v1/billing/bills/{id:guid}/adjust-advance"] = FeatureKeys.Billing,
        ["Billing.PaymentEndpoints POST /api/v1/billing/ip-accounts/{id:guid}/deposits"] = FeatureKeys.Billing,
        ["Billing.PosSettlementEndpoints /api/v1/billing/pos/settlements"] = FeatureKeys.Billing,
        ["Billing.RateListEndpoints /api/v1/billing/rate-list"] = FeatureKeys.Billing,
        ["Billing.ReconciliationEndpoints /api/v1/billing/gateway"] = FeatureKeys.Billing,
        ["Billing.RefundPayoutEndpoints GET /api/v1/billing/refunds/{id:guid}/payout-ways"] = FeatureKeys.Billing,
        ["Billing.ShiftEndpoints /api/v1/billing/shifts"] = FeatureKeys.Billing,
        ["Billing.ShiftEndpoints GET /api/v1/billing/reports/day-end"] = FeatureKeys.Billing,
        ["Billing.TallyEndpoints /api/v1/billing/tally"] = FeatureKeys.Billing,
        ["Billing.TariffEndpoints /api/v1/billing/tariffs"] = FeatureKeys.Billing,
        ["Billing.VisitPayerEndpoints /api/v1/billing/visits/{visitId:guid}/payer"] = FeatureKeys.Billing,

        ["Billing.ClaimEndpoints /api/v1/insurance/claims"] = FeatureKeys.Insurance,
        ["Billing.ClaimEndpoints GET /api/v1/insurance/receivables/ageing"] = FeatureKeys.Insurance,
        // PM-JAY's benefit packages, for the scheme's pre-authorisations and claims.
        ["Billing.HbpEndpoints /api/v1/billing/hbp"] = FeatureKeys.Insurance,
        ["Billing.PayerEndpoints /api/v1/insurance/non-payable-items"] = FeatureKeys.Insurance,
        ["Billing.PayerEndpoints /api/v1/insurance/payers"] = FeatureKeys.Insurance,
        ["Billing.PayerEndpoints /api/v1/insurance/policies"] = FeatureKeys.Insurance,
        ["Billing.PreAuthEndpoints /api/v1/insurance/preauths"] = FeatureKeys.Insurance,

        ["Billing.DoctorFeeEndpoints /api/v1/doctor-fees"] = FeatureKeys.DoctorFees,
        ["Billing.DoctorFeeEndpoints /api/v1/doctor-fees/rules"] = FeatureKeys.DoctorFees,

        ["Clinical.DiagnosisEndpoints /api/v1/emr"] = FeatureKeys.Emr,
        // FeatureSwitchTests keeps the summary's PDF free of any switch (it is not the portal's): with the EMR's, that
        // test changes.
        ["Clinical.DischargeSummaryEndpoints /api/v1/clinical/discharge-summaries"] = FeatureKeys.Emr,
        ["Clinical.DrugSafetyEndpoints /api/v1/clinical"] = FeatureKeys.Emr,
        ["Clinical.DrugSearchEndpoints GET /api/v1/emr/drugs"] = FeatureKeys.Emr,
        ["Clinical.EncounterEndpoints /api/v1/emr/encounters"] = FeatureKeys.Emr,
        ["Clinical.FlagEndpoints /api/v1/emr"] = FeatureKeys.Emr,
        ["Clinical.HandoverEndpoints /api/v1/emr/handovers"] = FeatureKeys.Emr,
        ["Clinical.ImmunizationEndpoints /api/v1/emr"] = FeatureKeys.Emr,
        ["Clinical.NoteEndpoints /api/v1/emr"] = FeatureKeys.Emr,
        ["Clinical.OrderEndpoints /api/v1/clinical/orders"] = FeatureKeys.Emr,
        ["Clinical.OutpatientStepEndpoints /api/v1/emr/visits"] = FeatureKeys.Emr,
        ["Clinical.PatientRecordEndpoints /api/v1/emr/patients/{patientId:guid}"] = FeatureKeys.Emr,
        // FeatureSwitchTests keeps the prescription's PDF free of any switch (it is not the portal's): with the EMR's,
        // that test changes.
        ["Clinical.PrescriptionEndpoints /api/v1/clinical/prescriptions"] = FeatureKeys.Emr,
        ["Clinical.ProcedureEndpoints /api/v1/emr"] = FeatureKeys.Emr,
        ["Clinical.TemplateEndpoints /api/v1/clinical/order-sets"] = FeatureKeys.Emr,
        ["Clinical.TemplateEndpoints /api/v1/emr/favourites"] = FeatureKeys.Emr,
        ["Clinical.TemplateEndpoints /api/v1/emr/templates"] = FeatureKeys.Emr,
        ["Clinical.VitalEndpoints /api/v1/emr"] = FeatureKeys.Emr,
        ["Clinical.WorklistEndpoints /api/v1/emr"] = FeatureKeys.Emr,

        ["Clinical.EmergencyEndpoints /api/v1/emergency"] = FeatureKeys.Emergency,

        ["Clinical.CatalogueEndpoints /api/v1/mrd/catalogue"] = FeatureKeys.MedicalRecords,
        ["Clinical.ChartEndpoints /api/v1/mrd"] = FeatureKeys.MedicalRecords,
        ["Clinical.CodeCatalogueEndpoints /api/v1/mrd"] = FeatureKeys.MedicalRecords,
        ["Clinical.CodingEndpoints /api/v1/mrd"] = FeatureKeys.MedicalRecords,
        // Notifiable diseases: the staff app keeps them under Medical records (modules/mrd).
        ["Clinical.IdspEndpoints /api/v1/idsp"] = FeatureKeys.MedicalRecords,
        ["Clinical.VitalRegistrationEndpoints /api/v1/mrd"] = FeatureKeys.MedicalRecords,

        ["Clinical.StewardshipEndpoints /api/v1/ams"] = FeatureKeys.Stewardship,

        // The lab agent's relay to a serial analyser (Integrations).
        ["- GET /api/v1/integrations/lab/agent/relay/{code}"] = FeatureKeys.Laboratory,
        ["Diagnostics.EqasEndpoints /api/v1/lab/eqas"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabMasterEndpoints /api/v1/lab/instruments"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabMasterEndpoints /api/v1/lab/instruments/channels"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabMasterEndpoints /api/v1/lab/referral-labs"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabMasterEndpoints /api/v1/lab/tests"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabOrderEndpoints /api/v1/lab"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabOrderEndpoints /api/v1/lab/orders"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabReportEndpoints /api/v1/lab/reports"] = FeatureKeys.Laboratory,
        ["Diagnostics.LabResultEndpoints /api/v1/lab"] = FeatureKeys.Laboratory,
        ["Diagnostics.OutsourcingEndpoints /api/v1/lab/outsourcing"] = FeatureKeys.Laboratory,
        ["Diagnostics.QcEndpoints /api/v1/lab/qc"] = FeatureKeys.Laboratory,
        ["Diagnostics.SampleEndpoints /api/v1/lab/orders"] = FeatureKeys.Laboratory,
        ["Diagnostics.SampleEndpoints /api/v1/lab/samples"] = FeatureKeys.Laboratory,
        ["Diagnostics.UnmatchedResultEndpoints /api/v1/lab/unmatched-results"] = FeatureKeys.Laboratory,
        ["Integrations.LabAgentEndpoints POST /api/v1/integrations/lab/agent/heartbeat"] = FeatureKeys.Laboratory,
        ["Integrations.LabConnectionEndpoints /api/v1/integrations/lab/connections"] = FeatureKeys.Laboratory,
        ["Integrations.LabDeviceEndpoints /api/v1/integrations/lab/devices"] = FeatureKeys.Laboratory,

        ["Diagnostics.FormFEndpoints /api/v1/radiology/form-f"] = FeatureKeys.Radiology,
        ["Diagnostics.FormFEndpoints /api/v1/radiology/studies/{id:guid}/form-f"] = FeatureKeys.Radiology,
        ["Diagnostics.RadiologyEndpoints /api/v1/radiology"] = FeatureKeys.Radiology,
        ["Diagnostics.RadiologyEndpoints /api/v1/radiology/studies"] = FeatureKeys.Radiology,
        ["Diagnostics.RadiologyImageEndpoints /api/v1/radiology/studies/{id:guid}"] = FeatureKeys.Radiology,
        ["Diagnostics.RadiologyMasterEndpoints /api/v1/radiology/procedures"] = FeatureKeys.Radiology,
        ["Diagnostics.RadiologyMasterEndpoints /api/v1/radiology/templates"] = FeatureKeys.Radiology,
        ["Diagnostics.RadiologyReportEndpoints /api/v1/radiology/studies/{id:guid}/report"] = FeatureKeys.Radiology,

        ["Diagnostics.CardiologyEndpoints /api/v1/cardiology/studies"] = FeatureKeys.Cardiology,
        ["Diagnostics.CardiologyEndpoints GET /api/v1/cardiology/reporting-worklist"] = FeatureKeys.Cardiology,
        ["Diagnostics.CardiologyEndpoints GET /api/v1/cardiology/reports/{reportId:guid}"] = FeatureKeys.Cardiology,

        ["SpecialtyCare.BedsideEndpoints /api/v1/blood-bank"] = FeatureKeys.BloodBank,
        ["SpecialtyCare.DonorEndpoints /api/v1/blood-bank"] = FeatureKeys.BloodBank,
        ["SpecialtyCare.InventoryEndpoints /api/v1/blood-bank"] = FeatureKeys.BloodBank,
        ["SpecialtyCare.TransfusionEndpoints /api/v1/blood-bank"] = FeatureKeys.BloodBank,

        ["Inpatient.AdmissionEndpoints /api/v1/inpatient/admissions"] = FeatureKeys.Wards,
        ["Inpatient.AdmissionEndpoints GET /api/v1/patients/{patientId:guid}/admissions"] = FeatureKeys.Wards,
        ["Inpatient.BedEndpoints /api/v1/beds"] = FeatureKeys.Wards,
        ["Inpatient.CarePlanEndpoints /api/v1/nursing"] = FeatureKeys.Wards,
        ["Inpatient.CensusEndpoints GET /api/v1/inpatient/census"] = FeatureKeys.Wards,
        ["Inpatient.DischargeEndpoints /api/v1/inpatient/admissions/{id:guid}/discharge"] = FeatureKeys.Wards,
        ["Inpatient.DischargeEndpoints GET /api/v1/inpatient/discharges/pending"] = FeatureKeys.Wards,
        ["Inpatient.DowntimePrintEndpoints GET /api/v1/inpatient/downtime-print"] = FeatureKeys.Wards,
        ["Inpatient.EarlyWarningEndpoints /api/v1/nursing"] = FeatureKeys.Wards,
        ["Inpatient.MarEndpoints /api/v1/nursing"] = FeatureKeys.Wards,
        ["Inpatient.MasterEndpoints /api/v1/inpatient"] = FeatureKeys.Wards,
        ["Inpatient.NursingEndpoints /api/v1/nursing"] = FeatureKeys.Wards,
        ["Inpatient.RestraintEndpoints /api/v1/nursing"] = FeatureKeys.Wards,
        ["Inpatient.RoundEndpoints GET /api/v1/inpatient/rounds"] = FeatureKeys.Wards,
        ["Inpatient.SafetyEventEndpoints /api/v1/nursing"] = FeatureKeys.Wards,
        ["Inpatient.TransferEndpoints /api/v1/inpatient"] = FeatureKeys.Wards,

        ["SpecialtyCare.OtClinicalEndpoints /api/v1/ot/bookings/{id:guid}"] = FeatureKeys.OperationTheatre,
        ["SpecialtyCare.OtStoreEndpoints GET /api/v1/ot/store-items"] = FeatureKeys.OperationTheatre,
        ["SpecialtyCare.RecoveryEndpoints /api/v1/ot/bookings/{id:guid}/recovery"] = FeatureKeys.OperationTheatre,
        ["SpecialtyCare.SurgeryEndpoints /api/v1/ot/bookings"] = FeatureKeys.OperationTheatre,
        ["SpecialtyCare.SurgeryEndpoints GET /api/v1/patients/{patientId:guid}/surgeries"] = FeatureKeys.OperationTheatre,
        ["SpecialtyCare.TheatreEndpoints /api/v1/ot"] = FeatureKeys.OperationTheatre,

        ["SpecialtyCare.DialysisSessionEndpoints /api/v1/dialysis"] = FeatureKeys.Dialysis,
        ["SpecialtyCare.DialysisSetupEndpoints /api/v1/dialysis"] = FeatureKeys.Dialysis,

        ["SpecialtyCare.PhysioEndpoints /api/v1/physio"] = FeatureKeys.Physiotherapy,

        ["SpecialtyCare.MtpEndpoints /api/v1/mtp"] = FeatureKeys.Mtp,

        ["SupportServices.CssdEndpoints /api/v1/cssd"] = FeatureKeys.Cssd,
        ["SupportServices.SterilizationEndpoints /api/v1/cssd/loads"] = FeatureKeys.Cssd,
        ["SupportServices.SterilizationEndpoints GET /api/v1/cssd/sterilizers"] = FeatureKeys.Cssd,
        ["SupportServices.WashCycleEndpoints /api/v1/cssd/wash-cycles"] = FeatureKeys.Cssd,

        ["SupportServices.DietaryEndpoints /api/v1/dietary"] = FeatureKeys.Dietary,
        ["SupportServices.MealPlanEndpoints /api/v1/dietary"] = FeatureKeys.Dietary,

        // The counter's card or UPI terminal, mapped by Platform for the canteen.
        ["Platform.CounterTerminalEndpoints /api/v1/canteen/terminal-sales"] = FeatureKeys.Canteen,
        ["SupportServices.CanteenEndpoints /api/v1/canteen"] = FeatureKeys.Canteen,
        ["SupportServices.StaffCreditEndpoints /api/v1/canteen/staff-credit"] = FeatureKeys.Canteen,

        ["SupportServices.LinenEndpoints /api/v1/linen"] = FeatureKeys.Linen,

        ["SupportServices.HousekeepingEndpoints /api/v1/housekeeping"] = FeatureKeys.Housekeeping,

        ["SupportServices.WasteEndpoints /api/v1/bmw"] = FeatureKeys.BiomedicalWaste,

        ["SupportServices.MortuaryEndpoints /api/v1/mortuary"] = FeatureKeys.Mortuary,

        ["SupportServices.AmbulanceEndpoints /api/v1/ambulance"] = FeatureKeys.Ambulance,

        ["Engagement.CampaignEndpoints /api/v1/crm/campaigns"] = FeatureKeys.Crm,
        ["Engagement.FollowUpEndpoints /api/v1/crm/follow-ups"] = FeatureKeys.Crm,
        ["Engagement.LeadEndpoints /api/v1/crm/leads"] = FeatureKeys.Crm,
        ["Engagement.Patient360Endpoints /api/v1/crm/patients/{patientId:guid}"] = FeatureKeys.Crm,
        ["Engagement.ReferralEndpoints /api/v1/crm"] = FeatureKeys.Crm,

        ["Engagement.ComplaintEndpoints /api/v1/feedback/complaints"] = FeatureKeys.Feedback,
        ["Engagement.FeedbackFormEndpoints /api/v1/feedback/forms"] = FeatureKeys.Feedback,
        ["Engagement.FeedbackResponseEndpoints /api/v1/feedback"] = FeatureKeys.Feedback,
        // Opting out of a campaign (CRM-03) stays open whatever is off, as privacy does: it leaves this group before
        // the group gets its switch. FeatureSwitchTests keeps it and the feedback links open today.
        ["Engagement.PublicFeedbackEndpoints /api/v1/public"] = FeatureKeys.Feedback,

        ["Quality.AuditEndpoints /api/v1/quality/audits"] = FeatureKeys.Quality,
        ["Quality.CapaEndpoints /api/v1/quality/capas"] = FeatureKeys.Quality,
        ["Quality.ComputedIndicatorEndpoints /api/v1/quality/indicators"] = FeatureKeys.Quality,
        ["Quality.DowntimeEndpoints /api/v1/quality/downtime"] = FeatureKeys.Quality,
        ["Quality.HaiEndpoints /api/v1/quality/hai"] = FeatureKeys.Quality,
        ["Quality.IncidentEndpoints /api/v1/quality/incidents"] = FeatureKeys.Quality,
        ["Quality.IndicatorEndpoints /api/v1/quality/indicators"] = FeatureKeys.Quality,
        ["Quality.InvestigationEndpoints /api/v1/quality/incidents/{id:guid}/investigation"] = FeatureKeys.Quality,
        ["Quality.MvpiEndpoints /api/v1/quality/mvpi"] = FeatureKeys.Quality,
        ["Quality.QualityDashboardEndpoints GET /api/v1/quality/dashboard"] = FeatureKeys.Quality,
        ["Quality.RiskEndpoints /api/v1/quality/risks"] = FeatureKeys.Quality,

        ["HR.AdmsEndpoints /iclock"] = FeatureKeys.Hr,
        ["HR.AttendanceEndpoints /api/v1/hr/attendance"] = FeatureKeys.Hr,
        ["HR.AttendanceEndpoints POST /api/v1/hr/employees/{employeeId:guid}/regularisations"] = FeatureKeys.Hr,
        ["HR.BiometricDeviceEndpoints /api/v1/hr/biometric-devices"] = FeatureKeys.Hr,
        ["HR.BiometricDeviceEndpoints POST /api/v1/hr/attendance/device-punches"] = FeatureKeys.Hr,
        ["HR.CredentialEndpoints /api/v1/hr"] = FeatureKeys.Hr,
        ["HR.DesignationEndpoints /api/v1/hr/designations"] = FeatureKeys.Hr,
        ["HR.EmployeeEndpoints /api/v1/hr/employees"] = FeatureKeys.Hr,
        ["HR.LeaveEndpoints /api/v1/hr"] = FeatureKeys.Hr,
        ["HR.OvertimeEndpoints /api/v1/hr/me/overtime"] = FeatureKeys.Hr,
        ["HR.OvertimeEndpoints /api/v1/hr/overtime"] = FeatureKeys.Hr,
        ["HR.OvertimePolicyEndpoints /api/v1/hr/payroll/overtime-policies"] = FeatureKeys.Hr,
        ["HR.PayrollEndpoints /api/v1/hr/payroll"] = FeatureKeys.Hr,
        ["HR.PayrollSetupEndpoints /api/v1/hr"] = FeatureKeys.Hr,
        ["HR.RosterEndpoints /api/v1/hr"] = FeatureKeys.Hr,
        ["HR.RosterPeriodEndpoints /api/v1/hr/roster/coverage"] = FeatureKeys.Hr,
        ["HR.RosterPeriodEndpoints /api/v1/hr/roster/periods"] = FeatureKeys.Hr,
        ["HR.RosterPeriodEndpoints /api/v1/hr/roster/rotations"] = FeatureKeys.Hr,
        ["HR.RosterPeriodEndpoints /api/v1/hr/roster/rules"] = FeatureKeys.Hr,
        ["HR.RosterSwapEndpoints /api/v1/hr/me/roster"] = FeatureKeys.Hr,
        ["HR.RosterSwapEndpoints GET /api/v1/hr/roster/swaps"] = FeatureKeys.Hr,
        ["HR.SelfServiceEndpoints /api/v1/hr/me"] = FeatureKeys.Hr,
        ["HR.StatutoryEndpoints /api/v1/hr/me"] = FeatureKeys.Hr,
        ["HR.StatutoryEndpoints /api/v1/hr/statutory"] = FeatureKeys.Hr,
        ["HR.StatutoryRateEndpoints /api/v1/hr/payroll"] = FeatureKeys.Hr,

        ["Analytics.DashboardEndpoints /api/v1/analytics/dashboards"] = FeatureKeys.Mis,
        ["Analytics.KpiTargetEndpoints /api/v1/analytics/kpi-targets"] = FeatureKeys.Mis,
        ["Analytics.ReportEndpoints /api/v1/analytics"] = FeatureKeys.Mis,
        ["Analytics.ScheduleEndpoints /api/v1/analytics"] = FeatureKeys.Mis,

        ["AI.AiStatusEndpoints /api/v1/ai"] = FeatureKeys.AiAssistant,
        ["AI.AssistantEndpoints POST /api/v1/ai/assistant/command"] = FeatureKeys.AiAssistant,
        ["AI.ClinicalNoteEndpoints POST /api/v1/ai/clinical/structure-note"] = FeatureKeys.AiAssistant,
        ["AI.VoiceEndpoints POST /api/v1/ai/voice/transcribe"] = FeatureKeys.AiAssistant,

        ["Patients.PortalFamilyEndpoints /api/v1/patients"] = FeatureKeys.PatientPortal,
        ["Patients.PortalLinkEndpoints /api/v1/patients"] = FeatureKeys.PatientPortal,

        // FeatureSwitchTests keeps every remote monitoring endpoint, the devices' readings among them, free of any
        // switch: with this one, that test changes.
        ["VirtualCare.RpmAlertEndpoints /api/v1/rpm/alerts"] = FeatureKeys.RemoteMonitoring,
        ["VirtualCare.RpmDeviceEndpoints /api/v1/rpm/devices"] = FeatureKeys.RemoteMonitoring,
        ["VirtualCare.RpmEnrollmentEndpoints /api/v1/rpm"] = FeatureKeys.RemoteMonitoring,
        ["VirtualCare.RpmIngestEndpoints POST /api/v1/rpm/ingest"] = FeatureKeys.RemoteMonitoring,

        // FeatureSwitchTests keeps the FHIR API's reads free of any switch (it stops with neither ABDM nor the
        // portal): with its own, that test changes.
        ["Interop.FhirEndpoints /fhir/r4"] = FeatureKeys.FhirApi,
        ["Interop.FhirEndpoints ANY /fhir/{**rest}"] = FeatureKeys.FhirApi,
        ["Interop.SmartEndpoints /api/v1/smart"] = FeatureKeys.FhirApi,
        ["Interop.SmartEndpoints /api/v1/smart/clients"] = FeatureKeys.FhirApi,
        ["Interop.SmartEndpoints /oauth2"] = FeatureKeys.FhirApi,
        ["Interop.SmartEndpoints GET /fhir/r4/.well-known/smart-configuration"] = FeatureKeys.FhirApi,
    };
}
