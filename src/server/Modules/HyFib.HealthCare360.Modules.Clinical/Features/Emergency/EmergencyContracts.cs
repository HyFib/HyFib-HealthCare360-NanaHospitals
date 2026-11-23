using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Approvals;

namespace HyFib.HealthCare360.Modules.Clinical.Features.Emergency;

/// <summary>
/// A patient on the ER board. Times are in minutes from arrival; a restricted patient the user may not open shows initials.
/// <paramref name="ClosingWaiting"/> is set while closing the case as died or absconded waits for a second person's approval.
/// </summary>
public sealed record ErBoardRow(
    Guid CaseId,
    Guid VisitId,
    Guid PatientId,
    string PatientName,
    string Uhid,
    string? Gender,
    int? AgeYears,
    DateTimeOffset ArrivedAt,
    ArrivalMode ArrivalMode,
    int? Level,
    string? ChiefComplaint,
    int MinutesInDepartment,
    int? DoorToTriageMinutes,
    int? DoorToDoctorMinutes,
    string? DoctorName,
    bool IsMlc,
    string? MlcNumber,
    bool MlcIntimationOverdue,
    uint Version,
    Guid? BayId = null,
    string? BayCode = null,
    EmergencyDisposition? ClosingWaiting = null);

/// <summary>The department now: who is in it, most urgent first, and how many at each level.</summary>
/// <param name="ByLevel">Patients at levels 1 to 5, in that order.</param>
public sealed record ErBoard(IReadOnlyList<ErBoardRow> Rows, int Untriaged, IReadOnlyList<int> ByLevel);

public sealed record EsiTriageDto(
    Guid Id,
    DateTimeOffset AssessedAt,
    string AssessedByName,
    string ChiefComplaint,
    int ComputedLevel,
    int Level,
    IReadOnlyList<string> Reasons,
    string? OverrideReason,
    int? Pulse,
    int? RespiratoryRate,
    int? SpO2,
    int? SystolicBp,
    int? DiastolicBp,
    decimal? TemperatureCelsius,
    int? Gcs,
    int? PainScore);

public sealed record MlcDto(
    Guid Id,
    string Number,
    DateTimeOffset IdentifiedAt,
    MlcBroughtBy BroughtBy,
    string? BroughtByName,
    MlcCause Cause,
    DateTimeOffset? IncidentAt,
    string? IncidentPlace,
    string Injuries,
    bool? ConsciousOnArrival,
    bool? SmellOfAlcohol,
    string DoctorName,
    string? DoctorRegistrationNumber,
    string PoliceStation,
    DateTimeOffset? IntimatedAt,
    MlcIntimationMode? IntimationMode,
    string? ReceivedBy,
    string? PoliceEntryNumber,
    bool IntimationOverdue,
    uint Version,
    bool IsChild = false,
    bool IsPocso = false,
    PocsoReportedTo? ReportedTo = null,
    MlcExaminationDto? Examination = null,
    string? InvestigatingOfficer = null,
    DateTimeOffset? ReportForwardedAt = null,
    DateTimeOffset? ReportDueAt = null,
    bool ReportOverdue = false);

/// <summary>A sexual-assault victim's medical examination, as recorded (BNSS 2023, s.184; for a child, POCSO Act 2012, s.27).</summary>
/// <param name="MissingSafeguards">
/// For a child's case found to be one only after the examination was recorded: what of s.27 the examination lacks.
/// </param>
public sealed record MlcExaminationDto(
    Guid ExaminerId,
    string ExaminerName,
    string? ExaminerRegistration,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    string ConsentGivenBy,
    ExaminationAttendant? AttendantKind,
    string? AttendantName,
    IReadOnlyList<PocsoSafeguard> MissingSafeguards);

public sealed record EmergencyCaseDetail(
    Guid Id,
    Guid VisitId,
    Guid PatientId,
    string PatientName,
    string Uhid,
    string? Gender,
    int? AgeYears,
    DateTimeOffset ArrivedAt,
    ArrivalMode ArrivalMode,
    int? Level,
    DateTimeOffset? TriagedAt,
    DateTimeOffset? DoctorSeenAt,
    string? DoctorName,
    EmergencyDisposition? Disposition,
    DateTimeOffset? DisposedAt,
    string? DisposedByName,
    string? DispositionNotes,
    string? ReferredTo,
    IReadOnlyList<EsiTriageDto> Triages,
    MlcDto? Mlc,
    uint Version,
    AgainstAdviceDto? AgainstAdvice = null,
    Guid? BayId = null,
    string? BayCode = null,
    DateTimeOffset? BayAssignedAt = null,
    WoundCertificateDto? WoundCertificate = null,
    bool IsMlc = false,
    ErDepartureDto? Departure = null,
    ErPendingDisposition? PendingDisposition = null,
    ErDeathCertificateDto? DeathCertificate = null);

