using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Common;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;

public sealed record DialysisMachineDto(
    Guid Id, string Code, string Model, string? Manufacturer, string? SerialNumber, string? Station, SeroStatus SeroDedication,
    DialysisMachineStatus Status, DateTimeOffset? LastDisinfectedAt, string? LastDisinfectionMethod, DateTimeOffset? LastUsedAt,
    bool NeedsDisinfection, bool IsActive, uint Version);

public sealed record SaveDialysisMachineRequest(
    string Code, string Model, string? Manufacturer, string? SerialNumber, string? Station, SeroStatus SeroDedication,
    DialysisMachineStatus Status, bool IsActive, uint? Version);

public sealed record RecordDisinfectionRequest(string Method);

public sealed record DialysisProfileDto(
    Guid Id, Guid PatientId, string Uhid, string PatientName, Gender Gender, string? Age, decimal DryWeightKg, VascularAccessType VascularAccess,
    string? AccessSite, DateOnly? AccessCreatedOn, IReadOnlyList<Weekday> ScheduleDays, DialysisShift Shift, int SessionMinutes, SeroStatus SeroStatus,
    DateOnly? SeroTestedOn, bool SeroRescreeningDue, DialyzerReusePolicy ReusePolicy, int MaxDialyzerUses, int EffectiveMaxDialyzerUses,
    Guid? NephrologistId, string? NephrologistName, string? PrimaryDiagnosis, string? AnticoagulationNotes, DateOnly EnrolledOn, bool IsActive, uint Version)
{
    /// <summary>Who changed the infection status last, who asked when a second person approved it, and the result it rests on.</summary>
    public string? SeroChangedByName { get; init; }

    public string? SeroChangeRequestedByName { get; init; }
    public Guid? SeroLabResultId { get; init; }

    /// <summary>A change asked for and waiting for a second person: the status in force stands until then.</summary>
    public Guid? InfectionStatusPendingApprovalId { get; init; }
}

/// <summary>A verified HBsAg, HCV or HIV result of the patient, recent enough to change their infection status on.</summary>
public sealed record InfectionResultDto(Guid Id, SeroStatus Infection, string TestName, string? Value, string? Flag, DateOnly VerifiedOn)
{
    /// <summary>The clinical test date: when the sample was collected, or the verification day for a result with no sample.</summary>
    public DateOnly TestedOn { get; init; }

    /// <summary>Whether <see cref="TestedOn"/> is the sample's collection date.</summary>
    public bool SampleCollected { get; init; }
}

/// <summary>Change the patient's infection status on the verified lab result that supports it.</summary>
/// <remarks>
/// <see cref="SeroStatus"/> is required (a missing one is refused, never read as sero-negative). For a patient awaiting serology,
/// sero-negative rests on the latest verified result of each of the three screens (HBsAg, anti-HCV, HIV) from the last 90 days,
/// all non-reactive; <see cref="LabResultId"/> is then one of them.
/// </remarks>
public sealed record ChangeInfectionStatusRequest(SeroStatus? SeroStatus, Guid LabResultId, string Reason, uint Version);

/// <summary>
/// Enrol or edit a dialysis patient. It carries no infection status: a new patient is awaiting serology until the lab result that
/// supports a status is recorded (<see cref="ChangeInfectionStatusRequest"/>).
/// </summary>
public sealed record SaveDialysisProfileRequest(
    decimal DryWeightKg, VascularAccessType VascularAccess, string? AccessSite, DateOnly? AccessCreatedOn, IReadOnlyList<Weekday> ScheduleDays,
    DialysisShift Shift, int SessionMinutes, DialyzerReusePolicy ReusePolicy, int MaxDialyzerUses,
    Guid? NephrologistId, string? PrimaryDiagnosis, string? AnticoagulationNotes, bool IsActive, uint? Version);

public sealed record DialyzerDto(
    Guid Id, Guid PatientId, string SerialNumber, string? Brand, string? Model, decimal? SurfaceAreaM2, int UsesCount, int MaxUses, int RemainingUses,
    DateTimeOffset? FirstUsedAt, DateTimeOffset? LastUsedAt, bool IsDiscarded, DateTimeOffset? DiscardedAt, string? DiscardReason);

public sealed record RegisterDialyzerRequest(string SerialNumber, string? Brand, string? Model, decimal? SurfaceAreaM2);

