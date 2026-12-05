using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Inpatient.Domain;

public enum MedicationOrderSource
{
    /// <summary>Copied from a signed in-patient e-prescription.</summary>
    Prescription = 0,

    /// <summary>Issued by the IP pharmacy without a linked prescription line.</summary>
    Pharmacy,

    /// <summary>Transcribed on the ward (verbal or paper order).</summary>
    Manual,
}

public enum MedicationOrderStatus
{
    Active = 0,
    Stopped,
    Completed,
}

/// <summary>
/// How the order reached the chart. A doctor who writes an order in their own name signs it there and then (<see cref="Written"/>,
/// as is every e-prescription line); anyone else writing it in a doctor's name records what the doctor said, face to face
/// or on the telephone, read back to the doctor, and the doctor countersigns it from their own sign-in (NABH MOM).
/// </summary>
public enum MedicationOrderMode
{
    /// <summary>Signed by the prescriber who wrote it: an e-prescription line, or a doctor's own ward order.</summary>
    Written = 0,

    /// <summary>Given face to face and written by someone else, awaiting the doctor's countersignature.</summary>
    Verbal,

    /// <summary>Given on the telephone and written by someone else, awaiting the doctor's countersignature.</summary>
    Telephone,
}

/// <summary>
/// A line on the in-patient medication chart: what the doctor ordered. MAR rows are scheduled from its frequency once the
/// pharmacy first supplies it (or when a ward order is transcribed), and from then on the chart is kept a day ahead
/// (<see cref="KeptChartedAhead"/>) until the order stops or ends, whatever quantity each issue carried.
/// </summary>
public sealed class MedicationOrder : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid AdmissionId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? PrescriptionId { get; set; }
    public Guid? PrescriptionLineId { get; set; }
    public Guid? DrugItemId { get; set; }
    public string DrugName { get; set; } = string.Empty;
    public string? GenericName { get; set; }
    public string? Strength { get; set; }
    public string Dose { get; set; } = string.Empty;
    public string? Route { get; set; }
    public string Frequency { get; set; } = string.Empty;
    public int? DurationDays { get; set; }
    public DateTimeOffset StartAt { get; set; }
    public DateTimeOffset? EndAt { get; set; }
    public string? Instructions { get; set; }

    /// <summary>
    /// For a medicine given only when required (<see cref="DoseSchedule.IsWhenRequired"/>), the least time between doses in
    /// hours: no dose is charted as given sooner after another (<see cref="PrnLimits"/>). From the prescription line, or the
    /// ward order. Null for any other medicine, and on an order charted before it was asked for (MAR-1).
    /// </summary>
    public decimal? MinIntervalHours { get; set; }

    /// <summary>For a medicine given only when required, the most doses charted as given in any 24 hours; null when not limited.</summary>
    public int? MaxDosesPer24Hours { get; set; }

    /// <summary>
    /// Schedule H1/X or narcotic: administration needs a witness (second nurse). From the drug master when the order names
    /// an item of it; an order typed in without one is handled as high-alert (<see cref="IsHighAlert"/>), so the flags cannot
    /// be cleared by typing a name instead of picking the drug.
    /// </summary>
    public bool IsControlledDrug { get; set; }

    /// <summary>
    /// A high-alert medicine (insulin, heparin, concentrated potassium chloride, chemotherapy…), from the drug master when the
    /// order names an item of it: administration needs a witness (second nurse), as a controlled drug's does. A line the
    /// master cannot class, a ward order or an e-prescription line typed in without a drug-master item, or one naming an item
    /// the master no longer has, is always high-alert (<see cref="MarRules.DrugClass"/>): what it is cannot be known, so it
    /// is handled as the worst.
    /// </summary>
    public bool IsHighAlert { get; set; }

    public MedicationOrderSource Source { get; set; }
    public MedicationOrderStatus Status { get; set; }

    /// <summary>What a dose or frequency says when the doctor has not ordered one.</summary>
    public const string AsDirected = "As directed";

    /// <summary>What a line made for a medicine the pharmacy issued with no order says on the chart.</summary>
    public const string PharmacyIssueWaits =
        "Issued by the pharmacy with no prescription line and no order on the chart: no dose is charted. Confirm the dose and frequency with the doctor, who orders it.";

    /// <summary>
    /// The chart line of a signed in-patient prescription line (ChartPrescriptionAsync). Its class comes from the drug master
    /// (<see cref="MarRules.DrugClass"/>): a line typed in by hand, or naming an item the master no longer has, is high-alert.
    /// It is controlled as the master said at signing (Clinical reads it again then).
    /// </summary>
    public static MedicationOrder FromPrescriptionLine(
        PrescriptionSigned signed, PrescriptionLine line, Guid facilityId, Guid admissionId, Guid patientId,
        IReadOnlyDictionary<Guid, (bool Controlled, bool HighAlert)> master) => new()
        {
            FacilityId = facilityId,
            AdmissionId = admissionId,
            PatientId = patientId,
            PrescriptionId = signed.PrescriptionId,
            PrescriptionLineId = line.LineId,
            DrugItemId = line.DrugItemId,
            DrugName = Fit(line.DrugName, 200) ?? "Medicine",
            GenericName = Fit(line.GenericName, 200),
            Strength = Fit(line.Strength, 64),
            Dose = Fit(line.Dose, 64) ?? AsDirected,
            Route = Fit(line.Route, 32),
            Frequency = Fit(line.Frequency, 32) ?? AsDirected,
            DurationDays = line.DurationDays > 0 ? line.DurationDays : null,
            StartAt = signed.SignedAt,
            EndAt = line.DurationDays > 0 ? signed.SignedAt.AddDays(line.DurationDays) : null,
            Instructions = Fit(line.Instructions, 500),
            IsControlledDrug = line.IsControlledDrug,
            IsHighAlert = MarRules.DrugClass(line.DrugItemId, master).HighAlert,
            Source = MedicationOrderSource.Prescription,
            Status = MedicationOrderStatus.Active,
            OrderedByPractitionerId = signed.PractitionerId,
        };

    /// <summary>
    /// The chart line made for a medicine the pharmacy issued with no line on the chart (ChartDispenseAsync): "as directed",
    /// with no dose. It takes the drug's class from the master (<see cref="MarRules.DrugClass"/>); an item the master no
    /// longer has is high-alert.
    /// </summary>
    public static MedicationOrder FromPharmacyIssue(
        MedicationDispensed dispensed, DispensedLine line, Guid facilityId, Guid admissionId, Guid patientId,
        IReadOnlyDictionary<Guid, (bool Controlled, bool HighAlert)> master)
    {
        var drug = MarRules.DrugClass(line.ItemId, master);
        return new MedicationOrder
        {
            FacilityId = facilityId,
            AdmissionId = admissionId,
            PatientId = patientId,
            DrugItemId = line.ItemId,
            DrugName = Fit(line.ItemName, 200) ?? "Medicine",
            IsControlledDrug = drug.Controlled,
            IsHighAlert = drug.HighAlert,
            Dose = AsDirected,
            Frequency = AsDirected,
            StartAt = dispensed.DispensedAt,
            Instructions = PharmacyIssueWaits,
            Source = MedicationOrderSource.Pharmacy,
            Status = MedicationOrderStatus.Active,
            LastDispensedAt = dispensed.DispensedAt,
        };
    }

    /// <summary>Other modules' text may exceed this module's column sizes; truncating keeps their transaction from failing.</summary>
    private static string? Fit(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    /// <summary>The doctor in whose name the order is given: who countersigns it when someone else wrote it.</summary>
    public Guid? OrderedByPractitionerId { get; set; }

    public DateTimeOffset? LastDispensedAt { get; set; }
    public DateTimeOffset? StoppedAt { get; set; }
    public Guid? StoppedBy { get; set; }
    public string? StopReason { get; set; }

    /// <summary>Written by the doctor named, or a verbal or telephone order someone else wrote in the doctor's name.</summary>
    public MedicationOrderMode Mode { get; set; }

    /// <summary>A verbal or telephone order was read back to the doctor, who confirmed it, before it was charted.</summary>
    public bool ReadBack { get; set; }

    /// <summary>
    /// A verbal order the nurse marked as an emergency (read back): a high-alert, controlled or chemotherapy medicine is
    /// given before the doctor countersigns it, each dose witnessed as always, and the order stays flagged until then.
    /// </summary>
    public bool IsEmergency { get; set; }

    /// <summary>Who wrote the order on the ward (the doctor named, or the nurse who took the verbal order).</summary>
    public Guid? EnteredBy { get; set; }

    public string? EnteredByName { get; set; }

    /// <summary>When a verbal or telephone order should be countersigned by (setting <c>inpatient.verbalOrderCountersignHours</c>).</summary>
    public DateTimeOffset? CountersignDueAt { get; set; }

    public DateTimeOffset? CountersignedAt { get; private set; }
    public Guid? CountersignedBy { get; private set; }
    public string? CountersignedByName { get; private set; }

    /// <summary>When the doctor and the ward's nurses in charge were told the order was not countersigned in time.</summary>
    public DateTimeOffset? CountersignOverdueNotifiedAt { get; set; }

    /// <summary>
    /// A stop asked for by someone who does not prescribe (a nurse): the doses are held while it waits for the doctor's
    /// countersignature, and the order stops once the doctor confirms it.
    /// </summary>
    public DateTimeOffset? StopRequestedAt { get; private set; }

    public Guid? StopRequestedBy { get; private set; }
    public string? StopRequestedByName { get; private set; }
    public string? StopRequestReason { get; private set; }
    public DateTimeOffset? StopCountersignDueAt { get; private set; }

    /// <summary>When the doctor and the ward's nurses in charge were told the stop was not countersigned in time.</summary>
    public DateTimeOffset? StopOverdueNotifiedAt { get; set; }

    public bool IsAsNeeded => DoseSchedule.IsAsNeeded(Frequency);

    /// <summary>A verbal or telephone order the doctor has not yet countersigned (stopped or not: the record still needs it).</summary>
    public bool AwaitingCountersignature => Mode != MedicationOrderMode.Written && CountersignedAt is null;

    /// <summary>A controlled drug or a high-alert medicine (chemotherapy among them, and any medicine typed in that the drug master does not name).</summary>
    public bool IsHighRisk => IsControlledDrug || IsHighAlert;

    /// <summary>A stop a nurse asked for, waiting for the doctor's countersignature.</summary>
    public bool StopPending => StopRequestedAt is not null && Status == MedicationOrderStatus.Active;

    /// <summary>
    /// The order is active but no dose of it is given now: a stop waiting for the doctor, or a high-alert verbal order not
    /// countersigned (<see cref="CanGiveDose"/> says why). A stopped order is not held: it is over.
    /// </summary>
    public bool DosesHeld => Status == MedicationOrderStatus.Active && CanGiveDose().IsFailure;

    /// <summary>
    /// Whether the chart of this order is kept a day ahead (<c>MarChartAheadJob</c>): the order is active, its doses are not
    /// held, it has not ended, its frequency has rounds, and it is on the chart already: a dose of it is charted
    /// (<paramref name="hasDoses"/>), the pharmacy has supplied it, or it is a ward order whose start has come. An
    /// e-prescription line waits for the pharmacy's first supply; a STAT dose is charted once, and SOS doses as given.
    /// </summary>
    public bool KeptChartedAhead(bool hasDoses, DateTimeOffset now) =>
        Status == MedicationOrderStatus.Active && !DosesHeld && (EndAt is not { } end || end > now)
        && DoseSchedule.TimesOfDay(Frequency).Count > 0
        && (hasDoses || LastDispensedAt is not null || (Source == MedicationOrderSource.Manual && StartAt <= now));

    /// <summary>
    /// The order's doses from <paramref name="from"/> for the next <see cref="MarRules.ChartAhead"/>, on its rounds and within
    /// its start and end, that are not on the chart yet (<paramref name="charted"/>: the times already charted). A STAT order
    /// is a single dose: none once a dose of it is on the chart (<paramref name="hasDoses"/>), whatever the time.
    /// </summary>
    public IReadOnlyList<DateTimeOffset> DosesToChart(DateTimeOffset from, IReadOnlyCollection<DateTimeOffset> charted, bool hasDoses = false) =>
        DoseSchedule.IsImmediate(Frequency) && hasDoses
            ? []
            : [.. DoseSchedule.Between(Frequency, from, from + MarRules.ChartAhead, StartAt, EndAt).Where(at => !charted.Contains(at))];

    public bool CountersignOverdue(DateTimeOffset now) => AwaitingCountersignature && CountersignDueAt is { } due && now > due;

    public bool StopCountersignOverdue(DateTimeOffset now) => StopPending && StopCountersignDueAt is { } due && now > due;

    /// <summary>
    /// Whether a dose may be given now. Never once the order has stopped: a dose still due then, overdue or not, was
    /// cancelled with the stop. A stop waiting for the doctor holds every dose (the safe direction); so does a verbal or
    /// telephone order of a high-alert, controlled or chemotherapy medicine until the doctor countersigns it, unless the
    /// nurse took it as an emergency order, read back.
    /// </summary>
    public Result CanGiveDose()
    {
        if (Status != MedicationOrderStatus.Active)
        {
            return Error.Rule("medication.not_active",
                $"This medicine was stopped{(string.IsNullOrWhiteSpace(StopReason) ? string.Empty : $" ({StopReason})")}, so none of its doses is given. "
                + "If the patient still needs it, ask the doctor for a new order.");
        }

        if (StopPending)
        {
            return Error.Rule("medication.stop_pending",
                "A stop of this medicine is waiting for the doctor's countersignature, so its doses are held. Record a dose due now as held.");
        }

        if (AwaitingCountersignature && IsHighRisk && !IsEmergency)
        {
            return Error.Rule("medication.awaiting_countersignature",
                "This verbal or telephone order of a high-alert or controlled medicine gives no dose until the doctor countersigns it. In an emergency, write it as an emergency verbal order, read back.");
        }

        return Result.Success();
    }

    public Result Stop(Guid? userId, string reason, DateTimeOffset now)
    {
        if (Status != MedicationOrderStatus.Active)
        {
            return Error.Rule("medication.not_active", "This medication order is no longer active.");
        }

        Status = MedicationOrderStatus.Stopped;
        StoppedAt = now;
        StoppedBy = userId;
        StopReason = reason.Trim();
        return Result.Success();
    }

    /// <summary>The doctor named countersigns the verbal or telephone order someone else wrote in their name.</summary>
    public Result Countersign(Guid userId, string name, DateTimeOffset now)
    {
        if (Mode == MedicationOrderMode.Written)
        {
            return Error.Rule("medication.not_verbal", "This order was written by the doctor and needs no countersignature.");
        }

        if (CountersignedAt is not null)
        {
            return Error.Rule("medication.already_countersigned", "This order is already countersigned.");
        }

        CountersignedAt = now;
        CountersignedBy = userId;
        CountersignedByName = name;
        return Result.Success();
    }

    /// <summary>A nurse asks for the order to stop: its doses are held until the doctor confirms the stop or declines it.</summary>
    public Result RequestStop(Guid userId, string name, string reason, DateTimeOffset now, DateTimeOffset countersignBy)
    {
        if (Status != MedicationOrderStatus.Active)
        {
            return Error.Rule("medication.not_active", "This medication order is no longer active.");
        }

        if (StopPending)
        {
            return Error.Rule("medication.stop_pending", "A stop of this medicine is already waiting for the doctor's countersignature.");
        }

        StopRequestedAt = now;
        StopRequestedBy = userId;
        StopRequestedByName = name;
        StopRequestReason = reason.Trim();
        StopCountersignDueAt = countersignBy;
        StopOverdueNotifiedAt = null;
        return Result.Success();
    }

    /// <summary>The doctor confirms the stop a nurse asked for: the order stops, in the doctor's name, for the nurse's reason.</summary>
    public Result ConfirmStop(Guid userId, DateTimeOffset now)
    {
        if (!StopPending)
        {
            return Error.Rule("medication.no_stop_pending", "No stop of this medicine is waiting for a countersignature.");
        }

        return Stop(userId, StopRequestReason ?? "Stopped", now);
    }

    /// <summary>The doctor declines the stop a nurse asked for: the order goes on, and its doses are given again.</summary>
    public Result DeclineStop()
    {
        if (!StopPending)
        {
            return Error.Rule("medication.no_stop_pending", "No stop of this medicine is waiting for a countersignature.");
        }

        (StopRequestedAt, StopRequestedBy, StopRequestedByName, StopRequestReason, StopCountersignDueAt, StopOverdueNotifiedAt) =
            (null, null, null, null, null, null);
        return Result.Success();
    }
}

