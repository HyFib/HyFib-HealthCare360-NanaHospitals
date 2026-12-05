using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Contracts;

// The out-patient journey's mandatory steps (SRS 2.3.D, OPW-): appointment or walk-in check-in, vital signs before the
// consultation, the consultation's outcome, the pharmacy, and both bills. Patients owns the check-in and puts the journey
// together; every other step is reported by the module that owns its facts, through IOutpatientJourneySource, as the
// discharge holds are (IDischargeHoldSource): Clinical the vitals and the consultation, Pharmacy the pharmacy and its bill,
// Billing the consultation bill. Each step's own service refuses what comes out of order; none references a higher layer.

/// <summary>A step of an out-patient visit, in the order the hospital takes them.</summary>
public enum OutpatientStep
{
    /// <summary>Checked in from an appointment, or registered as a walk-in by the front desk (Patients).</summary>
    CheckIn = 0,

    /// <summary>Vital signs recorded for the visit, or why they were not taken (Clinical).</summary>
    Vitals,

    /// <summary>The consultation's outcome: a signed prescription for the visit, or "no medicines prescribed" (Clinical).</summary>
    Consultation,

    /// <summary>Every prescribed medicine dispensed, or the rest declined, bought outside or not in stock (Pharmacy).</summary>
    Pharmacy,

    /// <summary>The bill of the consultation charged at check-in settled (Billing).</summary>
    ConsultationBill,

    /// <summary>The pharmacy invoices of the visit settled (Pharmacy).</summary>
    PharmacyBill,
}

/// <summary>Where a step of the journey stands.</summary>
public enum OutpatientStepStatus
{
    /// <summary>Not done yet: it holds the gates that need it.</summary>
    Pending = 0,

    Done,

    /// <summary>Not done, and let go by someone allowed to, with a reason (visits.journey.override).</summary>
    Overridden,

    /// <summary>The visit does not need it: a teleconsultation's vitals, no prescription for the pharmacy, a free follow-up's bill.</summary>
    NotApplicable,
}

/// <summary>The moments the journey is checked, each by the service that takes the step.</summary>
public enum OutpatientGate
{
    /// <summary>The doctor starts the consultation (the queue token started, or an encounter started for the visit): the vitals are needed.</summary>
    StartConsultation = 0,

    /// <summary>The doctor finishes the consultation (the queue token completed): the vitals and the consultation's outcome are needed.</summary>
    ConcludeConsultation,

    /// <summary>The visit is completed: every step is needed.</summary>
    CompleteVisit,
}

/// <summary>
/// What Patients knows of the visit, handed to every <see cref="IOutpatientJourneySource"/> so none reads the visit again.
/// </summary>
/// <param name="Urgent">Checked in on an emergency or priority token: the doctor may see the patient before the vitals.</param>
/// <param name="Teleconsultation">A teleconsultation: no vitals are taken at the hospital.</param>
/// <param name="FreeFollowUp">A free follow-up with the same doctor: there is no consultation bill.</param>
/// <param name="PayerCovers">
/// A payer stands behind the visit: an insurer, a corporate or a government scheme the front desk put it on at check-in, with
/// the patient's cover verified by a second person (PayerChoice). What is left on credit to it is covered; a self-paying
/// patient's credit is not.
/// </param>
public sealed record OutpatientVisitFacts(
    Guid VisitId,
    Guid PatientId,
    Guid FacilityId,
    string VisitNumber,
    bool Urgent,
    bool Teleconsultation,
    bool FreeFollowUp,
    bool PayerCovers);

/// <summary>One step of a visit's journey, as the module that owns it reports it.</summary>
/// <param name="Summary">
/// What was done, or what is awaited, in words for the screen and the refusal: "Recorded at 10:05", "1 of 3 medicines is not
/// dispensed or accounted for".
/// </param>
public sealed record OutpatientStepReport(OutpatientStep Step, OutpatientStepStatus Status, string Summary)
{
    /// <summary>For a pending step, the code of the refusal it causes ("opd.vitals_pending").</summary>
    public string? HoldCode { get; init; }

    /// <summary>Who did it, when it is done.</summary>
    public Guid? ByUserId { get; init; }

    /// <summary>When it was done.</summary>
    public DateTimeOffset? At { get; init; }

    public static OutpatientStepReport Pending(OutpatientStep step, string holdCode, string summary) =>
        new(step, OutpatientStepStatus.Pending, summary) { HoldCode = holdCode };

    public static OutpatientStepReport Done(OutpatientStep step, string summary, Guid? byUserId, DateTimeOffset? at) =>
        new(step, OutpatientStepStatus.Done, summary) { ByUserId = byUserId, At = at };

    public static OutpatientStepReport NotApplicable(OutpatientStep step, string summary) =>
        new(step, OutpatientStepStatus.NotApplicable, summary);
}

/// <summary>
/// A module's word on the journey of an out-patient visit: the steps whose facts it owns. Registered by each module
/// (<c>services.AddScoped&lt;IOutpatientJourneySource, …&gt;()</c>) and read together by Patients, which applies the
/// overrides and refuses a gate while a step it needs is pending.
/// </summary>
public interface IOutpatientJourneySource
{
    /// <summary>One report for each step this module owns.</summary>
    Task<IReadOnlyList<OutpatientStepReport>> StepsAsync(OutpatientVisitFacts visit, CancellationToken cancellationToken);
}