public sealed record DialysisReasonRequest(string Reason);

/// <param name="RescreeningReason">
/// The nephrologist's or dialysis medical officer's clinical reason (at least 10 characters) to go ahead although the sero-negative
/// patient's re-screening is overdue; without it an overdue patient is refused.
/// </param>
/// <param name="OrderId">
/// The doctor's EMR order the session is booked for (<c>GET /dialysis/orders</c>): the patient's, open, with a session still to
/// book. Its line in the EMR goes In progress when the first of its sessions starts and is completed once the sessions ordered are done.
/// </param>
public sealed record ScheduleDialysisRequest(
    Guid PatientId, DateOnly ScheduledDate, DialysisShift Shift, Guid? MachineId, Guid? VisitId, Guid? AdmissionId, string? RescreeningReason = null,
    Guid? OrderId = null);

public sealed record AssignDialysisMachineRequest(Guid MachineId, uint Version);

public sealed record PreDialysisRequest(decimal WeightKg, int Systolic, int Diastolic, int Pulse, decimal? TemperatureC, int? TargetUfMl);

/// <summary>Start with an existing (reused) dialyzer of this patient, or register a new one at the chair.</summary>
/// <param name="RescreeningReason">The clinical reason to start although the sero-negative patient's re-screening is overdue (as when scheduling).</param>
public sealed record StartDialysisRequest(
    Guid MachineId, Guid? DialyzerId, RegisterDialyzerRequest? NewDialyzer, int? HeparinLoadingUnits, int? HeparinHourlyUnits, string? RescreeningReason = null);

public sealed record AddDialysisReadingsRequest(IReadOnlyList<DialysisReading> Readings);

public sealed record CompleteDialysisRequest(
    decimal WeightKg, int Systolic, int Diastolic, int? Pulse, int? UfAchievedMl, IReadOnlyList<DialysisComplication>? Complications, string? ComplicationNotes);

public sealed record CancelDialysisRequest(string Reason, bool PatientDidNotCome);

public sealed record DialysisSessionListItem(
    Guid Id, string SessionNumber, Guid PatientId, string Uhid, string PatientName, DateOnly ScheduledDate, DialysisShift Shift,
    DialysisSessionStatus Status, Guid? MachineId, string? MachineCode, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, ChargeStatus ChargeStatus,
    uint Version);

public sealed record DialysisSessionDetail(
    Guid Id, string SessionNumber, Guid PatientId, string Uhid, string PatientName, SeroStatus? SeroStatus, decimal? DryWeightKg, Guid? VisitId,
    Guid? AdmissionId, DateOnly ScheduledDate, DialysisShift Shift, DialysisSessionStatus Status, Guid? MachineId, string? MachineCode,
    decimal? PreWeightKg, int? PreSystolic, int? PreDiastolic, int? PrePulse, decimal? PreTemperatureC, int? TargetUfMl, DateTimeOffset? PreAssessedAt,
    IReadOnlyList<DialysisReading> Readings, decimal? PostWeightKg, int? PostSystolic, int? PostDiastolic, int? PostPulse, int? UfAchievedMl,
    int? HeparinLoadingUnits, int? HeparinHourlyUnits, Guid? DialyzerId, string? DialyzerSerial, int? DialyzerUseNumber, int? DialyzerMaxUses,
    IReadOnlyList<DialysisComplication> Complications, string? ComplicationNotes, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, int? DurationMinutes,
    string? PerformedByName, string? CancelReason, ChargeStatus ChargeStatus, string? ChargeError, uint Version)
{
    /// <summary>The session was scheduled or started on an overdue re-screening of a sero-negative patient, on a doctor's reason.</summary>
    public bool RescreeningOverdue { get; init; }

    public string? RescreeningOverrideReason { get; init; }
    public string? RescreeningOverrideByName { get; init; }

    /// <summary>The patient's re-screening is overdue today: a start (or the booking) needs a doctor's clinical reason.</summary>
    public bool SeroRescreeningOverdueNow { get; init; }

    public DateOnly? SeroTestedOn { get; init; }

    /// <summary>The number of the doctor's EMR order the session was booked for; none for a session of the unit's own schedule.</summary>
    public string? OrderNumber { get; init; }
}