/// <summary>
/// How a death or an abscondence closed the case (wave 3): the declared time of death and the death certificate it closed
/// with, or that the certificate is pending (<paramref name="CertificatePendingPostMortem"/>, or through the emergency
/// override, <paramref name="CertificateOverrideReason"/>); the police intimation recorded with it (null when the MLC
/// register's own stood for it, or the case is not medico-legal); and the second person who approved.
/// </summary>
public sealed record ErDepartureDto(
    DateTimeOffset? DiedAt,
    string? DeathCertificateNumber,
    bool DeathCertificatePending,
    bool CertificatePendingPostMortem,
    string? CertificateOverrideReason,
    ErPoliceIntimation? PoliceIntimation,
    string? ApprovedBy);

/// <summary>The case's closing waiting for a second person (died without its certificate, or absconded): the request, who asked and when.</summary>
public sealed record ErPendingDisposition(Guid ApprovalId, EmergencyDisposition Disposition, string Summary, string RequestedBy, DateTimeOffset RequestedAt);

/// <summary>
/// The patient's death certificate as the doctor closing an open case as died sees it: its number, whether the case can close
/// with it (<paramref name="Settled"/>: confirmed by a second doctor, reported, or at a facility that asks for no confirmation),
/// what the doctor is told, the time of death on it (the one declared must agree with it within 10 minutes, and the patient
/// is marked deceased from it), and whether it names a stay on the ward (<paramref name="OtherStay"/>: the case then closes
/// neither with it nor through the emergency override until the certificate is corrected).
/// </summary>
public sealed record ErDeathCertificateDto(Guid Id, string SerialNumber, bool Settled, string Status, DateTimeOffset DiedAt, bool OtherStay);

/// <summary>The case closed (<paramref name="Closed"/>), or the request for a second person to approve closing it (<paramref name="Asked"/>, answered 202).</summary>
public sealed record ErDispositionOutcome(EmergencyCaseDetail? Closed, ApprovalRequestDto? Asked);

/// <summary>
/// A bay of the emergency department and who is in it: the case, the patient (initials for a restricted record the user
/// may not open), their level and since when. A free bay has no case. <paramref name="ClosingWaiting"/> is set while closing
/// the case as died waits for approval (an abscondence frees the bay when it is asked for).
/// </summary>
public sealed record ErBayDto(
    Guid Id,
    string Code,
    ErArea Area,
    int DisplayOrder,
    bool IsActive,
    Guid? CaseId,
    string? PatientName,
    string? Uhid,
    int? Level,
    DateTimeOffset? Since,
    uint Version,
    EmergencyDisposition? ClosingWaiting = null);

/// <summary>The department's bays in board order, with how many are free (in use, no patient) and taken.</summary>
public sealed record ErBays(IReadOnlyList<ErBayDto> Bays, int Free, int Occupied);

/// <summary>Adds a bay, or changes one (<paramref name="Version"/>: the bay's).</summary>
public sealed record SaveErBayRequest(string Code, ErArea Area, int DisplayOrder, bool IsActive, uint? Version);

/// <summary>Puts the patient in a bay, or moves them to another. <paramref name="Version"/>: the case's.</summary>
public sealed record AssignBayRequest(Guid BayId, uint Version);

/// <summary>The wound certificate of a medico-legal case, as written and, once signed, by whom.</summary>
public sealed record WoundCertificateDto(
    Guid Id,
    DateTimeOffset ExaminedAt,
    string IdentificationMarks,
    string? History,
    IReadOnlyList<WoundInjury> Injuries,
    string? Remarks,
    bool IsSigned,
    DateTimeOffset? SignedAt,
    string? DoctorName,
    string? DoctorRegistration,
    uint Version);

/// <summary>Writes the wound certificate while it is a draft. <paramref name="Version"/>: the certificate's, once it exists.</summary>
public sealed record SaveWoundCertificateRequest(
    DateTimeOffset ExaminedAt, string IdentificationMarks, string? History, IReadOnlyList<WoundInjury> Injuries, string? Remarks, uint? Version);

/// <summary>
/// The medico-legal report for a court, made from the MLC record: the court and the case it is for, and the police's
/// requisition it answers.
/// </summary>
public sealed record CourtReportRequest(string Court, string? CaseReference, string? Requisition);

