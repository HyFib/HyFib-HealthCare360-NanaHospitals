using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Inpatient.Domain;

/// <summary>
/// How urgently an early warning score asks for a doctor: NEWS2 urgent at 5–6 or a single 3 and emergency at 7 or more;
/// PEWS urgent at medium or high and emergency at emergency; MEWS urgent at low-medium or medium and emergency at high.
/// </summary>
public enum EscalationLevel
{
    /// <summary>An urgent review by the ward's doctor (NEWS2 5–6 or a single 3; PEWS medium or high; MEWS low-medium or medium).</summary>
    Urgent = 0,

    /// <summary>The emergency response (NEWS2 7 or more; PEWS emergency; MEWS high).</summary>
    Emergency,
}

public enum EscalationStatus
{
    Open = 0,
    Responded,

    /// <summary>Closed unanswered because the vital signs that raised it were marked entered in error: no response is due.</summary>
    EnteredInError,

    /// <summary>
    /// Closed with no response recorded because the stay ended (a death, a discharge a doctor made over it, a patient who left
    /// or absconded, an admission cancelled): there is no patient on the ward to answer it for.
    /// </summary>
    StayEnded,
}

/// <summary>
/// The latest early warning score of a stay, for the bed board, the round and the ward print: the chart that scored it
/// (NEWS2, PEWS or MEWS) and its name, the total, the chart's level in words, what it calls for, whether every parameter
/// the chart scores was taken, when the set was taken, and its summary ("PEWS 7 (medium)").
/// </summary>
/// <param name="Summary">
/// "PEWS 9 (high: SpO₂ scored 4)": it names parameters, so it is null for a user the patient's chart is withheld from (a
/// restricted or confidential record on the round and the bed board, <see cref="Withheld"/>).
/// </param>
public sealed record EarlyWarningLatest(
    EarlyWarningChart Chart, string Name, int Score, string Level, EarlyWarningCall Call, bool IsComplete, DateTimeOffset RecordedAt, string? Summary)
{
    public static EarlyWarningLatest From(EarlyWarningScore score, DateTimeOffset recordedAt) =>
        new(score.Chart, score.Name, score.Total, score.Level, score.Call, score.IsComplete, recordedAt, score.Summary);

    /// <summary>The score as a user the patient's chart is withheld from sees it: the chart, name, score, level and call, without the summary.</summary>
    public EarlyWarningLatest Withheld() => this with { Summary = null };

    /// <summary>The NEWS2 response, for the fields that carry NEWS2 alone; null when another chart scored the stay.</summary>
    public static News2Response? News2ResponseOf(EarlyWarningLatest? latest) => latest is { Chart: EarlyWarningChart.News2 } news2
        ? news2.Call switch
        {
            EarlyWarningCall.Emergency => News2Response.Emergency,
            EarlyWarningCall.Urgent => News2Response.Urgent,
            _ => News2Response.Routine,
        }
        : null;
}

/// <summary>
/// A stay's early warning score as the bed board, the round and the ward print show it. The score never vanishes because
/// the latest observations scored nothing on their chart (a child's temperature check): <see cref="Latest"/> is the latest
/// set of the stay that has a score, with its time, and <see cref="Note"/> says why the latest observations have none.
/// Both are null with no observations this stay.
/// </summary>
/// <param name="Latest">The latest score of the stay; null when no set of the stay has one.</param>
/// <param name="Note">
/// Why the stay's latest observations have no score, in words: "PEWS is not switched on at this hospital (the chart awaits
/// clinical sign-off)", or "The observations at 11:30 have none of the PEWS parameters"; null when they have one.
/// </param>
public sealed record StayEarlyWarning(EarlyWarningLatest? Latest, string? Note)
{
    /// <summary>No observations this stay: no score, and nothing to explain.</summary>
    public static readonly StayEarlyWarning None = new(null, null);

