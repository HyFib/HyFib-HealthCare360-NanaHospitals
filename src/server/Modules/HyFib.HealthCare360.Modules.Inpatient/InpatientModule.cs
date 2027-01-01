using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.CarePlan;
using HyFib.HealthCare360.Modules.Inpatient.Features.Census;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Inpatient.Features.DowntimePrint;
using HyFib.HealthCare360.Modules.Inpatient.Features.EarlyWarning;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Inpatient.Features.Nursing;
using HyFib.HealthCare360.Modules.Inpatient.Features.Rounds;
using HyFib.HealthCare360.Modules.Inpatient.Features.Transfers;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Numbering;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HyFib.HealthCare360.Modules.Inpatient;

public static class InpatientPermissions
{
    public const string AdmissionsRead = "inpatient.admissions.read";

    /// <summary>
    /// The live bed board: every ward's beds, their state and who is in them. Kept apart from
    /// <see cref="AdmissionsRead"/> so that a desk can admit a patient (choosing among the vacant beds, then printing the
    /// slip and the wristband) without watching the board: at Nana Hospitals the IP coordinator watches it, not reception
    /// (December 2026). Neither the front office nor the pharmacist gets it by default; the ward team, billing and the other
    /// roles that read admissions do.
    /// </summary>
    public const string BedBoardRead = "inpatient.bedboard.read";

    /// <summary>
    /// The patients in the hospital, looked up by name to send medicines to their bed, and the discharges in progress. Kept
    /// apart from <see cref="AdmissionsRead"/> so that the pharmacy counter can issue to a ward without the census and the
    /// admissions screens: at Nana Hospitals the pharmacy's masters watch those (December 2026), and hold
    /// <see cref="AdmissionsRead"/> for it.
    /// </summary>
    public const string AdmittedLookup = "inpatient.admitted.lookup";

    /// <summary>Who may look up an admitted patient and see the discharges in progress.</summary>
    internal static readonly string[] AdmittedReaders = [AdmissionsRead, AdmittedLookup];

    public const string Admit = "inpatient.admissions.admit";
    public const string Transfer = "inpatient.admissions.transfer";
    public const string Discharge = "inpatient.admissions.discharge";
    public const string MastersManage = "inpatient.masters.manage";
    public const string BedsManage = "beds.manage";
    public const string BedsHousekeeping = "beds.housekeeping";
    public const string NursingChart = "nursing.chart";
    public const string NursingMar = "nursing.mar";

    /// <summary>
    /// The ward's nurse in charge: lists the verbal and telephone orders, and the nurses' stops, not countersigned in time on
    /// the facility's wards, and is told of each. The hospital administrator holds it by default (no built-in role is a
    /// ward sister, and every nurse being told would bury it); a hospital gives it to its ward sisters' role.
    /// </summary>
    public const string NursingInCharge = "nursing.in_charge";

    /// <summary>
    /// Order a patient's restraint, renew it after seeing them again, and end it (Mental Healthcare Act 2017 s.97): doctors.
    /// The nurses' checks and the debrief are charting (<see cref="NursingChart"/>).
    /// </summary>
    public const string RestraintOrder = "nursing.restraint.order";

