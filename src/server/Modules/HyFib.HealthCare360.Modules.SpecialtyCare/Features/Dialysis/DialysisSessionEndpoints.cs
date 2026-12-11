using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Dialysis;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Features.Dialysis;

/// <summary>
/// /api/v1/dialysis/sessions, /api/v1/dialysis/board and /api/v1/dialysis/orders — the doctors' orders to book, scheduling,
/// pre/intra/post recording, charges.
/// </summary>
internal static class DialysisSessionEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/dialysis").WithTags("Dialysis").RequireFeature(FeatureKeys.Dialysis);

        group.MapGet("/board", Board).RequirePermission(SpecialtyCarePermissions.DialysisRead);
        group.MapGet("/orders", Orders).RequirePermission(SpecialtyCarePermissions.DialysisRead);
        group.MapGet("/sessions", List).RequirePermission(SpecialtyCarePermissions.DialysisRead);
        group.MapGet("/sessions/{id:guid}", Get).RequirePermission(SpecialtyCarePermissions.DialysisRead);
        group.MapPost("/sessions", async (ScheduleDialysisRequest r, DialysisService s, CancellationToken ct) =>
                (await s.ScheduleAsync(r, ct)).ToHttpResult(id => TypedResults.Created($"/api/v1/dialysis/sessions/{id}", new { id })))
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions).WithValidation<ScheduleDialysisRequest>();
        group.MapPut("/sessions/{id:guid}/machine", async (Guid id, AssignDialysisMachineRequest r, DialysisService s, CancellationToken ct) =>
                (await s.AssignMachineAsync(id, r.MachineId, r.Version, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions).WithValidation<AssignDialysisMachineRequest>();
        group.MapPost("/sessions/{id:guid}/pre-assessment", async (Guid id, PreDialysisRequest r, DialysisService s, CancellationToken ct) =>
                (await s.RecordPreAssessmentAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions).WithValidation<PreDialysisRequest>();
        group.MapPost("/sessions/{id:guid}/start", async (Guid id, StartDialysisRequest r, DialysisService s, CancellationToken ct) =>
                (await s.StartAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions).WithValidation<StartDialysisRequest>();
        group.MapPost("/sessions/{id:guid}/readings", async (Guid id, AddDialysisReadingsRequest r, DialysisService s, CancellationToken ct) =>
                (await s.AddReadingsAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions).WithValidation<AddDialysisReadingsRequest>();
        group.MapPost("/sessions/{id:guid}/complete", async (Guid id, CompleteDialysisRequest r, DialysisService s, CancellationToken ct) =>
                (await s.CompleteAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions).WithValidation<CompleteDialysisRequest>();
        group.MapPost("/sessions/{id:guid}/cancel", async (Guid id, CancelDialysisRequest r, DialysisService s, CancellationToken ct) =>
                (await s.CancelAsync(id, r, ct)).ToNoContent())
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions).WithValidation<CancelDialysisRequest>();
        group.MapPost("/sessions/{id:guid}/charges/retry", async (Guid id, DialysisService s, CancellationToken ct) =>
                (await s.RetryChargesAsync(id, ct)).ToOk())
            .RequirePermission(SpecialtyCarePermissions.DialysisSessions);
    }

    /// <summary>
    /// Day board: machines grouped by sero category with their sessions, unassigned sessions and patients due but not booked. As on
    /// the bed board, a restricted (VIP) patient whose chart the user may not open is not named (<see cref="WorkListPrivacy"/>);
    /// the UHID, the machine and the shift stay, so the session is still run.
    /// </summary>
    private static async Task<IResult> Board(DateOnly? date, DialysisShift? shift, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time, CancellationToken ct)
    {
        var day = date ?? time.Today();
        var sessions = await Rows(db, db.Set<DialysisSession>().AsNoTracking()
                .Where(s => s.ScheduledDate == day && (shift == null || s.Shift == shift) && s.Status != DialysisSessionStatus.Cancelled))
            .ToListAsync(ct);
        var machines = await db.Set<DialysisMachine>().AsNoTracking().Where(m => m.IsActive)
            .OrderBy(SqlOrdering.Rank<DialysisMachine, SeroStatus>(m => m.SeroDedication)).ThenBy(m => m.Code)
            .ToListAsync(ct);

        var booked = sessions.Where(s => s.Status != DialysisSessionStatus.Missed).Select(s => (s.PatientId, s.Shift)).ToHashSet();
        var profiles = await (
                from d in db.Set<DialysisPatientProfile>().AsNoTracking()
                join p in db.Set<Patient>() on d.PatientId equals p.Id
                where d.IsActive && (shift == null || d.Shift == shift)
                select new { d.PatientId, p.Uhid, p.FullName, d.SeroStatus, d.Shift, d.ScheduleDays, d.SeroTestedOn })
            .ToListAsync(ct);
        var weekday = DialysisPatientProfile.ToWeekday(day.DayOfWeek);
        var withheld = await guard.WithheldChartsAsync([.. sessions.Select(s => s.PatientId).Concat(profiles.Select(p => p.PatientId)).Distinct()], ct);
        sessions = [.. sessions.Select(s => Masked(s, withheld))];
        var due = profiles
            .Where(p => p.ScheduleDays.Contains(weekday) && !booked.Contains((p.PatientId, p.Shift)))
            .OrderBy(p => p.Shift).ThenBy(p => p.FullName)
            .Select(p => new DialysisDuePatient(p.PatientId, p.Uhid, WorkListPrivacy.Name(p.FullName, WorkListPrivacy.Of(withheld, p.PatientId)), p.SeroStatus, p.Shift,
                SeroSegregation.IsRescreeningDue(p.SeroStatus, p.SeroTestedOn, time.Today())))
            .ToList();

        return TypedResults.Ok(new DialysisBoard(
            day,
            shift,
            machines.Select(m => new DialysisBoardMachine(m.Id, m.Code, m.Station, m.SeroDedication, m.Status, m.NeedsDisinfection,
                sessions.Where(s => s.MachineId == m.Id).OrderBy(s => s.Shift).ToList())).ToList(),
            sessions.Where(s => s.MachineId is null).OrderBy(s => s.Shift).ThenBy(s => s.PatientName).ToList(),
            due));
    }

    /// <summary>
    /// The doctors' EMR orders for dialysis with a session still to book (<see cref="DialysisOrder"/>), stat and urgent first, then
    /// the oldest; a patient's alone with <paramref name="patientId"/>. As on the board, a restricted (VIP) patient whose chart the
    /// user may not open is not named, and for a chart the user may not open the service ordered and the doctor's notes are left out.
    /// </summary>
    private static async Task<IResult> Orders(Guid? patientId, HospitalDbContext db, PatientAccessGuard guard, CancellationToken ct)
    {
        DialysisSessionStatus[] running = [DialysisSessionStatus.Scheduled, DialysisSessionStatus.InProgress];
        var rows = await (
                from o in db.Set<DialysisOrder>().AsNoTracking()
                join p in db.Set<Patient>() on o.PatientId equals p.Id
                where o.Status == DialysisOrderStatus.Open && (patientId == null || o.PatientId == patientId)
                let booked = db.Set<DialysisSession>().Count(s => s.OrderId == o.Id && running.Contains(s.Status))
                let done = db.Set<DialysisSession>().Count(s => s.OrderId == o.Id && s.Status == DialysisSessionStatus.Completed)
                where booked + done < o.SessionsOrdered
                // Priority is stored as text: rank it explicitly (stat, urgent, routine) rather than alphabetically.
                orderby o.Priority == OrderPriority.Stat ? 0 : o.Priority == OrderPriority.Urgent ? 1 : 2, o.OrderedAt
                select new
                {
                    o,
                    p.Uhid,
                    p.FullName,
                    Booked = booked,
                    Done = done,
                    Enrolled = db.Set<DialysisPatientProfile>().Any(d => d.PatientId == o.PatientId && d.IsActive),
                })
            .Take(200)
            .ToListAsync(ct);

        var names = await SpecialtyLookups.PractitionerNamesAsync(db, rows.Select(r => r.o.OrderedByPractitionerId), ct);
        var withheld = await guard.WithheldChartsAsync([.. rows.Select(r => r.o.PatientId).Distinct()], ct);
        return TypedResults.Ok(rows.Select(r =>
        {
            var why = WorkListPrivacy.Of(withheld, r.o.PatientId);
            return new DialysisOrderListItem(
                r.o.Id, r.o.OrderNumber, r.o.PatientId, r.Uhid, WorkListPrivacy.Name(r.FullName, why), why is { } closed ? WorkListPrivacy.Text(closed) : r.o.ServiceName,
                r.o.Priority, r.o.SessionsOrdered, r.Booked, r.Done, r.o.OrderedByPractitionerId,
                r.o.OrderedByPractitionerId is { } by ? names.GetValueOrDefault(by) : null, r.o.OrderedAt, why is null ? r.o.Notes : null, r.Enrolled);
        }).ToList());
    }

    /// <summary>Sessions, newest day first; a restricted (VIP) patient whose chart the user may not open is not named, as on the board.</summary>
    private static async Task<IResult> List(
        [AsParameters] PageQuery query, DateOnly? from, DateOnly? to, DialysisSessionStatus? status, Guid? patientId, HospitalDbContext db,
        PatientAccessGuard guard, CancellationToken ct)
    {
        var page = query.ToRequest();
        var sessions = db.Set<DialysisSession>().AsNoTracking();
        if (from is not null)
        {
            sessions = sessions.Where(s => s.ScheduledDate >= from);
        }

        if (to is not null)
        {
            sessions = sessions.Where(s => s.ScheduledDate <= to);
        }

        if (status is not null)
        {
            sessions = sessions.Where(s => s.Status == status);
        }

        if (patientId is not null)
        {
            sessions = sessions.Where(s => s.PatientId == patientId);
        }

        if (page.SearchTerm is { } term)
        {
            var number = term.ToUpperInvariant();
            var like = term.ToLikePattern();
            sessions = sessions.Where(s => s.SessionNumber == number
                                           || db.Set<Patient>().Any(p => p.Id == s.PatientId && (p.Uhid == number || EF.Functions.ILike(p.FullName, like, QueryExtensions.LikeEscape))));
        }

        var result = await Rows(db, sessions.OrderByDescending(s => s.ScheduledDate)
            .ThenBy(SqlOrdering.Rank<DialysisSession, DialysisShift>(s => s.Shift))).ToPagedResultAsync(page, ct);
        var withheld = await guard.WithheldChartsAsync([.. result.Items.Select(s => s.PatientId).Distinct()], ct);
        return TypedResults.Ok(result.Map(s => Masked(s, withheld)));
    }

    /// <summary>The session as a work list shows it to the user (<see cref="WorkListPrivacy"/>).</summary>
    private static DialysisSessionListItem Masked(DialysisSessionListItem session, IReadOnlyDictionary<Guid, ChartWithholding> withheld) =>
        WorkListPrivacy.Of(withheld, session.PatientId) is { } why ? session with { PatientName = WorkListPrivacy.Name(session.PatientName, why) } : session;

    private static async Task<IResult> Get(Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var row = await (
                from x in db.Set<DialysisSession>().AsNoTracking()
                join p in db.Set<Patient>() on x.PatientId equals p.Id
                join m in db.Set<DialysisMachine>() on x.MachineId equals m.Id into machines
                from m in machines.DefaultIfEmpty()
                join z in db.Set<Dialyzer>() on x.DialyzerId equals z.Id into dialyzers
                from z in dialyzers.DefaultIfEmpty()
                join d in db.Set<DialysisPatientProfile>() on x.PatientId equals d.PatientId into profiles
                from d in profiles.DefaultIfEmpty()
                join o in db.Set<DialysisOrder>() on x.OrderId equals o.Id into orders
                from o in orders.DefaultIfEmpty()
                where x.Id == id
                select new
                {
                    s = x,
                    p.Uhid,
                    p.FullName,
                    MachineCode = m != null ? m.Code : null,
                    DialyzerSerial = z != null ? z.SerialNumber : null,
                    DialyzerMaxUses = z != null ? (int?)z.MaxUses : null,
                    Sero = d != null ? (SeroStatus?)d.SeroStatus : null,
                    SeroTestedOn = d != null ? d.SeroTestedOn : null,
                    DryWeight = d != null ? (decimal?)d.DryWeightKg : null,
                    OrderNumber = o != null ? o.OrderNumber : null,
                })
            .FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return Error.NotFound(nameof(DialysisSession), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenChartAsync(row.s.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(row.s.PatientId, $"Viewed dialysis session {row.s.SessionNumber}", ct);
        var s = row.s;
        var today = time.Today();
        return TypedResults.Ok(new DialysisSessionDetail(
            s.Id, s.SessionNumber, s.PatientId, row.Uhid, row.FullName, row.Sero, row.DryWeight, s.VisitId, s.AdmissionId, s.ScheduledDate, s.Shift, s.Status,
            s.MachineId, row.MachineCode, s.PreWeightKg, s.PreSystolic, s.PreDiastolic, s.PrePulse, s.PreTemperatureC, s.TargetUfMl, s.PreAssessedAt,
            s.Readings, s.PostWeightKg, s.PostSystolic, s.PostDiastolic, s.PostPulse, s.UfAchievedMl, s.HeparinLoadingUnits, s.HeparinHourlyUnits,
            s.DialyzerId, row.DialyzerSerial, s.DialyzerUseNumber, row.DialyzerMaxUses, s.Complications, s.ComplicationNotes, s.StartedAt, s.EndedAt,
            s.DurationMinutes, s.PerformedByName, s.CancelReason, s.ChargeStatus, s.ChargeError, s.Version)
        {
            RescreeningOverdue = s.RescreeningOverdue,
            RescreeningOverrideReason = s.RescreeningOverrideReason,
            RescreeningOverrideByName = s.RescreeningOverrideByName,
            SeroTestedOn = row.SeroTestedOn,
            OrderNumber = row.OrderNumber,
            SeroRescreeningOverdueNow = row.Sero is { } sero && SeroSegregation.BlocksSession(sero, row.SeroTestedOn, today),
        });
    }

    private static IQueryable<DialysisSessionListItem> Rows(HospitalDbContext db, IQueryable<DialysisSession> sessions) =>
        from s in sessions
        join p in db.Set<Patient>() on s.PatientId equals p.Id
        join m in db.Set<DialysisMachine>() on s.MachineId equals m.Id into machines
        from m in machines.DefaultIfEmpty()
        select new DialysisSessionListItem(
            s.Id, s.SessionNumber, s.PatientId, p.Uhid, p.FullName, s.ScheduledDate, s.Shift, s.Status, s.MachineId, m != null ? m.Code : null,
            s.StartedAt, s.EndedAt, s.ChargeStatus, s.Version);
}