public enum MarStatus
{
    Due = 0,
    Given,
    Held,
    Refused,
    Missed,

    /// <summary>The order stopped, or the patient was discharged, while the dose was still due, overdue or not: it is never given.</summary>
    Cancelled,
}

/// <summary>One scheduled or ad-hoc (SOS/STAT) dose on the Medication Administration Record.</summary>
public sealed class MedicationAdministration : AuditableEntity, IFacilityScoped
{
    public Guid FacilityId { get; set; }
    public Guid AdmissionId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? MedicationOrderId { get; set; }
    public Guid? DispenseId { get; set; }
    public string DrugName { get; set; } = string.Empty;
    public string Dose { get; set; } = string.Empty;
    public string? Route { get; set; }
    public DateTimeOffset ScheduledAt { get; set; }
    public MarStatus Status { get; set; }
    public bool IsAdHoc { get; set; }
    public DateTimeOffset? AdministeredAt { get; set; }
    public DateTimeOffset? RecordedAt { get; set; }
    public Guid? RecordedBy { get; set; }
    public string? RecordedByName { get; set; }
    public string? Reason { get; set; }
    public string? BatchNumber { get; set; }

    /// <summary>
    /// The second nurse who witnessed the dose, who proved who they are at the recording nurse's screen
    /// (<see cref="MarWitness"/>). Doses recorded before that was asked for name a witness by the name typed, with no account.
    /// </summary>
    public Guid? WitnessUserId { get; set; }

