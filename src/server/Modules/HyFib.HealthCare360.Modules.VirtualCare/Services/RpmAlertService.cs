using System.Globalization;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Realtime;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.VirtualCare.Services;

/// <summary>
/// Raises and routes RPM alerts (RPM-03/05). New or escalated alerts page the care team by SMS/WhatsApp (queued in the
/// same transaction as the readings) and every holder of <c>rpm.alerts.manage</c> in the facility in-app (after commit,
/// so staff are never alerted about data that was rolled back). A care-team member who cannot be paged (no mobile number)
/// is named on the alert and told in-app too; an alert that paged nobody (no care team, nobody in it still active, or no
/// mobile number) records why, and its in-app notice says so (<see cref="CareTeamPaging"/>). A silent device also nudges
/// the patient. Critical alerts nobody acknowledges climb further (<see cref="RpmEscalationService"/>).
/// </summary>
public sealed class RpmAlertService(
    HospitalDbContext db,
    INotificationService notifications,
    IRealtimePublisher realtime,
    PatientAccessGuard guard,
    ILogger<RpmAlertService> logger)
{
    /// <summary>Facility event after alerts are raised, acknowledged or resolved, so alert queues refresh at once.</summary>
    public const string ChangedEvent = "rpm.alerts.changed";

    public const string CareTeamTemplate = "rpm.alert";

    /// <summary>
    /// The page of an escalation, with the reading and the minutes in variables of their own, each under 30 characters.
    /// Not built in: the hospital registers it with its SMS operator (and WhatsApp), as each hospital's DLT template is its
    /// own. Until it is set up for a channel, an escalation is paged there in <see cref="CareTeamTemplate"/>, with the
    /// reading alone.
    /// </summary>
    public const string EscalationTemplate = "rpm.alert_escalation";
    public const string DeviceSilentTemplate = "rpm.device_silent";

    /// <summary>The category of the in-app notices about alerts.</summary>
    internal const string Category = "rpm";

    internal static readonly NotificationChannel[] Channels = [NotificationChannel.Sms, NotificationChannel.WhatsApp];

    /// <summary>Opens or escalates alerts for out-of-range readings; returns the alerts that need notifying.</summary>
    public async Task<IReadOnlyList<RpmAlert>> RaiseForReadingsAsync(RpmEnrollment enrollment, IReadOnlyList<RpmReading> outOfRange, DateTimeOffset now, CancellationToken ct)
    {
        if (outOfRange.Count == 0)
        {
            return [];
        }

        var types = outOfRange.Select(r => r.Type).Distinct().ToList();
        var active = await db.Set<RpmAlert>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(a => a.EnrollmentId == enrollment.Id && a.Kind == RpmAlertKind.Threshold
                        && (a.Status == RpmAlertStatus.Open || a.Status == RpmAlertStatus.Acknowledged)
                        && a.ReadingType != null && types.Contains(a.ReadingType.Value))
            .ToListAsync(ct);

        var toNotify = new List<RpmAlert>();
        foreach (var reading in outOfRange.OrderBy(r => r.MeasuredAt))
        {
            var existing = active.FirstOrDefault(a => a.ReadingType == reading.Type);
            if (existing is null)
            {
                var alert = RpmAlert.ForReading(enrollment, reading, now);
                db.Add(alert);
                active.Add(alert);
                toNotify.Add(alert);
            }
            else if (existing.Recur(reading, now) && !toNotify.Contains(existing))
            {
                toNotify.Add(existing);
            }
        }

        await QueueCareTeamAsync(enrollment, toNotify, ct);
        return toNotify;
    }

    /// <summary>RPM-05: records a silence alert for the device and reminds the patient to take a reading.</summary>
    public async Task<RpmAlert> RaiseSilenceAsync(RpmEnrollment enrollment, RpmDevice device, TimeSpan silentFor, DateTimeOffset now, CancellationToken ct)
    {
        var alert = RpmAlert.ForSilence(enrollment, device, silentFor, now);
        db.Add(alert);
        device.MarkSilenceAlerted(now);

        var patient = await db.Set<Patient>().AsNoTracking()
            .Where(p => p.Id == enrollment.PatientId)
            .Select(p => new { p.Id, p.FullName, p.Phone, p.Email, p.PreferredLanguage })
            .FirstOrDefaultAsync(ct);
        if (patient?.Phone is not null)
        {
            var since = HospitalCalendar.India.ToLocal(device.LastSeenAt ?? device.AssignedAt ?? now - silentFor);
            notifications.Queue(
                DeviceSilentTemplate,
                NotificationRecipient.Patient(patient.Phone, patient.Email, patient.Id, patient.FullName, patient.PreferredLanguage),
                new Dictionary<string, string>
                {
                    ["name"] = patient.FullName,
                    ["device"] = DeviceName(device.Type),
                    ["since"] = since.ToString("dd MMM, hh:mm tt", CultureInfo.InvariantCulture),
                },
                Channels,
                TimeSpan.FromHours(12),
                enrollment.FacilityId);
        }

        return alert;
    }

    /// <summary>
    /// In-app notifications to every alert handler of the facility, and to the care-team members a threshold alert could
    /// not page for want of a mobile number (call after the alerts are committed).
    /// </summary>
    public async Task NotifyInAppAsync(IReadOnlyCollection<RpmAlert> alerts, CancellationToken ct)
    {
        if (alerts.Count == 0)
        {
            return;
        }

        var patients = await NoticeLabelsAsync([.. alerts.Select(a => a.PatientId).Distinct()], ct);

        foreach (var alert in alerts)
        {
            try
            {
                var (label, restricted) = patients.GetValueOrDefault(alert.PatientId, ("patient", false));
                var (title, body, severity) = RpmAlertNotices.Raised(alert, label, restricted);
                var recipients = await AlertHandlersAsync(alert.FacilityId, ct);
                if (alert.Kind == RpmAlertKind.Threshold)
                {
                    recipients.UnionWith(await StaffOfAsync(alert.UnpagedPractitionerIds, alert.FacilityId, ct));
                }

                await notifications.NotifyUsersAsync(recipients, title, body, Link(alert), Category, severity, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The alert itself is stored and listed; a failed bell notification must not fail ingestion.
                logger.LogWarning(ex, "In-app notification for RPM alert {AlertId} failed", alert.Id);
            }
        }

        foreach (var facility in alerts.GroupBy(a => a.FacilityId))
        {
            try
            {
                await realtime.ToFacilityAsync(facility.Key, ChangedEvent, new { raised = facility.Count() }, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Realtime push for RPM alerts failed");
            }
        }
    }

    /// <summary>The care team as paging reads it from the practitioner master: every member, active or not.</summary>
    internal async Task<CareTeamPaging> CareTeamPagingAsync(IReadOnlyList<Guid> team, CancellationToken ct)
    {
        List<CareTeamContact> contacts = team.Count == 0
            ? []
            : await db.Set<Practitioner>().AsNoTracking()
                .Where(p => team.Contains(p.Id))
                .Select(p => new CareTeamContact(p.Id, p.DisplayName, p.IsActive, p.Phone))
                .ToListAsync(ct);
        return CareTeamPaging.For(team, contacts);
    }

    /// <summary>Queues the care team's SMS and WhatsApp page (<see cref="CareTeamTemplate"/>) about an alert to one person.</summary>
    internal void Page(CareTeamContact member, RpmAlert alert, string patient, string reading)
    {
        var when = HospitalCalendar.India.ToLocal(alert.LastOccurredAt).ToString("dd MMM, hh:mm tt", CultureInfo.InvariantCulture);
        notifications.Queue(
            CareTeamTemplate,
            new NotificationRecipient(member.Phone, null, null, member.Name),
            new Dictionary<string, string> { ["patient"] = patient, ["reading"] = reading, ["time"] = when },
            Channels,
            TimeSpan.FromHours(6),
            alert.FacilityId);
    }

    /// <summary>The channels the hospital has set up <see cref="EscalationTemplate"/> on, for the facility.</summary>
    internal async Task<IReadOnlySet<NotificationChannel>> EscalationChannelsAsync(Guid facilityId, CancellationToken ct) =>
        (await db.Set<NotificationTemplate>().AsNoTracking()
            .Where(t => t.Key == EscalationTemplate && t.IsActive && (t.FacilityId == null || t.FacilityId == facilityId))
            .Select(t => t.Channel)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

    /// <summary>
    /// Queues the page of an escalation to one person: in <see cref="EscalationTemplate"/> on each channel the hospital has
    /// set it up on (reading and minutes in their own variables), and in <see cref="CareTeamTemplate"/>, the reading alone,
    /// on the others.
    /// </summary>
    internal void PageEscalation(CareTeamContact member, RpmAlert alert, string patient, int minutes, IReadOnlySet<NotificationChannel> escalationChannels)
    {
        var when = HospitalCalendar.India.ToLocal(alert.LastOccurredAt).ToString("dd MMM, hh:mm tt", CultureInfo.InvariantCulture);
        var recipient = new NotificationRecipient(member.Phone, null, null, member.Name);
        foreach (var channel in Channels)
        {
            var own = escalationChannels.Contains(channel);
            notifications.Queue(
                own ? EscalationTemplate : CareTeamTemplate,
                recipient,
                own
                    ? new Dictionary<string, string>
                    {
                        ["patient"] = patient,
                        ["reading"] = RpmAlertNotices.ShortReading(alert),
                        ["minutes"] = minutes.ToString(CultureInfo.InvariantCulture),
                        ["time"] = when,
                    }
                    : new Dictionary<string, string> { ["patient"] = patient, ["reading"] = alert.Message, ["time"] = when },
                [channel],
                TimeSpan.FromHours(6),
                alert.FacilityId);
        }
    }

    /// <summary>
    /// The patients as the in-app notices name them, which every alert handler of the facility reads, whoever may open the
    /// record: by first name and UHID; a restricted (VIP) patient, or one merged into a restricted record, only as
    /// "Restricted patient (UHID)", and their notices carry no reading (<see cref="RpmAlertNotices"/>). The care team's
    /// pages still name the patient (<see cref="PatientLabelAsync"/>).
    /// </summary>
    internal async Task<Dictionary<Guid, (string Label, bool Restricted)>> NoticeLabelsAsync(IReadOnlyCollection<Guid> patientIds, CancellationToken ct)
    {
        var restricted = await guard.RestrictedPatientsAsync(patientIds, ct);
        var patients = await db.Set<Patient>().AsNoTracking()
            .Where(p => patientIds.Contains(p.Id))
            .Select(p => new { p.Id, p.FirstName, p.Uhid })
            .ToListAsync(ct);
        return patients.ToDictionary(
            p => p.Id,
            p => restricted.Contains(p.Id) ? (RpmAlertNotices.RestrictedPatient(p.Uhid), true) : ($"{p.FirstName} ({p.Uhid})", false));
    }

    /// <summary>The patient as pages name them: first name and UHID only (minimum necessary PHI).</summary>
    internal async Task<string> PatientLabelAsync(Guid patientId, CancellationToken ct)
    {
        var patient = await db.Set<Patient>().AsNoTracking()
            .Where(p => p.Id == patientId)
            .Select(p => new { p.FirstName, p.Uhid })
            .FirstOrDefaultAsync(ct);
        return patient is null ? "A monitored patient" : $"{patient.FirstName} ({patient.Uhid})";
    }

    /// <summary>The active staff who hold <c>rpm.alerts.manage</c> and work in the facility.</summary>
    internal async Task<HashSet<Guid>> AlertHandlersAsync(Guid facilityId, CancellationToken ct) =>
        [.. await PermissionHolders.Of(db, VirtualCarePermissions.RpmAlerts)
            .Where(u => u.AllFacilities || u.Facilities.Any(f => f.FacilityId == facilityId))
            .Select(u => u.Id)
            .ToListAsync(ct)];

    /// <summary>
    /// The active staff who hold <c>rpm.alerts.escalation</c> through a role of their own and work in the facility. All-access
    /// (Super Administrators) is not counted: it holds every permission, so it would always be someone and the fall back to
    /// the alert handlers would never come.
    /// </summary>
    internal async Task<HashSet<Guid>> EscalationContactsAsync(Guid facilityId, CancellationToken ct) =>
        [.. await db.Set<User>().AsNoTracking()
            .Where(u => u.IsActive && u.Type == UserType.Staff
                        && u.Roles.Any(r => r.Role!.IsActive
                            && db.Set<RolePermission>().Any(rp => rp.RoleId == r.RoleId && rp.Permission == VirtualCarePermissions.RpmAlertsEscalation))
                        && (u.AllFacilities || u.Facilities.Any(f => f.FacilityId == facilityId)))
            .Select(u => u.Id)
            .ToListAsync(ct)];

    /// <summary>The active staff accounts of the practitioners, those who work in the facility.</summary>
    internal async Task<List<Guid>> StaffOfAsync(IReadOnlyCollection<Guid> practitionerIds, Guid facilityId, CancellationToken ct) =>
        practitionerIds.Count == 0
            ? []
            : await db.Set<User>().AsNoTracking()
                .Where(u => u.IsActive && u.Type == UserType.Staff && u.PractitionerId != null && practitionerIds.Contains(u.PractitionerId.Value)
                            && (u.AllFacilities || u.Facilities.Any(f => f.FacilityId == facilityId)))
                .Select(u => u.Id)
                .ToListAsync(ct);

    /// <summary>Where an alert's notices open: its enrolment, with the alert picked out.</summary>
    internal static string Link(RpmAlert alert) => $"/rpm/enrollments/{alert.EnrollmentId}?alert={alert.Id}";

    /// <summary>
    /// Pages the care team's active members with a mobile number about each alert, and records on the alert who could not
    /// be paged and why: no care team, nobody in it still active, or the members with no mobile number, by name.
    /// </summary>
    private async Task QueueCareTeamAsync(RpmEnrollment enrollment, IReadOnlyList<RpmAlert> alerts, CancellationToken ct)
    {
        if (alerts.Count == 0)
        {
            return;
        }

        var paging = await CareTeamPagingAsync(enrollment.CareTeamPractitionerIds, ct);
        var label = await PatientLabelAsync(enrollment.PatientId, ct);
        foreach (var alert in alerts)
        {
            alert.RecordPaging(paging);
            foreach (var member in paging.Paged)
            {
                Page(member, alert, label, alert.Message);
            }
        }
    }

    private static string DeviceName(RpmDeviceType type) => type switch
    {
        RpmDeviceType.BpMonitor => "BP monitor",
        RpmDeviceType.Glucometer => "glucometer",
        RpmDeviceType.PulseOximeter => "pulse oximeter",
        RpmDeviceType.WeightScale => "weighing scale",
        RpmDeviceType.Thermometer => "thermometer",
        _ => "ECG patch",
    };
}