    /// <summary>
    /// As a user the patient's chart is withheld from sees it (a restricted or confidential record on the round and the bed
    /// board): the score without its summary (<see cref="EarlyWarningLatest.Withheld"/>), and of the notes only the one
    /// about the hospital's setting (PEWS not switched on); the note on what the latest observations held is left out.
    /// </summary>
    public StayEarlyWarning Withheld() => new(Latest?.Withheld(), Note == EarlyWarning.PewsNotSwitchedOn ? Note : null);

    /// <summary>
    /// The stay's early warning from its sets, newest first (the stay's own, none entered in error): the newest set that has a
    /// score, and, when the newest set has none, why (<see cref="EarlyWarning.WhyNoScore"/>, with the set's time in India).
    /// </summary>
    /// <remarks>Each set is scored as PEWS stood when it was recorded (<see cref="VitalSigns.PewsEnabled"/>).</remarks>
    public static StayEarlyWarning Of(IReadOnlyList<VitalSigns> newestFirst, DateOnly? dateOfBirth)
    {
        ArgumentNullException.ThrowIfNull(newestFirst);
        if (newestFirst.Count == 0)
        {
            return None;
        }

        var newest = newestFirst[0];
        if (newest.Score(dateOfBirth) is { } score)
        {
            return new StayEarlyWarning(EarlyWarningLatest.From(score, newest.RecordedAt), null);
        }

        var earlier = newestFirst.Skip(1)
            .Select(v => (Vitals: v, Score: v.Score(dateOfBirth)))
            .FirstOrDefault(x => x.Score is not null);
        return new StayEarlyWarning(
            earlier.Score is { } older ? EarlyWarningLatest.From(older, earlier.Vitals.RecordedAt) : null,
            EarlyWarning.WhyNoScore(newest.ChartFor(dateOfBirth), newest.PewsEnabled, IndiaClock.LocalTime(newest.RecordedAt)));
    }
}

/// <summary>What the clinician who responded did.</summary>
public enum EscalationOutcome
{
    /// <summary>Reviewed; plan unchanged, observations continue at a closer interval.</summary>
    ReviewedContinueObservation = 0,

    /// <summary>Reviewed and treatment started or changed.</summary>
    TreatmentChanged,

    /// <summary>The rapid response or critical-care outreach team was called.</summary>
    RapidResponseCalled,

    /// <summary>Moved (or being moved) to critical care.</summary>
    TransferToCriticalCare,
}

