namespace HyFib.HealthCare360.Modules.VirtualCare.Domain;

public enum RpmAlertKind
{
    /// <summary>A reading outside the patient's limits (RPM-03).</summary>
    Threshold = 0,

    /// <summary>An assigned device sent nothing for the configured number of hours (RPM-05).</summary>
    DeviceSilence,
}

public enum RpmAlertSeverity
{
    Warning = 0,
    Critical,
}

public enum RpmAlertStatus
{
    Open = 0,
    Acknowledged,
    Resolved,
}

/// <summary>
/// An alert for the care team with acknowledgement tracking (RPM-03). There is at most one active alert per enrolment
/// and reading type: repeated out-of-range readings are counted on it instead of paging the team again, but a warning
/// that turns critical is escalated and reopened so it is looked at again. It records who of the care team could not be
/// paged and why (<see cref="PagingGap"/>), and each level a critical alert nobody acknowledged climbed
/// (<see cref="RpmEscalation"/>).
/// </summary>
public sealed class RpmAlert : AuditableEntity, IFacilityScoped
{
    public const int MaxNotesLength = 1000;
    public const int MaxEscalationsLength = 1000;
    public const int MaxPagingGapLength = 500;

    public Guid FacilityId { get; set; }
    public Guid EnrollmentId { get; set; }
    public Guid PatientId { get; set; }
    public RpmAlertKind Kind { get; set; }
    public Guid? ReadingId { get; set; }
    public Guid? DeviceId { get; set; }
    public RpmReadingType? ReadingType { get; set; }
    public decimal? Value { get; set; }
    public string? Unit { get; set; }
    public RpmAlertSeverity Severity { get; set; }
    public RpmAlertStatus Status { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset RaisedAt { get; set; }
    public DateTimeOffset LastOccurredAt { get; set; }
    public int Occurrences { get; set; } = 1;
    public Guid? AcknowledgedByUserId { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? Notes { get; set; }

    /// <summary>
    /// How far up the escalation ladder the alert climbed while nobody acknowledged it (<see cref="RpmEscalation"/>):
    /// 0 not escalated, 1 the head of the primary clinician's department, 2 the facility's escalation contacts.
    /// </summary>
    public int EscalationLevel { get; set; }

    /// <summary>When the alert last climbed a level.</summary>
    public DateTimeOffset? EscalatedAt { get; set; }

    /// <summary>One line for each level climbed: when, who was told, and who could not be reached.</summary>
    public string? Escalations { get; set; }

    /// <summary>
    /// Why the care team was not all paged by SMS and WhatsApp when the alert was raised (or turned critical): no care
    /// team, nobody in it still active, or the members with no mobile number, by name. Null when every active member was.
    /// </summary>
    public string? PagingGap { get; set; }

    /// <summary>Nobody was paged by SMS or WhatsApp when the alert was raised (or turned critical).</summary>
    public bool NobodyPaged { get; set; }

    /// <summary>
    /// The care team members the alert paged by SMS and WhatsApp when it was raised (or turned critical), as they were then.
    /// The escalation pages the department head only when the head was not one of them, whatever the care team is later.
    /// Empty for an alert raised before they were kept: its escalation pages the head.
    /// </summary>
    public List<Guid> PagedPractitionerIds { get; set; } = [];

    /// <summary>
    /// The care team members the alert could not page for want of a mobile number when it was raised (or turned critical), as
    /// they were then: they are told in-app instead, whatever the care team or their numbers are by the time that is sent.
    /// </summary>
    public List<Guid> UnpagedPractitionerIds { get; set; } = [];

    public bool IsActive => Status is RpmAlertStatus.Open or RpmAlertStatus.Acknowledged;

    public static RpmAlert ForReading(RpmEnrollment enrollment, RpmReading reading, DateTimeOffset now)
    {
        var severity = reading.Severity == ReadingSeverity.Critical ? RpmAlertSeverity.Critical : RpmAlertSeverity.Warning;
        return new RpmAlert
        {
            FacilityId = enrollment.FacilityId,
            EnrollmentId = enrollment.Id,
            PatientId = enrollment.PatientId,
            Kind = RpmAlertKind.Threshold,
            ReadingId = reading.Id,
            DeviceId = reading.DeviceId,
            ReadingType = reading.Type,
            Value = reading.Value,
            Unit = reading.Unit,
            Severity = severity,
            Status = RpmAlertStatus.Open,
            Message = Describe(reading, severity),
            RaisedAt = now,
            LastOccurredAt = reading.MeasuredAt,
        };
    }

    public static RpmAlert ForSilence(RpmEnrollment enrollment, RpmDevice device, TimeSpan silentFor, DateTimeOffset now) => new()
    {
        FacilityId = enrollment.FacilityId,
        EnrollmentId = enrollment.Id,
        PatientId = enrollment.PatientId,
        Kind = RpmAlertKind.DeviceSilence,
        DeviceId = device.Id,
        Severity = RpmAlertSeverity.Warning,
        Status = RpmAlertStatus.Open,
        Message = $"No readings from {device.Type} {device.SerialNumber} for {(int)silentFor.TotalHours} hours",
        RaisedAt = now,
        LastOccurredAt = now,
    };

    /// <summary>Counts a further breach of the same kind. Returns true when a warning escalated to critical (notify again).</summary>
    public bool Recur(RpmReading reading, DateTimeOffset now)
    {
        Occurrences++;
        if (reading.MeasuredAt > LastOccurredAt)
        {
            LastOccurredAt = reading.MeasuredAt;
        }

        if (reading.Severity != ReadingSeverity.Critical || Severity == RpmAlertSeverity.Critical)
        {
            return false;
        }

        Severity = RpmAlertSeverity.Critical;
        ReadingId = reading.Id;
        Value = reading.Value;
        Unit = reading.Unit;
        Message = Describe(reading, RpmAlertSeverity.Critical);
        Status = RpmAlertStatus.Open;
        AcknowledgedAt = null;
        AcknowledgedByUserId = null;
        RaisedAt = now;

        // Critical from now: its escalation clock starts now, at the bottom of the ladder.
        EscalationLevel = RpmEscalation.None;
        EscalatedAt = null;
        return true;
    }

    public Result Acknowledge(Guid? userId, string? notes, DateTimeOffset now)
    {
        if (Status == RpmAlertStatus.Resolved)
        {
            return Error.Rule("rpm.alert_resolved", "This alert is already resolved.");
        }

        if (Status == RpmAlertStatus.Open)
        {
            Status = RpmAlertStatus.Acknowledged;
            AcknowledgedByUserId = userId;
            AcknowledgedAt = now;
        }

        AddNote(notes);
        return Result.Success();
    }

    public Result Resolve(Guid? userId, string? notes, DateTimeOffset now)
    {
        if (Status == RpmAlertStatus.Resolved)
        {
            return Result.Success();
        }

        AcknowledgedByUserId ??= userId;
        AcknowledgedAt ??= now;
        Status = RpmAlertStatus.Resolved;
        ResolvedByUserId = userId;
        ResolvedAt = now;
        AddNote(notes);
        return Result.Success();
    }

    /// <summary>
    /// Records the climb to <paramref name="level"/> of the escalation ladder, with a line for each level reached (one, or
    /// more when the job catches up). Refused unless the alert still climbs and the level is above the one it reached: a
    /// level is climbed once.
    /// </summary>
    public Result Escalate(int level, IReadOnlyList<string> lines, DateTimeOffset now)
    {
        if (!RpmEscalation.Applies(this))
        {
            return Error.Rule("rpm.alert_not_escalating", "Only an open critical alert is escalated.");
        }

        if (level <= EscalationLevel || level > RpmEscalation.FinalLevel)
        {
            return Error.Rule("rpm.escalation_taken", "The alert has climbed to this level already.");
        }

        EscalationLevel = level;
        EscalatedAt = now;
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            var combined = string.IsNullOrEmpty(Escalations) ? line.Trim() : $"{Escalations}\n{line.Trim()}";
            Escalations = combined.Length > MaxEscalationsLength ? combined[..MaxEscalationsLength] : combined;
        }

        return Result.Success();
    }

    /// <summary>Records who of the care team the alert paged by SMS and WhatsApp, who it could not for want of a mobile number, and why.</summary>
    public void RecordPaging(CareTeamPaging paging)
    {
        PagingGap = paging.Gap is { Length: > MaxPagingGapLength } gap ? gap[..MaxPagingGapLength] : paging.Gap;
        NobodyPaged = paging.NobodyPaged;
        PagedPractitionerIds = [.. paging.Paged.Select(m => m.PractitionerId)];
        UnpagedPractitionerIds = [.. paging.WithoutMobile.Select(m => m.PractitionerId)];
    }

    private void AddNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return;
        }

        var combined = string.IsNullOrEmpty(Notes) ? note.Trim() : $"{Notes}\n{note.Trim()}";
        Notes = combined.Length > MaxNotesLength ? combined[..MaxNotesLength] : combined;
    }

    private static string Describe(RpmReading reading, RpmAlertSeverity severity) =>
        $"{(severity == RpmAlertSeverity.Critical ? "Critical" : "Out of range")}: {ReadingUnits.Describe(reading.Type, reading.Value, reading.TextValue)}";
}
