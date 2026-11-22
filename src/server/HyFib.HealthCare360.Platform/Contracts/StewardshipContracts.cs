namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// Antimicrobial stewardship (kept by Clinical): a restricted antibiotic goes out for its first doses only while it waits for
/// approval, never once it is rejected, and once approved only while the approval is in force (within the days approved, not
/// stopped at its review). The pharmacy asks it before issuing medicines against a prescription or to a patient's ward, the
/// ward before a dose of a restricted antibiotic is charted, and the ward raises a request for a ward medication order as it
/// raises one for a prescription line, and withdraws a pending one when the chart line stops. The ward and the pharmacy are
/// asked by patient and antibiotic as well as by order: a line the pharmacy made on the chart, a dose with no order and an
/// issue with no ward order are refused unless the patient has an approved request for that antibiotic in force, or a
/// pending one still inside its first 24 hours, raised in the same admission (an approval of an earlier stay covers nothing
/// in the next one, even within its days). Without Clinical, <see cref="NoAntimicrobialStewardship"/> stands in: no
/// request is raised and nothing is refused.
/// </summary>
public interface IAntimicrobialStewardship
{
    /// <summary>Why the prescription lines may not be issued now (the first reason found); null when they may.</summary>
    Task<string?> IssueRefusalAsync(IReadOnlyCollection<Guid> prescriptionLineIds, CancellationToken cancellationToken);

    /// <summary>
    /// Raises the stewardship request of a ward medication order when its medicine is a restricted antibiotic (the same
    /// list, justification, decision and reviews as a prescription line's), in the order's own transaction: staged, saved by
    /// the caller. Null when the medicine is not restricted.
    /// </summary>
    Task<WardAntimicrobialRequest?> RequestForWardOrderAsync(WardAntimicrobialOrder order, CancellationToken cancellationToken);