/// <summary>
/// An early-warning escalation: a set of vital signs taken during a stay scored at a level that calls for a doctor on the
/// patient's early warning chart (NEWS2 5 or more or 3 in a single parameter; PEWS medium or above; MEWS low-medium or
/// above), so the ward's doctor (the stay's consultant) and the nurses in charge were told. It stays open until a
/// clinician other than whoever took the vital signs records who responded, when and what they did, so the chart shows
/// the escalation was answered and how fast. One open escalation per stay and level, whatever the chart: a later score at
/// the same or a lower level does not raise another; a rise from urgent to emergency does.
/// </summary>
public sealed class EarlyWarningEscalation : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid AdmissionId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? WardId { get; set; }
    public Guid? BedId { get; set; }

    /// <summary>The vital signs (Clinical) that scored it.</summary>
    public Guid VitalSignsId { get; set; }

    public DateTimeOffset VitalsRecordedAt { get; set; }
    public Guid? VitalsRecordedBy { get; set; }

    /// <summary>The chart that scored it: NEWS2 (escalations raised before the other charts are all NEWS2), PEWS or MEWS.</summary>
    public EarlyWarningChart Chart { get; set; }

    public int Score { get; set; }

    /// <summary>NEWS2 only: a single parameter scored 3.</summary>
    public bool AnySingleParameterThree { get; set; }

    public bool IsScoreComplete { get; set; }

    /// <summary>Names the score: "NEWS2 6", "NEWS2 3 (respiration scored 3)", "PEWS 9 (high)", "MEWS 3 (low-medium)".</summary>
    public string Summary { get; set; } = string.Empty;

    public EscalationLevel Level { get; set; }
    public EscalationStatus Status { get; set; }
    public DateTimeOffset RaisedAt { get; set; }
    public Guid? ConsultantPractitionerId { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
    public Guid? RespondedBy { get; set; }
    public string? RespondedByName { get; set; }

    /// <summary>The one who responded is a doctor (their account is linked to a practitioner).</summary>
    public bool RespondedByDoctor { get; set; }

    public EscalationOutcome? Outcome { get; set; }
    public string? Response { get; set; }

    /// <summary>When the ward was reminded, once, that nobody had responded (<see cref="ReminderAfter"/>).</summary>
    public DateTimeOffset? ReminderSentAt { get; set; }

    /// <summary>
    /// How long an escalation, urgent or emergency, waits for a response before the ward is reminded: 30 minutes. Counted
    /// from when the escalation was raised, so vital signs entered late do not set off a reminder the moment they are saved.
    /// </summary>
    public static readonly TimeSpan ReminderAfter = TimeSpan.FromMinutes(30);

    /// <summary>Still open, not yet reminded, and waiting longer than its level allows.</summary>
    public bool IsReminderDue(DateTimeOffset now) =>
        Status == EscalationStatus.Open && ReminderSentAt is null && now - RaisedAt >= ReminderAfter;

    /// <summary>Minutes from the vital signs being recorded to the response.</summary>
    public int? MinutesToRespond => RespondedAt is { } at ? (int)Math.Max(0, (at - VitalsRecordedAt).TotalMinutes) : null;

    /// <summary>NEWS2 thresholds: emergency at 7+, urgent at 5–6 or any single parameter scoring 3, otherwise none.</summary>
    public static EscalationLevel? LevelFor(int score, bool anySingleParameterThree) =>
        score >= 7 ? EscalationLevel.Emergency
        : score >= 5 || anySingleParameterThree ? EscalationLevel.Urgent
        : null;

    /// <summary>
    /// Closes an escalation nobody answered because its vital signs were marked entered in error: no response is due, and it
    /// holds no discharge. One already answered stays as it was (the response was real). Returns whether it was closed.
    /// </summary>
    public bool CloseAsEnteredInError(string reason)
    {
        if (Status != EscalationStatus.Open)
        {
            return false;
        }

        Status = EscalationStatus.EnteredInError;
        Response = $"Closed: the vital signs that raised it were entered in error ({reason.Trim()}).";
        if (Response.Length > 1000)
        {
            Response = Response[..999] + "…";
        }

        return true;
    }

    /// <summary>
    /// Closes an escalation nobody answered because its stay ended (<paramref name="reason"/>: how): it leaves the ward's open
    /// list and is not reminded of. One already answered stays as it was. Returns whether it was closed.
    /// </summary>
    public bool CloseForStayEnd(string reason)
    {
        if (Status != EscalationStatus.Open)
        {
            return false;
        }

        Status = EscalationStatus.StayEnded;
        Response = $"Closed with no response recorded: {reason.Trim()}.";
        if (Response.Length > 1000)
        {
            Response = Response[..999] + "…";
        }

        return true;
    }

    /// <summary>The escalation a score calls for on its chart (Clinical decides the call: <see cref="EarlyWarningCall"/>), or none.</summary>
    public static EscalationLevel? LevelFor(EarlyWarningCall call) => call switch
    {
        EarlyWarningCall.Emergency => EscalationLevel.Emergency,
        EarlyWarningCall.Urgent => EscalationLevel.Urgent,
        _ => null,
    };

    /// <summary>"NEWS2 urgent review", "PEWS emergency: respond now": the notification's title.</summary>
    public static string TitleFor(EarlyWarningChart chart, EscalationLevel level) =>
        level == EscalationLevel.Emergency ? $"{EarlyWarning.NameOf(chart)} emergency: respond now" : $"{EarlyWarning.NameOf(chart)} urgent review";

    /// <summary>What the ward is asked to do, in the notification and its reminder; NEWS2's words are as they always were.</summary>
    public static string ActionFor(EarlyWarningChart chart, EscalationLevel level) => (chart, level) switch
    {
        (EarlyWarningChart.Pews, EscalationLevel.Emergency) => "Emergency response: review the child at once and put out the emergency call.",
        (EarlyWarningChart.Pews, _) => "The nurse in charge reviews the child now and the ward's doctor reviews urgently.",
        (EarlyWarningChart.Mews, EscalationLevel.Emergency) =>
            "Obstetric emergency: the consultant obstetrician and the anaesthetist review at once.",
        (EarlyWarningChart.Mews, _) => "Urgent review by the midwife or nurse in charge and the obstetric doctor.",
        (_, EscalationLevel.Emergency) => "Emergency response: review at once and call the rapid response team.",
        _ => "Urgent review by the ward's doctor.",
    };

    /// <summary>The chart's part of the audit action: inpatient.news2_escalated, inpatient.pews_escalated, inpatient.mews_escalated.</summary>
    public static string AuditKey(EarlyWarningChart chart) => EarlyWarning.NameOf(chart).ToLowerInvariant();

    public Result Respond(Guid? userId, string? userName, bool isDoctor, EscalationOutcome outcome, string response, DateTimeOffset now)
    {
        if (Status == EscalationStatus.Responded)
        {
            return Error.Rule("escalation.responded", $"{RespondedByName ?? "Someone"} already responded to this escalation.");
        }

        if (userId is not null && userId == VitalsRecordedBy)
        {
            return Error.Rule("escalation.self",
                "The escalation asks for a second clinician: the response is recorded by the doctor or nurse in charge who answered it, not by whoever took the vital signs.");
        }

        Status = EscalationStatus.Responded;
        RespondedAt = now;
        RespondedBy = userId;
        RespondedByName = userName;
        RespondedByDoctor = isDoctor;
        Outcome = outcome;
        Response = response.Trim();
        return Result.Success();
    }
}

