using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Downtime;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Identity;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Queue;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Localization;
using HyFib.HealthCare360.Platform.Numbering;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HyFib.HealthCare360.Modules.Patients;

public static class PatientsPermissions
{
    public const string Read = "patients.read";
    public const string Register = "patients.register";
    public const string Merge = "patients.merge";

    /// <summary>
    /// Approve a change someone else asked for to an existing patient's identity (name, sex, date of birth, ABHA, Aadhaar)
    /// or deceased status (maker-checker, slice 7). The medical records officer and the hospital administrator hold it by
    /// default; grant it to a front-office supervisor's role.
    /// </summary>
    public const string IdentityApprove = "patients.identity.approve";
    public const string ReadRestricted = "patients.restricted.read";

    /// <summary>
    /// See patients' phone numbers, email, street address and emergency contact's phone in full (SRS PRV-03); without it they
    /// are masked. Those who contact or bill patients hold it, and editing a patient's details needs it.
    /// </summary>
    public const string ContactRead = "patients.contact.read";
    public const string BreakGlass = "patients.break_glass";

    /// <summary>Open the clinical record of a patient in the HIV category (<see cref="Domain.SensitiveCategory"/>).</summary>
    public const string SensitiveHiv = "patients.sensitive.hiv";

    /// <summary>Open the clinical record of a patient in the mental health category.</summary>
    public const string SensitiveMentalHealth = "patients.sensitive.mental_health";

    /// <summary>Open the clinical record of a patient in the MTP category. Medical records officers hold it by default: grant it to gynaecologists.</summary>
    public const string SensitiveMtp = "patients.sensitive.mtp";

    /// <summary>Open the clinical record of a patient in the sexual-violence category.</summary>
    public const string SensitiveSexualViolence = "patients.sensitive.sexual_violence";

    /// <summary>Put a patient's record in a sensitive category, or take it out, with a reason.</summary>
    public const string SensitiveManage = "patients.sensitive.manage";
    public const string Consents = "patients.consents";
    public const string Documents = "patients.documents";
    public const string IdentityVerify = "patients.identity.verify";

    /// <summary>
    /// Add an Aadhaar number to the record of a patient who has none, at the desk that meets them: OP check-in, admission and
    /// the lab counter, beside registration. Seeing a number in full is <see cref="PlatformPermissions.AadhaarOpen"/>.
    /// </summary>
    public const string AadhaarRecord = "patients.aadhaar.record";

    /// <summary>Issue blocks of UHIDs for the desks' downtime kits, see which were entered from paper, and void the unusable.</summary>
    public const string Downtime = "patients.downtime";

    /// <summary>
    /// Enter records from paper older than their back-entry window: ask a second person to approve a late batch, and see
    /// the windows in force.
    /// </summary>
    public const string BackEntry = "patients.back_entry";

    /// <summary>Approve someone else's late back-entry of paper records.</summary>
    public const string BackEntryApprove = "patients.back_entry.approve";

    /// <summary>Print or read the pre-downtime pack (census, medication sheets, pending orders, OT list), on demand or the nightly one.</summary>
    public const string DowntimePack = "patients.downtime_pack";
    public const string VisitsRead = "visits.read";
    public const string VisitsManage = "visits.manage";

    /// <summary>
    /// Approve the cancellation someone else asked for of a visit the doctor has started (a consultation under way, or
    /// with notes, orders or a prescription). Held by the hospital administrator and doctors by default; a doctor's account
    /// approves only the visits it treats. Grant it to a front-office supervisor's role.
    /// </summary>
    public const string VisitsCancelApprove = "visits.cancel.approve";

    /// <summary>
    /// Let a pending step of an out-patient visit's journey go, with a reason (SRS OPW-08): the patient left without the
    /// medicines, a bill is to be settled later. It sets aside a control the hospital made mandatory, so it is held by the
    /// hospital administrator alone by default and audited as critical; grant it to the duty manager's or the medical
    /// superintendent's role, never to the desks whose step it lets go.
    /// </summary>
    public const string VisitsJourneyOverride = "visits.journey.override";
    public const string QueueManage = "queue.manage";
    public const string QueueDisplay = "queue.display";
    public const string Enquiries = "frontoffice.enquiries";
    public const string Visitors = "frontoffice.visitors";
    public const string Dashboard = "frontoffice.dashboard";

