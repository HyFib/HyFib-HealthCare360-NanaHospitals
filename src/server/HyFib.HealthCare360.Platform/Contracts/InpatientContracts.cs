using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>Whether a stay goes on, as the modules that act on it need to know.</summary>
public enum StayStatus
{
    /// <summary>The patient is in a bed: admitted, or with the discharge begun.</summary>
    Open = 0,

    /// <summary>The stay has ended, however it ended: discharged, referred, against advice, absconded or died.</summary>
    Discharged,

    /// <summary>The admission was made in error, or the patient never came.</summary>
    Cancelled,
}

/// <summary>
/// An admission as the modules below Inpatient see it: its number, its patient and whether the stay goes on; the facility
/// it is in (<see cref="FacilityId"/>) and its own in-patient visit (<see cref="VisitId"/>).
/// </summary>
public sealed record StaySummary(Guid AdmissionId, string AdmissionNumber, Guid PatientId, StayStatus Status)
{
    /// <summary>The facility the patient is admitted in.</summary>
    public Guid FacilityId { get; init; }

    /// <summary>The stay's own in-patient visit, which closes with it.</summary>
    public Guid? VisitId { get; init; }
}

/// <summary>
/// Whose stay an admission id a request names is (<see cref="StaySummary"/>): the modules that take a client's
/// <c>admissionId</c> beside a patient (an order, a prescription, a chart) store it only when it is that patient's own stay,
/// and, where they pass a facility, in it. A wrong one is a field error on <c>admissionId</c>, and nothing is stored.
/// </summary>
public static class StayOwnership
{
    /// <summary>
    /// Why <paramref name="stay"/> (null when no admission has the id) is not the stay of <paramref name="patientId"/> (in
    /// <paramref name="facilityId"/> when given); null when it is. Another patient's admission is not named back: its number
    /// is that patient's.
    /// </summary>
    public static Error? Refusal(StaySummary? stay, Guid patientId, Guid? facilityId = null)
    {
        if (stay is null)
        {
            return Error.Field("admissionId", "This admission was not found. Choose the patient's own admission.");
        }

        if (stay.PatientId != patientId)
        {
            return Error.Field("admissionId", "This admission is not this patient's. Choose the patient's own admission.");
        }

        return facilityId is { } facility && stay.FacilityId != facility
            ? Error.Field("admissionId", $"Admission {stay.AdmissionNumber} is in another facility.")
            : null;
    }
}

/// <summary>
/// A maternity stay (a maternity admission, or a stay with a bed in a maternity ward that day): the admission and when it
/// began.
/// </summary>
public sealed record MaternityStay(Guid AdmissionId, DateTimeOffset AdmittedAt);

/// <summary>
/// Implemented by the Inpatient module, which keeps the admissions, for the modules below it that act on a stay: Clinical
/// takes no order for a stay that has ended, and scores a woman in a maternity stay on the maternity early warning chart;
/// the pharmacy indents and issues only for the patient's own stay, in its facility, while it goes on; the laboratory finds
/// the stay's tests drawn and not resulted, which hold its discharge.
/// </summary>
public interface IAdmissionDirectory
{
    /// <summary>The admission with this id, in any facility; null when there is none.</summary>
    Task<StaySummary?> FindAsync(Guid admissionId, CancellationToken cancellationToken);

    /// <summary>
    /// The patient's maternity stay on <paramref name="day"/> (the hospital's calendar day), in any facility: a maternity
    /// admission begun by the end of that day and not ended before it, or a stay whose bed history has the patient in a
    /// maternity ward at some time that day (whatever ward the stay is in now), never a cancelled one; the latest begun when
    /// there are several; null when there is none.
    /// </summary>
    Task<MaternityStay?> MaternityStayAsync(Guid patientId, DateOnly day, CancellationToken cancellationToken);
}

/// <summary>
/// Work of a stay that keeps the patient in the hospital: an operation under way in the theatre, however the stay is to
/// end; or, for a planned discharge only (<see cref="PlannedDischargeOnly"/>), a discharge summary not yet signed, an
/// early-warning escalation nobody has answered, or tests drawn whose results are not out. <see cref="Code"/> is the code
/// the discharge is refused with; <see cref="Message"/> names the work and says what is to be done first.
/// </summary>
public sealed record DischargeHold(string Code, string Message)
{
    /// <summary>
    /// Holds only a planned discharge (home, or referred to another hospital); a death, a patient who left against advice
    /// or absconded keeps its own rules and is not held by it (an unsigned discharge summary).
    /// </summary>
    public bool PlannedDischargeOnly { get; init; }

    /// <summary>
    /// A clinical hold a doctor may discharge over, giving the clinical reason for going anyway (at least ten characters:
    /// for results still to come, how they will be followed up and by whom), kept in the audit trail at Critical with the
    /// holds gone over: an early-warning escalation nobody has answered, tests drawn and not resulted. Every other hold is
    /// absolute (the theatre, a transfusion running, the discharge summary, a restraint): its work is finished first.
    /// </summary>
    public bool Overridable { get; init; }

    /// <summary>
    /// What exactly the hold names (the escalations, the tests), as a short fingerprint (<see cref="OccurrenceOf"/>): a
    /// doctor's acknowledgement names it, so a hold of the same kind that names more (an escalation or a test that came
    /// since) is a new hold to see and give a reason for. Null for a hold that names nothing beyond its code.
    /// </summary>
    public string? Occurrence { get; init; }

    /// <summary>What a doctor's acknowledgement of the hold names: <see cref="Occurrence"/>, or the code for a hold without one.</summary>
    public string Key => Occurrence ?? Code;

    /// <summary>The occurrence of a hold of <paramref name="code"/> naming <paramref name="items"/> (stable ids or names), whatever their order.</summary>
    public static string OccurrenceOf(string code, IEnumerable<string> items) =>
        code + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", items.Order(StringComparer.Ordinal)))))[..16].ToLowerInvariant();
}

/// <summary>
/// A department's word on whether a stay may end now, from a module Inpatient cannot reference (SpecialtyCare's theatre,
/// Clinical's discharge summary, Diagnostics' tests drawn). Inpatient asks every source before it completes a discharge,
/// and refuses it while any of them names a hold, unless a doctor goes over holds that let them
/// (<see cref="DischargeHold.Overridable"/>), with the reason.
/// </summary>
public interface IDischargeHoldSource
{
    /// <summary>What keeps the patient of <paramref name="admissionId"/> from leaving now; empty when nothing does.</summary>
    Task<IReadOnlyList<DischargeHold>> HoldsAsync(Guid admissionId, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the Inpatient module registers its directory: nothing is known of any admission.</summary>
internal sealed class NullAdmissionDirectory : IAdmissionDirectory
{
    public Task<StaySummary?> FindAsync(Guid admissionId, CancellationToken cancellationToken) => Task.FromResult<StaySummary?>(null);

    public Task<MaternityStay?> MaternityStayAsync(Guid patientId, DateOnly day, CancellationToken cancellationToken) => Task.FromResult<MaternityStay?>(null);
}
