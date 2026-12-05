namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>A stretch of a person's time, as UTC instants.</summary>
public readonly record struct DutyInterval(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Overlaps(DateTimeOffset start, DateTimeOffset end) => Start < end && start < End;

    public bool Covers(DateTimeOffset start, DateTimeOffset end) => Start <= start && end <= End;
}

/// <summary>A local day on which a facility's published roster has the doctor in it.</summary>
public readonly record struct RosteredDay(Guid FacilityId, DateOnly Date);

/// <summary>
/// A doctor's duty as HR rosters it (SRS ROS-07), over the days asked for: the days a published (or locked) roster period of
/// a facility has the doctor in it (<see cref="Rostered"/>), the duty on those days whose shift allows OPD
/// (<see cref="OpdDuty"/>), and the doctor's approved leave (<see cref="Leave"/>, half days included).
/// </summary>
public sealed record DoctorDuty(IReadOnlySet<RosteredDay> Rostered, IReadOnlyList<DutyInterval> OpdDuty, IReadOnlyList<DutyInterval> Leave)
{
    /// <summary>A doctor HR does not roster and who has no approved leave: their weekly sessions decide alone.</summary>
    public static DoctorDuty None { get; } = new(new HashSet<RosteredDay>(), [], []);

    /// <summary>
    /// Whether the doctor can see patients at <paramref name="facilityId"/> from <paramref name="start"/> to
    /// <paramref name="end"/>, on the local day <paramref name="date"/>: never during approved leave; on a day the facility's
    /// published roster has the doctor in it, only inside duty that allows OPD; on any other day as their sessions say.
    /// </summary>
    public bool Allows(Guid facilityId, DateOnly date, DateTimeOffset start, DateTimeOffset end) =>
        !Leave.Any(l => l.Overlaps(start, end))
        && (!Rostered.Contains(new RosteredDay(facilityId, date)) || OpdDuty.Any(d => d.Covers(start, end)));
}

/// <summary>Someone on duty at a moment, by the published roster: who, their staff category, and their shift.</summary>
public sealed record OnDutyStaff(
    Guid EmployeeId, string Name, Guid? UserId, Guid? PractitionerId, string? StaffCategory, string ShiftCode, DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// The duty of doctors and staff as HR's roster and leave give it (SRS ROS-07). Scheduling reads a doctor's to give OPD slots
/// only within it; other modules may read who is on duty in a department now (to route work to them, say).
/// </summary>
public interface IDoctorDutySource
{
    /// <summary>The duty of each of <paramref name="practitionerIds"/> on the local days <paramref name="from"/> to <paramref name="to"/>; a doctor HR does not know is left out.</summary>
    Task<IReadOnlyDictionary<Guid, DoctorDuty>> DutyAsync(IReadOnlyCollection<Guid> practitionerIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>
    /// Who the published roster has on duty at <paramref name="at"/> in the department, of the staff category when one is given
    /// (<c>Medical</c>, <c>Nursing</c>, <c>Paramedical</c>, <c>Administrative</c>, <c>Support</c>), leaving out those on approved leave then.
    /// </summary>
    Task<IReadOnlyList<OnDutyStaff>> OnDutyAsync(Guid facilityId, Guid departmentId, string? staffCategory, DateTimeOffset at, CancellationToken cancellationToken);
}

/// <summary>A doctor whose duty changed on the local days <see cref="From"/> to <see cref="To"/>.</summary>
public sealed record DoctorDutyChange(Guid PractitionerId, DateOnly From, DateOnly To);

/// <summary>
/// Told when doctors' duty changes (leave approved or cancelled, a roster published or changed after), inside the
/// transaction that saved it and after it was saved, so that bookings the change leaves outside duty are found and their
/// patients told with it. Scheduling listens.
/// </summary>
public interface IDoctorDutyListener
{
    /// <param name="cause">The change in words, for the audit trail ("leave 05 Dec to 07 Dec approved").</param>
    /// <param name="entityType">What changed (a leave request, a roster period).</param>
    /// <param name="entityId">Its id.</param>
    Task DutyChangedAsync(IReadOnlyCollection<DoctorDutyChange> changes, string cause, string entityType, Guid entityId, CancellationToken cancellationToken);
}

/// <summary>Without HR: no doctor is rostered and no leave is known, so the weekly sessions decide alone.</summary>
internal sealed class NullDoctorDutySource : IDoctorDutySource
{
    public Task<IReadOnlyDictionary<Guid, DoctorDuty>> DutyAsync(IReadOnlyCollection<Guid> practitionerIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, DoctorDuty>>(new Dictionary<Guid, DoctorDuty>());

    public Task<IReadOnlyList<OnDutyStaff>> OnDutyAsync(Guid facilityId, Guid departmentId, string? staffCategory, DateTimeOffset at, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OnDutyStaff>>([]);
}

/// <summary>Without Scheduling: nobody listens.</summary>
internal sealed class NullDoctorDutyListener : IDoctorDutyListener
{
    public Task DutyChangedAsync(IReadOnlyCollection<DoctorDutyChange> changes, string cause, string entityType, Guid entityId, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
