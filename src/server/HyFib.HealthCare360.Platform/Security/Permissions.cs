namespace HyFib.HealthCare360.Platform.Security;

/// <summary>
/// A grantable capability. Modules declare their own; roles aggregate them. <paramref name="DefaultRoles"/>
/// are granted this permission once when it first appears (admins may revoke it afterwards).
/// </summary>
public sealed record PermissionDefinition(string Name, string Group, string Description, string[]? DefaultRoles = null);

/// <summary>Built-in role names seeded on first start. Administrators can create more.</summary>
public static class SystemRoles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string HospitalAdmin = "HospitalAdmin";
    public const string Doctor = "Doctor";
    public const string Nurse = "Nurse";
    public const string FrontOffice = "FrontOffice";
    public const string Billing = "Billing";
    public const string Cashier = "Cashier";
    public const string InsuranceDesk = "InsuranceDesk";
    public const string Pharmacist = "Pharmacist";
    public const string LabTechnician = "LabTechnician";
    public const string Pathologist = "Pathologist";
    public const string Radiographer = "Radiographer";
    public const string Radiologist = "Radiologist";
    public const string CardiologyTechnician = "CardiologyTechnician";
    public const string Cardiologist = "Cardiologist";
    public const string StoreKeeper = "StoreKeeper";
    public const string PurchaseOfficer = "PurchaseOfficer";
    public const string MrdOfficer = "MrdOfficer";
    public const string OtCoordinator = "OtCoordinator";
    public const string DialysisTechnician = "DialysisTechnician";
    public const string Physiotherapist = "Physiotherapist";
    public const string BloodBankOfficer = "BloodBankOfficer";
    public const string Dietitian = "Dietitian";
    public const string CanteenManager = "CanteenManager";
    public const string CssdTechnician = "CssdTechnician";
    public const string BiomedicalEngineer = "BiomedicalEngineer";
    public const string HrManager = "HrManager";
    public const string CrmExecutive = "CrmExecutive";
    public const string QualityManager = "QualityManager";
    public const string Accountant = "Accountant";
    public const string MisAnalyst = "MisAnalyst";
    public const string Patient = "Patient";

    public static IReadOnlyList<(string Name, string Description)> All { get; } =
    [
        (SuperAdmin, "Full access to everything, including security settings"),
        (HospitalAdmin, "Hospital administration, masters, users and reports"),
        (Doctor, "Consultants and residents: EMR, orders, e-prescriptions"),
        (Nurse, "Nursing care, vitals, ward operations"),
        (FrontOffice, "Registration, visits, queue and enquiries"),
        (Billing, "OP/IP billing and charge management"),
        (Cashier, "Payments, receipts and day-end closing"),
        (InsuranceDesk, "Insurance verification, pre-authorisation and claims"),
        (Pharmacist, "OP/IP pharmacy dispensing and pharmacy stock"),
        (LabTechnician, "Sample collection, processing and result entry"),
        (Pathologist, "Laboratory result verification and sign-off"),
        (Radiographer, "Imaging acquisition and modality worklist"),
        (Radiologist, "Imaging reporting and sign-off"),
        (CardiologyTechnician, "ECG/Echo/TMT acquisition"),
        (Cardiologist, "Cardiology reporting and sign-off (give cardiologists the Doctor role as well)"),
        (StoreKeeper, "Stores, stock issues and receipts"),
        (PurchaseOfficer, "Purchase requisitions, orders and vendors"),
        (MrdOfficer, "Medical records, coding and record requests"),
        (OtCoordinator, "Operation theatre scheduling and records"),
        (DialysisTechnician, "Dialysis sessions and machines"),
        (Physiotherapist, "Physiotherapy assessment and sessions"),
        (BloodBankOfficer, "Blood donors, inventory and issue"),
        (Dietitian, "Diet orders and meal planning"),
        (CanteenManager, "Canteen menu and sales"),
        (CssdTechnician, "Sterilisation cycles and instrument sets"),
        (BiomedicalEngineer, "Assets, maintenance and calibration"),
        (HrManager, "Employees, attendance, leave and payroll"),
        (CrmExecutive, "Leads, follow-ups, campaigns and feedback"),
        (QualityManager, "Incidents, risk register and quality indicators"),
        (Accountant, "Accounts hand-off, doctor fees and Tally"),
        (MisAnalyst, "MIS reports and BI dashboards"),
        (Patient, "Patient portal user"),
    ];

    /// <summary>
    /// The roles never turned off (<c>Role.IsActive</c>): the Super Administrator's, which is how the hospital is
    /// administered, and the Patient role, which every portal account holds (the patient portal's own switch turns patients
    /// off). Every other role, built-in or the hospital's own, can be.
    /// </summary>
    public static IReadOnlyList<string> AlwaysInUse { get; } = [SuperAdmin, Patient];
}

