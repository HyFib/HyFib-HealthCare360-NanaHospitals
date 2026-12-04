namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;

/// <summary>A booked (or proposed) theatre slot and the people it ties up: the patient and the whole operating team.</summary>
public sealed record SurgerySlot(
    Guid BookingId,
    Guid TheatreId,
    Guid SurgeonId,
    Guid PatientId,
    Guid? AnaesthetistId,
    DateTimeOffset Start,
    DateTimeOffset End,
    IReadOnlyList<Guid>? AssistantIds = null,
    Guid? NurseId = null)
{
    /// <summary>Everyone the slot ties up in the theatre, whatever their part in it: surgeon, anaesthetist, assistants and nurse.</summary>
    public IReadOnlySet<Guid> Team
    {
        get
        {
            var team = new HashSet<Guid> { SurgeonId };
            if (AnaesthetistId is { } anaesthetist)
            {
                team.Add(anaesthetist);
            }

            team.UnionWith(AssistantIds ?? []);
            if (NurseId is { } nurse)
            {
                team.Add(nurse);
            }

            return team;
        }
    }
}

public enum ConflictKind
{
    Theatre = 0,
    Surgeon,
    Anaesthetist,
    Patient,

    /// <summary>An assisting surgeon of the slot is already in another operation (in whatever part).</summary>
    Assistant,

    /// <summary>The slot's assisting nurse or OT technician is already in another operation (in whatever part).</summary>
    Nurse,
}

public sealed record SchedulingConflict(Guid BookingId, ConflictKind Kind, DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// Double-booking prevention (OT-01/02). Pure rules so they can be unit-tested; the service loads candidate
/// bookings from the database under an advisory lock and asks this class which ones actually collide.
/// </summary>
public static class SurgeryScheduling
{
    /// <summary>Longest slot we accept; anything longer is almost certainly a date-entry mistake.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(24);

    /// <summary>Statuses whose slot is protected. Requested/Postponed/Cancelled bookings do not hold a theatre.</summary>
    public static readonly IReadOnlyList<SurgeryStatus> BlockingStatuses =
        [SurgeryStatus.Scheduled, SurgeryStatus.InPreOp, SurgeryStatus.InProgress];

    public static bool IsBlocking(SurgeryStatus status) => BlockingStatuses.Contains(status);

    /// <summary>
    /// Half-open interval overlap: [start, end) — a case ending at 10:00 and the next starting at 10:00 do not clash,
    /// which allows back-to-back lists in the same theatre.
    /// </summary>
    public static bool Overlaps(DateTimeOffset aStart, DateTimeOffset aEnd, DateTimeOffset bStart, DateTimeOffset bEnd) =>
        aStart < bEnd && bStart < aEnd;

    public static Result ValidateWindow(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
        {
            return Error.Field("scheduledEnd", "The end time must be after the start time.");
        }

        return end - start > MaxDuration
            ? Error.Field("scheduledEnd", "A surgery slot cannot be longer than 24 hours.")
            : Result.Success();
    }

    /// <summary>
    /// Every way <paramref name="candidate"/> collides with <paramref name="existing"/> slots at an overlapping time: the same
    /// theatre or patient, or someone of its team (surgeon, anaesthetist, assistant, nurse) already in the other operation in
    /// any part, so a surgeon booked to assist elsewhere, or an anaesthetist booked as an assistant, is caught too. The
    /// conflict is named by the candidate's part of the person. The candidate's own booking is ignored (rescheduling).
    /// </summary>
    public static IReadOnlyList<SchedulingConflict> FindConflicts(SurgerySlot candidate, IEnumerable<SurgerySlot> existing)
    {
        var conflicts = new List<SchedulingConflict>();
        foreach (var other in existing)
        {
            if (other.BookingId == candidate.BookingId || !Overlaps(candidate.Start, candidate.End, other.Start, other.End))
            {
                continue;
            }

            void Add(ConflictKind kind) => conflicts.Add(new SchedulingConflict(other.BookingId, kind, other.Start, other.End));

            if (other.TheatreId == candidate.TheatreId)
            {
                Add(ConflictKind.Theatre);
            }

            var busy = other.Team;
            if (busy.Contains(candidate.SurgeonId))
            {
                Add(ConflictKind.Surgeon);
            }

            if (candidate.AnaesthetistId is { } anaesthetist && busy.Contains(anaesthetist))
            {
                Add(ConflictKind.Anaesthetist);
            }

            if ((candidate.AssistantIds ?? []).Any(busy.Contains))
            {
                Add(ConflictKind.Assistant);
            }

            if (candidate.NurseId is { } nurse && busy.Contains(nurse))
            {
                Add(ConflictKind.Nurse);
            }

            if (other.PatientId == candidate.PatientId)
            {
                Add(ConflictKind.Patient);
            }
        }

        return conflicts;
    }

    /// <summary>Plain-language summary for the 409 response.</summary>
    public static string Describe(IReadOnlyList<SchedulingConflict> conflicts)
    {
        var kinds = conflicts.Select(c => c.Kind).Distinct().Select(k => k switch
        {
            ConflictKind.Theatre => "the theatre is already booked",
            ConflictKind.Surgeon => "the surgeon is already operating",
            ConflictKind.Anaesthetist => "the anaesthetist is already allocated",
            ConflictKind.Assistant => "an assisting surgeon is already in another operation",
            ConflictKind.Nurse => "the assisting nurse is already in another operation",
            _ => "the patient already has a surgery",
        });
        return $"This slot clashes with another booking: {string.Join("; ", kinds)}.";
    }
}
