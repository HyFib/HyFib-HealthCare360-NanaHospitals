using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// Doctors' duty from HR (ROS-07), for Scheduling's slots: a doctor is the employee linked to the practitioner. Their approved
/// leave always takes their time (a half day the morning to 13:00, or the afternoon from it). On a day a published or locked
/// roster period of a facility has the doctor in it (a cell of theirs anywhere in the period), their OPD time at that facility
/// is the duty of shifts that allow OPD, night shifts running into the next morning; a doctor in no published period keeps
/// their weekly sessions unchanged. Read at every branch, as a doctor's time is theirs wherever they work.
/// </summary>
internal sealed class DoctorDutySource(HospitalDbContext db) : IDoctorDutySource
{
    /// <summary>Where a half day of leave splits the day: the first half ends, and the second begins, at this local time.</summary>
    public static readonly TimeOnly Midday = new(13, 0);

    public async Task<IReadOnlyDictionary<Guid, DoctorDuty>> DutyAsync(IReadOnlyCollection<Guid> practitionerIds, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var wanted = practitionerIds.Distinct().ToList();
        if (wanted.Count == 0 || to < from)
        {
            return new Dictionary<Guid, DoctorDuty>();
        }

        var doctors = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => e.PractitionerId != null && wanted.Contains(e.PractitionerId.Value) && e.Status != EmployeeStatus.Separated)
            .Select(e => new { e.Id, PractitionerId = e.PractitionerId!.Value })
            .ToListAsync(cancellationToken);
        if (doctors.Count == 0)
        {
            return new Dictionary<Guid, DoctorDuty>();
        }

        var ids = doctors.Select(d => d.Id).ToList();
        var leave = await db.Set<LeaveRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(l => ids.Contains(l.EmployeeId) && l.Status == ApprovalStatus.Approved && l.FromDate <= to && l.ToDate >= from)
            .ToListAsync(cancellationToken);

