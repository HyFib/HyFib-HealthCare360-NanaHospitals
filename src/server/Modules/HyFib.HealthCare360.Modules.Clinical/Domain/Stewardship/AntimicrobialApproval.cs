using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Clinical.Domain.Stewardship;

public enum ApprovalStatus
{
    Pending = 0,
    Approved,
    Rejected,

    /// <summary>
    /// The chart line or prescription it was raised for ended before the team decided (the order stopped, the prescription
    /// was cancelled, the stay ended): out of the queue, and no later request carries its first-dose window over.
    /// </summary>
    Withdrawn,
}

/// <summary>What the review of a restricted antibiotic decided, at 72 hours or when the culture came back.</summary>
public enum StewardshipDecision
{
    Continue = 0,
    DeEscalate,
    Escalate,
    SwitchToOral,
    Stop,
}

public enum InfectionSite
{
    Respiratory = 0,
    UrinaryTract,
    Bloodstream,
    IntraAbdominal,
    SkinAndSoftTissue,
    BoneAndJoint,
    CentralNervousSystem,
    SurgicalSite,
    FebrileNeutropenia,
    Other,
}

/// <summary>
/// A restricted antibiotic on a signed prescription, waiting for (or given) the stewardship team's approval. The first
/// doses may be given while it waits, for at most <see cref="ApprovalWindow"/>; then the pharmacy issues no more until
/// it is approved, never once it is rejected, and once approved only while the approval is in force (<see cref="InForce"/>).
/// An approved course is reviewed at <see cref="ReviewAt"/> (the antibiotic time-out) or as soon as a culture result is
/// released, whichever comes first, to continue, narrow, switch to oral or stop it. A request still pending when its line
/// ends (the order stopped, the prescription cancelled, the stay over) is withdrawn (<see cref="Withdraw"/>).
/// </summary>
public sealed class AntimicrobialApproval : AuditableEntity, IFacilityScoped
{
    public static readonly TimeSpan ApprovalWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan ReviewAt = TimeSpan.FromHours(72);

    public Guid FacilityId { get; set; }
    public Guid PatientId { get; set; }
    public Guid PrescriptionId { get; set; }
    public string PrescriptionNumber { get; set; } = string.Empty;
    public Guid PrescriptionLineId { get; set; }
    public Guid? AdmissionId { get; set; }

    /// <summary>The out-patient visit of a prescription with no admission: the stay a carried-over first-dose window belongs to.</summary>
    public Guid? VisitId { get; set; }

    /// <summary>
    /// The ward medication order this request is for, when it is for one and not a prescription line. Then
    /// <see cref="PrescriptionId"/> is empty and <see cref="PrescriptionLineId"/> holds the order's id (the line's unique key).
    /// </summary>
    public Guid? WardOrderId { get; set; }

    /// <summary>The drug master's item of a ward order, when it was picked from it.</summary>
    public Guid? DrugItemId { get; set; }

    public string DrugName { get; set; } = string.Empty;

    /// <summary>The antibiotic as the AWaRe list names it.</summary>
    public string Antimicrobial { get; set; } = string.Empty;

    public AwareGroup Group { get; set; }
    public string? Dose { get; set; }
    public string? Route { get; set; }
    public int DurationDays { get; set; }
    public Guid? PrescribedByUserId { get; set; }

    /// <summary>
    /// The ordering doctor of a ward order, who may have no single account (<see cref="PrescribedByUserId"/> is then empty):
    /// whoever signs in as that practitioner justifies the request, and never decides on it.
    /// </summary>
    public Guid? PrescribedByPractitionerId { get; set; }

    public string PrescribedByName { get; set; } = string.Empty;
    public DateTimeOffset PrescribedAt { get; set; }

    // The prescriber's justification.
    public InfectionSite? Site { get; private set; }
    public string? Indication { get; private set; }
    public bool? Empirical { get; private set; }
    public bool? CultureSent { get; private set; }