/// <summary>The setting that makes the steps mandatory, and the steps each gate needs.</summary>
public static class OutpatientJourneyRules
{
    /// <summary>
    /// On (the default, hospital-wide or for a facility): each step of an out-patient visit is enforced by its service. Off,
    /// nothing is refused and the journey is only shown. Turning it off waits for a second administrator (SettingGuard).
    /// </summary>
    public const string Setting = "patients.outpatientJourney.mandatory";

    /// <summary>Whether the facility enforces the steps (<see cref="Setting"/>, on unless set to false).</summary>
    public static async Task<bool> MandatoryAsync(ISettingsService settings, Guid facilityId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return await settings.GetAsync<bool?>(Setting, facilityId, cancellationToken) ?? true;
    }

    /// <summary>The steps the gate needs done (or not applicable, or overridden).</summary>
    public static IReadOnlyList<OutpatientStep> Needs(OutpatientGate gate) => gate switch
    {
        OutpatientGate.StartConsultation => [OutpatientStep.Vitals],
        OutpatientGate.ConcludeConsultation => [OutpatientStep.Vitals, OutpatientStep.Consultation],
        _ => Enum.GetValues<OutpatientStep>(),
    };
}

/// <summary>Which of an out-patient visit's two bills a <see cref="VisitBillSettled"/> is about.</summary>
public enum OutpatientBill
{
    /// <summary>The hospital's bill holding the consultation charged at check-in (Billing).</summary>
    Consultation = 0,

    /// <summary>A pharmacy invoice of the medicines dispensed on the visit's prescription (Pharmacy).</summary>
    Pharmacy,
}

/// <summary>How a bill of the visit was settled.</summary>
public enum VisitBillSettlement
{
    /// <summary>Nothing is left for the patient to pay: paid, covered by the payer, or cleared by a credit note or write-off.</summary>
    Paid = 0,

    /// <summary>Left on credit to the payer the visit is on (an insurer, a corporate or a government scheme).</summary>
    OnPayerCredit,
}

// The journey's events, for the modules that follow a visit's steps (task lists, the patient's messages). Each is raised by
// the module that owns the fact, in the transaction that records it, for any visit the fact names; a module that wants only
// the visits the journey covers (out-patient and teleconsultation visits) looks the visit up. A step with several facts (two
// prescriptions, two invoices) is complete once all are: GET /api/v1/visits/{id}/journey is the authority.

/// <summary>
/// Vital signs were recorded for the visit (<paramref name="VitalSignsId"/>), or a nurse or doctor recorded why they were not
/// taken (<paramref name="NotTakenReason"/>). Raised by Clinical.
/// </summary>
public sealed record VisitVitalsResolved(
    Guid VisitId,
    Guid PatientId,
    Guid FacilityId,
    Guid? VitalSignsId,
    string? NotTakenReason,
    Guid? ByUserId,
    DateTimeOffset At) : DomainEvent;

/// <summary>
/// The consultation has its outcome: a prescription for the visit was signed (<paramref name="PrescriptionId"/>), or the doctor
/// recorded that no medicines were prescribed. Raised by Clinical, once per prescription signed or outcome recorded.
/// </summary>
public sealed record VisitConsultationConcluded(
    Guid VisitId,
    Guid PatientId,
    Guid FacilityId,
    Guid? PrescriptionId,
    bool NoMedicinesPrescribed,
    Guid? ByUserId,
    DateTimeOffset At) : DomainEvent;

/// <summary>
/// The visit's pharmacy step is resolved: every prescription of the visit in the pharmacy queue
/// (<paramref name="QueueEntryIds"/>) is dispensed, or closed with what was left declined, bought outside or not in stock.
/// Raised by Pharmacy, by the dispensing or the closing that resolves the last of them.
/// </summary>
public sealed record VisitPharmacyResolved(
    Guid VisitId,
    Guid PatientId,
    Guid FacilityId,
    IReadOnlyList<Guid> QueueEntryIds,
    Guid? ByUserId,
    DateTimeOffset At) : DomainEvent;

/// <summary>
/// A bill of the visit was settled: the hospital bill holding its consultation (Billing), or a pharmacy invoice of its
/// medicines (Pharmacy). <paramref name="DocumentId"/> and <paramref name="DocumentNumber"/> are the bill's or the invoice's.
/// </summary>
public sealed record VisitBillSettled(
    Guid VisitId,
    Guid PatientId,
    Guid FacilityId,
    OutpatientBill Bill,
    Guid DocumentId,
    string DocumentNumber,
    decimal Amount,
    VisitBillSettlement Settlement,
    Guid? ByUserId,
    DateTimeOffset At) : DomainEvent;

/// <summary>
/// Someone allowed to (visits.journey.override) let a pending step of the visit go, with a reason, recorded on the visit
/// and audited as critical. <paramref name="HoldCode"/> is the code of what was pending. Raised by Patients.
/// </summary>
public sealed record VisitJourneyHoldOverridden(
    Guid VisitId,
    Guid PatientId,
    Guid FacilityId,
    OutpatientStep Step,
    string HoldCode,
    string Reason,
    Guid ByUserId,
    DateTimeOffset At) : DomainEvent;