/// <summary>A patient who left against medical advice: who signed (or "refused to sign"), the doctor who explained the risks, the witness and the scanned form.</summary>
public sealed record AgainstAdviceDto(AgainstAdviceSignatory SignedBy, string? SignatoryName, string? Relationship, string DoctorName, string WitnessName, Guid? SignedFormFileId);

/// <summary>A triage: the answers at decision points A to C, the measured vitals, and the level if the nurse assigns another.</summary>
public sealed record TriageRequest(
    string ChiefComplaint,
    ArrivalMode ArrivalMode,
    bool NeedsLifeSavingIntervention,
    bool HighRiskSituation,
    bool ConfusedLethargicOrDisoriented,
    bool SevereDistress,
    int ExpectedResources,
    int? Pulse,
    int? RespiratoryRate,
    int? SpO2,
    int? SystolicBp,
    int? DiastolicBp,
    decimal? TemperatureCelsius,
    int? Gcs,
    int? PainScore,
    int? Level,
    string? OverrideReason,
    uint Version);

/// <summary>The answers and vitals typed so far, for the level the algorithm gives before the triage is saved.</summary>
public sealed record TriagePreviewRequest(
    bool NeedsLifeSavingIntervention,
    bool HighRiskSituation,
    bool ConfusedLethargicOrDisoriented,
    bool SevereDistress,
    int ExpectedResources,
    int? Pulse,
    int? RespiratoryRate,
    int? SpO2,
    int? SystolicBp,
    int? DiastolicBp,
    decimal? TemperatureCelsius,
    int? Gcs,
    int? PainScore);

/// <summary>The level the algorithm gives for the answers and vitals typed so far.</summary>
public sealed record TriagePreview(int Level, IReadOnlyList<string> Reasons, bool DangerZoneVitals);

public sealed record CaseVersionRequest(uint Version);

/// <summary>
/// Where the patient goes. LAMA goes with <paramref name="AgainstAdvice"/>: who signed the form (or that the patient
/// refused), the doctor who explained the risks and a witness's confirmation (maker-checker, slice 8). A death goes with
/// <paramref name="DiedAt"/>, the time of death as declared, and closes at once only with the patient's death certificate a
/// second doctor confirmed; without one it is asked for, for a second doctor to approve: a medico-legal death whose
/// certificate waits for the post-mortem (<paramref name="CertificatePendingPostMortem"/>), or any other through the
/// emergency override (<paramref name="OverrideReason"/>, the clinical reason, at least 10 characters). An abscondence is
/// asked for, for a second person to approve. A medico-legal death or abscondence goes with
/// <paramref name="PoliceIntimation"/>, unless the MLC register already records the police intimation (wave 3).
/// </summary>
public sealed record DispositionRequest(
    EmergencyDisposition Disposition,
    string? Notes,
    string? ReferredTo,
    uint Version,
    AgainstAdviceRequest? AgainstAdvice = null,
    DateTimeOffset? DiedAt = null,
    bool CertificatePendingPostMortem = false,
    string? OverrideReason = null,
    ErPoliceIntimation? PoliceIntimation = null);

/// <summary>Opens or corrects the case's MLC entry. <paramref name="Version"/>: the entry's, when correcting one.</summary>
/// <param name="ChildVictim">
/// Whether the patient is under 18, said by the doctor for a sexual assault when the date of birth is not known; a date of
/// birth under 18 makes the patient a child whatever is said.
/// </param>
public sealed record SaveMlcRequest(
    MlcBroughtBy BroughtBy,
    string? BroughtByName,
    MlcCause Cause,
    DateTimeOffset? IncidentAt,
    string? IncidentPlace,
    string Injuries,
    bool? ConsciousOnArrival,
    bool? SmellOfAlcohol,
    string PoliceStation,
    string? DoctorRegistrationNumber,
    uint? Version,
    bool? ChildVictim = null);

/// <param name="ReportedTo">For a sexual offence against a child: the Special Juvenile Police Unit or the local police (POCSO s.19(1)).</param>
public sealed record MlcIntimationRequest(
    DateTimeOffset IntimatedAt, MlcIntimationMode Mode, string ReceivedBy, string? PoliceEntryNumber, uint Version, PocsoReportedTo? ReportedTo = null);

