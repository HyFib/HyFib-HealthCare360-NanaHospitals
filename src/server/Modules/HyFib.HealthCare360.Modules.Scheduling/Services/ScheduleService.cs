using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Features.Schedules;

namespace HyFib.HealthCare360.Modules.Scheduling.Services;

/// <summary>
/// Maintains doctor OPD sessions and their dated exceptions (PMS-01). A doctor may never have two sessions that
/// overlap in time (at any branch). Changes that strand existing bookings are allowed — the doctor's leave is a
/// fact — but the affected appointments are returned so the front desk can reschedule them. Nothing is moved to another
/// doctor. Every change to a doctor's schedule (a session added, changed or deleted; a leave, block or extra session saved
/// or withdrawn) is saved under the doctor's lock with their notices brought in line (<see cref="StrandedPatientNotifier.RefreshAsync"/>):
/// the patients of the bookings a leave or block takes away are told at once to choose another time; every booking of the
/// doctor's that no session covers any more, whichever session the change was to and whichever it was taken from, is marked
/// and listed, and its patient told after <see cref="StrandedPatientNotifier.SessionChangeWait"/>, so a replacement session
/// saved meanwhile keeps them from being told; once each time a booking becomes stranded, and with no reminder while it is
/// (<see cref="AppointmentReminderRunner"/>). A booking stranded no longer is forgotten, so its reminders resume and a later
/// stranding tells the patient again.
/// </summary>
public sealed class ScheduleService(HospitalDbContext db, ICurrentUser currentUser, StrandedPatientNotifier stranded)
{
    public async Task<Result<SchedulesCreated>> CreateAsync(CreateSchedulesRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var check = await CheckReferencesAsync(request.PractitionerId, request.DepartmentId, ct);
        if (check.IsFailure)
        {
            return check.Error!;
        }

        var schedules = request.Weekdays.Distinct().Select(day => new DoctorSchedule
        {
            FacilityId = facilityId,
            PractitionerId = request.PractitionerId,
            DepartmentId = request.DepartmentId,
            Weekday = day,
            StartTime = request.StartTime,
            EndTime = request.EndTime,
            SlotMinutes = request.SlotMinutes,
            CapacityPerSlot = request.CapacityPerSlot,
            Mode = request.Mode,
            Room = Clean(request.Room),
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            Notes = Clean(request.Notes),
        }).ToList();

        // A new session can cover bookings an earlier change left without one: they are stranded no longer. The overlap is
        // checked under the doctor's lock, as the session is saved: two sessions added at once for the same doctor take turns,
        // and the second sees the first.
        db.AddRange(schedules);
        var saved = await SaveAsync(
            [request.PractitionerId], null, null, StrandingCause.Of(schedules[0], SessionChange.Added), ct, () => FindOverlapAsync(schedules, ct));
        return saved.IsFailure ? saved.Error! : new SchedulesCreated(schedules.Select(s => s.Id).ToList());
    }

    public async Task<Result<ScheduleSaved>> UpdateAsync(Guid id, UpdateScheduleRequest request, CancellationToken ct)
    {
        var schedule = await db.Set<DoctorSchedule>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (schedule is null)
        {
            return Error.NotFound(nameof(DoctorSchedule), id);
        }

        var check = await CheckReferencesAsync(schedule.PractitionerId, request.DepartmentId, ct);
        if (check.IsFailure)
        {
            return check.Error!;
        }

        db.SetExpectedVersion(schedule, request.Version);
        schedule.DepartmentId = request.DepartmentId;
        schedule.Weekday = request.Weekday;
        schedule.StartTime = request.StartTime;
        schedule.EndTime = request.EndTime;
        schedule.SlotMinutes = request.SlotMinutes;
        schedule.CapacityPerSlot = request.CapacityPerSlot;
        schedule.Mode = request.Mode;
        schedule.Room = Clean(request.Room);
        schedule.EffectiveFrom = request.EffectiveFrom;
        schedule.EffectiveTo = request.EffectiveTo;
        schedule.IsActive = request.IsActive;
        schedule.Notes = Clean(request.Notes);

        // Shortened, moved to another day, ended or turned off: the bookings still to come that no session covers any more,
        // the session's own and any another session covered for a while, are stranded, marked, and their patients told. The
        // overlap is checked under the doctor's lock, as the change is saved.
        return For(schedule.Id, await SaveAsync(
            [schedule.PractitionerId], null, schedule.Id, StrandingCause.Of(schedule), ct, () => FindOverlapAsync([schedule], ct)));
    }