    public string? WitnessName { get; set; }
    public string? Notes { get; set; }

    public bool IsOverdue(DateTimeOffset now, TimeSpan grace) => MarRules.IsOverdue(Status, ScheduledAt, now, grace);

    /// <summary>
    /// Records what the nurse did with the dose. A dose on the round charted as given is not dated before its order was
    /// written (<paramref name="orderedAt"/>, when known), nor more than the ward's grace period before it is due
    /// (<paramref name="grace"/>: <c>inpatient.marGraceMinutes</c>; <see cref="MarRules.TooEarly"/>).
    /// </summary>
    public Result Record(
        MarOutcome outcome, Guid? userId, string? userName, bool requiresWitness, DateTimeOffset now, TimeSpan grace, DateTimeOffset? orderedAt = null)
    {
        // A dose cancelled when its order stopped (or the patient was discharged) is never given afterwards.
        if (Status == MarStatus.Cancelled)
        {
            return Error.Rule("mar.cancelled",
                $"This dose was cancelled ({Reason ?? "its order stopped"}), so it is not given. Write a nursing note for anything to add.");
        }

        var check = MarRules.ValidateOutcome(Status, outcome, requiresWitness, now);
        if (check.IsFailure)
        {
            return check;
        }

        if (outcome.Status == MarStatus.Given && !IsAdHoc)
        {
            var givenAt = outcome.AdministeredAt ?? now;
            if (orderedAt is { } ordered && givenAt < ordered)
            {
                return Error.Field("administeredAt", "The dose cannot be given before it was ordered.");
            }

            if (MarRules.TooEarly(ScheduledAt, givenAt, grace) is { } early)
            {
                return early;
            }
        }

        Status = outcome.Status;
        AdministeredAt = outcome.Status == MarStatus.Given ? outcome.AdministeredAt ?? now : null;
        RecordedAt = now;
        RecordedBy = userId;
        RecordedByName = userName;
        Reason = Clean(outcome.Reason);
        BatchNumber = Clean(outcome.BatchNumber) ?? BatchNumber;
        (WitnessUserId, WitnessName) = (outcome.Witness?.UserId, outcome.Witness?.Name);
        Notes = Clean(outcome.Notes);
        return Result.Success();
    }

