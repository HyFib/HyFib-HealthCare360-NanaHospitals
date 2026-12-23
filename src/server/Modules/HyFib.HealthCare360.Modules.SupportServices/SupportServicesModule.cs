using HyFib.HealthCare360.Modules.SupportServices.Features.Ambulance;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Features.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Housekeeping;
using HyFib.HealthCare360.Modules.SupportServices.Features.Linen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Mortuary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Waste;
using HyFib.HealthCare360.Modules.SupportServices.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.SupportServices;

public static class SupportServicesPermissions
{
    public const string CssdRead = "cssd.read";
    public const string CssdRequests = "cssd.requests";
    public const string CssdProcess = "cssd.process";
    public const string CssdRelease = "cssd.release";
    public const string CssdRecalls = "cssd.recalls";
    public const string CssdMasters = "cssd.masters.manage";

    public const string DietOrdersRead = "dietary.orders.read";
    public const string DietOrdersManage = "dietary.orders.manage";
    public const string DietMeals = "dietary.meals.manage";
    public const string DietMasters = "dietary.masters.manage";

    public const string CanteenSales = "canteen.sales.create";
    public const string CanteenCancel = "canteen.sales.cancel";

    /// <summary>Approve a canteen bill's cancellation another asked for (never one's own sale): the money goes back.</summary>
    public const string CanteenCancelApprove = "canteen.cancellations.approve";
    public const string CanteenMenu = "canteen.menu.manage";
    public const string CanteenReports = "canteen.reports.read";
    public const string CanteenCredit = "canteen.credit.manage";

    /// <summary>Make, print, renew and retire the food-ordering QR codes at the beds (CAN-05).</summary>
    public const string CanteenRoomQr = "canteen.roomqr.manage";

    /// <summary>Take the food ordered from the rooms to the beds; delivering it charges the patient's stay (CAN-05).</summary>
    public const string CanteenRoomOrders = "canteen.roomorders.manage";

    /// <summary>Weigh and bar-code bags of bio-medical waste where it is generated.</summary>
    public const string WasteRecord = "bmw.record";

    /// <summary>Hand bags over to the treatment facility, and keep the register and the annual report (Form IV).</summary>
    public const string WasteManage = "bmw.manage";

    /// <summary>Receive bodies into the mortuary, release them, and keep the register.</summary>
    public const string MortuaryManage = "mortuary.manage";

    /// <summary>Set the mortuary's cold-storage slots.</summary>
    public const string MortuaryConfigure = "mortuary.configure";

    /// <summary>Take ambulance calls, send vehicles and record each trip.</summary>
    public const string AmbulanceDispatch = "ambulance.dispatch";

    /// <summary>Approve the waiver of a completed trip's charge another asked for.</summary>
    public const string AmbulanceWaiverApprove = "ambulance.waivers.approve";

    /// <summary>Keep the ambulance fleet and its certificates.</summary>
    public const string AmbulanceFleet = "ambulance.fleet";

    /// <summary>Ask housekeeping for a spill, terminal or routine cleaning.</summary>
    public const string HousekeepingRequest = "housekeeping.request";

    /// <summary>Do the scheduled and asked-for cleaning, against the checklists.</summary>
    public const string HousekeepingWork = "housekeeping.work";

    /// <summary>Verify cleaning someone else did (a supervisor), and see the report.</summary>
    public const string HousekeepingVerify = "housekeeping.verify";

    /// <summary>Set up the areas cleaned on a schedule, their frequency and checklists.</summary>
    public const string HousekeepingManage = "housekeeping.manage";

    /// <summary>Send a ward's soiled linen to the laundry and report what it has lost.</summary>
    public const string LinenWard = "linen.ward";