    public async Task<Result<ScheduleSaved>> DeleteAsync(Guid id, CancellationToken ct)
    {
        var schedule = await db.Set<DoctorSchedule>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (schedule is null)
        {
            return Error.NotFound(nameof(DoctorSchedule), id);
        }

        db.Remove(schedule);
        return For(schedule.Id, await SaveAsync([schedule.PractitionerId], null, schedule.Id, StrandingCause.Of(schedule, SessionChange.Deleted), ct));
    }

    public async Task<Result<ScheduleSaved>> SaveExceptionAsync(Guid? id, SaveScheduleExceptionRequest request, CancellationToken ct)
    {
        if (!await db.Set<Practitioner>().AnyAsync(p => p.Id == request.PractitionerId && p.IsActive, ct))
        {
            return Error.Field("practitionerId", "Choose an active doctor.");
        }

        Guid? facilityId = request.AllFacilities ? null : currentUser.FacilityId;
        if (!request.AllFacilities && facilityId is null)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        if (request.Type == ScheduleExceptionType.ExtraSession
            && !await db.Set<Department>().AnyAsync(d => d.Id == request.DepartmentId && d.IsActive, ct))
        {
            return Error.Field("departmentId", "Choose an active department.");
        }

        ScheduleException exception;
        var doctors = new List<Guid> { request.PractitionerId };
        if (id is { } existingId)
        {
            var found = await db.Set<ScheduleException>().FirstOrDefaultAsync(e => e.Id == existingId, ct);
            if (found is null)
            {
                return Error.NotFound(nameof(ScheduleException), existingId);
            }

            if (!BelongsToCurrentFacility(found))
            {
                return OtherBranch;
            }

            exception = found;
            if (request.Version is { } version)
            {
                db.SetExpectedVersion(exception, version);
            }

            // Moved to another doctor: the first doctor's bookings it covered are stranded no longer.
            doctors.Add(found.PractitionerId);
        }
        else
        {
            exception = new ScheduleException();
            db.Add(exception);
        }

        var isExtra = request.Type == ScheduleExceptionType.ExtraSession;
        exception.PractitionerId = request.PractitionerId;
        exception.FacilityId = facilityId;
        exception.Type = request.Type;
        exception.FromDate = request.FromDate;
        exception.ToDate = request.ToDate;
        exception.StartTime = request.StartTime;
        exception.EndTime = request.EndTime;
        exception.Reason = request.Reason.Trim();
        exception.DepartmentId = isExtra ? request.DepartmentId : null;
        exception.SlotMinutes = isExtra ? request.SlotMinutes : null;
        exception.CapacityPerSlot = isExtra ? request.CapacityPerSlot : null;
        exception.Mode = isExtra ? request.Mode ?? ConsultationMode.InPerson : null;
        exception.Room = isExtra ? Clean(request.Room) : null;

        // The leave and the notices to the patients it strands are saved together; their messages follow from the outbox. A
        // patient already told about the booking (by an earlier save of this leave, or another leave over it) is not told
        // again; a booking it no longer covers, shortened or edited, is forgotten, so a later leave over it tells them again.
        // An extra session cut or moved off a booking leaves it without a session: it is stranded as a session change's are.
        return For(exception.Id, await SaveAsync(doctors, () => StrandedLookup.ByLeaveAsync(db, exception, ct), null, StrandingCause.Of(exception), ct));
    }

    public async Task<Result<ScheduleSaved>> DeleteExceptionAsync(Guid id, CancellationToken ct)
    {
        var exception = await db.Set<ScheduleException>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (exception is null)
        {
            return Error.NotFound(nameof(ScheduleException), id);
        }

        if (!BelongsToCurrentFacility(exception))
        {
            return OtherBranch;
        }

        // Withdrawn: a leave's or block's bookings are stranded no longer (unless another leave covers them), and their
        // reminders go; an extra session's bookings that no other session covers are left without one, and stranded.
        db.Remove(exception);
        return For(exception.Id, await SaveAsync([exception.PractitionerId], null, null, StrandingCause.Of(exception, withdrawn: true), ct));
    }