    /// <summary>Patient Portal access (granted to the Patient role; data is always scoped by <see cref="Services.PortalPatientScope"/>).</summary>
    public const string Portal = "portal.access";

    private static readonly string[] Clinical = [SystemRoles.Doctor, SystemRoles.Nurse];
    private static readonly string[] Desk = [SystemRoles.FrontOffice, SystemRoles.HospitalAdmin];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(Read, "Patients", "Search and view patient demographics", PlatformPermissions.PatientFacingStaff),
        new(Register, "Patients", "Register patients and edit demographics", [.. Desk, SystemRoles.Nurse, SystemRoles.Billing, SystemRoles.InsuranceDesk]),
        new(Merge, "Patients", "Merge duplicate patient records", [SystemRoles.HospitalAdmin, SystemRoles.MrdOfficer]),
        new(IdentityApprove, "Patients", "Approve a change someone else asked for to a patient's name, sex, date of birth, ABHA, Aadhaar or deceased status",
            [SystemRoles.HospitalAdmin, SystemRoles.MrdOfficer]),
        new(ReadRestricted, "Patients", "Open restricted (VIP/confidential) records without break-the-glass", [SystemRoles.HospitalAdmin]),
        new(ContactRead, "Patients", "See patients' phone numbers, email and address in full (others see them masked); needed to edit a patient",
        [
            .. Desk, .. Clinical, SystemRoles.Billing, SystemRoles.Cashier, SystemRoles.InsuranceDesk, SystemRoles.CrmExecutive,
            SystemRoles.MrdOfficer,
        ]),
        new(BreakGlass, "Patients", "Emergency access to restricted records (audited)", Clinical),
        new(SensitiveHiv, "Patients", "Open the clinical record of patients in the HIV category", [.. Clinical, SystemRoles.MrdOfficer]),
        new(SensitiveMentalHealth, "Patients", "Open the clinical record of patients in the mental health category", [.. Clinical, SystemRoles.MrdOfficer]),
        new(SensitiveMtp, "Patients", "Open the clinical record of patients in the termination-of-pregnancy (MTP) category", [SystemRoles.MrdOfficer]),
        new(SensitiveSexualViolence, "Patients", "Open the clinical record of patients in the sexual-violence category", [.. Clinical, SystemRoles.MrdOfficer]),
        new(SensitiveManage, "Patients", "Put a patient's record in a sensitive category (HIV, mental health, MTP, sexual violence) or take it out",
            [SystemRoles.Doctor]),
        new(Consents, "Patients", "Capture and revoke patient consents", [.. Desk, .. Clinical]),
        new(Documents, "Patients", "Attach and view patient documents", [.. Desk, .. Clinical, SystemRoles.MrdOfficer, SystemRoles.InsuranceDesk]),
        new(IdentityVerify, "Patients", "Check a patient's identity with their Aadhaar fingerprint (UIDAI) or their ABHA (a code from ABDM)", Desk),
        new(AadhaarRecord, "Patients", "Add a patient's Aadhaar number at any desk when none is on record (only its last four digits then show)",
            [.. Desk, SystemRoles.Nurse, SystemRoles.Billing, SystemRoles.InsuranceDesk, SystemRoles.LabTechnician]),
        new(Downtime, "Patients", "Issue downtime UHID, visit, bill and receipt blocks for paper work, follow their entry and return them", [SystemRoles.HospitalAdmin, SystemRoles.MrdOfficer]),
        new(BackEntry, "Downtime", "Ask for a late back-entry of paper records older than their window",
            [.. Desk, .. Clinical, SystemRoles.Billing, SystemRoles.Cashier, SystemRoles.MrdOfficer]),
        new(BackEntryApprove, "Downtime", "Approve someone else's late back-entry of paper records", [SystemRoles.HospitalAdmin, SystemRoles.MrdOfficer]),
        new(DowntimePack, "Downtime", "Print the pre-downtime pack and read the nightly one (census, medication sheets, pending orders, OT list)",
            [SystemRoles.HospitalAdmin, SystemRoles.MrdOfficer, SystemRoles.Nurse, SystemRoles.Doctor]),
        new(VisitsRead, "Visits", "View visits and queues", PlatformPermissions.PatientFacingStaff),
        new(VisitsManage, "Visits", "Create, cancel and complete visits", [.. Desk, .. Clinical]),
        new(VisitsCancelApprove, "Visits",
            "Approve cancelling a visit the doctor has started, asked for by someone else (a doctor approves only the visits they treat)",
            [SystemRoles.HospitalAdmin, SystemRoles.Doctor]),
        new(VisitsJourneyOverride, "Visits",
            "Let a pending step of an out-patient visit go with a reason (vitals, prescription, pharmacy or a bill), audited as critical",
            [SystemRoles.HospitalAdmin]),
        new(QueueManage, "Visits", "Call, start and complete queue tokens", [.. Desk, .. Clinical]),
        new(QueueDisplay, "Visits", "Show the queue display board (kiosk/TV)", Desk),
        new(Enquiries, "Front Office", "Record and resolve enquiries", [.. Desk, SystemRoles.CrmExecutive]),
        new(Visitors, "Front Office", "Issue and close visitor passes", [.. Desk, SystemRoles.Nurse]),
        new(Dashboard, "Front Office", "View the front-office dashboard", Desk),
        new(Portal, "Patient Portal", "Use the patient portal (own and family records only)", [SystemRoles.Patient]),
    ];
}

