using System.Globalization;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>
/// Escalates critical alerts nobody acknowledged (RPM-03, <see cref="RpmEscalation"/>), for <see cref="VirtualCareJobs"/>
/// every minute, across facilities. Each level climbed reaches someone the alert has not reached:
/// <list type="bullet">
/// <item>level 1: the head of the primary clinician's department (<c>Department.HeadPractitionerId</c>), by SMS and WhatsApp
/// at their mobile number in the practitioner master and in-app on their HC360 accounts in the facility, unless they were
/// paged with the care team;</item>
/// <item>level 2, the last: the holders of <c>rpm.alerts.escalation</c> in the facility in-app, as critical; where nobody
/// holds it, the holders of <c>rpm.alerts.manage</c>.</item>
/// </list>
/// The page is <see cref="RpmAlertService.EscalationTemplate"/> where the hospital has set it up, and the care team's
/// <c>rpm.alert</c> with the reading alone where it has not. A level that reaches nobody (no head of department on file,
/// one no longer active, one already paged) does not hold the alert back: the next level is climbed at once. Each level
/// climbed is recorded on the alert (<see cref="RpmAlert.Escalations"/>) and audited (<c>rpm.alert_escalated</c>, Critical).
/// Acknowledging or resolving the alert stops it; so do pausing and ending the enrolment. One alert that fails does not stop
/// the pass: it is logged (by id) and the others go on.
/// <para>
/// Each climb is claimed in the database, never in memory: the alert's new level is saved with the version it was read at
/// (PostgreSQL's <c>xmin</c>), in the transaction that queues the climb's SMS and WhatsApp messages, writes its in-app
/// notices and its audit entries. Another server climbing the same alert, or an acknowledgement or a reading saved
/// meanwhile, makes that save fail, and nothing of the climb is kept or sent; the next pass reads the alert again. A
/// restarted server finds the level climbed on the alert, and its notices stored. Only the live push to the bell follows
/// the commit.
/// </para>
/// </summary>
public sealed class RpmEscalationService(
    HospitalDbContext db,
    RpmAlertService alerts,
    VirtualCareSettings settings,
    IRealtimePublisher realtime,
    IAuditLogger audit,
    TimeProvider time,
    ILogger<RpmEscalationService> logger)
{
    public const string AuditAction = "rpm.alert_escalated";

    /// <summary>The audit trail's summary column.</summary>
    internal const int MaxSummaryLength = 1000;

    /// <summary>
    /// The most alerts one pass climbs: the open critical alerts of the last day with a level due by their own facility's
    /// escalation time, oldest first. Settable for tests.
    /// </summary>
    internal int BatchSize { get; set; } = 500;

    /// <summary>
    /// Climbs every level due; returns how many alerts climbed. Each facility's alerts are read with its own escalation time
    /// before the batch is cut, so alerts of a facility that waits longer, not yet due, never fill the batch ahead of alerts due
    /// elsewhere.
    /// </summary>
    public async Task<int> EscalateDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var raisedSince = now - RpmEscalation.Window;

        // Every facility's alerts (the job has no facility): both sources say so.
        var open =
            from a in db.Set<RpmAlert>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            join e in db.Set<RpmEnrollment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on a.EnrollmentId equals e.Id
            where a.Status == RpmAlertStatus.Open && a.Severity == RpmAlertSeverity.Critical && a.EscalationLevel < RpmEscalation.FinalLevel
                  && a.RaisedAt >= raisedSince && e.Status == RpmEnrollmentStatus.Active
            select a;
        var facilities = await open.Select(a => a.FacilityId).Distinct().ToListAsync(ct);

        var intervals = new Dictionary<Guid, TimeSpan>();
        var candidates = new List<(Guid Id, Guid FacilityId, DateTimeOffset RaisedAt)>();
        foreach (var facilityId in facilities)
        {
            var interval = intervals[facilityId] = await settings.AlertEscalationAsync(facilityId, ct);

            // A level is due once the alert has waited the facility's interval once per level climbed and once more
            // (RpmEscalation.Due): below the final level, an alert is at level 0 or 1.
            var firstDue = now - interval;
            var secondDue = now - (interval * 2);
            candidates.AddRange((await open.Where(a => a.FacilityId == facilityId
                        && ((a.EscalationLevel == RpmEscalation.None && a.RaisedAt <= firstDue)
                            || (a.EscalationLevel == RpmEscalation.DepartmentHead && a.RaisedAt <= secondDue)))
                    .OrderBy(a => a.RaisedAt)
                    .Select(a => new { a.Id, a.FacilityId, a.RaisedAt })
                    .AsNoTracking()
                    .Take(BatchSize)
                    .ToListAsync(ct))
                .Select(a => (a.Id, a.FacilityId, a.RaisedAt)));
        }

        var climbed = 0;
        foreach (var candidate in candidates.OrderBy(c => c.RaisedAt).Take(BatchSize))
        {
            var interval = intervals[candidate.FacilityId];
            if (await EscalationPass.TryAsync(() => EscalateAsync(candidate.Id, interval, ct), ex =>
                {
                    // By id only: the log carries no patient data. The next pass tries the alert again.
                    db.ChangeTracker.Clear();
                    logger.LogWarning(ex, "Escalating RPM alert {AlertId} failed; the other alerts go on", candidate.Id);
                }))
            {
                climbed++;
            }
        }

        return climbed;
    }

    /// <summary>One alert's climb, as a unit of work of its own: false when nothing was due or another got there first.</summary>
    private async Task<bool> EscalateAsync(Guid alertId, TimeSpan interval, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var now = time.GetUtcNow();
        var alert = await db.Set<RpmAlert>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(a => a.Id == alertId, ct);
        if (alert is null || RpmEscalation.Due(alert, interval, now) is not { } due)
        {
            return false;
        }

        var enrollment = await db.Set<RpmEnrollment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == alert.EnrollmentId, ct);
        if (enrollment is not { Status: RpmEnrollmentStatus.Active })
        {
            return false;
        }

        // The levels due, and on past them while none of them reached anyone.
        var steps = new List<Step>();
        var level = alert.EscalationLevel;
        while (level < due || (level < RpmEscalation.FinalLevel && !steps.Exists(s => s.Reached)))
        {
            level++;
            steps.Add(level == RpmEscalation.DepartmentHead ? await DepartmentHeadAsync(alert, enrollment, ct) : await EscalationContactsAsync(alert, ct));
        }

        var minutes = (int)(now - alert.RaisedAt).TotalMinutes;
        var at = HospitalCalendar.India.ToLocal(now).ToString("dd MMM, hh:mm tt", CultureInfo.InvariantCulture);
        if (alert.Escalate(level, [.. steps.Select(s => $"{at}: level {s.Level}, {s.Record}")], now).IsFailure)
        {
            return false;
        }

        // Pages name the patient as the care team's do; the in-app notices, which the escalation contacts read whoever may
        // open the record, name a restricted patient only as such, with no reading.
        var patient = await alerts.PatientLabelAsync(alert.PatientId, ct);
        var (notice, restricted) = (await alerts.NoticeLabelsAsync([alert.PatientId], ct)).GetValueOrDefault(alert.PatientId, ("A monitored patient", false));
        var pageChannels = await alerts.EscalationChannelsAsync(alert.FacilityId, ct);
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in steps.SelectMany(s => s.Paged).Where(m => numbers.Add(m.Phone!.Trim())))
        {
            alerts.PageEscalation(member, alert, patient, minutes, pageChannels);
        }

        // In the climb's own transaction, so a stop before the commit loses neither the level nor its notices.
        var notices = new List<UserNotification>();
        foreach (var step in steps)
        {
            var (title, body) = RpmAlertNotices.Escalated(alert, notice, step.Level, minutes, restricted);
            foreach (var userId in step.InApp)
            {
                notices.Add(new UserNotification
                {
                    UserId = userId,
                    Title = Clip(title, 200),
                    Body = Clip(body, 1000),
                    Link = RpmAlertService.Link(alert),
                    Category = RpmAlertService.Category,
                    Severity = "critical",
                    CreatedAt = now,
                });
            }
        }

        db.AddRange(notices);

        foreach (var step in steps)
        {
            audit.Add(new AuditEntry(AuditCategories.Clinical, AuditAction,
                Clip($"Critical remote monitoring alert not acknowledged for {minutes} min, escalated to {RpmEscalation.Describe(step.Level)}: {step.Record}", MaxSummaryLength))
            {
                PatientId = alert.PatientId,
                EntityType = nameof(RpmAlert),
                EntityId = alert.Id.ToString(),
                FacilityId = alert.FacilityId,
                Severity = AuditSeverity.Critical,
                Details = new
                {
                    level = step.Level,
                    to = RpmEscalation.Describe(step.Level),
                    minutes,
                    paged = step.Paged.Count,
                    toldInApp = step.InApp.Count,
                    notReached = step.NotReached,
                },
            });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another server climbed it, or it was acknowledged or a reading recurred on it meanwhile: nothing of this climb
            // is kept or sent, and the next pass reads it again.
            db.ChangeTracker.Clear();
            logger.LogInformation("RPM alert {AlertId} changed while it was escalated; the next pass reads it again", alertId);
            return false;
        }

        await PushAsync(alert, level, notices, ct);
        return true;
    }

    /// <summary>Level 1: the head of the primary clinician's department, by SMS and WhatsApp and on their HC360 accounts in the facility.</summary>
    private async Task<Step> DepartmentHeadAsync(RpmAlert alert, RpmEnrollment enrollment, CancellationToken ct)
    {
        var primary = enrollment.PrimaryPractitionerId is { } primaryId
            ? await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == primaryId).Select(p => new { p.DisplayName, p.DepartmentId }).FirstOrDefaultAsync(ct)
            : null;
        Guid? headId = null;
        if (primary?.DepartmentId is { } departmentId)
        {
            headId = await db.Set<Department>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(d => d.Id == departmentId)
                .Select(d => d.HeadPractitionerId)
                .FirstOrDefaultAsync(ct);
        }

        var head = headId is { } id
            ? await db.Set<Practitioner>().AsNoTracking()
                .Where(p => p.Id == id)
                .Select(p => new CareTeamContact(p.Id, p.DisplayName, p.IsActive, p.Phone))
                .FirstOrDefaultAsync(ct)
            : null;
        // Who the alert paged when it was raised, as kept on it: not the care team as it is now, which may have changed since.
        var alreadyPaged = alert.PagedPractitionerIds;
        var audience = RpmEscalationAudience.DepartmentHead(primary is not null, primary?.DisplayName, primary?.DepartmentId, headId, head, alreadyPaged);
        if (audience.Contact is not { } contact)
        {
            return new Step(RpmEscalation.DepartmentHead, [], [], audience.NotReached, $"the head of department: nobody told ({audience.NotReached}).");
        }

        var accounts = await alerts.StaffOfAsync([contact.PractitionerId], alert.FacilityId, ct);
        List<CareTeamContact> paged = contact.HasMobile ? [contact] : [];
        var record = (paged.Count > 0, accounts.Count > 0) switch
        {
            (true, true) => $"the head of department {contact.Name} paged by SMS and WhatsApp and told in HC360.",
            (true, false) => $"the head of department {contact.Name} paged by SMS and WhatsApp.",
            (false, true) => $"the head of department {contact.Name} told in HC360 (no mobile number).",
            _ => $"the head of department {contact.Name} not reached: no mobile number or HC360 account.",
        };
        var notReached = paged.Count > 0 ? null
            : accounts.Count > 0 ? $"no mobile number for {contact.Name}"
            : $"no mobile number or HC360 account for {contact.Name}";
        return new Step(RpmEscalation.DepartmentHead, paged, accounts, notReached, record);
    }

    /// <summary>Level 2, the last: the facility's escalation contacts in-app; where nobody is one, its RPM alert handlers.</summary>
    private async Task<Step> EscalationContactsAsync(RpmAlert alert, CancellationToken ct)
    {
        var contacts = RpmEscalationAudience.Final(await alerts.EscalationContactsAsync(alert.FacilityId, ct), await alerts.AlertHandlersAsync(alert.FacilityId, ct));
        var record = contacts.FellBack
            ? $"nobody holds rpm.alerts.escalation here: the facility's RPM alert handlers ({contacts.Users.Count}) told in HC360."
            : $"the facility's escalation contacts ({contacts.Users.Count}) told in HC360.";
        return new Step(RpmEscalation.Oversight, [], contacts.Users, contacts.Users.Count == 0 ? "nobody to tell in HC360" : null, record);
    }

    /// <summary>The live push to the bells of the people told, and the facility's alert queues refreshed; the notices are stored already.</summary>
    private async Task PushAsync(RpmAlert alert, int level, IReadOnlyList<UserNotification> notices, CancellationToken ct)
    {
        try
        {
            foreach (var notice in notices)
            {
                await realtime.ToUserAsync(notice.UserId, "notification.new",
                    new { notice.Id, notice.Title, notice.Severity, notice.Category, notice.Link }, ct);
            }

            await realtime.ToFacilityAsync(alert.FacilityId, RpmAlertService.ChangedEvent, new { alert.Id, escalated = level }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The climb is saved, paged, noticed and audited; a failed push must not hold up the other alerts' escalations.
            logger.LogWarning(ex, "Live push of the escalation of RPM alert {AlertId} failed", alert.Id);
        }
    }

    internal static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>What one level does: whom it pages, whose accounts it tells in-app, whom it could not reach, and its record.</summary>
    private sealed record Step(int Level, IReadOnlyList<CareTeamContact> Paged, IReadOnlyCollection<Guid> InApp, string? NotReached, string Record)
    {
        public bool Reached => Paged.Count > 0 || InApp.Count > 0;
    }
}

/// <summary>One alert's turn in a pass over many: what it does is its own, and a failure is reported and left behind.</summary>
internal static class EscalationPass
{
    /// <summary>
    /// Runs <paramref name="step"/>; true when it did its work. An exception other than a cancellation goes to
    /// <paramref name="failed"/> and the result is false, so the caller carries on with the next alert.
    /// </summary>
    public static async Task<bool> TryAsync(Func<Task<bool>> step, Action<Exception> failed)
    {
        try
        {
            return await step();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failed(ex);
            return false;
        }
    }
}