        // The periods with the doctor in them, and the doctor's cells there (from the day before: a night runs into the morning).
        var before = from.AddDays(-1);
        var periods = db.Set<RosterPeriod>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(p => p.Status != RosterPeriodStatus.Draft && p.FromDate <= to && p.ToDate >= before);
        var memberships = await (
                from r in db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                join p in periods on r.PeriodId equals p.Id
                where ids.Contains(r.EmployeeId)
                select new { r.EmployeeId, p.FacilityId, p.FromDate, p.ToDate })
            .Distinct()
            .ToListAsync(cancellationToken);
        var cells = await (
                from r in db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                join p in periods on r.PeriodId equals p.Id
                join s in db.Set<Shift>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.ShiftId equals s.Id
                where ids.Contains(r.EmployeeId) && !r.IsWeekOff && s.AllowsOpd && r.Date >= before && r.Date <= to
                select new { r.EmployeeId, r.Date, s.StartTime, s.EndTime })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<Guid, DoctorDuty>();
        foreach (var doctor in doctors)
        {
            var rostered = new HashSet<RosteredDay>();
            foreach (var period in memberships.Where(m => m.EmployeeId == doctor.Id))
            {
                for (var day = period.FromDate > from ? period.FromDate : from; day <= period.ToDate && day <= to; day = day.AddDays(1))
                {
                    rostered.Add(new RosteredDay(period.FacilityId, day));
                }
            }

            var opd = cells.Where(c => c.EmployeeId == doctor.Id).Select(c => Interval(c.Date, c.StartTime, c.EndTime)).ToList();
            var away = leave.Where(l => l.EmployeeId == doctor.Id).Select(LeaveInterval).OfType<DutyInterval>().ToList();
            if (rostered.Count > 0 || away.Count > 0)
            {
                result[doctor.PractitionerId] = new DoctorDuty(rostered, opd, away);
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<OnDutyStaff>> OnDutyAsync(Guid facilityId, Guid departmentId, string? staffCategory, DateTimeOffset at, CancellationToken cancellationToken)
    {
        StaffCategory? category = null;
        if (!string.IsNullOrWhiteSpace(staffCategory))
        {
            if (!Enum.TryParse<StaffCategory>(staffCategory, ignoreCase: true, out var parsed))
            {
                return [];
            }

            category = parsed;
        }

        var today = DateOnly.FromDateTime(HrClock.ToLocal(at));
        var yesterday = today.AddDays(-1);
        var rows = await (
                from r in db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                join p in db.Set<RosterPeriod>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.PeriodId equals p.Id
                join s in db.Set<Shift>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.ShiftId equals s.Id
                join e in db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.EmployeeId equals e.Id
                join g in db.Set<Designation>() on e.DesignationId equals g.Id into designations
                from g in designations.DefaultIfEmpty()
                where p.Status != RosterPeriodStatus.Draft && e.FacilityId == facilityId && e.DepartmentId == departmentId
                      && e.Status != EmployeeStatus.Separated && !r.IsWeekOff && (r.Date == today || r.Date == yesterday)
                      && (category == null || (g != null && g.Category == category))
                select new
                {
                    e.Id,
                    e.FullName,
                    e.UserId,
                    e.PractitionerId,
                    Category = g != null ? (StaffCategory?)g.Category : null,
                    s.Code,
                    r.Date,
                    s.StartTime,
                    s.EndTime,
                })
            .ToListAsync(cancellationToken);
        var onShift = rows.Select(r => (Row: r, Duty: Interval(r.Date, r.StartTime, r.EndTime))).Where(x => x.Duty.Covers(at, at)).ToList();
        if (onShift.Count == 0)
        {
            return [];
        }

        var ids = onShift.Select(x => x.Row.Id).Distinct().ToList();
        var leave = await db.Set<LeaveRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(l => ids.Contains(l.EmployeeId) && l.Status == ApprovalStatus.Approved && l.FromDate <= today && l.ToDate >= yesterday)
            .ToListAsync(cancellationToken);
        var away = leave.Where(l => LeaveInterval(l) is { } interval && interval.Covers(at, at)).Select(l => l.EmployeeId).ToHashSet();
        return [.. onShift.Where(x => !away.Contains(x.Row.Id))
            .OrderBy(x => x.Row.FullName, StringComparer.Ordinal)
            .Select(x => new OnDutyStaff(x.Row.Id, x.Row.FullName, x.Row.UserId, x.Row.PractitionerId, x.Row.Category?.ToString(), x.Row.Code, x.Duty.Start, x.Duty.End))];
    }

    /// <summary>A shift rostered on <paramref name="date"/>, as instants: one that ends at or before it starts ends the next day.</summary>
    internal static DutyInterval Interval(DateOnly date, TimeOnly start, TimeOnly end) =>
        new(HrClock.ToUtc(date.ToDateTime(start)), HrClock.ToUtc((end <= start ? date.AddDays(1) : date).ToDateTime(end)));

    /// <summary>An approved leave as instants, its half days included; null when it covers no time.</summary>
    internal static DutyInterval? LeaveInterval(LeaveRequest leave)
    {
        var start = HrClock.ToUtc(leave.FromDate.ToDateTime(leave.FromSession == LeaveSession.SecondHalf ? Midday : TimeOnly.MinValue));
        var end = leave.ToSession == LeaveSession.FirstHalf ? HrClock.ToUtc(leave.ToDate.ToDateTime(Midday)) : HrClock.StartOfDayUtc(leave.ToDate.AddDays(1));
        return end > start ? new DutyInterval(start, end) : null;
    }
}

/// <summary>
/// Tells Scheduling which doctors' duty a change of HR's touched (ROS-07), inside the change's transaction once it is saved,
/// so the bookings it leaves outside their duty are found and their patients told with it.
/// </summary>
public sealed class DoctorDutyNotices(HospitalDbContext db, IDoctorDutyListener listener)
{
    /// <summary>The doctors among the employees of <paramref name="cells"/>, each over the days of theirs (and the morning after).</summary>
    public async Task ChangedAsync(IEnumerable<(Guid EmployeeId, DateOnly Date)> cells, string cause, string entityType, Guid entityId, CancellationToken ct)
    {
        var days = cells.GroupBy(c => c.EmployeeId).ToDictionary(g => g.Key, g => (From: g.Min(c => c.Date), To: g.Max(c => c.Date)));
        if (days.Count == 0)
        {
            return;
        }

        var ids = days.Keys.ToList();
        var doctors = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => ids.Contains(e.Id) && e.PractitionerId != null)
            .Select(e => new { e.Id, PractitionerId = e.PractitionerId!.Value })
            .ToListAsync(ct);
        if (doctors.Count == 0)
        {
            return;
        }

        await listener.DutyChangedAsync(
            [.. doctors.Select(d => new DoctorDutyChange(d.PractitionerId, days[d.Id].From, days[d.Id].To.AddDays(1)))], RosterService.Fit(cause, 300), entityType, entityId, ct);
    }
}