public sealed record DialysisBoardMachine(
    Guid Id, string Code, string? Station, SeroStatus SeroDedication, DialysisMachineStatus Status, bool NeedsDisinfection,
    IReadOnlyList<DialysisSessionListItem> Sessions);

public sealed record DialysisDuePatient(Guid PatientId, string Uhid, string PatientName, SeroStatus SeroStatus, DialysisShift Shift, bool SeroRescreeningDue);

/// <summary>Schedule board for one day (optionally one shift): machines by sero category, unassigned sessions, and patients due but not booked.</summary>
public sealed record DialysisBoard(
    DateOnly Date, DialysisShift? Shift, IReadOnlyList<DialysisBoardMachine> Machines, IReadOnlyList<DialysisSessionListItem> Unassigned,
    IReadOnlyList<DialysisDuePatient> DueNotScheduled);

/// <summary>
/// A doctor's EMR order for dialysis with a session still to book: <paramref name="SessionsBooked"/> are booked or running,
/// <paramref name="SessionsDone"/> given. <paramref name="Enrolled"/>: the patient has an active dialysis profile in the unit,
/// which a booking needs.
/// </summary>
public sealed record DialysisOrderListItem(
    Guid Id, string OrderNumber, Guid PatientId, string Uhid, string PatientName, string ServiceName, OrderPriority Priority, int SessionsOrdered,
    int SessionsBooked, int SessionsDone, Guid? OrderedByPractitionerId, string? OrderedByName, DateTimeOffset OrderedAt, string? Notes, bool Enrolled)
{
    /// <summary>The sessions ordered that are neither booked, running nor given.</summary>
    public int SessionsToBook => Math.Max(0, SessionsOrdered - SessionsBooked - SessionsDone);
}

public sealed class SaveDialysisMachineRequestValidator : AbstractValidator<SaveDialysisMachineRequest>
{
    public SaveDialysisMachineRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(16).Matches("^[A-Za-z0-9-]+$").WithMessage("Use letters, digits and hyphens (for example HD-01).");
        RuleFor(x => x.Model).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Manufacturer).MaximumLength(100);
        RuleFor(x => x.SerialNumber).MaximumLength(64);
        RuleFor(x => x.Station).MaximumLength(64);
    }
}

public sealed class RecordDisinfectionRequestValidator : AbstractValidator<RecordDisinfectionRequest>
{
    public RecordDisinfectionRequestValidator() => RuleFor(x => x.Method).NotEmpty().MaximumLength(100);
}

public sealed class ChangeInfectionStatusRequestValidator : AbstractValidator<ChangeInfectionStatusRequest>
{
    public ChangeInfectionStatusRequestValidator()
    {
        RuleFor(x => x.SeroStatus).NotNull().WithMessage("Choose the infection status: negative, HBsAg, HCV or HIV.")
            .IsInEnum().NotEqual(SeroStatus.AwaitingSerology)
            .WithMessage("A status comes with a lab result: choose negative, HBsAg, HCV or HIV.");
        RuleFor(x => x.LabResultId).NotEmpty().WithMessage("Choose the lab result that supports the change.");
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).SafeText(500);
        RuleFor(x => x.Version).SeenVersion();
    }
}

public sealed class SaveDialysisProfileRequestValidator : AbstractValidator<SaveDialysisProfileRequest>
{
    public SaveDialysisProfileRequestValidator()
    {
        RuleFor(x => x.DryWeightKg).InclusiveBetween(10m, 250m).WithMessage("Enter a dry weight between 10 and 250 kg.");
        RuleFor(x => x.AccessSite).SafeText(200);
        RuleFor(x => x.ScheduleDays).NotEmpty().WithMessage("Choose the dialysis days.")
            .Must(d => d.Distinct().Count() == d.Count && d.Count <= 7).WithMessage("Choose each day once.");
        RuleFor(x => x.SessionMinutes).InclusiveBetween(60, 720);
        RuleFor(x => x.MaxDialyzerUses).InclusiveBetween(1, 20);
        RuleFor(x => x.PrimaryDiagnosis).SafeText(300);
        RuleFor(x => x.AnticoagulationNotes).SafeText(1000);
    }
}

public sealed class RegisterDialyzerRequestValidator : AbstractValidator<RegisterDialyzerRequest>
{
    public RegisterDialyzerRequestValidator()
    {
        RuleFor(x => x.SerialNumber).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Brand).MaximumLength(100);
        RuleFor(x => x.Model).MaximumLength(100);
        RuleFor(x => x.SurfaceAreaM2).InclusiveBetween(0.1m, 3m);
    }
}