    /// <summary>The linen store and the laundry: issue, receive, wash and condemn linen, and set ward par levels.</summary>
    public const string LinenManage = "linen.manage";

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(CssdRead, "CSSD", "View instrument sets, loads, packs, issues and CSSD reports",
            [SystemRoles.CssdTechnician, SystemRoles.Nurse, SystemRoles.OtCoordinator, SystemRoles.QualityManager, SystemRoles.HospitalAdmin]),
        new(CssdRequests, "CSSD", "Request sterile sets for a department and record packs used on patients",
            [SystemRoles.Nurse, SystemRoles.OtCoordinator, SystemRoles.CssdTechnician, SystemRoles.HospitalAdmin]),
        new(CssdProcess, "CSSD", "Receive soiled trays, run wash cycles and sterilizer loads, and issue sterile packs", [SystemRoles.CssdTechnician, SystemRoles.HospitalAdmin]),
        new(CssdRelease, "CSSD", "Release loads and record biological indicator results (triggers recalls)", [SystemRoles.CssdTechnician, SystemRoles.HospitalAdmin]),
        new(CssdRecalls, "CSSD", "Receive CSSD recall and count-discrepancy alerts and acknowledge recalled packs",
            [SystemRoles.CssdTechnician, SystemRoles.OtCoordinator, SystemRoles.Nurse, SystemRoles.QualityManager, SystemRoles.HospitalAdmin]),
        new(CssdMasters, "CSSD", "Maintain instrument sets and count sheets", [SystemRoles.CssdTechnician, SystemRoles.HospitalAdmin]),