/// <summary>
/// An early-warning escalation nobody has answered holds a planned discharge (home, or referred to another hospital): a
/// patient whose score called for a doctor does not go until a clinician has responded and the response is on the chart.
/// The hold is on the escalation, whatever raised it (NEWS2, or another early-warning score raising the same escalation)
/// and however urgent. A doctor may discharge anyway, with the clinical reason (<see cref="DischargeHold.Overridable"/>); a
/// death, a patient who left against advice or absconded is not held (<see cref="DischargeHold.PlannedDischargeOnly"/>).
/// </summary>
public static class EarlyWarningDischargeHold
{
    public const string Code = "discharge.early_warning_open";

    /// <summary>
    /// The hold the stay's escalations put on its planned discharge, naming each one still open (oldest first) and when it
    /// was raised; none while every one is answered.
    /// </summary>
    public static IReadOnlyList<DischargeHold> For(IEnumerable<EarlyWarningEscalation> escalations)
    {
        var open = escalations.Where(e => e.Status == EscalationStatus.Open).OrderBy(e => e.RaisedAt).ToList();
        if (open.Count == 0)
        {
            return [];
        }

        var which = string.Join("; ", open.Select(e =>
            $"{e.Summary} ({(e.Level == EscalationLevel.Emergency ? "emergency" : "urgent")}), raised {DocumentFormat.DateTime(e.RaisedAt)}"));
        var what = open.Count == 1 ? "An early-warning escalation has no response recorded" : "Early-warning escalations have no response recorded";
        return
        [
            new DischargeHold(Code,
                $"{what}: {which}. A clinician reviews the patient and records the response before the discharge, or a doctor discharges the patient anyway with the clinical reason.")
            {
                PlannedDischargeOnly = true,
                Overridable = true,
                Occurrence = DischargeHold.OccurrenceOf(Code, open.Select(e => e.Id.ToString())),
            },
        ];
    }
}
