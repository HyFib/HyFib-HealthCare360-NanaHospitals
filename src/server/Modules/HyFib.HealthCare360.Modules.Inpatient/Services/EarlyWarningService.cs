using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.EarlyWarning;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Settings;
using EarlyWarningSettings = HyFib.HealthCare360.Modules.Clinical.Services.EarlyWarningSettings;

namespace HyFib.HealthCare360.Modules.Inpatient.Services;

/// <summary>
/// Early-warning escalation on the ward. When vital signs taken during a stay score at a level that calls for a doctor on
/// the patient's chart (NEWS2 5 or more or 3 in a single parameter; for a child PEWS medium or above, where the hospital has
/// switched PEWS on; in pregnancy and for six weeks after a delivery MEWS low-medium or above), an
/// <see cref="EarlyWarningEscalation"/> is raised in the same transaction as the vital signs, naming the score, and the
/// stay's consultant and the facility's nurses in charge (<see cref="InpatientPermissions.NursingInCharge"/>) are told; a
/// clinician other than whoever took them records the response.
/// </summary>
public sealed class EarlyWarningService(
    HospitalDbContext db,
    INotificationService notifications,
    IAuditLogger audit,
    ICurrentUser currentUser,
    PatientAccessGuard guard,
    TimeProvider time)
{
    internal const string Category = "inpatient";

    /// <summary>Runs in Clinical's unit of work (before commit): stages the escalation and tells the ward; never saves.</summary>
    public async Task RaiseAsync(VitalSignsRecorded recorded, CancellationToken ct)
    {
        // The score on the patient's chart; an event that carries only the NEWS2 fields is NEWS2's.
        var scored = recorded.EarlyWarning
                     ?? (recorded.News2Total is { } news2
                         ? new EarlyWarningResult(EarlyWarningChart.News2, news2, string.Empty,
                             EarlyWarningEscalation.LevelFor(news2, recorded.News2AnySingleParameterThree) switch
                             {
                                 EscalationLevel.Emergency => EarlyWarningCall.Emergency,
                                 EscalationLevel.Urgent => EarlyWarningCall.Urgent,
                                 _ => EarlyWarningCall.None,
                             },
                             recorded.News2Complete, recorded.News2Summary ?? $"NEWS2 {news2}")
                         : null);
        if (scored is null || EarlyWarningEscalation.LevelFor(scored.Call) is not { } level)
        {
            return;
        }

        var admission = await db.Set<Admission>().AsNoTracking()
            .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(a => a.PatientId == recorded.PatientId
                        && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated)
                        && a.AdmittedAt <= recorded.RecordedAt)
            .Select(a => new { a.Id, a.FacilityId, a.PatientId, a.WardId, a.BedId, a.ConsultantPractitionerId })
            .FirstOrDefaultAsync(ct);
        if (admission is null)
        {
            return;
        }

        // A discharge decides on the stay's holds under its lock: the escalation takes the same lock and reads the stay again,
        // so it either is seen by a discharge that has not committed yet, or is not raised on a stay a discharge has closed.
        if (db.Database.CurrentTransaction is not null)
        {
            await EncounterLocks.LockAsync(db, [admission.Id], ct);
            var status = await db.Set<Admission>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(a => a.Id == admission.Id).Select(a => a.Status).FirstAsync(ct);
            if (status is not (AdmissionStatus.Admitted or AdmissionStatus.DischargeInitiated))
            {
                return;
            }
        }

        // Levels are stored as words, so "at this level or above" is spelt out rather than compared.
        var coveredBy = level == EscalationLevel.Emergency ? [EscalationLevel.Emergency] : new[] { EscalationLevel.Urgent, EscalationLevel.Emergency };
        var alreadyOpen = await db.Set<EarlyWarningEscalation>()
            .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .AnyAsync(e => e.AdmissionId == admission.Id && e.Status == EscalationStatus.Open && coveredBy.Contains(e.Level), ct);
        if (alreadyOpen)
        {
            return;
        }

        var escalation = new EarlyWarningEscalation
        {
            FacilityId = admission.FacilityId,
            AdmissionId = admission.Id,
            PatientId = admission.PatientId,
            WardId = admission.WardId,
            BedId = admission.BedId,
            VitalSignsId = recorded.VitalSignsId,
            VitalsRecordedAt = recorded.RecordedAt,
            VitalsRecordedBy = recorded.RecordedByUserId,
            Chart = scored.Chart,
            Score = scored.Total,
            AnySingleParameterThree = scored.Chart == EarlyWarningChart.News2 && recorded.News2AnySingleParameterThree,
            IsScoreComplete = scored.IsComplete,
            Summary = scored.Summary.Length > SummaryLength ? scored.Summary[..SummaryLength] : scored.Summary,
            Level = level,
            Status = EscalationStatus.Open,
            RaisedAt = time.GetUtcNow(),
            ConsultantPractitionerId = admission.ConsultantPractitionerId,
        };
        db.Add(escalation);

        var title = EarlyWarningEscalation.TitleFor(scored.Chart, level);
        await TellWardAsync(escalation, title, EarlyWarningEscalation.ActionFor(scored.Chart, level), ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.Clinical, $"inpatient.{EarlyWarningEscalation.AuditKey(scored.Chart)}_escalated",
            $"{title}: {escalation.Summary}")
        {
            PatientId = admission.PatientId,
            EntityType = nameof(EarlyWarningEscalation),
            EntityId = escalation.Id.ToString(),
            Severity = level == EscalationLevel.Emergency ? AuditSeverity.Critical : AuditSeverity.Warning,
        }, ct);
    }

    /// <summary>The longest summary the escalation keeps (its column's length).</summary>
    private const int SummaryLength = 200;

    /// <summary>
    /// Runs in Clinical's unit of work (before commit), as vital signs are marked entered in error: the escalation they raised
    /// and nobody answered is closed (<see cref="EscalationStatus.EnteredInError"/>), so it holds no discharge and is not
    /// reminded of; audited at Warning. One answered stays answered. Stages only; never saves.
    /// </summary>
    public async Task CloseForVitalsEnteredInErrorAsync(VitalSignsEnteredInError entered, CancellationToken ct)
    {
        var open = await db.Set<EarlyWarningEscalation>()
            .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.VitalSignsId == entered.VitalSignsId && e.Status == EscalationStatus.Open)
            .ToListAsync(ct);
        foreach (var escalation in open.Where(e => e.CloseAsEnteredInError(entered.Reason)))
        {
            await audit.WriteAsync(new AuditEntry(AuditCategories.Clinical,
                $"inpatient.{EarlyWarningEscalation.AuditKey(escalation.Chart)}_closed_entered_in_error",
                $"{escalation.Summary} closed with no response: its vital signs were entered in error ({entered.Reason})")
            {
                PatientId = escalation.PatientId,
                EntityType = nameof(EarlyWarningEscalation),
                EntityId = escalation.Id.ToString(),
                Severity = AuditSeverity.Warning,
            }, ct);
        }
    }

    /// <summary>
    /// The reminder: every escalation still open 30 minutes after it was raised (<see cref="EarlyWarningEscalation.ReminderAfter"/>,
    /// urgent or emergency) is told again, once, to the stay's consultant and the nurses in charge, marked as a
    /// reminder and audited at Warning, naming the ward and bed the patient is in now; a stay that has ended is not reminded of (<c>inpatient.news2_reminder</c>, <c>inpatient.pews_reminder</c>,
    /// <c>inpatient.mews_reminder</c>). One answered before its time is never reminded. Run by
    /// <see cref="EarlyWarningReminderJob"/> every 5 minutes across facilities; returns how many it reminded of.
    /// </summary>
    public async Task<int> RemindUnansweredAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var earliestDue = now - EarlyWarningEscalation.ReminderAfter;
        var stays = db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]);
        var candidates = await db.Set<EarlyWarningEscalation>()
            .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.Status == EscalationStatus.Open && e.ReminderSentAt == null && e.RaisedAt <= earliestDue)
            .Where(e => stays.Any(a => a.Id == e.AdmissionId && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated)))
            .OrderBy(e => e.RaisedAt)
            .Take(200)
            .ToListAsync(ct);
        var due = candidates.Where(e => e.IsReminderDue(now)).ToList();
        foreach (var escalation in due)
        {
            var waited = (int)(now - escalation.RaisedAt).TotalMinutes;
            escalation.ReminderSentAt = now;
            await TellWardAsync(escalation, $"Reminder: {escalation.Summary} unanswered for {waited} min",
                "Nobody has recorded a response yet. " + EarlyWarningEscalation.ActionFor(escalation.Chart, escalation.Level), ct);
            await audit.WriteAsync(new AuditEntry(AuditCategories.Clinical, $"inpatient.{EarlyWarningEscalation.AuditKey(escalation.Chart)}_reminder",
                $"{escalation.Summary} not answered {waited} minutes after it was raised; the ward was reminded")
            {
                PatientId = escalation.PatientId,
                EntityType = nameof(EarlyWarningEscalation),
                EntityId = escalation.Id.ToString(),
                Severity = AuditSeverity.Warning,
            }, ct);
        }

        await db.SaveChangesAsync(ct);
        return due.Count;
    }

    /// <summary>
    /// Tells the stay's consultant and the facility's nurses in charge, by UHID, ward and bed only (never the name). The ward and
    /// bed are where the patient is now: a reminder after a transfer sends the nurses to the new bed, not the one the escalation
    /// was raised in.
    /// </summary>
    private async Task TellWardAsync(EarlyWarningEscalation escalation, string title, string action, CancellationToken ct)
    {
        var ignore = new[] { HospitalDbContext.FacilityFilter };
        var uhid = await db.Set<Patient>().IgnoreQueryFilters(ignore).Where(p => p.Id == escalation.PatientId).Select(p => p.Uhid).FirstAsync(ct);
        var now = await db.Set<Admission>().IgnoreQueryFilters(ignore).Where(a => a.Id == escalation.AdmissionId)
            .Select(a => new { a.WardId, a.BedId }).FirstOrDefaultAsync(ct);
        var (wardId, bedId) = (now?.WardId ?? escalation.WardId, now?.BedId ?? escalation.BedId);
        var wardName = await db.Set<Ward>().IgnoreQueryFilters(ignore).Where(w => w.Id == wardId).Select(w => w.Name).FirstOrDefaultAsync(ct);
        var bedLabel = await db.Set<Bed>().IgnoreQueryFilters(ignore).Where(b => b.Id == bedId).Select(b => b.Label).FirstOrDefaultAsync(ct);
        var body = $"{uhid}, {wardName ?? "ward"} bed {bedLabel ?? "-"}: {escalation.Summary}. {action}";
        var link = $"/inpatient/admissions/{escalation.AdmissionId}";
        var severity = escalation.Level == EscalationLevel.Emergency ? "critical" : "warning";
        if (escalation.ConsultantPractitionerId is { } consultant)
        {
            var doctors = await db.Set<User>().AsNoTracking().IgnoreQueryFilters(ignore)
                .Where(u => u.PractitionerId == consultant && u.IsActive && u.Type == UserType.Staff)
                .Select(u => u.Id)
                .ToListAsync(ct);
            await notifications.NotifyUsersAsync(doctors, title, body, link, Category, severity, ct);
        }

        await notifications.NotifyPermissionHoldersAsync(InpatientPermissions.NursingInCharge, escalation.FacilityId, title, body, link, Category, severity, ct);
    }

    public async Task<Result<EscalationDto>> RespondAsync(Guid id, RespondToEscalationRequest request, CancellationToken ct)
    {
        var escalation = await db.Set<EarlyWarningEscalation>().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (escalation is null)
        {
            return Error.NotFound("Escalation", id);
        }

        // The answer carries the escalation's summary, which names vital signs: only to someone who may open the chart, as the stay's escalations are (EHR-07).
        var access = await guard.EnsureCanOpenChartAsync(escalation.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        if (request.Version != escalation.Version)
        {
            return Error.Conflict("escalation.stale", "Someone else changed this escalation. Reload it and try again.");
        }

        var isDoctor = currentUser.UserId is { } userId
                       && await db.Set<User>().AnyAsync(u => u.Id == userId && u.PractitionerId != null, ct);
        var responded = escalation.Respond(currentUser.UserId, currentUser.DisplayName, isDoctor, request.Outcome, request.Response, time.GetUtcNow());
        if (responded.IsFailure)
        {
            return responded.Error!;
        }

        await audit.WriteAsync(new AuditEntry(AuditCategories.Clinical, $"inpatient.{EarlyWarningEscalation.AuditKey(escalation.Chart)}_responded",
            $"Responded to {escalation.Summary} after {escalation.MinutesToRespond} min: {request.Outcome}")
        {
            PatientId = escalation.PatientId,
            EntityType = nameof(EarlyWarningEscalation),
            EntityId = escalation.Id.ToString(),
        }, ct);
        await db.SaveChangesAsync(ct);
        return (await ListAsync(Escalations().Where(x => x.Escalation.Id == id), ct)).Single();
    }

    /// <summary>Escalations of a stay, newest first.</summary>
    public Task<List<EscalationDto>> ForAdmissionAsync(Guid admissionId, CancellationToken ct) =>
        ListAsync(Escalations().Where(x => x.Escalation.AdmissionId == admissionId), ct);

    /// <summary>
    /// A ward's escalations (open ones by default), newest first; the whole facility without a ward. One still open is the
    /// ward's where the patient is now (a transferred patient's goes with them), and only while the stay goes on; one answered
    /// or closed is the ward's it was raised in.
    /// </summary>
    public Task<List<EscalationDto>> ForWardAsync(Guid? wardId, bool openOnly, CancellationToken ct) =>
        ListAsync(Escalations().Where(x =>
            (x.Escalation.Status == EscalationStatus.Open
             && (x.Stay.Status == AdmissionStatus.Admitted || x.Stay.Status == AdmissionStatus.DischargeInitiated)
             && (wardId == null || x.Stay.WardId == wardId))
            || (!openOnly && x.Escalation.Status != EscalationStatus.Open && (wardId == null || x.Escalation.WardId == wardId))), ct);

    /// <summary>
    /// Runs in the unit of work that ends the stay (a completed discharge, a cancelled admission): every escalation of the stay
    /// nobody answered is closed (<see cref="EscalationStatus.StayEnded"/>), so it leaves the ward's open list and is not
    /// reminded of, and the closing is audited at Warning. One answered stays answered. Stages only; never saves.
    /// </summary>
    public async Task CloseForStayEndAsync(Guid admissionId, string reason, CancellationToken ct)
    {
        var open = await db.Set<EarlyWarningEscalation>()
            .IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.AdmissionId == admissionId && e.Status == EscalationStatus.Open)
            .ToListAsync(ct);
        foreach (var escalation in open.Where(e => e.CloseForStayEnd(reason)))
        {
            audit.Add(new AuditEntry(AuditCategories.Clinical, $"inpatient.{EarlyWarningEscalation.AuditKey(escalation.Chart)}_closed_stay_ended",
                $"{escalation.Summary} closed with no response recorded: {reason}")
            {
                PatientId = escalation.PatientId,
                EntityType = nameof(EarlyWarningEscalation),
                EntityId = escalation.Id.ToString(),
                Severity = AuditSeverity.Warning,
            });
        }
    }

    /// <summary>The escalations, each with its stay.</summary>
    private IQueryable<EscalationOfStay> Escalations() =>
        from e in db.Set<EarlyWarningEscalation>().AsNoTracking()
        join a in db.Set<Admission>() on e.AdmissionId equals a.Id
        select new EscalationOfStay { Escalation = e, Stay = a };

    private async Task<List<EscalationDto>> ListAsync(IQueryable<EscalationOfStay> escalations, CancellationToken ct)
    {
        var rows = await (
                from x in escalations
                join p in db.Set<Patient>() on x.Escalation.PatientId equals p.Id
                orderby x.Escalation.RaisedAt descending
                select new { x.Escalation, x.Stay.WardId, x.Stay.BedId, StayOpen = x.Stay.Status == AdmissionStatus.Admitted || x.Stay.Status == AdmissionStatus.DischargeInitiated, p.Uhid })
            .Take(200)
            .ToListAsync(ct);

        // An open escalation shows where the patient is now; an answered or closed one, where it was raised.
        var wardIds = rows.SelectMany(r => new[] { r.WardId, r.Escalation.WardId }).OfType<Guid>().Distinct().ToList();
        var bedIds = rows.SelectMany(r => new[] { r.BedId, r.Escalation.BedId }).OfType<Guid>().Distinct().ToList();
        var wards = await db.Set<Ward>().AsNoTracking().Where(w => wardIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Name, ct);
        var beds = await db.Set<Bed>().AsNoTracking().Where(b => bedIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Label, ct);
        var now = time.GetUtcNow();
        return rows.Select(r =>
        {
            var current = r.Escalation.Status == EscalationStatus.Open && r.StayOpen;
            var (wardId, bedId) = current ? (r.WardId, r.BedId) : (r.Escalation.WardId, r.Escalation.BedId);
            return ToDto(r.Escalation, r.Uhid, wardId, wardId is { } w ? wards.GetValueOrDefault(w) : null, bedId is { } b ? beds.GetValueOrDefault(b) : null, now);
        }).ToList();
    }

    /// <summary>An escalation with its stay, for a filter that reads both.</summary>
    internal sealed class EscalationOfStay
    {
        public required EarlyWarningEscalation Escalation { get; init; }
        public required Admission Stay { get; init; }
    }

    private static EscalationDto ToDto(EarlyWarningEscalation e, string uhid, Guid? wardId, string? wardName, string? bedLabel, DateTimeOffset now) => new(
        e.Id, e.AdmissionId, e.PatientId, uhid, wardId, wardName, bedLabel, e.VitalSignsId, e.VitalsRecordedAt, e.Score, e.AnySingleParameterThree,
        e.IsScoreComplete, e.Summary, e.Level, e.Status, e.RaisedAt,
        e.Status == EscalationStatus.Open ? (int)Math.Max(0, (now - e.VitalsRecordedAt).TotalMinutes) : null,
        e.RespondedAt, e.RespondedByName, e.RespondedByDoctor, e.Outcome, e.Response, e.MinutesToRespond, e.Version, e.ReminderSentAt, e.Chart);

    /// <summary>
    /// The early warning score of each stay's patient since admission, on the chart the patient was scored on when each set
    /// was taken (NEWS2, PEWS where the stay's facility has switched it on, or MEWS), for the bed board, the round and the
    /// ward print (<see cref="StayEarlyWarning.Of"/>): the latest set that has a score, with its time, and why the latest
    /// set has none when it has none. A stay with no observations since admission is left out.
    /// </summary>
    internal async Task<Dictionary<Guid, StayEarlyWarning>> LatestAsync(
        IReadOnlyCollection<(Guid AdmissionId, Guid PatientId, Guid FacilityId, DateTimeOffset AdmittedAt, DateOnly? DateOfBirth)> stays,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, StayEarlyWarning>();
        if (stays.Count == 0)
        {
            return result;
        }

        var patientIds = stays.Select(s => s.PatientId).Distinct().ToList();
        var since = stays.Min(s => s.AdmittedAt);
        var latest = (await db.Set<VitalSigns>().AsNoTracking()
                .Where(v => patientIds.Contains(v.PatientId) && !v.IsEnteredInError && v.RecordedAt >= since)
                .GroupBy(v => v.PatientId)
                .Select(g => g.OrderByDescending(v => v.RecordedAt).First())
                .ToListAsync(ct))
            .ToDictionary(v => v.PatientId);

        var unscored = new List<(Guid AdmissionId, Guid PatientId, DateTimeOffset AdmittedAt, DateOnly? DateOfBirth, VitalSigns Newest)>();
        foreach (var stay in stays)
        {
            if (!latest.TryGetValue(stay.PatientId, out var vitals) || vitals.RecordedAt < stay.AdmittedAt)
            {
                continue;
            }

            var shown = StayEarlyWarning.Of([vitals], stay.DateOfBirth);
            if (shown.Note is null)
            {
                result[stay.AdmissionId] = shown;
            }
            else
            {
                unscored.Add((stay.AdmissionId, stay.PatientId, stay.AdmittedAt, stay.DateOfBirth, vitals));
            }
        }

        if (unscored.Count == 0)
        {
            return result;
        }

        // A stay whose latest set scores nothing on its chart (a child's temperature check) keeps showing its latest set that
        // scores: the earlier sets of those stays alone are read.
        var earlier = (await ScorableSets(unscored.Select(u => u.PatientId).Distinct().ToList(), unscored.Min(u => u.AdmittedAt)).ToListAsync(ct))
            .ToLookup(v => v.PatientId);
        foreach (var stay in unscored)
        {
            var sets = earlier[stay.PatientId].Where(v => v.Id != stay.Newest.Id && v.RecordedAt >= stay.AdmittedAt).Prepend(stay.Newest).ToList();
            result[stay.AdmissionId] = StayEarlyWarning.Of(sets, stay.DateOfBirth);
        }

        return result;
    }

    /// <summary>
    /// The patients' sets since <paramref name="since"/> with something an early warning chart scores or escalates on (none
    /// entered in error), newest first: supplemental oxygen alone is a MEWS concern (<see cref="Mews"/>).
    /// </summary>
    internal IQueryable<VitalSigns> ScorableSets(IReadOnlyCollection<Guid> patientIds, DateTimeOffset since) =>
        db.Set<VitalSigns>().AsNoTracking()
            .Where(v => patientIds.Contains(v.PatientId) && !v.IsEnteredInError && v.RecordedAt >= since
                        && (v.RespiratoryRate != null || v.SpO2 != null || v.Pulse != null || v.SystolicBp != null || v.DiastolicBp != null
                            || v.Temperature != null || v.Consciousness != null || v.RespiratoryDistress != null || v.OnSupplementalOxygen))
            .OrderByDescending(v => v.RecordedAt);
}
