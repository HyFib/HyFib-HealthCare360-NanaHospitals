namespace HyFib.HealthCare360.Modules.Analytics;

/// <summary>
/// Analytics permissions (MIS-01..05, BI-01..05). Reading is split by audience so each report states who may see it:
/// operational MIS, finance (revenue, collections, doctor fees) and clinical quality (which also unlocks the few reports
/// that list individual patients).
/// </summary>
public static class AnalyticsPermissions
{
    public const string MisRead = "analytics.mis.read";
    public const string FinanceRead = "analytics.finance.read";
    public const string ClinicalRead = "analytics.clinical.read";

    /// <summary>The purchase, sales, margin, tax, MIS, indent and stock reports of the pharmacy and front office (RPT-01).</summary>
    public const string PharmacyRead = "analytics.pharmacy.read";

    /// <summary>
    /// Reports of the pharmacy that list individual patients (the patient-wise sales report, the Schedule H register). The
    /// audited patient-level rule of the framework applies as it does to clinical reports: every page viewed and every
    /// export records the patients listed, the reports are never scheduled or e-mailed, and a restricted patient is shown
    /// as the viewer may see them.
    /// </summary>
    public const string PharmacyPatientsRead = "analytics.pharmacy.patients.read";

    /// <summary>
    /// The consumables by department report alone, for a role that needs it and none of the other MIS reports (the
    /// housekeeping in-charge). A reader of MIS or finance reports opens it without this.
    /// </summary>
    public const string ConsumablesRead = "analytics.consumables.read";

    public const string DashboardsManage = "analytics.dashboards.manage";
    public const string SchedulesManage = "analytics.schedules.manage";
    public const string KpiTargetsManage = "analytics.kpi_targets.manage";

    /// <summary>
    /// On the executive dashboard outside the hospital (<see cref="PlatformPermissions.ExecutiveDashboard"/>, which only signs in
    /// there): the headline figures and the reports, those the person may open at the hospital and that name no patient. It
    /// opens no report by itself.
    /// </summary>
    public const string ExecutiveReports = "analytics.executive.reports";

    /// <summary>
    /// On the executive dashboard outside the hospital: the monthly report (out-patients, in-patients and discharges), and by
    /// itself nothing else there, whatever the person may read at the hospital.
    /// </summary>
    public const string ExecutiveMonthly = "analytics.executive.monthly";

    /// <summary>Any analytics reader (the catalogue and dashboards are filtered per report afterwards).</summary>
    public static readonly string[] AnyRead = [MisRead, FinanceRead, ClinicalRead, PharmacyRead, PharmacyPatientsRead, ConsumablesRead];

    /// <summary>
    /// Those the hospital's headline figures (KPIs) are given to: a reader of MIS, clinical or finance reports. Which
    /// figures each sees is <c>KpiService</c>'s; a reader of the pharmacy's reports, or of the consumables report, alone is given none.
    /// </summary>
    public static readonly string[] KpiRead = [MisRead, ClinicalRead, FinanceRead];

    /// <summary>Those the executive dashboard shows anything to, once signed in there.</summary>
    public static readonly string[] ExecutiveRead = [ExecutiveReports, ExecutiveMonthly];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(MisRead, "Analytics", "View MIS reports: census, occupancy, diagnostics, pharmacy stock, quality and HR", [SystemRoles.MisAnalyst, SystemRoles.HospitalAdmin, SystemRoles.Accountant]),
        new(FinanceRead, "Analytics", "View revenue, collections, dues, discounts, refunds and doctor-fee reports", [SystemRoles.Accountant, SystemRoles.HospitalAdmin]),
        new(ClinicalRead, "Analytics", "View clinical quality reports, including reports that list individual patients (audited)", [SystemRoles.HospitalAdmin, SystemRoles.QualityManager, SystemRoles.MrdOfficer]),
        new(PharmacyRead, "Analytics", "View and download the pharmacy purchase, sales, margin, tax, MIS, indent and stock reports",
            [SystemRoles.Pharmacist, SystemRoles.FrontOffice, SystemRoles.HospitalAdmin]),
        new(PharmacyPatientsRead, "Analytics",
            "View and download the pharmacy reports that list individual patients: the patient-wise sales report and the Schedule H register (audited)",
            [SystemRoles.Pharmacist, SystemRoles.FrontOffice, SystemRoles.HospitalAdmin]),
        new(ConsumablesRead, "Analytics", "View and download the consumables by department report: what the stores issued to each department", [SystemRoles.HospitalAdmin]),
        new(DashboardsManage, "Analytics", "Build, share and edit BI dashboards", [SystemRoles.HospitalAdmin, SystemRoles.MisAnalyst]),
        new(SchedulesManage, "Analytics", "Schedule reports to be e-mailed as Excel, CSV or PDF files, and BI extracts for tools such as Power BI", [SystemRoles.HospitalAdmin, SystemRoles.MisAnalyst]),
        new(KpiTargetsManage, "Analytics", "Set each KPI's target and amber and red thresholds for the facility, and who is told when it is missed", [SystemRoles.HospitalAdmin]),
        new(ExecutiveReports, "Analytics", "On the executive dashboard outside the hospital: see the headline figures and open the reports the person may open at the hospital, except those that list patients"),
        new(ExecutiveMonthly, "Analytics", "On the executive dashboard outside the hospital: see the monthly report of out-patients, in-patients and discharges (alone, nothing else there)"),
    ];
}