    public void CancelIfDue(string reason)
    {
        if (Status == MarStatus.Due)
        {
            Status = MarStatus.Cancelled;
            Reason = reason;
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>What the nurse recorded for a dose.</summary>
public sealed record MarOutcome(MarStatus Status, DateTimeOffset? AdministeredAt, string? Reason, string? BatchNumber, MarWitness? Witness, string? Notes);

/// <summary>A second nurse who witnessed a dose, and proved who they are at the recording nurse's screen: never that nurse.</summary>
public sealed record MarWitness(Guid UserId, string Name);

/// <summary>
/// MAR recording rules. A dose is recorded once (corrections are nursing notes, never overwrites); anything other than
/// "given" needs a reason; controlled drugs given need a witness who proved who they are; and administration cannot be
/// documented in the future.
/// </summary>
public static class MarRules
{
    /// <summary>
    /// The default grace period either side of a dose's time (setting <c>inpatient.marGraceMinutes</c>, 5 to 240 minutes): after
    /// it, a due dose shows overdue; before it, a dose on the round is not charted as given (<see cref="TooEarly"/>).
    /// </summary>
    public static readonly TimeSpan DefaultGrace = TimeSpan.FromMinutes(30);

    /// <summary>How far ahead an order's doses are on the chart: a day.</summary>
    public static readonly TimeSpan ChartAhead = TimeSpan.FromHours(24);

    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Why a dose on the round due at <paramref name="scheduledAt"/> may not be charted as given at <paramref name="givenAt"/>:
    /// more than the ward's grace period (<paramref name="grace"/>: <c>inpatient.marGraceMinutes</c>, 30 minutes unless the
    /// hospital sets 5 to 240) before it, whatever the medicine. Earlier, it would be given closer to the last dose than ordered:
    /// an 8 pm dose charted as given at 7:50 am was medication-safety-6 (review of 4 December 2026; SRS revision 2.4). A dose
    /// given early in a round is charted with its true time inside the grace period, and a ward whose rounds start earlier has
    /// a longer one set. Null when it may.
    /// </summary>
    public static Error? TooEarly(DateTimeOffset scheduledAt, DateTimeOffset givenAt, TimeSpan grace)
    {
        var from = scheduledAt - grace;
        if (givenAt >= from)
        {
            return null;
        }

        static string Local(DateTimeOffset at) => IndiaClock.ToLocal(at).ToString("dd-MM-yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return Error.Rule("mar.too_early",
            $"This dose is due at {Local(scheduledAt)}: it can be charted as given from {Local(from)}. If the patient needs it sooner, ask the doctor.");
    }

    public static bool IsOverdue(MarStatus status, DateTimeOffset scheduledAt, DateTimeOffset now, TimeSpan grace) =>
        status == MarStatus.Due && now > scheduledAt + grace;

    /// <summary>
    /// The chart line an issued medicine supplies: the line its prescription line became; else, for a medicine issued with
    /// no prescription line on the chart (a ward indent, a direct issue: a replacement ampoule, a ward order's supply), an
    /// active line of the same drug of the master, one with a dose and frequency before one the pharmacy made, the latest
    /// first. Null when the chart has no line of the drug.
    /// </summary>
    public static MedicationOrder? OrderSupplied(Guid? prescriptionLineId, Guid itemId, IEnumerable<MedicationOrder> orders)
    {
        var chart = orders as IReadOnlyCollection<MedicationOrder> ?? [.. orders];
        return (prescriptionLineId is { } lineId ? chart.FirstOrDefault(o => o.PrescriptionLineId == lineId) : null)
               ?? chart.Where(o => o.Status == MedicationOrderStatus.Active && o.DrugItemId == itemId)
                   .OrderBy(o => o.Source == MedicationOrderSource.Pharmacy)
                   .ThenByDescending(o => o.StartAt)
                   .FirstOrDefault();
    }

    /// <summary>
    /// How a medicine the drug master cannot class is charted: typed in with no item of the master, or naming an item the
    /// master no longer has, what it is cannot be known, so it is handled as the worst: high-alert, so its doses are
    /// witnessed (<see cref="RequiresWitness"/>) and, ordered verbally, wait for the doctor. Not known to be controlled: a
    /// line's own word (the signing check's, or the ward form's) can still add that.
    /// </summary>
    public static readonly (bool Controlled, bool HighAlert) Unclassified = (false, true);

    /// <summary>
    /// How the drug master classes the medicine a chart line names, from <paramref name="master"/> (the classes of the items
    /// found in it: a controlled drug, a high-alert medicine): as the master says for an item it has, and
    /// <see cref="Unclassified"/> for none or one it does not have. Every way a line reaches the chart takes its class from
    /// here: a ward order, a signed e-prescription line and a medicine the pharmacy issued with no line on the chart.
    /// </summary>
    public static (bool Controlled, bool HighAlert) DrugClass(Guid? itemId, IReadOnlyDictionary<Guid, (bool Controlled, bool HighAlert)> master) =>
        itemId is { } id && master.TryGetValue(id, out var drug) ? drug : Unclassified;

    /// <summary>
    /// Whether a dose given is witnessed by a second nurse: always for a dose with no order behind it (nobody prescribed it,
    /// so the second nurse is the only other check), and for an order of a controlled drug or a high-alert medicine.
    /// </summary>
    public static bool RequiresWitness(MedicationOrder? order) => order is null || order.IsHighRisk;

    public static Result ValidateOutcome(MarStatus current, MarOutcome outcome, bool requiresWitness, DateTimeOffset now)
    {
        if (current != MarStatus.Due)
        {
            return Error.Rule("mar.already_recorded", "This dose has already been recorded. Write a nursing note to correct it.");
        }

        if (outcome.Status is MarStatus.Due or MarStatus.Cancelled)
        {
            return Error.Rule("mar.invalid_outcome", "Record the dose as given, held, refused or missed.");
        }

        if (outcome.Status != MarStatus.Given && string.IsNullOrWhiteSpace(outcome.Reason))
        {
            return Error.Rule("mar.reason_required", "Give a reason when a dose is held, refused or missed.");
        }

        if (outcome.Status == MarStatus.Given && requiresWitness && outcome.Witness is null)
        {
            return Error.Rule("mar.witness_required",
                "Controlled drugs, high-alert medicines and doses with no order are witnessed: a second nurse confirms at this screen with their own user name and password.");
        }

        if (outcome.AdministeredAt is { } at && at > now + ClockTolerance)
        {
            return Error.Rule("mar.future", "The administration time cannot be in the future.");
        }

        return Result.Success();
    }
}