/// <summary>Patient administration and Front Office (SRS FO-01..06, PMS-03, EHR-06).</summary>
public sealed class PatientsModule : IModule
{
    public string Name => "patients";

    public IEnumerable<PermissionDefinition> Permissions => PatientsPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => PatientsNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        PatientsRealtimeTopics.Register(services);
        services.AddScoped<PatientRegistrationService>();
        services.AddScoped<Seed.LoadTestPatients>();
        services.AddScoped<PatientAccessGuard>();
        services.TryAddScoped<IVisitClinicalWork, NoVisitClinicalWork>();
        services.AddScoped<PatientDeaths>();
        services.AddScoped<PatientRecordApprovals>();
        services.AddScoped<PatientContactAccess>();
        services.AddScoped<IPatientRecordAccess>(sp => sp.GetRequiredService<PatientAccessGuard>());
        services.AddScoped<VisitService>();
        services.AddScoped<OutpatientJourneyService>();
        services.AddScoped<PortalPatientScope>();
        services.AddScoped<MergedRecords>();
        services.AddScoped<PortalFamilyService>();
        services.AddWitnessPurpose(FrontOfficeEndpoints.RecordSharingWitness);
        services.AddScoped<PortalLinkService>();
        services.AddScoped<PatientPhoneChangeService>();
        services.AddScoped<PatientPhoneVerificationService>();
        services.AddScoped<PortalRecordConfirmationService>();
        services.AddScoped<IPortalAccountResolver, PortalAccountResolver>();
        services.AddScoped<IPatientLanguageSource, PatientLanguageSource>();
        services.AddScoped<IdentityCheckService>();
        services.AddScoped<PatientAadhaarService>();
        services.AddScoped<DowntimeUhidService>();
        services.AddScoped<BackEntryService>();
        services.AddScoped<DowntimeNumberService>();
        services.AddScoped<IVoidedDocumentNumbers, DowntimeVoidedNumbers>();
        services.AddScoped<DowntimePackService>();
        services.AddScoped<IDowntimePackSource, DowntimePackNumbers>();
        services.AddHostedService<DowntimePackJob>();
        services.AddScoped<OutpatientVisitCloser>();
        services.AddHostedService<OutpatientVisitCloserJob>();
        services.AddSingleton(new DowntimeNumberSeries(DowntimeNumberKind.Visit, PatientsNumberSeries.Visit, BackEntryRecord.Visit, "visit"));
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        PatientEndpoints.Map(endpoints);
        PatientAadhaarEndpoints.Map(endpoints);
        VisitEndpoints.Map(endpoints);
        QueueEndpoints.Map(endpoints);
        FrontOfficeEndpoints.Map(endpoints);
        PortalFamilyEndpoints.Map(endpoints);
        PortalLinkEndpoints.Map(endpoints);
        PatientPhoneChangeEndpoints.Map(endpoints);
        PatientPhoneVerificationEndpoints.Map(endpoints);
        PortalRecordConfirmationEndpoints.Map(endpoints);
        IdentityCheckEndpoints.Map(endpoints);
        DowntimeUhidEndpoints.Map(endpoints);
        DowntimeNumberEndpoints.Map(endpoints);
    }
}