/// <summary>The medical examination of a victim of sexual assault, by the examining doctor in the practitioner master.</summary>
/// <param name="ConsentGivenBy">Who consented: the patient, or a person competent to consent for them, with their relation.</param>
/// <param name="AttendantKind">For a child: who was present (POCSO s.27(3)–(4)).</param>
public sealed record MlcExaminationRequest(
    Guid ExaminerId, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string ConsentGivenBy, ExaminationAttendant? AttendantKind,
    string? AttendantName, uint Version);

/// <summary>The examination's report forwarded to the investigating officer (BNSS s.184(6)).</summary>
public sealed record MlcReportRequest(DateTimeOffset ForwardedAt, string InvestigatingOfficer, uint Version);

public sealed record MlcRegisterRow(
    Guid Id,
    Guid CaseId,
    string Number,
    DateTimeOffset IdentifiedAt,
    string PatientName,
    string Uhid,
    MlcCause Cause,
    string PoliceStation,
    DateTimeOffset? IntimatedAt,
    string? ReceivedBy,
    bool IntimationOverdue,
    string DoctorName,
    bool IsPocso = false,
    DateTimeOffset? ReportDueAt = null,
    DateTimeOffset? ReportForwardedAt = null,
    bool ReportOverdue = false,
    bool PocsoSafeguardsMissing = false);

public sealed class TriageRequestValidator : AbstractValidator<TriageRequest>
{
    public TriageRequestValidator()
    {
        RuleFor(x => x.ChiefComplaint).NotEmpty().SafeText(300);
        RuleFor(x => x.ArrivalMode).IsInEnum();
        RuleFor(x => x.ExpectedResources).InclusiveBetween(0, 2);
        RuleFor(x => x.Pulse).InclusiveBetween(0, 300);
        RuleFor(x => x.RespiratoryRate).InclusiveBetween(0, 100);
        RuleFor(x => x.SpO2).InclusiveBetween(0, 100);
        RuleFor(x => x.SystolicBp).InclusiveBetween(0, 300);
        RuleFor(x => x.DiastolicBp).InclusiveBetween(0, 250);
        RuleFor(x => x.TemperatureCelsius).InclusiveBetween(25m, 45m);
        RuleFor(x => x.Gcs).InclusiveBetween(3, 15);
        RuleFor(x => x.PainScore).InclusiveBetween(0, 10);
        RuleFor(x => x.Level).InclusiveBetween(1, 5);
        RuleFor(x => x.OverrideReason).SafeText(300);
    }
}

public sealed class TriagePreviewRequestValidator : AbstractValidator<TriagePreviewRequest>
{
    public TriagePreviewRequestValidator()
    {
        RuleFor(x => x.ExpectedResources).InclusiveBetween(0, 2);
    }
}

public sealed class DispositionRequestValidator : AbstractValidator<DispositionRequest>
{
    public DispositionRequestValidator()
    {
        RuleFor(x => x.Disposition).IsInEnum();
        RuleFor(x => x.Notes).SafeText(1000);
        RuleFor(x => x.ReferredTo).SafeText(200);
        RuleFor(x => x.AgainstAdvice).NotNull().When(x => x.Disposition == EmergencyDisposition.Lama)
            .WithMessage("Record who signed the LAMA form (or that the patient refused to sign), and a witness who confirms with their own user name and password.");
        RuleFor(x => x.AgainstAdvice!).SetValidator(new AgainstAdviceRequestValidator()).When(x => x.AgainstAdvice is not null);

        // A death or an abscondence (wave 3).
        RuleFor(x => x.DiedAt).NotNull().When(x => x.Disposition == EmergencyDisposition.Died).WithMessage("Enter the time of death as declared.");
        RuleFor(x => x.CertificatePendingPostMortem).Equal(false).When(x => x.Disposition != EmergencyDisposition.Died)
            .WithMessage("Only a death waits for the post-mortem.");
        RuleFor(x => x.OverrideReason).SafeText(500);
        RuleFor(x => x.OverrideReason).Must(r => r!.Trim().Length >= ErDepartureRules.MinimumOverrideReason).When(x => !string.IsNullOrWhiteSpace(x.OverrideReason))
            .WithMessage($"Give the clinical reason for closing the death without its certificate (at least {ErDepartureRules.MinimumOverrideReason} characters).");
        RuleFor(x => x.OverrideReason).Empty().When(x => x.Disposition != EmergencyDisposition.Died || x.CertificatePendingPostMortem)
            .WithMessage("The emergency override is for a death closed without its certificate whose post-mortem is not pending.");
        RuleFor(x => x.PoliceIntimation!).SetValidator(new ErPoliceIntimationValidator()).When(x => x.PoliceIntimation is not null);
    }
}

