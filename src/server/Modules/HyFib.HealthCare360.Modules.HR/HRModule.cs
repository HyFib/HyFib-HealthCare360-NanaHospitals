using HyFib.HealthCare360.Modules.HR.Features.Attendance;
using HyFib.HealthCare360.Modules.HR.Features.Credentials;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Leave;
using HyFib.HealthCare360.Modules.HR.Features.Overtime;
using HyFib.HealthCare360.Modules.HR.Features.Payroll;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Features.SelfService;
using HyFib.HealthCare360.Modules.HR.Features.Statutory;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Numbering;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HyFib.HealthCare360.Modules.HR;

public static class HRPermissions
{
    public const string EmployeesRead = "hr.employees.read";
    public const string EmployeesManage = "hr.employees.manage";
    public const string AttendanceManage = "hr.attendance.manage";
    public const string RosterManage = "hr.roster.manage";
    public const string LeaveApprove = "hr.leave.approve";
    public const string PayrollProcess = "hr.payroll.process";
    public const string PayrollApprove = "hr.payroll.approve";
    public const string CredentialsManage = "hr.credentials.manage";

    /// <summary>
    /// The first of the two approvals overtime needs: an Operations Department manager's, who knows the work was needed. Only the
    /// hospital administrator holds it by default; the hospital grants it to the role its Operations managers have. Deciding is
    /// never one's own request, one's own overtime, or (at HR's stage) the one one already approved.
    /// </summary>
    public const string OvertimeOperations = "hr.overtime.operations";

    /// <summary>The second and final approval of overtime: HR's, by someone other than the Operations approver, the one who asked, and the employee.</summary>
    public const string OvertimeApprove = "hr.overtime.approve";

    /// <summary>Employee self-service (own profile, attendance, leave, payslips) and reporting-manager approvals.</summary>
    public const string Self = "hr.self";

    private static readonly string[] Hr = [SystemRoles.HrManager, SystemRoles.HospitalAdmin];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(EmployeesRead, "HR", "View the employee master and credentials", Hr),
        new(EmployeesManage, "HR", "Add and edit employees, bank details, designations, leave policies; separate employees", Hr),
        new(AttendanceManage, "HR", "Biometric terminals, attendance, holidays and regularisation approvals", Hr),
        new(RosterManage, "HR", "Shifts and duty rosters", Hr),
        new(LeaveApprove, "HR", "Approve leave for any employee; credit and adjust leave balances", Hr),
        new(PayrollProcess, "HR", "Prepare payroll: salary structures, inputs and processing", Hr),
        new(PayrollApprove, "HR", "Approve payroll, export the bank transfer file and edit professional-tax slabs", Hr),
        new(CredentialsManage, "HR", "Maintain staff licences and certifications; receives expiry alerts", Hr),
        new(OvertimeOperations, "HR", "Approve overtime for the Operations department: the first of its two approvals", [SystemRoles.HospitalAdmin]),
        new(OvertimeApprove, "HR", "Approve overtime for HR: the second and final approval", Hr),
        new(Self, "HR", "Employee self-service: own profile, attendance, leave and payslips", PlatformPermissions.AllStaff),
    ];
}

/// <summary>HRMS: employees, shifts, biometric attendance, leave and payroll (SRS HR-01..08, INT-BIO).</summary>
public sealed class HRModule : IModule
{
    public string Name => "hr";

    public IEnumerable<PermissionDefinition> Permissions => HRPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => HRNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<EmployeeService>();
        services.AddScoped<CurrentEmployee>();
        services.AddScoped<HrApprovers>();
        services.AddScoped<RosterService>();
        services.AddScoped<RosterPeriodService>();
        services.AddScoped<RosterRuleBook>();
        services.AddScoped<RosterCoverageService>();
        services.AddScoped<RotationService>();
        services.AddScoped<RosterSwapService>();
        services.AddScoped<DoctorDutyNotices>();
        services.AddScoped<BiometricIngestionService>();
        services.AddScoped<IHealthWarningSource, BiometricAddressWarnings>();
        services.AddScoped<BiometricPullService>();
        services.AddScoped<AttendanceService>();
        services.AddScoped<AttendanceBoardService>();
        services.AddScoped<RegularisationService>();
        services.AddScoped<LeaveService>();
        services.AddScoped<OvertimeService>();
        services.AddScoped<PayrollService>();
        services.AddScoped<PayrollInputService>();
        services.AddScoped<StatutoryService>();
        services.AddScoped<SalaryStructureService>();

        // Maker-checker slice 11: payment details, pay and leave credits asked for and approved by someone else.
        services.AddScoped<PaymentDetailsApprovals>();
        services.AddScoped<AttendanceExemptionApprovals>();
        services.AddScoped<PayApprovals>();
        services.AddScoped<MinimumWageService>();
        services.AddScoped<LeaveEncashmentService>();

        // Cross-module lookup (canteen staff credit and similar); identification only.
        services.AddScoped<IEmployeeDirectory, EmployeeDirectory>();

        // A practitioner's council registration, for prescribing (Clinical) and ward orders (Inpatient), in place of Platform's stand-in.
        services.Replace(ServiceDescriptor.Scoped<IRegistrationStanding, RegistrationStanding>());
        services.Replace(ServiceDescriptor.Scoped<IDoctorDutySource, DoctorDutySource>());

        // Both jobs return immediately on API-only nodes (PlatformOptions.RunsJobs).
        services.AddHostedService<AttendanceComputationJob>();
        services.AddHostedService<CredentialExpiryAlertJob>();
        services.AddHostedService<BiometricPullJob>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        EmployeeEndpoints.Map(endpoints);
        DesignationEndpoints.Map(endpoints);
        CredentialEndpoints.Map(endpoints);
        RosterEndpoints.Map(endpoints);
        RosterPeriodEndpoints.Map(endpoints);
        RosterSwapEndpoints.Map(endpoints);
        AttendanceEndpoints.Map(endpoints);
        BiometricDeviceEndpoints.Map(endpoints);
        AdmsEndpoints.Map(endpoints);
        LeaveEndpoints.Map(endpoints);
        OvertimeEndpoints.Map(endpoints);
        OvertimePolicyEndpoints.Map(endpoints);
        PayrollSetupEndpoints.Map(endpoints);
        StatutoryRateEndpoints.Map(endpoints);
        PayrollEndpoints.Map(endpoints);
        SelfServiceEndpoints.Map(endpoints);
        StatutoryEndpoints.Map(endpoints);
    }
}