    /// <summary>
    /// Saves a change to the <paramref name="doctors"/>' schedules under their locks, which the reminder job and the notices'
    /// outbox step take too, with their notices brought in line in the same transaction (<see cref="StrandedPatientNotifier.RefreshAsync"/>):
    /// the bookings a leave or block takes away (<paramref name="onLeave"/>, read once it is saved) are told at once; every
    /// booking of the doctors' still to come that no session covers now is marked, and its patient told after the wait; and
    /// any stranded no longer are forgotten. What the change strands: the leave's bookings, the bookings of
    /// <paramref name="changedSession"/> no session covers, and every other booking this change was the first to leave
    /// without a session (one another session covered for a while, or an extra session's), with how many patients are to be
    /// told, and when.
    /// </summary>
    /// <param name="refusedUnderLock">
    /// A rule the change must meet, read under the doctors' locks before anything is saved (a session may not overlap
    /// another): what another change committed while this one waited for the lock is seen. Its error stops the change.
    /// </param>
    private async Task<Result<Stranded>> SaveAsync(
        IReadOnlyCollection<Guid> doctors, Func<Task<IReadOnlyList<StrandedLookup.StrandedRow>>>? onLeave, Guid? changedSession,
        StrandingCause cause, CancellationToken ct, Func<Task<Error?>>? refusedUnderLock = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.AcquireAsync(db, doctors.Select(AdvisoryLocks.DoctorKey), ct);
        if (refusedUnderLock is not null && await refusedUnderLock() is { } refused)
        {
            return refused;
        }

        await db.SaveChangesAsync(ct);
        var leave = onLeave is null ? [] : await onLeave();
        var affected = new List<StrandedLookup.StrandedRow>(leave);
        var toTell = 0;
        DateTimeOffset? tellAt = null;
        foreach (var doctor in doctors.Distinct())
        {
            var refreshed = await stranded.RefreshAsync(doctor, [.. leave.Where(b => b.Slot.PractitionerId == doctor)], cause, ct);
            affected.AddRange(refreshed.WithoutSession.Where(b =>
                (changedSession is not null && b.Slot.ScheduleId == changedSession) || refreshed.NewlyMarked.Contains(b.Affected.Id)));
            toTell += refreshed.ToTell;
            tellAt = refreshed.TellAt is { } at && (tellAt is null || at > tellAt) ? at : tellAt;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var shown = await stranded.ForUserAsync([.. affected.DistinctBy(b => b.Affected.Id).OrderBy(b => b.Affected.StartsAt).Select(b => b.Affected)], ct);
        return new Stranded(shown, toTell, tellAt);
    }

    /// <summary>What a change strands, and how many patients it is to tell, and when.</summary>
    private sealed record Stranded(IReadOnlyList<AffectedAppointment> Affected, int ToTell, DateTimeOffset? TellAt)
    {
        public ScheduleSaved For(Guid id) => new(id, Affected, ToTell, TellAt);
    }

    private static Result<ScheduleSaved> For(Guid id, Result<Stranded> saved) => saved.IsFailure ? saved.Error! : saved.Value.For(id);

    private async Task<Result> CheckReferencesAsync(Guid practitionerId, Guid departmentId, CancellationToken ct)
    {
        if (!await db.Set<Practitioner>().AnyAsync(p => p.Id == practitionerId && p.IsActive, ct))
        {
            return Error.Field("practitionerId", "Choose an active doctor.");
        }

        return await db.Set<Department>().AnyAsync(d => d.Id == departmentId && d.IsActive, ct)
            ? Result.Success()
            : Error.Field("departmentId", "Choose an active department of this facility.");
    }

    /// <summary>Compares the candidate sessions with the doctor's other sessions at every branch.</summary>
    private async Task<Error?> FindOverlapAsync(IReadOnlyCollection<DoctorSchedule> candidates, CancellationToken ct)
    {
        var practitionerId = candidates.First().PractitionerId;
        var ids = candidates.Select(c => c.Id).ToList();
        var existing = await db.Set<DoctorSchedule>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => s.PractitionerId == practitionerId && s.IsActive && !ids.Contains(s.Id))
            .ToListAsync(ct);

        var clash = candidates.SelectMany(c => existing.Where(c.Overlaps).Select(e => (Candidate: c, Existing: e))).FirstOrDefault();
        return clash.Existing is null
            ? null
            : Error.Conflict(
                "schedule.overlap",
                $"The doctor already has a session on {clash.Existing.Weekday} {clash.Existing.StartTime:HH\\:mm}–{clash.Existing.EndTime:HH\\:mm}. Sessions cannot overlap.",
                new { scheduleId = clash.Existing.Id });
    }


    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Error OtherBranch => Error.Forbidden("schedule.other_facility", "This entry belongs to another branch. Switch facility to change it.");

    /// <summary>Exceptions are not facility-filtered (leave spans branches), so branch-specific rows are checked explicitly.</summary>
    private bool BelongsToCurrentFacility(ScheduleException exception) =>
        exception.FacilityId is null || currentUser.FacilityId is null || exception.FacilityId == currentUser.FacilityId;
}