public sealed class DialysisReasonRequestValidator : AbstractValidator<DialysisReasonRequest>
{
    public DialysisReasonRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(300);
}

public sealed class ScheduleDialysisRequestValidator : AbstractValidator<ScheduleDialysisRequest>
{
    public ScheduleDialysisRequestValidator()
    {
        RuleFor(x => x.PatientId).NotEmpty();
        RuleFor(x => x.RescreeningReason).SafeText(500);
    }
}

public sealed class AssignDialysisMachineRequestValidator : AbstractValidator<AssignDialysisMachineRequest>
{
    public AssignDialysisMachineRequestValidator() => RuleFor(x => x.MachineId).NotEmpty();
}

public sealed class PreDialysisRequestValidator : AbstractValidator<PreDialysisRequest>
{
    public PreDialysisRequestValidator()
    {
        RuleFor(x => x.WeightKg).WeightKg();
        RuleFor(x => x.Systolic).Systolic();
        RuleFor(x => x.Diastolic).Diastolic();
        RuleFor(x => x.Pulse).Pulse();
        RuleFor(x => x.TemperatureC).TemperatureC();
        RuleFor(x => x.TargetUfMl).InclusiveBetween(0, 6000).WithMessage("Target ultrafiltration must be between 0 and 6000 ml.");
    }
}

public sealed class StartDialysisRequestValidator : AbstractValidator<StartDialysisRequest>
{
    public StartDialysisRequestValidator()
    {
        RuleFor(x => x.MachineId).NotEmpty();
        RuleFor(x => x).Must(x => (x.DialyzerId is null) != (x.NewDialyzer is null))
            .WithName("dialyzerId").WithMessage("Choose the patient's dialyzer or register a new one (not both).");
        RuleFor(x => x.NewDialyzer!).SetValidator(new RegisterDialyzerRequestValidator()).When(x => x.NewDialyzer is not null);
        RuleFor(x => x.RescreeningReason).SafeText(500);
        RuleFor(x => x.HeparinLoadingUnits).InclusiveBetween(0, 10_000);
        RuleFor(x => x.HeparinHourlyUnits).InclusiveBetween(0, 5_000);
    }
}

public sealed class AddDialysisReadingsRequestValidator : AbstractValidator<AddDialysisReadingsRequest>
{
    public AddDialysisReadingsRequestValidator(TimeProvider time)
    {
        RuleFor(x => x.Readings).NotEmpty().Must(r => r.Count <= 24).WithMessage("Send between 1 and 24 readings.");
        RuleForEach(x => x.Readings).ChildRules(r =>
        {
            r.RuleFor(v => v.At).NotInFuture(time);
            r.RuleFor(v => v.Systolic).Systolic();
            r.RuleFor(v => v.Diastolic).Diastolic();
            r.RuleFor(v => v.Pulse).Pulse();
            r.RuleFor(v => v.BloodFlowMlMin).InclusiveBetween(0, 600);
            r.RuleFor(v => v.UfRateMlHr).InclusiveBetween(0, 3000);
            r.RuleFor(v => v.VenousPressure).InclusiveBetween(-500, 500);
            r.RuleFor(v => v.ArterialPressure).InclusiveBetween(-500, 500);
            r.RuleFor(v => v.TransmembranePressure).InclusiveBetween(-500, 800);
            r.RuleFor(v => v.Notes).SafeText(300);
        });
    }
}

public sealed class CompleteDialysisRequestValidator : AbstractValidator<CompleteDialysisRequest>
{
    public CompleteDialysisRequestValidator()
    {
        RuleFor(x => x.WeightKg).WeightKg();
        RuleFor(x => x.Systolic).Systolic();
        RuleFor(x => x.Diastolic).Diastolic();
        RuleFor(x => x.Pulse).Pulse();
        RuleFor(x => x.UfAchievedMl).InclusiveBetween(0, 8000);
        RuleFor(x => x.ComplicationNotes).SafeText(1000);
    }
}

public sealed class CancelDialysisRequestValidator : AbstractValidator<CancelDialysisRequest>
{
    public CancelDialysisRequestValidator() => RuleFor(x => x.Reason).NotEmpty().SafeText(300);
}