    /// <summary>
    /// The stewardship requests that cover chart lines, by order id: the request of the order (a ward order, or the line of a
    /// prescription), else, for a restricted antibiotic, the patient's best request for it in the line's admission (a line the
    /// pharmacy made has none of its own). A line with no request is not in it.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, WardAntimicrobialRequest>> RequestsForMedicinesAsync(
        IReadOnlyCollection<WardMedicineRef> medicines, CancellationToken cancellationToken);

    /// <summary>
    /// Whether stewardship covers the doses of this medicine (a chart line, or a drug with no order): the line has a stewardship
    /// request of its own (a ward order's, or the prescription line's it came from), or its drug is a restricted antibiotic.
    /// The ward bounds the time a dose is judged at, and asks <see cref="DoseRefusalAsync"/>, only for these: every other
    /// medicine is charted as it always was.
    /// </summary>
    Task<bool> CoversAsync(WardMedicineRef medicine, CancellationToken cancellationToken);

    /// <summary>
    /// Why a dose of this medicine (a chart line, or a drug with no order) may not be charted as given at
    /// <paramref name="at"/>; null when it may. The caller bounds <paramref name="at"/> (a dose cannot be dated back to
    /// get round the refusal: an extra dose is judged when it is recorded as given). A dose of a chart slot given before a
    /// rejection began is not refused: the chart records what was done.
    /// </summary>
    Task<string?> DoseRefusalAsync(WardMedicineRef medicine, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Withdraws the pending stewardship request of a chart line that has stopped (the ward order's own, or the prescription
    /// line's it came from), in the stop's own save: staged, saved by the caller, and audited. It leaves the team's queue,
    /// and no later request carries its first-dose window over. Nothing when the line has no request, or the team has decided.
    /// </summary>
    Task WithdrawForStoppedLineAsync(Guid orderId, Guid? prescriptionLineId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Why the pharmacy may not issue these items to the patient for the ward of <paramref name="admissionId"/> now (the first
    /// reason found); null when it may: a restricted antibiotic goes out only against an approved request for it still in force,
    /// or a pending one inside its first 24 hours, from a prescription line or a ward order of that admission. The issue is
    /// judged on the patient, the stay and the antibiotic, not on an order. The pharmacy asks it, and
    /// <see cref="IssueRefusalAsync"/>, in the transaction that makes the issue, under the patient's
    /// <see cref="StewardshipLocks"/> lock, which the team's decisions and reviews also take: a rejection or a stop recorded as
    /// the vial is issued is read here, or recorded after the issue.
    /// </summary>
    Task<string?> WardIssueRefusalAsync(
        Guid facilityId, Guid patientId, Guid admissionId, IReadOnlyCollection<WardIssueItem> items, CancellationToken cancellationToken);
}

/// <summary>A ward medication order as the stewardship request is raised from it.</summary>
/// <param name="PrescribedByUserId">The doctor's own account, when it is known (a verbal order is written by a nurse in the doctor's name).</param>
/// <param name="PrescribedByPractitionerId">The ordering doctor; the request is theirs to justify, and they never decide on it, whether or not they have a single account.</param>
public sealed record WardAntimicrobialOrder(
    Guid FacilityId,
    Guid PatientId,
    Guid AdmissionId,
    Guid OrderId,
    Guid? DrugItemId,
    string DrugName,
    string? GenericName,
    string? Dose,
    string? Route,
    int DurationDays,
    Guid? PrescribedByUserId,
    string PrescribedByName,
    DateTimeOffset OrderedAt,
    Guid? PrescribedByPractitionerId = null);

/// <summary>
/// A medicine on a patient's chart, or a drug given with no order (<paramref name="OrderId"/> null), as stewardship is asked
/// about it. <paramref name="AdmissionId"/> is the stay whose chart it is on: the patient's requests of that stay alone cover
/// it. <paramref name="PrescriptionLineId"/> is the prescription line the chart line came from, when it did.
/// </summary>
public sealed record WardMedicineRef(
    Guid FacilityId,
    Guid PatientId,
    Guid AdmissionId,
    Guid? OrderId,
    Guid? PrescriptionLineId,
    Guid? DrugItemId,
    string DrugName,
    string? GenericName);

/// <summary>
/// The stewardship request that covers a chart line, for the MAR to show: <paramref name="Status"/> is Pending, Approved,
/// Rejected or Withdrawn (the line it was raised for stopped before the team decided), <paramref name="Group"/> the WHO AWaRe
/// group (Access, Watch, Reserve), <paramref name="DoseRefusal"/> why no dose of the line is charted now (null while doses
/// go ahead).
/// </summary>
public sealed record WardAntimicrobialRequest(
    Guid ApprovalId,
    string Antimicrobial,
    string Group,
    string Status,
    DateTimeOffset ApprovalDueBy,
    bool ApprovalOverdue,
    bool ReviewDue,
    bool Justified,
    string? DecisionNotes,
    string? DoseRefusal = null);

/// <summary>A medicine the pharmacy is about to issue: the drug master's item and its names.</summary>
public sealed record WardIssueItem(Guid ItemId, string Name, string? GenericName);

/// <summary>The stand-in when Clinical is not installed: no restricted antibiotic is known, so no request is raised and nothing is refused.</summary>
public sealed class NoAntimicrobialStewardship : IAntimicrobialStewardship
{
    public Task<string?> IssueRefusalAsync(IReadOnlyCollection<Guid> prescriptionLineIds, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<WardAntimicrobialRequest?> RequestForWardOrderAsync(WardAntimicrobialOrder order, CancellationToken cancellationToken) =>
        Task.FromResult<WardAntimicrobialRequest?>(null);

    public Task<IReadOnlyDictionary<Guid, WardAntimicrobialRequest>> RequestsForMedicinesAsync(
        IReadOnlyCollection<WardMedicineRef> medicines, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, WardAntimicrobialRequest>>(new Dictionary<Guid, WardAntimicrobialRequest>());

    public Task<bool> CoversAsync(WardMedicineRef medicine, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<string?> DoseRefusalAsync(WardMedicineRef medicine, DateTimeOffset at, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    public Task WithdrawForStoppedLineAsync(Guid orderId, Guid? prescriptionLineId, string reason, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string?> WardIssueRefusalAsync(
        Guid facilityId, Guid patientId, Guid admissionId, IReadOnlyCollection<WardIssueItem> items, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);
}
