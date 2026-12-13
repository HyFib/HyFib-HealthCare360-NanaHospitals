using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Domain;

namespace HyFib.HealthCare360.Modules.Inpatient.Features.Rounds;

/// <summary>
/// One in-patient on the ward round, with what needs the doctor's attention. "Seen", "note" and results are the
/// doctor's own when the round is a doctor's, and anyone's when it is a department's. For a restricted (VIP) patient the
/// name reads "Restricted patient", and the diagnosis and vital-sign details are left out, unless the user may open
/// restricted records; for a patient in a sensitive category the user does not hold, the diagnosis and vital-sign details
/// are left out (<see cref="IsConfidential"/>). <paramref name="News2Score"/> and its response carry the latest NEWS2 when
/// NEWS2 is the patient's chart; <paramref name="EarlyWarning"/> carries the latest early warning score on whichever chart
/// scored the stay (NEWS2, PEWS for a child where the hospital has switched it on, MEWS in pregnancy and for six weeks after
/// a delivery), with its name and the time of its set: the latest set that has a score, so it does not vanish when later
/// observations have none. For a restricted or confidential record it comes as chart, name, score, level and call, with
/// no summary (which names vital signs). <paramref name="EarlyWarningNote"/> says why the stay's latest observations have
/// no score ("PEWS is not switched on at this hospital (the chart awaits clinical sign-off)", "The observations at 11:30
/// have none of the PEWS parameters"); both are null with no observations this stay.
/// </summary>
public sealed record WardRoundPatient(
    Guid AdmissionId,
    string AdmissionNumber,
    Guid PatientId,
    string Uhid,
    string PatientName,
    Gender Gender,
    string? Age,
    Guid? WardId,
    string? WardName,
    string? BedLabel,
    bool IsCriticalCare,
    AdmissionStatus Status,
    DateTimeOffset AdmittedAt,
    int DayOfStay,
    DateOnly? ExpectedDischargeDate,
    string? ProvisionalDiagnosis,
    bool IsMlc,
    bool IsRestricted,
    Guid? ConsultantId,
    string? ConsultantName,
    bool IsPrimaryConsultant,
    bool HasActiveAllergies,
    bool HasCriticalAlerts,
    DateTimeOffset? LastVisitAt,
    bool SeenToday,
    DateTimeOffset? LastNoteAt,
    int ResultsToReview,
    bool HasCriticalResults,
    DateTimeOffset? VitalsAt,
    FlagSeverity? VitalsSeverity,
    IReadOnlyList<string> VitalsFlags,
    int? News2Score = null,
    News2Response? News2Response = null,
    bool News2Complete = false,
    bool HasOpenEscalation = false,
    EarlyWarningLatest? EarlyWarning = null,
    string? EarlyWarningNote = null)
{
    /// <summary>
    /// A record in a sensitive category the user does not hold (HIV, mental health, MTP, sexual violence): named, as on the
    /// bed board, without the diagnosis and vital-sign details.
    /// </summary>
    public bool IsConfidential { get; init; }
}

/// <summary>
/// The ward round (EMR-01 "IP rounds"): the in-patients under a doctor's care (their own admissions and those they have
/// visited during the stay) or a department's, in the ward's walking order within a page. It comes a page at a time, the
/// patients admitted first coming first: <paramref name="Total"/> is how many the round has in all, and
/// <paramref name="NextCursor"/> is what to ask for the next page with (<c>?cursor=</c>), or null on the last page.
/// </summary>
public sealed record WardRound(
    DateOnly Date,
    Guid? PractitionerId,
    Guid? DepartmentId,
    IReadOnlyList<WardRoundPatient> Patients,
    int Total,
    string? NextCursor);
