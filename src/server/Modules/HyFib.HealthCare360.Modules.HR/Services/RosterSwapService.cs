using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Notifications;
using ApprovalStatus = HyFib.HealthCare360.Platform.Approvals.ApprovalStatus;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>The swap or change request an approval is about.</summary>
public sealed record RosterSwapPayload(Guid SwapId);

/// <summary>
/// Swap and change requests (ROS-06). A member of staff asks, from self-service, to swap a duty of a published roster with a
/// colleague of their department (the colleague agrees, then HR approves) or to change a duty of their own (HR approves). HR
/// decides in the approvals inbox (<see cref="Kind"/>, by someone who manages the roster and is not a party to it). Approved,
/// the roster is changed as a revision of the period, judged by the roster's rules as any change (a breach of a rule set to
/// block refuses it), and both people are told. A request is checked against the roster when it is asked for and again when
/// it is approved: if either duty changed meanwhile, or the day has passed, nothing is changed.
/// </summary>
public sealed class RosterSwapService(
    HospitalDbContext db,
    ICurrentUser currentUser,
    CurrentEmployee self,
    TimeProvider time,
    IApprovals approvals,
    INotificationService notifications,
    RosterService roster)
{
    public const string Kind = "hr.roster_swap";
    public const string NotPublishedCode = "roster.swap_not_published";
    public const string PastCode = "roster.swap_past";
    public const string OpenCode = "roster.swap_open";
    public const string NotColleagueCode = "roster.swap_not_colleague";
    public const string NothingChangesCode = "roster.swap_no_change";
    public const string BlockedCode = "roster.swap_blocked";
    public const string NotAwaitingCode = "roster.swap_not_awaiting";
    public const string WithHrCode = "roster.swap_with_hr";
    public const string OwnCode = "roster.swap_own";
    public const string OtherFacilityCode = "roster.swap_other_facility";

    /// <summary>The most days of colleagues' duties listed at once.</summary>
    public const int MaxColleagueDays = 31;

    private const int MaxListed = 200;
    private const string MyRoster = "/hr/me/roster";

    /// <summary>The published duties of the caller's department colleagues who can sign in to agree to a swap.</summary>
    public async Task<Result<IReadOnlyList<ColleagueDutyDto>>> ColleaguesAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (me.IsFailure)
        {
            return me.Error!;
        }

        var first = from ?? time.LocalToday();
        var last = to ?? first.AddDays(13);
        if (last < first || last.DayNumber - first.DayNumber >= MaxColleagueDays)
        {
            return Error.Field("to", $"Choose at most {MaxColleagueDays} days, ending on or after the first.");
        }

        if (me.Value.DepartmentId is not { } departmentId)
        {
            return Result<IReadOnlyList<ColleagueDutyDto>>.Ok([]);
        }

        var facilityId = me.Value.FacilityId;
        var selfId = me.Value.Id;
        var periods = db.Set<RosterPeriod>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);
        var rows = await (
                from r in db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                join e in db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on r.EmployeeId equals e.Id
                where e.FacilityId == facilityId && e.DepartmentId == departmentId && e.Id != selfId && e.UserId != null && e.Status != EmployeeStatus.Separated
                      && r.Date >= first && r.Date <= last
                      && periods.Any(p => p.Id == r.PeriodId && p.Status == RosterPeriodStatus.Published)
                orderby r.Date, e.FullName
                select new { r.Id, r.EmployeeId, e.FullName, r.Date, r.ShiftId, r.IsWeekOff })
            .ToListAsync(ct);
        var shifts = await ShiftsAsync(rows.Select(r => r.ShiftId), ct);
        return Result<IReadOnlyList<ColleagueDutyDto>>.Ok(
            [.. rows.Select(r => new ColleagueDutyDto(r.Id, r.EmployeeId, r.FullName, r.Date, RosterService.Describe([(r.ShiftId, r.IsWeekOff)], shifts) ?? "Week off"))]);
    }

    /// <summary>The requests the caller asked for or was asked to agree to, newest first.</summary>
    public async Task<Result<IReadOnlyList<RosterSwapDto>>> MineAsync(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (me.IsFailure)
        {
            return me.Error!;
        }

        var id = me.Value.Id;
        var swaps = await db.Set<RosterSwapRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => s.RequesterId == id || s.ColleagueId == id)
            .OrderByDescending(s => s.CreatedAt)
            .Take(MaxListed)
            .ToListAsync(ct);
        return Result<IReadOnlyList<RosterSwapDto>>.Ok(await ToDtosAsync(swaps, ct));
    }

    /// <summary>The current facility's requests for HR, newest first, optionally only those standing at <paramref name="status"/>.</summary>
    public async Task<IReadOnlyList<RosterSwapDto>> ListAsync(RosterSwapStatus? status, CancellationToken ct)
    {
        var query = db.Set<RosterSwapRequest>().AsNoTracking();

        // A request stands where its stored state and its approval put it: narrow by the stored states that can lead there.
        query = status switch
        {
            null => query,
            RosterSwapStatus.AwaitingColleague => query.Where(s => s.Status == RosterSwapStatus.AwaitingColleague),
            RosterSwapStatus.AwaitingApproval or RosterSwapStatus.Rejected or RosterSwapStatus.Cancelled =>
                query.Where(s => s.Status == RosterSwapStatus.AwaitingApproval || s.Status == status),
            RosterSwapStatus.Lapsed => query.Where(s => s.Status == RosterSwapStatus.AwaitingColleague || s.Status == RosterSwapStatus.AwaitingApproval || s.Status == status),
            _ => query.Where(s => s.Status == status),
        };
        var swaps = await query.OrderByDescending(s => s.CreatedAt).Take(MaxListed * 2).ToListAsync(ct);
        var dtos = await ToDtosAsync(swaps, ct);
        return [.. dtos.Where(d => status is null || d.Status == status).Take(MaxListed)];
    }

    /// <summary>Asks for a swap with a colleague (who is told), or for a change (which goes to HR at once).</summary>
    public async Task<Result<Guid>> CreateAsync(CreateRosterSwapRequest request, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (me.IsFailure)
        {
            return me.Error!;
        }

        var requester = me.Value;
        if (SameFacility(requester) is { } elsewhere)
        {
            return elsewhere;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await RosterLocks.LockAsync(db, [requester.FacilityId], ct);

        var today = time.LocalToday();
        var mine = await DutyAsync(request.EntryId, ct);
        if (mine is null || mine.Entry.EmployeeId != requester.Id)
        {
            return Error.NotFound("Roster entry", request.EntryId);
        }

        if (Unswappable(mine, today) is { } refused)
        {
            return refused;
        }

        var swap = new RosterSwapRequest
        {
            FacilityId = requester.FacilityId,
            Kind = request.Kind,
            RequesterId = requester.Id,
            RequesterEntryId = mine.Entry.Id,
            RequesterDate = mine.Entry.Date,
            RequesterDuty = mine.Duty,
            Reason = request.Reason.Trim(),
        };
        RosterEmployee? colleague = null;
        if (request.Kind == RosterSwapKind.Swap)
        {
            var theirs = await DutyAsync(request.ColleagueEntryId!.Value, ct);
            if (theirs is null)
            {
                return Error.NotFound("Roster entry", request.ColleagueEntryId);
            }

            colleague = await EmployeeAsync(theirs.Entry.EmployeeId, ct);
            if (colleague is null || colleague.Id == requester.Id || colleague.FacilityId != requester.FacilityId || colleague.DepartmentId is null
                || colleague.DepartmentId != requester.DepartmentId || colleague.Status == EmployeeStatus.Separated)
            {
                return Error.Rule(NotColleagueCode, "You can swap only with a colleague of your own department.");
            }

            if (colleague.UserId is null)
            {
                return Error.Rule(NotColleagueCode, $"{colleague.Name} has no sign-in to agree to a swap: ask HR to change the roster instead.");
            }

            if (Unswappable(theirs, today) is { } theirsRefused)
            {
                return theirsRefused;
            }

            swap.ColleagueId = colleague.Id;
            swap.ColleagueEntryId = theirs.Entry.Id;
            swap.ColleagueDate = theirs.Entry.Date;
            swap.ColleagueDuty = theirs.Duty;
            swap.Status = RosterSwapStatus.AwaitingColleague;
        }
        else
        {
            Shift? shift = null;
            if (!request.WeekOff)
            {
                shift = await db.Set<Shift>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                    .FirstOrDefaultAsync(s => s.Id == request.ShiftId && s.FacilityId == requester.FacilityId && s.IsActive, ct);
                if (shift is null)
                {
                    return Error.Field("shiftId", "Choose an active shift.");
                }
            }

            swap.RequestedShiftId = shift?.Id;
            swap.RequestedDuty = shift?.Code ?? "Week off";
            if (swap.RequestedDuty == swap.RequesterDuty)
            {
                return Error.Rule(NothingChangesCode, $"You are already rostered for {swap.RequesterDuty} that day.");
            }

            swap.Status = RosterSwapStatus.AwaitingApproval;
        }

        List<Guid> duties = [swap.RequesterEntryId];
        if (swap.ColleagueEntryId is { } other)
        {
            duties.Add(other);
        }

        if (await OpenOnAsync(duties, today, ct))
        {
            return Error.Conflict(OpenCode, "A swap or change of this duty is already asked for: wait for its decision, or cancel it.");
        }

        // What the roster would be is judged now, so a swap the rules refuse is not asked for at all.
        var plan = await PlanAsync(swap, ct);
        if (plan.IsFailure)
        {
            return plan.Error!;
        }

        db.Add(swap);
        await db.SaveChangesAsync(ct);
        if (swap.Kind == RosterSwapKind.Change)
        {
            var asked = await AskAsync(swap, plan.Value, requester.Name, null, ct);
            if (asked.IsFailure)
            {
                return asked.Error!;
            }
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        if (colleague?.UserId is { } colleagueUser)
        {
            await notifications.NotifyUsersAsync([colleagueUser], "A colleague asks to swap duties",
                RosterService.Fit($"{requester.Name} asks to take your {swap.ColleagueDuty} on {swap.ColleagueDate:dd MMM} for their {swap.RequesterDuty} on {swap.RequesterDate:dd MMM}: {swap.Reason}", 1000),
                MyRoster, "hr", "info", ct);
        }

        return swap.Id;
    }

    /// <summary>The colleague agrees: the swap goes to HR for approval.</summary>
    public async Task<Result<RosterSwapDto>> AcceptAsync(Guid id, RespondRosterSwapRequest request, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (me.IsFailure)
        {
            return me.Error!;
        }

        if (SameFacility(me.Value) is { } elsewhere)
        {
            return elsewhere;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var swap = await db.Set<RosterSwapRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(s => s.Id == id && s.ColleagueId == me.Value.Id, ct);
        if (swap is null)
        {
            return Error.NotFound("Swap request", id);
        }

        await RosterLocks.LockAsync(db, [swap.FacilityId], ct);
        db.SetExpectedVersion(swap, request.Version);
        var standing = await StandingAsync(swap, ct);
        if (standing != RosterSwapStatus.AwaitingColleague)
        {
            return NotAwaiting(standing);
        }

        var plan = await PlanAsync(swap, ct);
        if (plan.IsFailure)
        {
            return plan.Error!;
        }

        swap.Status = RosterSwapStatus.AwaitingApproval;
        swap.RespondedAt = time.GetUtcNow();
        swap.ResponseNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        await db.SaveChangesAsync(ct);
        var requester = await EmployeeAsync(swap.RequesterId, ct);
        var asked = await AskAsync(swap, plan.Value, requester?.Name ?? "Employee", me.Value.Name, ct);
        if (asked.IsFailure)
        {
            return asked.Error!;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        if (requester?.UserId is { } requesterUser)
        {
            await notifications.NotifyUsersAsync([requesterUser], "Your swap was agreed",
                $"{me.Value.Name} agreed to swap duties with you on {swap.RequesterDate:dd MMM}. HR decides it next.", MyRoster, "hr", "info", ct);
        }

        return (await ToDtosAsync([swap], ct))[0];
    }

    /// <summary>The colleague says no.</summary>
    public async Task<Result<RosterSwapDto>> DeclineAsync(Guid id, RespondRosterSwapRequest request, CancellationToken ct) =>
        await CloseAsync(id, request, asColleague: true, ct);

    /// <summary>The requester takes back a request their colleague has not yet agreed to.</summary>
    public async Task<Result<RosterSwapDto>> CancelAsync(Guid id, RespondRosterSwapRequest request, CancellationToken ct) =>
        await CloseAsync(id, request, asColleague: false, ct);

    private async Task<Result<RosterSwapDto>> CloseAsync(Guid id, RespondRosterSwapRequest request, bool asColleague, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (me.IsFailure)
        {
            return me.Error!;
        }

        var employeeId = me.Value.Id;
        var swap = await db.Set<RosterSwapRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .FirstOrDefaultAsync(s => s.Id == id && (asColleague ? s.ColleagueId == employeeId : s.RequesterId == employeeId), ct);
        if (swap is null)
        {
            return Error.NotFound("Swap request", id);
        }

        db.SetExpectedVersion(swap, request.Version);
        var standing = await StandingAsync(swap, ct);
        if (!asColleague && standing == RosterSwapStatus.AwaitingApproval)
        {
            return Error.Rule(WithHrCode, swap.Kind == RosterSwapKind.Change
                ? "This change is with HR: withdraw it in your approvals, or ask HR to reject it."
                : "Your colleague agreed and the swap is with HR: ask HR to reject it, or your colleague to withdraw it in their approvals.");
        }

        if (standing != RosterSwapStatus.AwaitingColleague)
        {
            return NotAwaiting(standing);
        }

        swap.Status = asColleague ? RosterSwapStatus.Declined : RosterSwapStatus.Cancelled;
        swap.RespondedAt = time.GetUtcNow();
        swap.ResponseNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        await db.SaveChangesAsync(ct);
        var told = await EmployeeAsync(asColleague ? swap.RequesterId : swap.ColleagueId!.Value, ct);
        if (told?.UserId is { } userId)
        {
            var (title, body) = asColleague
                ? ("Your swap was declined", $"{me.Value.Name} declined to swap duties on {swap.RequesterDate:dd MMM}.{Said(swap.ResponseNote)}")
                : ("A swap was withdrawn", $"{me.Value.Name} withdrew the swap they asked of you for {swap.ColleagueDate:dd MMM}.");
            await notifications.NotifyUsersAsync([userId], title, RosterService.Fit(body, 1000), MyRoster, "hr", "info", ct);
        }

        return (await ToDtosAsync([swap], ct))[0];
    }

    /// <summary>
    /// Makes an approved swap or change, in the approval's transaction: refused if the approver is a party to it, if the day
    /// has passed, if either duty changed since it was asked for, or if the roster's rules block it.
    /// </summary>
    internal async Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct)
    {
        var payload = ApprovalPayload.Read<RosterSwapPayload>(request.Payload);
        var swap = await db.Set<RosterSwapRequest>().FirstOrDefaultAsync(s => s.Id == payload.SwapId, ct);
        if (swap is null)
        {
            return Error.Rule("roster.swap_gone", "The request no longer exists, so the roster was not changed.");
        }

        await RosterLocks.LockAsync(db, [swap.FacilityId], ct);
        var parties = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => e.Id == swap.RequesterId || e.Id == swap.ColleagueId)
            .Select(e => e.UserId)
            .ToListAsync(ct);
        if (currentUser.UserId is { } approver && parties.Contains(approver))
        {
            return Error.Forbidden(OwnCode, "This is your own duty, so someone else who manages the roster decides it.");
        }

        if (swap.Status != RosterSwapStatus.AwaitingApproval)
        {
            return Error.Rule("approval.stale", "The request is no longer waiting, so the roster was not changed.");
        }

        if (swap.Dates.Min() < time.LocalToday())
        {
            return Error.Rule(PastCode, "The day has passed, so the roster was not changed.");
        }

        var plan = await PlanAsync(swap, ct);
        if (plan.IsFailure)
        {
            return plan.Error!;
        }

        var saved = await roster.SaveAsync(plan.Value, checkVersions: true, RosterRevisionKind.Swap, ct);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        swap.Status = RosterSwapStatus.Approved;
        await db.SaveChangesAsync(ct);
        return swap.Kind == RosterSwapKind.Swap
            ? $"Duties swapped on {string.Join(" and ", swap.Dates.Order().Select(d => d.ToString("dd MMM", System.Globalization.CultureInfo.InvariantCulture)))}"
            : $"Duty on {swap.RequesterDate:dd MMM} changed to {swap.RequestedDuty}";
    }

    /// <summary>
    /// Where a request stands: its stored state, unless its approval was decided, withdrawn or ran out of time, or its day
    /// passed while it waited.
    /// </summary>
    internal static RosterSwapStatus StatusOf(RosterSwapStatus stored, DateOnly firstDay, ApprovalStatus? approval, bool approvalExpired, DateOnly today) =>
        stored switch
        {
            RosterSwapStatus.AwaitingColleague => firstDay < today ? RosterSwapStatus.Lapsed : stored,
            RosterSwapStatus.AwaitingApproval => approval switch
            {
                ApprovalStatus.Approved => RosterSwapStatus.Approved,
                ApprovalStatus.Rejected => RosterSwapStatus.Rejected,
                ApprovalStatus.Withdrawn => RosterSwapStatus.Cancelled,
                ApprovalStatus.Failed => RosterSwapStatus.Lapsed,
                _ when approvalExpired || firstDay < today => RosterSwapStatus.Lapsed,
                _ => stored,
            },
            _ => stored,
        };

    /// <summary>
    /// The roster change a request makes, from the roster as it is now: refused if either duty is not what it was when asked
    /// for, if it would change nothing, or if the roster's rules would refuse it. A swap exchanges the two people's whole days.
    /// </summary>
    private async Task<Result<SaveRosterRequest>> PlanAsync(RosterSwapRequest swap, CancellationToken ct)
    {
        var dates = swap.Dates.ToList();
        var colleagueId = swap.ColleagueId;
        var entries = await db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => (r.EmployeeId == swap.RequesterId || r.EmployeeId == colleagueId) && dates.Contains(r.Date))
            .ToListAsync(ct);
        var shifts = await ShiftsAsync(entries.Select(e => e.ShiftId), ct);
        string? DutyOf(Guid employeeId, DateOnly date) =>
            RosterService.Describe(entries.Where(e => e.EmployeeId == employeeId && e.Date == date).Select(e => (e.ShiftId, e.IsWeekOff)), shifts);
        bool Unchanged(Guid? entryId, string? duty) =>
            entries.FirstOrDefault(e => e.Id == entryId) is { } entry && RosterService.Describe([(entry.ShiftId, entry.IsWeekOff)], shifts) == duty;

        if (!Unchanged(swap.RequesterEntryId, swap.RequesterDuty) || (swap.Kind == RosterSwapKind.Swap && !Unchanged(swap.ColleagueEntryId, swap.ColleagueDuty)))
        {
            return Error.Rule("approval.stale", "The roster changed after this was asked for, so it was not changed again. Ask afresh against the roster as it is now.");
        }

        var reason = RosterService.Fit($"{(swap.Kind == RosterSwapKind.Swap ? "Swap" : "Change")} asked for by staff: {swap.Reason}", 1000);
        SaveRosterRequest change;
        if (swap.Kind == RosterSwapKind.Change)
        {
            var entry = entries.First(e => e.Id == swap.RequesterEntryId);
            change = new SaveRosterRequest(
                [new RosterAssignmentInput(swap.RequesterId, swap.RequesterDate, swap.RequestedShiftId, swap.RequestedShiftId is null, null)],
                ReplaceExisting: false, AcknowledgeWarnings: true, ChangeReason: reason, Remove: [new RosterEntryVersion(entry.Id, entry.Version)]);
        }
        else
        {
            var other = colleagueId!.Value;
            if (dates.All(d => DutyOf(swap.RequesterId, d) == DutyOf(other, d)))
            {
                return Error.Rule(NothingChangesCode, "You and your colleague have the same duties on those days, so a swap would change nothing.");
            }

            List<RosterAssignmentInput> assignments = [];
            List<RosterEntryVersion> replacing = [];
            List<RosterEntryVersion> remove = [];
            foreach (var date in dates)
            {
                foreach (var (person, giver) in new[] { (swap.RequesterId, other), (other, swap.RequesterId) })
                {
                    var own = entries.Where(e => e.EmployeeId == person && e.Date == date).Select(e => new RosterEntryVersion(e.Id, e.Version)).ToList();
                    var taking = entries.Where(e => e.EmployeeId == giver && e.Date == date).ToList();
                    if (taking.Count == 0)
                    {
                        remove.AddRange(own);
                        continue;
                    }

                    assignments.AddRange(taking.Select(e => new RosterAssignmentInput(person, date, e.IsWeekOff ? null : e.ShiftId, e.IsWeekOff, null)));
                    replacing.AddRange(own);
                }
            }

            change = new SaveRosterRequest(assignments, ReplaceExisting: true, AcknowledgeWarnings: true, Replacing: replacing, ChangeReason: reason, Remove: remove);
        }

        var check = await roster.CheckAsync(change, ct);
        if (!check.CanSave)
        {
            var errors = check.Conflicts.Where(c => c.Severity == ConflictSeverity.Error).Select(Line);
            return Error.Rule(BlockedCode, RosterService.Fit($"The roster's rules do not allow this: {string.Join(" ", errors)}", 1000));
        }

        return change;
    }

    /// <summary>Asks HR to approve, listing what the roster's rules warn of, so approving acknowledges it.</summary>
    private async Task<Result<ApprovalRequestDto>> AskAsync(RosterSwapRequest swap, SaveRosterRequest change, string requesterName, string? colleagueName, CancellationToken ct)
    {
        var check = await roster.CheckAsync(change, ct);
        var warnings = check.Conflicts.Where(c => c.Severity != ConflictSeverity.Error).Select(Line).ToList();
        var summary = swap.Kind == RosterSwapKind.Swap
            ? $"Swap: {requesterName}'s {swap.RequesterDuty} on {swap.RequesterDate:dd MMM} for {colleagueName}'s {swap.ColleagueDuty} on {swap.ColleagueDate:dd MMM}"
            : $"Change: {requesterName}'s {swap.RequesterDuty} on {swap.RequesterDate:dd MMM} to {swap.RequestedDuty}";
        List<ApprovalDetail> details =
        [
            new("Asked by", requesterName),
            new(swap.Kind == RosterSwapKind.Swap ? "Swap" : "Change", summary),
            new("Reason", swap.Reason),
        ];
        if (colleagueName is not null)
        {
            details.Add(new("Agreed by", swap.ResponseNote is { } note ? $"{colleagueName}: {note}" : colleagueName));
        }

        details.Add(new("Roster rules", warnings.Count == 0 ? "No warnings." : string.Join("\n", warnings)));
        var asked = await approvals.RequestAsync(Kind, new ApprovalSubject(nameof(RosterSwapRequest), swap.Id, null, swap.FacilityId, null),
            new RosterSwapPayload(swap.Id), summary, details, swap.Reason, ct);
        if (asked.IsFailure)
        {
            return asked.Error!;
        }

        swap.ApprovalId = asked.Value.Id;
        await db.SaveChangesAsync(ct);
        return asked;
    }

    private static string Line(RosterConflictDto conflict) => $"{conflict.EmployeeName ?? "Employee"}, {conflict.Date:dd MMM}: {conflict.Message}";

    private static string Said(string? note) => note is null ? string.Empty : $" They said: {note}";

    private static Error NotAwaiting(RosterSwapStatus standing) =>
        Error.Rule(NotAwaitingCode, $"This request is no longer waiting for an answer: it is {Words(standing)}.");

    private static string Words(RosterSwapStatus status) => status switch
    {
        RosterSwapStatus.AwaitingColleague => "waiting for the colleague",
        RosterSwapStatus.AwaitingApproval => "waiting for HR",
        _ => status.ToString().ToLowerInvariant(),
    };

    /// <summary>A refusal unless the caller is signed in at their own facility, whose roster a swap changes.</summary>
    private Error? SameFacility(RosterEmployee employee) =>
        currentUser.FacilityId is { } facilityId && facilityId != employee.FacilityId
            ? Error.Rule(OtherFacilityCode, "Your roster belongs to another facility: sign in there to ask for or agree to a swap.")
            : null;

    /// <summary>A refusal unless the duty is in a published period and its day has not passed.</summary>
    private static Error? Unswappable(Cell duty, DateOnly today)
    {
        if (duty.Period is not { Status: RosterPeriodStatus.Published })
        {
            return Error.Rule(NotPublishedCode, duty.Period is { Status: RosterPeriodStatus.Locked }
                ? $"The roster for {duty.Period.Name} is locked, so its duties are not swapped."
                : "Only a duty of a published roster can be swapped or changed.");
        }

        return duty.Entry.Date < today ? Error.Rule(PastCode, "That day has passed.") : null;
    }

    /// <summary>Whether a request still waiting is about any of these duties.</summary>
    private async Task<bool> OpenOnAsync(IReadOnlyCollection<Guid> entryIds, DateOnly today, CancellationToken ct)
    {
        var waiting = await db.Set<RosterSwapRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => (s.Status == RosterSwapStatus.AwaitingColleague || s.Status == RosterSwapStatus.AwaitingApproval)
                        && (entryIds.Contains(s.RequesterEntryId) || (s.ColleagueEntryId != null && entryIds.Contains(s.ColleagueEntryId.Value))))
            .ToListAsync(ct);
        if (waiting.Count == 0)
        {
            return false;
        }

        var decisions = await ApprovalsAsync(waiting.Select(s => s.ApprovalId), ct);
        var now = time.GetUtcNow();
        return waiting.Any(s => Standing(s, decisions, today, now) is RosterSwapStatus.AwaitingColleague or RosterSwapStatus.AwaitingApproval);
    }

    private async Task<RosterSwapStatus> StandingAsync(RosterSwapRequest swap, CancellationToken ct) =>
        Standing(swap, await ApprovalsAsync([swap.ApprovalId], ct), time.LocalToday(), time.GetUtcNow());

    private static RosterSwapStatus Standing(RosterSwapRequest swap, IReadOnlyDictionary<Guid, Decision> decisions, DateOnly today, DateTimeOffset now)
    {
        var decision = swap.ApprovalId is { } id ? decisions.GetValueOrDefault(id) : null;
        return StatusOf(swap.Status, swap.Dates.Min(), decision?.Status, decision is not null && decision.Status == ApprovalStatus.Pending && now >= decision.ExpiresAt, today);
    }

    private sealed record Decision(Guid Id, ApprovalStatus Status, DateTimeOffset ExpiresAt, uint Version);

    private async Task<IReadOnlyDictionary<Guid, Decision>> ApprovalsAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        if (wanted.Count == 0)
        {
            return new Dictionary<Guid, Decision>();
        }

        return await db.Set<ApprovalRequest>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => wanted.Contains(r.Id))
            .Select(r => new Decision(r.Id, r.Status, r.ExpiresAt, r.Version))
            .ToDictionaryAsync(r => r.Id, ct);
    }

    private async Task<IReadOnlyList<RosterSwapDto>> ToDtosAsync(IReadOnlyList<RosterSwapRequest> swaps, CancellationToken ct)
    {
        var employeeIds = swaps.Select(s => s.RequesterId).Concat(swaps.Select(s => s.ColleagueId).OfType<Guid>()).Distinct().ToList();
        var names = await db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(e => employeeIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var decisions = await ApprovalsAsync(swaps.Select(s => s.ApprovalId), ct);
        var today = time.LocalToday();
        var now = time.GetUtcNow();
        return swaps.Select(s => new RosterSwapDto(
                s.Id, s.Kind, Standing(s, decisions, today, now), s.RequesterId, names.GetValueOrDefault(s.RequesterId) ?? "Employee", s.RequesterDate, s.RequesterDuty,
                s.ColleagueId, s.ColleagueId is { } c ? names.GetValueOrDefault(c) : null, s.ColleagueDate, s.ColleagueDuty, s.RequestedDuty, s.Reason, s.ResponseNote,
                s.CreatedAt, s.ApprovalId, s.ApprovalId is { } a && decisions.TryGetValue(a, out var d) ? d.Version : null, s.Version))
            .ToList();
    }

    /// <summary>A roster cell with its period (none for a cell planned before periods) and its duty in words.</summary>
    private sealed record Cell(RosterEntry Entry, RosterPeriod? Period, string Duty);

    private async Task<Cell?> DutyAsync(Guid entryId, CancellationToken ct)
    {
        var entry = await db.Set<RosterEntry>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().FirstOrDefaultAsync(r => r.Id == entryId, ct);
        if (entry is null)
        {
            return null;
        }

        var period = entry.PeriodId is { } periodId
            ? await db.Set<RosterPeriod>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId, ct)
            : null;
        var shifts = await ShiftsAsync([entry.ShiftId], ct);
        return new Cell(entry, period, RosterService.Describe([(entry.ShiftId, entry.IsWeekOff)], shifts) ?? "Week off");
    }

    private async Task<IReadOnlyDictionary<Guid, Shift>> ShiftsAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        return wanted.Count == 0
            ? new Dictionary<Guid, Shift>()
            : await db.Set<Shift>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Where(s => wanted.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
    }

    private Task<RosterEmployee?> EmployeeAsync(Guid id, CancellationToken ct) =>
        RosterEmployee.Query(db, db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(e => e.Id == id)).FirstOrDefaultAsync(ct);

    private async Task<Result<RosterEmployee>> MeAsync(CancellationToken ct)
    {
        var id = await self.IdAsync(ct);
        if (id.IsFailure)
        {
            return id.Error!;
        }

        var employee = await EmployeeAsync(id.Value, ct);
        if (employee is null)
        {
            return Error.NotFound("Employee", id.Value);
        }

        return employee;
    }
}

/// <summary>A swap or change asked for by staff: someone who manages the roster, and is not a party to it, decides.</summary>
internal sealed class RosterSwapApproval(RosterSwapService swaps) : IApprovalAction
{
    public string Kind => RosterSwapService.Kind;

    public string Title => "Roster swap or change";

    public string ApprovePermission => HRPermissions.RosterManage;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => swaps.ApplyAsync(request, ct);
}