/// <summary>All permissions known to this server (platform + loaded modules).</summary>
public sealed class PermissionRegistry
{
    /// <summary>Grants every permission (Super Administrator only).</summary>
    public const string Wildcard = "*";

    private readonly Dictionary<string, PermissionDefinition> _byName;

    public PermissionRegistry(IEnumerable<PermissionDefinition> definitions)
    {
        _byName = definitions
            .GroupBy(d => d.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    public IReadOnlyCollection<PermissionDefinition> All => _byName.Values;

    public bool IsDefined(string name) => name == Wildcard || _byName.ContainsKey(name);
}

/// <summary>Permissions owned by the platform (administration, masters, files).</summary>
public static class PlatformPermissions
{
    public const string UsersRead = "admin.users.read";
    public const string UsersManage = "admin.users.manage";
    public const string RolesManage = "admin.roles.manage";

    /// <summary>
    /// Give access without a second person (roles and facilities added to a user, a user reactivated, permissions added to a
    /// role), and approve what waits for one: access given by someone who does not hold this, or by an administrator to
    /// themselves, and changes to an account. Administrative, so only those who hold it give it out, and they use two-step
    /// verification.
    /// </summary>
    public const string GrantsApprove = "admin.grants.approve";
    public const string DevicesManage = "admin.devices.manage";
    public const string AuditRead = "admin.audit.read";
    public const string SettingsManage = "admin.settings.manage";
    public const string IntegrationsManage = "admin.integrations.manage";
    public const string NumberingManage = "admin.numbering.manage";

    /// <summary>Set up how documents print (Hospital setup › Print templates, SRS HMS-04).</summary>
    public const string PrintManage = "admin.print.manage";
    public const string NotificationTemplatesManage = "admin.notifications.manage";
    public const string SystemRead = "admin.system.read";

    /// <summary>
    /// Change the server's own credentials (its database password and encryption keys), make a new backup recovery key,
    /// sign everybody out, and set how long the audit trail is kept and purge it (one asks, another approves). Only SuperAdmin
    /// has it by default.
    /// </summary>
    public const string SystemManage = "admin.system.manage";
    public const string BackupsManage = "admin.backups.manage";
    public const string MastersRead = "masters.read";
    public const string MastersManage = "masters.manage";

    /// <summary>
    /// Approve a price another person changes (maker-checker): a service's price and GST rate, and whether it may be priced
    /// at the counter, discounted or charged at all; a tariff plan's prices and terms; a payer's category, plan and co-pay,
    /// and putting it in use. Held by those who approve money today, as refunds and discounts.
    /// </summary>
    public const string PricesApprove = "masters.prices.approve";
    public const string FilesRead = "files.read";
    public const string FilesWrite = "files.write";

    /// <summary>
    /// See an Aadhaar number in full: a patient's, an attendant's, or a person's at a medical camp. Everyone else sees its last
    /// four digits. Each opening asks for a reason and is recorded (<see cref="AadhaarOpening"/>). The hospital administrator
    /// alone holds it by default. Defined here because the numbers are kept by more than one module.
    /// </summary>
    public const string AadhaarOpen = "aadhaar.open";

    /// <summary>
    /// Sign in to the executive dashboard from outside the hospital, over the internet (<see cref="Http.Listener.Executive"/>),
    /// with a code from an authenticator app every time. Given to no role: the hospital chooses who may, a Super Admin
    /// included (<see cref="Identity.AuthService"/>), and those who hold it must use two-step verification
    /// (<see cref="Identity.SignInPolicy"/>). Which figures the dashboard shows still goes by the holder's Analytics
    /// permissions. Defined here, not by Analytics, because sign-in checks it.
    /// </summary>
    public const string ExecutiveDashboard = "analytics.executive.remote";

    private static readonly string[] Admins = [SystemRoles.HospitalAdmin];
    private static readonly string[] PriceApprovers = [SystemRoles.Accountant, SystemRoles.HospitalAdmin];

    /// <summary>
    /// The permissions that control accounts, roles, credentials and the server itself: all-access and the Administration
    /// ("admin.") permissions. Clinical and business permissions are handed out by user administrators every day. Only
    /// someone who holds them may give them out, and those who hold them must use two-step verification.
    /// </summary>
    public static bool IsAdministrative(string permission) =>
        permission == PermissionRegistry.Wildcard || permission.StartsWith("admin.", StringComparison.Ordinal);

    /// <summary>Every staff role (patients excluded).</summary>
    public static readonly string[] AllStaff = SystemRoles.All.Select(r => r.Name)
        .Where(r => r is not SystemRoles.Patient and not SystemRoles.SuperAdmin).ToArray();

    /// <summary>
    /// The staff roles whose work is about patients: every staff role but those that never see one (the canteen, CSSD,
    /// biomedical engineering, HR, stores, purchase and MIS). Searching the patient register is for them only (DPDP s.8
    /// data minimisation).
    /// </summary>
    public static readonly string[] PatientFacingStaff = AllStaff
        .Except([SystemRoles.CanteenManager, SystemRoles.CssdTechnician, SystemRoles.BiomedicalEngineer, SystemRoles.HrManager,
            SystemRoles.StoreKeeper, SystemRoles.PurchaseOfficer, SystemRoles.MisAnalyst])
        .ToArray();

    public static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(UsersRead, "Administration", "View users and their roles", Admins),
        new(UsersManage, "Administration", "Create, edit, lock and reset users", Admins),
        new(RolesManage, "Administration", "Create roles and assign permissions", Admins),
        new(GrantsApprove, "Administration", "Give users and roles access without a second person, and approve what waits for one", Admins),
        new(DevicesManage, "Administration", "Enrol and revoke workstations", Admins),
        new(AuditRead, "Administration", "View and verify the audit trail", [SystemRoles.HospitalAdmin, SystemRoles.QualityManager]),
        new(SettingsManage, "Administration", "Change system settings", Admins),
        new(IntegrationsManage, "Administration", "Configure integrations and credentials"),
        new(NumberingManage, "Administration", "Configure number series (UHID, bill numbers)", Admins),
        new(PrintManage, "Administration", "Set up print templates (letterhead, logo, closing notes)", Admins),
        new(NotificationTemplatesManage, "Administration", "Edit SMS/WhatsApp/e-mail templates", [SystemRoles.HospitalAdmin, SystemRoles.CrmExecutive]),
        new(SystemRead, "Administration", "View server health, WiFi link and backups", Admins),
        new(SystemManage, "Administration", "Change the server's database password and keys, make backup recovery keys, sign everybody out, and set how long the audit trail is kept and purge it (with a second person)"),
        new(BackupsManage, "Administration", "Run backups and see which recovery key opens each"),
        new(MastersRead, "Masters", "View facilities, departments, doctors and services", AllStaff),
        new(MastersManage, "Masters", "Edit facilities, departments, doctors and services", Admins),
        new(PricesApprove, "Masters", "Approve the changes another person makes to a service's price, GST and use, to tariff plans, packages and payers' terms, and to the PM-JAY HBP master", PriceApprovers),
        new(FilesRead, "Documents", "Download stored documents", AllStaff),
        new(FilesWrite, "Documents", "Upload documents", AllStaff),
        new(AadhaarOpen, "Aadhaar", "See an Aadhaar number in full, with a reason (others see its last four digits); each opening is recorded", Admins),
        new(ExecutiveDashboard, "Analytics", "Sign in to the executive dashboard from outside the hospital, over the internet (an authenticator code every time; a Super Admin needs this too)"),
    ];
}