    public ApprovalStatus Status { get; private set; }
    public string? DecidedByName { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public int? ApprovedDays { get; private set; }
    public string? DecisionNotes { get; private set; }

    // The culture that came back, and this antibiotic's result on its antibiogram.
    public Guid? CultureResultId { get; private set; }
    public string? Organism { get; private set; }
    public string? Susceptibility { get; private set; }
    public DateTimeOffset? CultureReleasedAt { get; private set; }

    public StewardshipDecision? ReviewDecision { get; private set; }
    public string? ReviewedByName { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? ReviewNotes { get; private set; }

    /// <summary>When the request was withdrawn, undecided, because its line ended (<see cref="ApprovalStatus.Withdrawn"/>).</summary>
    public DateTimeOffset? WithdrawnAt { get; private set; }

    /// <summary>Why it was withdrawn: the order stopped, the prescription was cancelled, the patient was discharged.</summary>
    public string? WithdrawnReason { get; private set; }

    /// <summary>
    /// Where the first doses' window ends when it does not run 24 hours from the request: carried over from the earliest open
    /// request for the patient's antibiotic in the same stay, or none at all (set to the request itself) when the team
    /// rejected it in the same stay within the last <see cref="CarryOver"/> (<see cref="CarriedFirstDoses"/>). Null for the
    /// usual 24 hours from the request.
    /// </summary>
    public DateTimeOffset? FirstDoseDueBy { get; set; }

    /// <summary>
    /// The request has no first doses because the team rejected the same antibiotic for the patient in the same stay not long
    /// before (directly, or through the waiting request whose window it carried over): what its refusal says.
    /// </summary>
    public bool FollowsRejection { get; set; }

    public DateTimeOffset ApprovalDueBy => FirstDoseDueBy ?? PrescribedAt + ApprovalWindow;

    /// <summary>
    /// No dose goes before the team approves it: the antibiotic was rejected for the patient in this stay not long ago, or the
    /// first 24 hours of an earlier request for it in this stay, still waiting, are already over.
    /// </summary>
    public bool NoFirstDoses => FirstDoseDueBy is { } due && due <= PrescribedAt;

    /// <summary>Whether the first doses' window has closed at <paramref name="at"/> (it is closed from the outset when there is none).</summary>
    public bool FirstDosesClosed(DateTimeOffset at) => at > ApprovalDueBy || NoFirstDoses;

    /// <summary>
    /// How long a rejection, or a request still waiting, carries over to a new request for the same patient and antibiotic in
    /// the same stay: a rejection decided, or a waiting request raised, within this long before the new one.
    /// </summary>
    public static readonly TimeSpan CarryOver = TimeSpan.FromDays(7);

    /// <summary>
    /// Where a new request's first-dose window ends, given the patient's other requests for the same antibiotic: re-ordering
    /// does not start the 24 hours again. Only requests of the same stay count (<see cref="SameStay"/>: the admission, or the
    /// out-patient visit of a prescription with no admission), and only for <see cref="CarryOver"/>: a rejection decided
    /// within it leaves no window at all (the new request's own time); else the window runs from the earliest request raised
    /// within it and still waiting for the team (a withdrawn one has ended and counts for nothing). Null when there is neither
    /// (the usual 24 hours), and for a request of no stay.
    /// </summary>
    public static FirstDoseCarry? CarriedFirstDoses(
        IEnumerable<AntimicrobialApproval> sameAntibiotic, Guid? admissionId, Guid? visitId, DateTimeOffset prescribedAt)
    {
        var since = prescribedAt - CarryOver;
        var sameStay = sameAntibiotic.Where(a => a.SameStay(admissionId, visitId)).ToList();
        if (sameStay.Any(a => a.Status == ApprovalStatus.Rejected && (a.DecidedAt ?? a.PrescribedAt) >= since))
        {
            return new FirstDoseCarry(prescribedAt, AfterRejection: true);
        }

        var waiting = sameStay.Where(a => a.Status == ApprovalStatus.Pending && a.PrescribedAt >= since).OrderBy(a => a.PrescribedAt).FirstOrDefault();
        return waiting is null ? null : new FirstDoseCarry(waiting.ApprovalDueBy, waiting.FollowsRejection);
    }

    /// <summary>
    /// Whether this request belongs to the stay of a new one: the same admission, or, for an out-patient prescription with no
    /// admission, the same visit. A request of no stay shares it with none.
    /// </summary>
    public bool SameStay(Guid? admissionId, Guid? visitId) =>
        admissionId is not null ? AdmissionId == admissionId : visitId is not null && AdmissionId is null && VisitId == visitId;

    public bool IsWardOrder => WardOrderId is not null;

    /// <summary>
    /// The request for a restricted antibiotic ordered on the ward chart: the doctor's order is the "prescription", and the
    /// 24 hours run from the order, unless <paramref name="carry"/> carries the stay's window or rejection over.
    /// </summary>
    public static AntimicrobialApproval ForWardOrder(WardAntimicrobialOrder order, Antimicrobial antimicrobial, FirstDoseCarry? carry = null) => new()
    {
        FacilityId = order.FacilityId,
        PatientId = order.PatientId,
        PrescriptionId = Guid.Empty,
        PrescriptionNumber = WardOrderNumber,
        PrescriptionLineId = order.OrderId,
        WardOrderId = order.OrderId,
        AdmissionId = order.AdmissionId,
        DrugItemId = order.DrugItemId,
        DrugName = order.DrugName,
        Antimicrobial = antimicrobial.Name,
        Group = antimicrobial.Group,
        Dose = order.Dose,
        Route = order.Route,
        DurationDays = order.DurationDays,
        PrescribedByUserId = order.PrescribedByUserId,
        PrescribedByPractitionerId = order.PrescribedByPractitionerId,
        PrescribedByName = order.PrescribedByName,
        PrescribedAt = order.OrderedAt,
        FirstDoseDueBy = carry?.DueBy,
        FollowsRejection = carry?.AfterRejection ?? false,
    };

    /// <summary>What a ward order's request shows where a prescription's shows its number.</summary>
    public const string WardOrderNumber = "Ward order";

    public bool ApprovalOverdue(DateTimeOffset now) => Status == ApprovalStatus.Pending && FirstDosesClosed(now);

    /// <summary>Whether <paramref name="userId"/> or <paramref name="practitionerId"/> is the doctor who ordered it (who justifies it and never decides on it).</summary>
    public bool IsPrescriber(Guid? userId, Guid? practitionerId) =>
        (userId is not null && userId == PrescribedByUserId) || (practitionerId is not null && practitionerId == PrescribedByPractitionerId);

    /// <summary>
    /// The approved course is in force at <paramref name="at"/>: within the days approved, and not stopped at its review (a dose
    /// given before the review stopped it was given under it).
    /// </summary>
    public bool InForce(DateTimeOffset at) =>
        Status == ApprovalStatus.Approved
        && (ReviewDecision != StewardshipDecision.Stop || (ReviewedAt is { } reviewed && at < reviewed))
        && (ApprovedDays is not { } days || DecidedAt is not { } decided || at <= decided.AddDays(days));

    /// <summary>The first doses may still go at <paramref name="at"/>: waiting for the team, inside the window.</summary>
    public bool FirstDosesOpen(DateTimeOffset at) => Status == ApprovalStatus.Pending && !FirstDosesClosed(at);

    /// <summary>The review is due at 72 hours, or once a culture result is in, unless the course was rejected, withdrawn or already reviewed.</summary>
    public bool ReviewDue(DateTimeOffset now) =>
        Status is not (ApprovalStatus.Rejected or ApprovalStatus.Withdrawn) && ReviewDecision is null
        && (CultureReleasedAt is not null || now >= PrescribedAt + ReviewAt);

    /// <summary>
    /// Why the pharmacy may not issue the antibiotic now; null when it may: waiting, inside its first 24 hours, or approved and
    /// in force (<see cref="InForce"/>), as for a dose charted.
    /// </summary>
    public string? IssueRefusal(DateTimeOffset now) => Status switch
    {
        ApprovalStatus.Rejected => RejectedRefusal(),
        ApprovalStatus.Pending when FirstDosesClosed(now) => OverdueRefusal(),
        ApprovalStatus.Approved when !InForce(now) => EndedRefusal(),
        ApprovalStatus.Withdrawn => WithdrawnRefusal(),
        _ => null,
    };

    /// <summary>
    /// Why a dose may not be charted as given at <paramref name="at"/>; null when it may. The rule is the pharmacy's, read at the
    /// time the dose was given: one given while the first 24 hours ran, before the team rejected the antibiotic, or while its
    /// approval was in force, is recorded.
    /// </summary>
    public string? ChartingRefusal(DateTimeOffset at) => Status switch
    {
        ApprovalStatus.Rejected when FirstDosesClosed(at) || DecidedAt is null || at >= DecidedAt => RejectedRefusal(),
        ApprovalStatus.Pending when FirstDosesClosed(at) => OverdueRefusal(),
        ApprovalStatus.Approved when !InForce(at) => EndedRefusal(),
        ApprovalStatus.Withdrawn => WithdrawnRefusal(),
        _ => null,
    };

    internal string RejectedRefusal() => $"{DrugName} was not approved by antimicrobial stewardship{(DecisionNotes is null ? "" : $": {DecisionNotes}")}.";

    internal string OverdueRefusal() => FollowsRejection
        ? $"{DrugName} was rejected by antimicrobial stewardship for this patient during this stay; no dose goes before the team approves it again."
        : NoFirstDoses
            ? $"{DrugName} is a restricted antibiotic and the patient's earlier request for it during this stay has waited more than 24 hours for stewardship approval; no dose goes before the team approves it."
            : $"{DrugName} is a restricted antibiotic and has waited more than 24 hours for stewardship approval; only first doses go without it.";

    /// <summary>Why an approved course no longer covers a dose or an issue: it was stopped at its review, or the days approved are over.</summary>
    internal string EndedRefusal() => ReviewDecision == StewardshipDecision.Stop
        ? $"{DrugName} was stopped at its stewardship review{(ReviewNotes is null ? "" : $": {ReviewNotes}")}. No more is given unless the team approves it again."
        : $"{DrugName} was approved by antimicrobial stewardship for {ApprovedDays} days, and they are over. The doctor asks the team again to go on with it.";

    /// <summary>Why a withdrawn request covers nothing: the line it was raised for ended before the team decided.</summary>
    internal string WithdrawnRefusal() =>
        $"{DrugName}'s stewardship request was withdrawn ({WithdrawnReason ?? "its order ended"}). The doctor orders it again for the team to approve.";

    private Error WithdrawnError() =>
        Error.Rule("ams.withdrawn", $"This request was withdrawn ({WithdrawnReason ?? "its order ended"}): there is nothing to decide or review on it.");

    /// <summary>
    /// Withdraws the request because the line it was raised for ended before the team decided (the order stopped, the
    /// prescription was cancelled, the stay ended): it leaves the queue and carries no first-dose window over. False, and
    /// nothing changes, when the team has already decided or it was withdrawn already.
    /// </summary>
    public bool Withdraw(string reason, DateTimeOffset now)
    {
        if (Status != ApprovalStatus.Pending)
        {
            return false;
        }

        var why = reason.Trim();
        Status = ApprovalStatus.Withdrawn;
        WithdrawnAt = now;
        WithdrawnReason = why.Length > MaxWithdrawnReason ? why[..MaxWithdrawnReason] : why;
        return true;
    }

    /// <summary>The longest reason for a withdrawal kept (the column's length).</summary>
    public const int MaxWithdrawnReason = 300;

    /// <summary>
    /// Whether the team decided more than 24 hours after the request was raised, or has not decided and those 24 hours are over:
    /// counted from the request's own time, not from a window carried over from another request; a withdrawn one up to its
    /// withdrawal.
    /// </summary>
    public bool DecidedLate(DateTimeOffset now) => (DecidedAt ?? WithdrawnAt ?? now) > PrescribedAt + ApprovalWindow;

    public Result Justify(InfectionSite site, string indication, bool empirical, bool cultureSent)
    {
        if (Status == ApprovalStatus.Withdrawn)
        {
            return WithdrawnError();
        }

        if (Status != ApprovalStatus.Pending)
        {
            return Error.Rule("ams.decided", "The stewardship team has already decided on this antibiotic.");
        }

        if (string.IsNullOrWhiteSpace(indication))
        {
            return Error.Field("indication", "State the indication: the infection treated or suspected.");
        }

        Site = site;
        Indication = indication.Trim();
        Empirical = empirical;
        CultureSent = cultureSent;
        return Result.Success();
    }

    /// <summary>The stewardship team's decision; the prescriber cannot approve their own antibiotic.</summary>
    public Result Decide(bool approve, int? days, string? notes, Guid? byUserId, string byName, DateTimeOffset now, Guid? byPractitionerId = null)
    {
        if (Status == ApprovalStatus.Withdrawn)
        {
            return WithdrawnError();
        }

        if (Status != ApprovalStatus.Pending)
        {
            return Error.Rule("ams.decided", "The stewardship team has already decided on this antibiotic.");
        }

        if (IsPrescriber(byUserId, byPractitionerId))
        {
            return Error.Rule("ams.own_prescription", "Another member of the stewardship team decides on an antibiotic you prescribed.");
        }

        if (approve && days is not (>= 1 and <= 42))
        {
            return Error.Field("days", "Approve for 1 to 42 days.");
        }

        if (!approve && string.IsNullOrWhiteSpace(notes))
        {
            return Error.Field("notes", "Say why it is not approved, and what to give instead.");
        }

        Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        ApprovedDays = approve ? days : null;
        DecisionNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        DecidedByName = byName;
        DecidedAt = now;
        return Result.Success();
    }

    /// <summary>A culture result released for the patient while the course runs: the review falls due at once.</summary>
    public void CultureReleased(Guid resultId, string organism, string? susceptibility, DateTimeOffset at)
    {
        if (ReviewDecision is not null || Status is ApprovalStatus.Rejected or ApprovalStatus.Withdrawn)
        {
            return;
        }

        CultureResultId = resultId;
        Organism = organism;
        Susceptibility = susceptibility;
        CultureReleasedAt = at;
    }

    public Result Review(StewardshipDecision decision, string? notes, string byName, DateTimeOffset now)
    {
        if (Status == ApprovalStatus.Withdrawn)
        {
            return WithdrawnError();
        }

        if (Status == ApprovalStatus.Rejected)
        {
            return Error.Rule("ams.rejected", "A rejected antibiotic has no course to review.");
        }

        if (ReviewDecision is not null)
        {
            return Error.Rule("ams.reviewed", "This course has already been reviewed.");
        }

        if (!ReviewDue(now))
        {
            return Error.Rule("ams.review_not_due", "The review is due 72 hours after prescribing, or when a culture result is released.");
        }

        if (decision == StewardshipDecision.Continue && Susceptibility == "Resistant")
        {
            if (string.IsNullOrWhiteSpace(notes))
            {
                return Error.Field("notes", $"The {Organism} isolate is resistant to {Antimicrobial}. Say why it continues.");
            }
        }

        if (decision != StewardshipDecision.Continue && string.IsNullOrWhiteSpace(notes))
        {
            return Error.Field("notes", "Name the antibiotic the patient goes on to, or why it stops.");
        }

        ReviewDecision = decision;
        ReviewNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ReviewedByName = byName;
        ReviewedAt = now;
        return Result.Success();
    }
}

/// <summary>
/// A new request's first-dose window carried over from the stay's other requests for the same antibiotic
/// (<see cref="AntimicrobialApproval.CarriedFirstDoses"/>): where it ends, and whether a rejection ended it.
/// </summary>
public sealed record FirstDoseCarry(DateTimeOffset DueBy, bool AfterRejection);