    private static readonly string[] WardTeam = [SystemRoles.Nurse, SystemRoles.Doctor];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(AdmissionsRead, "In-patients", "View admissions, discharges and census statistics",
            [SystemRoles.FrontOffice, SystemRoles.Nurse, SystemRoles.Doctor, SystemRoles.HospitalAdmin, SystemRoles.Billing, SystemRoles.Cashier,
             SystemRoles.InsuranceDesk, SystemRoles.Dietitian, SystemRoles.MrdOfficer]),
        new(BedBoardRead, "In-patients", "View the live bed board: every ward's beds, their state and who is in them",
            [SystemRoles.Nurse, SystemRoles.Doctor, SystemRoles.HospitalAdmin, SystemRoles.Billing, SystemRoles.Cashier,
             SystemRoles.InsuranceDesk, SystemRoles.Dietitian, SystemRoles.MrdOfficer]),
        new(AdmittedLookup, "In-patients", "Look up the patients in the hospital to issue medicines to them, and see the discharges in progress",
            [SystemRoles.Pharmacist]),
        new(Admit, "In-patients", "Admit patients, edit and cancel admissions",
            [SystemRoles.FrontOffice, SystemRoles.Nurse, SystemRoles.Doctor, SystemRoles.HospitalAdmin]),
        new(Transfer, "In-patients", "Transfer patients between beds and wards",
            [SystemRoles.FrontOffice, SystemRoles.Nurse, SystemRoles.Doctor, SystemRoles.HospitalAdmin]),
        new(Discharge, "In-patients", "Initiate, revoke and complete discharges", [SystemRoles.Doctor, SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(MastersManage, "In-patients", "Set up wards, rooms and beds", [SystemRoles.HospitalAdmin]),
        new(BedsManage, "Beds", "Reserve and block beds, send beds for maintenance or cleaning",
            [SystemRoles.FrontOffice, SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(BedsHousekeeping, "Beds", "Work the housekeeping queue and release cleaned beds", [SystemRoles.Nurse, SystemRoles.HospitalAdmin]),
        new(NursingChart, "Nursing", "Nursing notes, handovers, intake/output, risk assessments and consultant visits", WardTeam),
        new(NursingMar, "Nursing", "Medication chart and medication administration record (MAR)", WardTeam),
        new(RestraintOrder, "Nursing", "Order, renew and end a patient's restraint (a doctor's order, for at most four hours at a time)", [SystemRoles.Doctor]),
        new(NursingInCharge, "Nursing", "Ward nurse in charge: see the verbal and telephone medication orders and nurses' stops not countersigned in time, and be told of each",
            [SystemRoles.HospitalAdmin]),
    ];
}

/// <summary>
/// In-patient care: admission/discharge/transfer, ward and bed management with a live bed board, housekeeping,
/// occupancy and census statistics, automatic bed/nursing/consultant-visit charges, nursing documentation including the
/// medication administration record, and the doctor's ward round (SRS WB-01..06, IPB auto charges, PH-03 MAR feed, EMR-01).
/// </summary>
public sealed class InpatientModule : IModule
{
    public string Name => "inpatient";

    public IEnumerable<PermissionDefinition> Permissions => InpatientPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => InpatientNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        InpatientRealtimeTopics.Register(services);
        services.AddScoped<AdmissionService>();
        services.AddScoped<MlcApprovals>();
        services.AddScoped<DischargeService>();
        services.AddScoped<BedService>();
        services.AddScoped<BedBoardService>();
        services.AddScoped<CensusService>();
        services.AddScoped<InpatientChargeService>();
        services.AddScoped<IServiceChargeSource, InpatientServiceCharges>();
        services.AddScoped<IPractitionerWorkSource, InpatientPractitionerWork>();
        services.AddScoped<HyFib.HealthCare360.Modules.Clinical.Services.IStayCareTeams, StayCareTeams>();
        services.Replace(ServiceDescriptor.Scoped<IRoomClassDirectory, RoomClassDirectory>());
        services.Replace(ServiceDescriptor.Scoped<IAdmissionDirectory, AdmissionDirectory>());
        services.Replace(ServiceDescriptor.Scoped<IStayDetailsSource, StayDetailsSource>());
        services.AddScoped<MarService>();
        services.AddScoped<IMarChartAhead>(sp => sp.GetRequiredService<MarService>());
        services.AddScoped<IWardMedicines, WardMedicines>();
        services.TryAddScoped<IAntimicrobialStewardship, NoAntimicrobialStewardship>();
        services.AddScoped<HyFib.HealthCare360.Modules.Patients.Domain.IDowntimePackSource, Features.DowntimePack.DowntimePackInpatient>();
        services.AddWitnessPurpose(MarService.DoseWitness);
        services.AddWitnessPurpose(DischargeService.AgainstAdviceWitness);
        services.AddScoped<AdmissionAccess>();
        services.AddScoped<WardRoundQueries>();
        services.AddScoped<EarlyWarningService>();
        services.AddScoped<IDischargeHoldSource, EarlyWarningDischargeHolds>();
        services.AddScoped<TransferService>();
        services.AddScoped<DowntimePrintService>();
        services.AddHostedService<BedDayChargeJob>();
        services.AddHostedService<CountersignOverdueJob>();
        services.AddHostedService<EarlyWarningReminderJob>();
        services.AddScoped<RestraintAlertService>();
        services.AddHostedService<RestraintAlertJob>();
        services.AddHostedService<MarChartAheadJob>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        MasterEndpoints.Map(endpoints);
        BedEndpoints.Map(endpoints);
        AdmissionEndpoints.Map(endpoints);
        DischargeEndpoints.Map(endpoints);
        CensusEndpoints.Map(endpoints);
        NursingEndpoints.Map(endpoints);
        SafetyEventEndpoints.Map(endpoints);
        RestraintEndpoints.Map(endpoints);
        MarEndpoints.Map(endpoints);
        RoundEndpoints.Map(endpoints);
        EarlyWarningEndpoints.Map(endpoints);
        TransferEndpoints.Map(endpoints);
        CarePlanEndpoints.Map(endpoints);
        DowntimePrintEndpoints.Map(endpoints);
    }
}