        new(DietOrdersRead, "Dietary", "View diet orders and ward meal plans",
            [SystemRoles.Dietitian, SystemRoles.Nurse, SystemRoles.Doctor, SystemRoles.CanteenManager, SystemRoles.HospitalAdmin, SystemRoles.Billing]),
        new(DietOrdersManage, "Dietary", "Write, stop and review diet orders", [SystemRoles.Doctor, SystemRoles.Dietitian, SystemRoles.Nurse]),
        new(DietMeals, "Dietary", "Generate meal plans, view kitchen production lists and record meal deliveries",
            [SystemRoles.Dietitian, SystemRoles.CanteenManager, SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(DietMasters, "Dietary", "Maintain the diet master", [SystemRoles.Dietitian, SystemRoles.HospitalAdmin]),

        new(CanteenSales, "Canteen", "Bill canteen sales (POS) and take staff credit repayments", [SystemRoles.CanteenManager]),
        new(CanteenCancel, "Canteen", "Ask for today's canteen bills to be cancelled", [SystemRoles.CanteenManager, SystemRoles.HospitalAdmin]),
        new(CanteenCancelApprove, "Canteen", "Approve a canteen bill's cancellation another asked for, never one's own sale (the money goes back)",
            [SystemRoles.CanteenManager, SystemRoles.Accountant, SystemRoles.HospitalAdmin]),
        new(CanteenMenu, "Canteen", "Maintain the canteen menu, prices and stock", [SystemRoles.CanteenManager, SystemRoles.HospitalAdmin]),
        new(CanteenReports, "Canteen", "View canteen sales reports", [SystemRoles.CanteenManager, SystemRoles.HospitalAdmin, SystemRoles.Accountant]),
        new(CanteenCredit, "Canteen", "Staff credit balances, statements, payroll export and settlement",
            [SystemRoles.CanteenManager, SystemRoles.HrManager, SystemRoles.HospitalAdmin]),
        new(CanteenRoomQr, "Canteen", "Make, print, renew and retire the food-ordering QR codes at the beds", [SystemRoles.HospitalAdmin]),
        new(CanteenRoomOrders, "Canteen", "Take food ordered from the rooms to the beds; delivering it charges the patient's stay",
            [SystemRoles.CanteenManager, SystemRoles.HospitalAdmin]),

        new(WasteRecord, "Bio-medical waste", "Weigh and bar-code bags of bio-medical waste where it is generated",
            [SystemRoles.Nurse, SystemRoles.LabTechnician, SystemRoles.CssdTechnician, SystemRoles.OtCoordinator, SystemRoles.QualityManager, SystemRoles.HospitalAdmin]),
        new(WasteManage, "Bio-medical waste", "Hand waste over to the treatment facility, the register and the annual report (Form IV)",
            [SystemRoles.QualityManager, SystemRoles.HospitalAdmin]),

        new(MortuaryManage, "Mortuary", "Receive bodies into the mortuary, release them and keep the register",
            [SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(MortuaryConfigure, "Mortuary", "Set the mortuary's cold-storage slots", [SystemRoles.HospitalAdmin]),

        new(AmbulanceDispatch, "Ambulance", "Take ambulance calls, send vehicles and record each trip",
            [SystemRoles.FrontOffice, SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(AmbulanceWaiverApprove, "Ambulance", "Approve the waiver of a completed trip's charge another asked for",
            [SystemRoles.Accountant, SystemRoles.HospitalAdmin]),
        new(AmbulanceFleet, "Ambulance", "Keep the ambulance fleet and its certificates", [SystemRoles.HospitalAdmin]),

        new(HousekeepingRequest, "Housekeeping", "Ask housekeeping for a spill, terminal or routine cleaning",
            [SystemRoles.Nurse, SystemRoles.Doctor, SystemRoles.HospitalAdmin]),
        new(HousekeepingWork, "Housekeeping", "Do the scheduled and asked-for cleaning against the checklists", [SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(HousekeepingVerify, "Housekeeping", "Verify cleaning someone else did, and see the housekeeping report",
            [SystemRoles.Nurse, SystemRoles.QualityManager, SystemRoles.HospitalAdmin]),
        new(HousekeepingManage, "Housekeeping", "Set up the areas cleaned on a schedule, their frequency and checklists",
            [SystemRoles.QualityManager, SystemRoles.HospitalAdmin]),
        new(LinenWard, "Linen", "Send a ward's soiled linen to the laundry and report what it has lost",
            [SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(LinenManage, "Linen", "Issue, receive, wash and condemn linen, and set ward par levels",
            [SystemRoles.StoreKeeper, SystemRoles.HospitalAdmin]),
    ];
}

/// <summary>
/// Support services: CSSD with sterilizer loads, issue with expiry and recall by load (CSSD-01..05); dietary orders,
/// ward-wise meal plans, kitchen production and delivery tracking with optional diet charges (DIET-01..05); and the
/// canteen POS with GST, staff credit and payroll deduction (CAN-01..04); bio-medical waste; the mortuary; the ambulance fleet; and linen and laundry.
/// </summary>
public sealed class SupportServicesModule : IModule
{
    public string Name => "supportservices";

    public IEnumerable<PermissionDefinition> Permissions => SupportServicesPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => SupportServicesNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<SterilizationService>();
        services.AddScoped<WashCycleService>();
        services.AddScoped<CssdService>();
        services.AddScoped<DietOrderService>();
        services.AddScoped<MealPlanService>();
        services.AddScoped<IServiceChargeSource, DietServiceCharges>();
        services.AddScoped<CanteenService>();
        services.AddScoped<RoomOrderService>();
        services.AddScoped<RoomQrService>();
        services.AddScoped<IApprovalAction, CanteenCancelApproval>();
        services.AddScoped<StaffCreditService>();
        services.AddScoped<WasteService>();
        services.AddScoped<MortuaryService>();
        services.AddWitnessPurpose(MortuaryService.ReleaseWitness);
        services.AddScoped<AmbulanceService>();
        services.AddScoped<IApprovalAction, AmbulanceWaiverApproval>();
        services.AddScoped<LinenService>();
        services.AddScoped<HousekeepingService>();

        // The canteen's day for Billing's Tally day book (Billing reads it without referencing this module).
        services.AddScoped<ICounterSalesSource, CanteenDayBookSource>();
        services.AddScoped<IGstReturnSource, CanteenGstReturnSource>();
        services.AddHostedService<DailyMealPlanJob>();
        services.AddHostedService<BiologicalIndicatorOverdueJob>();
        services.AddHostedService<BmwOverdueJob>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        CssdEndpoints.Map(endpoints);
        SterilizationEndpoints.Map(endpoints);
        WashCycleEndpoints.Map(endpoints);
        DietaryEndpoints.Map(endpoints);
        MealPlanEndpoints.Map(endpoints);
        CanteenEndpoints.Map(endpoints);
        StaffCreditEndpoints.Map(endpoints);
        RoomQrEndpoints.Map(endpoints);
        RoomOrderEndpoints.Map(endpoints);
        PublicRoomOrderEndpoints.Map(endpoints);
        WasteEndpoints.Map(endpoints);
        MortuaryEndpoints.Map(endpoints);
        AmbulanceEndpoints.Map(endpoints);
        LinenEndpoints.Map(endpoints);
        HousekeepingEndpoints.Map(endpoints);
    }
}