public sealed class ErPoliceIntimationValidator : AbstractValidator<ErPoliceIntimation>
{
    public ErPoliceIntimationValidator()
    {
        RuleFor(x => x.PoliceStation).NotEmpty().WithMessage("Name the police station that was told.").SafeText(200);
        RuleFor(x => x.IntimatedAt).NotEmpty().WithMessage("Enter when the police were told.");
        RuleFor(x => x.InformedBy).NotEmpty().WithMessage("Say who informed the police (and the officer who took it, if known).").SafeText(200);
        RuleFor(x => x.Reference).SafeText(100);
    }
}

public sealed class SaveMlcRequestValidator : AbstractValidator<SaveMlcRequest>
{
    public SaveMlcRequestValidator()
    {
        RuleFor(x => x.BroughtBy).IsInEnum();
        RuleFor(x => x.BroughtByName).SafeText(200);
        RuleFor(x => x.Cause).IsInEnum();
        RuleFor(x => x.IncidentPlace).SafeText(300);
        RuleFor(x => x.Injuries).NotEmpty().SafeText(4000);
        RuleFor(x => x.PoliceStation).NotEmpty().SafeText(200);
        RuleFor(x => x.DoctorRegistrationNumber).SafeText(64);
    }
}

public sealed class MlcIntimationRequestValidator : AbstractValidator<MlcIntimationRequest>
{
    public MlcIntimationRequestValidator()
    {
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.ReceivedBy).NotEmpty().SafeText(200);
        RuleFor(x => x.PoliceEntryNumber).SafeText(64);
        RuleFor(x => x.ReportedTo).IsInEnum();
    }
}

public sealed class MlcExaminationRequestValidator : AbstractValidator<MlcExaminationRequest>
{
    public MlcExaminationRequestValidator()
    {
        RuleFor(x => x.ExaminerId).NotEmpty();
        RuleFor(x => x.ConsentGivenBy).NotEmpty().SafeText(200);
        RuleFor(x => x.AttendantKind).IsInEnum();
        RuleFor(x => x.AttendantName).SafeText(200);
    }
}

public sealed class MlcReportRequestValidator : AbstractValidator<MlcReportRequest>
{
    public MlcReportRequestValidator()
    {
        RuleFor(x => x.InvestigatingOfficer).NotEmpty().SafeText(200);
    }
}

public sealed class CaseVersionRequestValidator : AbstractValidator<CaseVersionRequest>;

public sealed class SaveErBayRequestValidator : AbstractValidator<SaveErBayRequest>
{
    public SaveErBayRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().SafeText(16);
        RuleFor(x => x.Area).IsInEnum();
        RuleFor(x => x.DisplayOrder).InclusiveBetween(0, 10_000);
    }
}

public sealed class AssignBayRequestValidator : AbstractValidator<AssignBayRequest>
{
    public AssignBayRequestValidator() => RuleFor(x => x.BayId).NotEmpty();
}

public sealed class SaveWoundCertificateRequestValidator : AbstractValidator<SaveWoundCertificateRequest>
{
    public SaveWoundCertificateRequestValidator()
    {
        RuleFor(x => x.IdentificationMarks).NotEmpty().SafeText(500);
        RuleFor(x => x.History).SafeText(2000);
        RuleFor(x => x.Remarks).SafeText(2000);
        RuleFor(x => x.Injuries).NotEmpty().Must(i => i.Count <= 50).WithMessage("Up to 50 injuries.");
        RuleForEach(x => x.Injuries).ChildRules(i =>
        {
            i.RuleFor(x => x.Number).InclusiveBetween(1, 50);
            i.RuleFor(x => x.Kind).IsInEnum();
            i.RuleFor(x => x.Site).NotEmpty().SafeText(200);
            i.RuleFor(x => x.Size).SafeText(100);
            i.RuleFor(x => x.Description).NotEmpty().SafeText(500);
            i.RuleFor(x => x.Weapon).IsInEnum();
            i.RuleFor(x => x.Age).NotEmpty().SafeText(100);
            i.RuleFor(x => x.Nature).IsInEnum();
            i.RuleFor(x => x.Clause).IsInEnum();
            i.RuleFor(x => x.ReservedFor).SafeText(200);
        });
    }
}

public sealed class CourtReportRequestValidator : AbstractValidator<CourtReportRequest>
{
    public CourtReportRequestValidator()
    {
        RuleFor(x => x.Court).NotEmpty().SafeText(200);
        RuleFor(x => x.CaseReference).SafeText(100);
        RuleFor(x => x.Requisition).SafeText(200);
    }
}
