using System.Net;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Localization;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Platform.Notifications;

public enum NotificationChannel
{
    Sms = 0,
    WhatsApp,
    Email,
    InApp,
}

public enum NotificationStatus
{
    Queued = 0,
    Sent,
    Failed,

    /// <summary>
    /// Not attempted, and never retried: there are no contact details for the channel, the WhatsApp template needs a
    /// document the message does not carry, or every version of the channel's template is "Not in use" (the log's
    /// error says which).
    /// </summary>
    Skipped,

    /// <summary>The provider confirmed delivery to the handset or inbox (delivery receipt).</summary>
    Delivered,

    /// <summary>
    /// Deliberately not sent, and never retried: the number opted out of the channel, a WhatsApp reminder went to a number
    /// that never opted in, or the message was withdrawn before it went (<see cref="NotificationLogs.WithdrawAsync"/>: a
    /// server's network cable back before the alert of its loss could go). The log's error says which.
    /// </summary>
    Suppressed,
}

/// <summary>Editable message template. Placeholders use <c>{{name}}</c>; SMS templates carry the TRAI DLT template id.</summary>
public sealed class NotificationTemplate : AuditableEntity
{
    public Guid? FacilityId { get; set; }
    public string Key { get; set; } = string.Empty;
    public NotificationChannel Channel { get; set; }
    public string Language { get; set; } = "en";
    public string? Subject { get; set; }
    public string Body { get; set; } = string.Empty;
    public string? DltTemplateId { get; set; }
    public string? WhatsAppTemplateName { get; set; }

    /// <summary>
    /// The WhatsApp template was approved with a document header: messages that carry a document (a report's PDF) send
    /// it there. Set it only to match the template registered with Meta, which rejects a header it does not expect.
    /// </summary>
    public bool WhatsAppDocumentHeader { get; set; }

    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>In-app notification for a staff user (bell icon).</summary>
public sealed class UserNotification : Entity
{
    public Guid UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    public string? Link { get; set; }
    public string Category { get; set; } = "general";
    public string Severity { get; set; } = "info";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }

    /// <summary>
    /// The outbox message whose handler made it, when one did, and which of its handler's alerts it is
    /// (<see cref="SourceSequence"/>): unique per user, so that a message delivered again alerts no one twice
    /// (platform-integrity-4, review of 4 December 2026).
    /// </summary>
    public Guid? SourceMessageId { get; set; }

    public int? SourceSequence { get; set; }
}

/// <summary>Delivery record for outbound patient/staff messages (recipient stored masked).</summary>
public sealed class NotificationLog : Entity
{
    public DateTimeOffset CreatedAt { get; set; }
    public NotificationChannel Channel { get; set; }
    public string TemplateKey { get; set; } = string.Empty;
    public string? Recipient { get; set; }
    public Guid? PatientId { get; set; }
    public Guid? FacilityId { get; set; }
    public NotificationStatus Status { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }

    /// <summary>
    /// When a try to send it began, committed before the provider is called and cleared with the try's outcome
    /// (<see cref="NotificationDeliveryHandler"/>). One found set was interrupted while sending: the message may have gone,
    /// so it is not sent again (platform-integrity-4, review of 4 December 2026).
    /// </summary>
    public DateTimeOffset? SendingAt { get; set; }
}

/// <summary>Messages queued earlier, found by their notification log ids.</summary>
internal static class NotificationLogs
{
    /// <summary>
    /// Withdraws those of <paramref name="logIds"/> not sent yet: queued, or failed and waiting for the outbox to try again.
    /// They are marked suppressed, with <paramref name="reason"/>, and the outbox, which reads the log before each try, does
    /// not send them (<see cref="NotificationDeliveryHandler"/>). One already sent is left as it is. Saved with the
    /// caller's changes; returns how many were withdrawn.
    /// </summary>
    internal static async Task<int> WithdrawAsync(HospitalDbContext db, IReadOnlyCollection<Guid> logIds, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(logIds);
        if (logIds.Count == 0)
        {
            return 0;
        }

        var unsent = await db.Set<NotificationLog>()
            .Where(l => logIds.Contains(l.Id) && (l.Status == NotificationStatus.Queued || l.Status == NotificationStatus.Failed))
            .ToListAsync(ct);
        foreach (var log in unsent)
        {
            log.Status = NotificationStatus.Suppressed;
            log.Error = reason;
        }

        return unsent.Count;
    }
}

internal sealed class NotificationTemplateConfiguration : IEntityTypeConfiguration<NotificationTemplate>
{
    public void Configure(EntityTypeBuilder<NotificationTemplate> b)
    {
        b.ToTable("notification_templates", "platform");
        b.Property(x => x.Key).HasMaxLength(64);
        b.Property(x => x.Language).HasMaxLength(8);
        b.Property(x => x.Subject).HasMaxLength(200);
        b.Property(x => x.Body).HasMaxLength(4000);
        b.Property(x => x.DltTemplateId).HasMaxLength(32);
        b.Property(x => x.WhatsAppTemplateName).HasMaxLength(128);
        b.Property(x => x.Description).HasMaxLength(300);
        b.HasIndex(x => new { x.Key, x.Channel, x.Language, x.FacilityId }).IsUnique().AreNullsDistinct(false);
    }
}

internal sealed class UserNotificationConfiguration : IEntityTypeConfiguration<UserNotification>
{
    public void Configure(EntityTypeBuilder<UserNotification> b)
    {
        b.ToTable("user_notifications", "platform");
        b.HasKey(x => x.Id);
        b.Property(x => x.Title).HasMaxLength(200);
        b.Property(x => x.Body).HasMaxLength(1000);
        b.Property(x => x.Link).HasMaxLength(500);
        b.Property(x => x.Category).HasMaxLength(32);
        b.Property(x => x.Severity).HasMaxLength(16);
        b.HasIndex(x => new { x.UserId, x.ReadAt, x.CreatedAt });
        b.HasIndex(x => new { x.UserId, x.SourceMessageId, x.SourceSequence })
            .IsUnique()
            .HasFilter("source_message_id IS NOT NULL")
            .HasDatabaseName(UserNotificationConfiguration.OncePerMessage);
    }

    internal const string OncePerMessage = "ux_user_notifications_source_message";
}

internal sealed class NotificationLogConfiguration : IEntityTypeConfiguration<NotificationLog>
{
    public void Configure(EntityTypeBuilder<NotificationLog> b)
    {
        b.ToTable("notification_logs", "platform");

        // As in the database, which partitions the log by month (SCAL-04): an update then names the row's month.
        b.HasKey(x => new { x.Id, x.CreatedAt });
        b.Property(x => x.TemplateKey).HasMaxLength(64);
        b.Property(x => x.Recipient).HasMaxLength(64);
        b.Property(x => x.ProviderMessageId).HasMaxLength(128);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.HasIndex(x => x.CreatedAt);
        b.HasIndex(x => new { x.PatientId, x.CreatedAt });

        // Every delivery receipt looks its message up by the provider's id.
        b.HasIndex(x => x.ProviderMessageId);
    }
}

public sealed record NotificationRecipient(string? Phone, string? Email, Guid? PatientId, string? Name, string Language = "en")
{
    /// <summary>
    /// A patient, written to in the language their record prefers when HC360 writes it (Hindi, Tamil: the template of that
    /// language when the hospital has one), English otherwise. The record's preference is free text ("Tamil", "தமிழ்", "ta").
    /// </summary>
    public static NotificationRecipient Patient(string? phone, string? email, Guid patientId, string? name, string? preferredLanguage) =>
        new(phone, email, patientId, name, PatientLanguages.FromPreference(preferredLanguage) ?? PatientLanguages.Default);
}

/// <summary>
/// A document to send with a message, named rather than attached: it is made when the message goes out, so the patient
/// gets the current version, and the outbox never holds the file.
/// </summary>
/// <param name="Kind">Which <see cref="INotificationDocumentSource"/> makes it, for example "diagnostics.lab-report".</param>
public sealed record NotificationDocument(string Kind, Guid Id);

public sealed record NotificationFile(string FileName, byte[] Content, string ContentType);

/// <summary>
/// Makes the documents of one kind that messages carry (a report's PDF, say). Modules register one per kind; e-mail
/// attaches the file and WhatsApp sends it in the template's document header.
/// </summary>
public interface INotificationDocumentSource
{
    string Kind { get; }

    /// <returns>The file, or null when the document no longer exists (the message then goes without it).</returns>
    Task<NotificationFile?> CreateAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>Outbox payload for one channel delivery.</summary>
public sealed record NotificationDelivery(
    Guid LogId,
    string TemplateKey,
    NotificationChannel Channel,
    string To,
    string? Name,
    string Language,
    IReadOnlyDictionary<string, string> Values,
    Guid? FacilityId,
    NotificationDocument? Document = null);

public interface INotificationService
{
    /// <summary>
    /// Queues a templated patient/staff message on the given channels (SMS, WhatsApp, e-mail). Delivery happens
    /// through the outbox after the caller's transaction commits, and retries through internet outages.
    /// </summary>
    /// <param name="facilityId">
    /// Facility whose templates, name and provider settings apply. Defaults to the signed-in user's facility; background
    /// jobs, which have none, should pass it.
    /// </param>
    /// <param name="document">A document to send with the message where the channel can carry one (e-mail, and WhatsApp templates with a document header).</param>
    /// <returns>The notification log ids created, one per channel (including channels skipped for missing contact details).</returns>
    IReadOnlyList<Guid> Queue(
        string templateKey,
        NotificationRecipient recipient,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyList<NotificationChannel> channels,
        TimeSpan? expiresIn = null,
        Guid? facilityId = null,
        NotificationDocument? document = null);

    /// <summary>Creates in-app notifications and pushes them in real time.</summary>
    Task NotifyUsersAsync(IEnumerable<Guid> userIds, string title, string? body, string? link, string category, string severity = "info", CancellationToken cancellationToken = default);

    /// <summary>Notifies every active user holding <paramref name="permission"/> (optionally within a facility).</summary>
    Task NotifyPermissionHoldersAsync(string permission, Guid? facilityId, string title, string? body, string? link, string category, string severity = "info", CancellationToken cancellationToken = default);
}

internal sealed class NotificationService(
    HospitalDbContext db,
    IDbContextFactory<HospitalDbContext> contextFactory,
    IOutbox outbox,
    IRealtimePublisher realtime,
    ICurrentUser currentUser,
    TimeProvider time) : INotificationService
{
    public const string SmsType = "notify.sms";
    public const string WhatsAppType = "notify.whatsapp";
    public const string EmailType = "notify.email";

    public IReadOnlyList<Guid> Queue(
        string templateKey,
        NotificationRecipient recipient,
        IReadOnlyDictionary<string, string> values,
        IReadOnlyList<NotificationChannel> channels,
        TimeSpan? expiresIn = null,
        Guid? facilityId = null,
        NotificationDocument? document = null)
    {
        var now = time.GetUtcNow();
        var facility = facilityId ?? currentUser.FacilityId;
        var logIds = new List<Guid>();
        foreach (var channel in channels.Distinct().Where(c => c != NotificationChannel.InApp))
        {
            var target = channel == NotificationChannel.Email ? recipient.Email : recipient.Phone;
            var log = new NotificationLog
            {
                CreatedAt = now,
                Channel = channel,
                TemplateKey = templateKey,
                Recipient = channel == NotificationChannel.Email ? Masking.MaskEmail(target) : Phone.Mask(target),
                PatientId = recipient.PatientId,
                FacilityId = facility,
                Status = string.IsNullOrWhiteSpace(target) ? NotificationStatus.Skipped : NotificationStatus.Queued,
                Error = string.IsNullOrWhiteSpace(target) ? "No contact details for this channel." : null,
            };
            db.Add(log);
            logIds.Add(log.Id);

            if (!string.IsNullOrWhiteSpace(target))
            {
                outbox.Enqueue(
                    channel switch { NotificationChannel.Sms => SmsType, NotificationChannel.WhatsApp => WhatsAppType, _ => EmailType },
                    new NotificationDelivery(log.Id, templateKey, channel, target, recipient.Name, recipient.Language, values, facility,
                        channel == NotificationChannel.Sms ? null : document),
                    facility,
                    expiresIn: expiresIn);
            }
        }

        return logIds;
    }

    public async Task NotifyUsersAsync(IEnumerable<Guid> userIds, string title, string? body, string? link, string category, string severity = "info", CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        // Made by an outbox handler: committed at once, not with the message, so a run of the message again would alert
        // everyone a second time. It alerts only those its earlier run did not.
        var source = OutboxDeliveryContext.Next();
        var users = userIds.Distinct().ToList();
        var notifications = users.Select(id => new UserNotification
        {
            UserId = id,
            Title = Truncate(title, 200)!,
            Body = Truncate(body, 1000),
            Link = Truncate(link, 500),
            Category = category,
            Severity = severity,
            CreatedAt = now,
            SourceMessageId = source?.MessageId,
            SourceSequence = source?.Sequence,
        }).ToList();

        if (notifications.Count == 0)
        {
            return;
        }

        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken))
        {
            // Telling people in the app is bookkeeping: it goes on while saving is paused (StandbyMode), and an alert of it
            // among the messages.
            using var bookkeeping = context.CommitLocally();
            if (source is { } from)
            {
                // The message is locked to this run while its handler runs, so no other run adds them meanwhile.
                var alerted = await context.Set<UserNotification>().AsNoTracking()
                    .Where(n => users.Contains(n.UserId) && n.SourceMessageId == from.MessageId && n.SourceSequence == from.Sequence)
                    .Select(n => n.UserId)
                    .ToListAsync(cancellationToken);
                notifications.RemoveAll(n => alerted.Contains(n.UserId));
                if (notifications.Count == 0)
                {
                    return;
                }
            }

            context.AddRange(notifications);
            await context.SaveChangesAsync(cancellationToken);
        }

        foreach (var notification in notifications)
        {
            await realtime.ToUserAsync(notification.UserId, "notification.new",
                new { notification.Id, notification.Title, notification.Severity, notification.Category, notification.Link }, cancellationToken);
        }
    }

    public async Task NotifyPermissionHoldersAsync(string permission, Guid? facilityId, string title, string? body, string? link, string category, string severity = "info", CancellationToken cancellationToken = default)
    {
        var users = PermissionHolders.Of(db, permission);
        if (facilityId is { } fid)
        {
            users = users.Where(u => u.AllFacilities || u.Facilities.Any(f => f.FacilityId == fid));
        }

        var ids = await users.Select(u => u.Id).ToListAsync(cancellationToken);
        await NotifyUsersAsync(ids, title, body, link, category, severity, cancellationToken);
    }

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

/// <summary>
/// Built-in templates seeded into the database (admins can edit wording and DLT ids). Each key must be classified in
/// <see cref="WhatsAppOptOutPolicy"/> (a unit test checks it).
/// </summary>
public static class DefaultNotificationTemplates
{
    public static IReadOnlyList<(string Key, NotificationChannel Channel, string? Subject, string Body, string Description)> All { get; } =
    [
        ("auth.otp", NotificationChannel.Sms, null, "{{code}} is your {{hospital}} verification code. It expires in {{minutes}} minutes. Do not share it with anyone.", "Patient portal sign-in OTP"),
        ("abdm.link_code", NotificationChannel.Sms, null, "{{code}} is your code to link your {{hospital}} records to your ABHA. It expires in {{minutes}} minutes. Do not share it with anyone.", "Code to link hospital records to the patient's ABHA from their PHR app"),
        ("portal.family_code", NotificationChannel.Sms, null, "{{requester}} wants to see your {{hospital}} records in the patient portal. Give them code {{code}} only if you agree. It expires in {{minutes}} minutes.", "Code for a family member to see a patient's records in the portal"),
        ("portal.family_code_desk", NotificationChannel.Sms, null, "{{hospital}}: you are sharing your records with the patient portal account of {{number}}. Give code {{code}} to the hospital staff only if you agree. It expires in {{minutes}} minutes.", "Code the front desk asks the patient for before sharing their records with a family member's portal account, sent to the patient's own number"),
        ("patients.phone_code", NotificationChannel.Sms, null, "{{code}} is your code to register this number with {{hospital}}. Give it to the hospital staff only if you asked to change your mobile number. It expires in {{minutes}} minutes.", "Code to confirm a patient's new mobile number, sent to the new number"),
        ("patients.verify_code", NotificationChannel.Sms, null, "{{code}} is your code to confirm this mobile number with {{hospital}}. Give it to the hospital staff only if you are at the hospital and asked them to confirm your number. It expires in {{minutes}} minutes.", "Code to verify the mobile number a patient is registered with, sent to that number"),
        ("patients.verify_code", NotificationChannel.WhatsApp, null, "{{code}} is your code to confirm this mobile number with {{hospital}}. Give it to the hospital staff only if you are at the hospital and asked them to confirm your number. It expires in {{minutes}} minutes.", "Code to verify the mobile number a patient is registered with (WhatsApp; register it with Meta as an authentication template first)"),
        ("portal.link", NotificationChannel.Sms, null, "{{hospital}}: open your patient portal here: {{link}} . We will send a sign-in code to this number. The link works for 7 days.", "Link to the patient portal, sent by staff to the patient's registered number"),
        ("portal.link", NotificationChannel.WhatsApp, null, "{{hospital}}: open your patient portal here: {{link}} . We will send a sign-in code to this number. The link works for 7 days.", "Link to the patient portal, sent by staff to the patient's registered number (WhatsApp)"),
        ("appointment.confirmed", NotificationChannel.Sms, null, "Dear {{name}}, your appointment with {{doctor}} is confirmed for {{date}} at {{time}}. Ref {{reference}}. - {{hospital}}", "Appointment booked"),
        ("appointment.confirmed", NotificationChannel.WhatsApp, null, "Dear {{name}}, your appointment with {{doctor}} is confirmed for {{date}} at {{time}}. Reference: {{reference}}.", "Appointment booked (WhatsApp)"),
        ("appointment.reminder", NotificationChannel.Sms, null, "Reminder: {{name}}, your appointment with {{doctor}} is on {{date}} at {{time}}. - {{hospital}}", "Appointment reminder"),
        ("appointment.reminder", NotificationChannel.WhatsApp, null, "Reminder: your appointment with {{doctor}} is on {{date}} at {{time}}.", "Appointment reminder (WhatsApp)"),
        ("appointment.cancelled", NotificationChannel.Sms, null, "Dear {{name}}, your appointment with {{doctor}} on {{date}} at {{time}} has been cancelled. - {{hospital}}", "Appointment cancelled"),
        ("visit.token", NotificationChannel.Sms, null, "Your token for {{department}} is {{token}}. Please wait for your turn. - {{hospital}}", "Queue token issued"),
        ("visit.token", NotificationChannel.WhatsApp, null, "Your token for {{department}} is {{token}}. Please wait for your turn; the display board calls it.", "Queue token issued (WhatsApp)"),
        ("bill.receipt", NotificationChannel.Sms, null, "Payment of Rs.{{amount}} received for {{billNumber}}. Thank you. - {{hospital}}", "Payment receipt"),
        ("bill.receipt", NotificationChannel.WhatsApp, null, "Dear {{name}}, we have received your payment of Rs.{{amount}} for {{billNumber}} (receipt {{receiptNumber}}). Thank you.", "Payment receipt (WhatsApp; not sent when the paid bill itself goes on WhatsApp)"),
        ("payment.link", NotificationChannel.Sms, null, "Dear {{name}}, pay Rs.{{amount}} for {{purpose}} securely: {{link}} - {{hospital}}", "Payment link"),
        ("payment.link", NotificationChannel.WhatsApp, null, "Dear {{name}}, please pay Rs.{{amount}} for {{purpose}} using this secure link: {{link}}", "Payment link (WhatsApp)"),
        ("lab.report_ready", NotificationChannel.Sms, null, "Dear {{name}}, your report {{reference}} is ready. View it on the patient portal. - {{hospital}}", "Report ready"),
        ("lab.report_ready", NotificationChannel.WhatsApp, null, "Dear {{name}}, your report {{reference}} is ready. It is also available on the patient portal.", "Report ready (WhatsApp)"),
        ("telehealth.link", NotificationChannel.Sms, null, "Dear {{name}}, join your video consultation with {{doctor}} at {{time}}: {{link}} - {{hospital}}", "Telehealth join link"),
        ("telehealth.link", NotificationChannel.WhatsApp, null, "Dear {{name}}, join your video consultation with {{doctor}} at {{time}} using this link: {{link}}", "Telehealth join link (WhatsApp)"),
        ("admission.admitted", NotificationChannel.Sms, null, "{{name}} has been admitted to {{ward}} bed {{bed}} under {{doctor}}. - {{hospital}}", "Admission confirmation"),
        ("admission.admitted", NotificationChannel.WhatsApp, null, "{{name}} has been admitted to {{ward}}, bed {{bed}}, under {{doctor}}. Visiting hours and the ward's rules are at the nursing station.", "Admission confirmation (WhatsApp)"),
        ("discharge.completed", NotificationChannel.Sms, null, "{{name}} has been discharged. Your discharge summary is on the patient portal. Get well soon. - {{hospital}}", "Discharge completed"),
        ("discharge.completed", NotificationChannel.WhatsApp, null, "{{name}} has been discharged. The discharge summary is on the patient portal. We wish you a speedy recovery.", "Discharge completed (WhatsApp)"),
        ("discharge.summary", NotificationChannel.WhatsApp, null, "{{name}} has been discharged. The signed discharge summary is attached, and it is also on the patient portal. We wish you a speedy recovery.", "Discharge summary (WhatsApp; carries the signed summary in its document header, and goes only for a discharge that has one)"),
        ("prescription.shared", NotificationChannel.WhatsApp, null, "Dear {{name}}, your prescription from {{doctor}} dated {{date}} is available on the patient portal.", "Prescription shared"),
        ("feedback.request", NotificationChannel.Sms, null, "Dear {{name}}, how was your visit? Please share feedback: {{link}} - {{hospital}}", "Feedback request"),
        ("feedback.request", NotificationChannel.WhatsApp, null, "Dear {{name}}, how was your visit? It takes a minute to tell us: {{link}}", "Feedback request (WhatsApp; numbers that opted in only)"),
        ("followup.reminder", NotificationChannel.Sms, null, "Dear {{name}}, your follow-up with {{doctor}} is due on {{date}}. Book at {{link}} - {{hospital}}", "Follow-up reminder"),
        ("followup.reminder", NotificationChannel.WhatsApp, null, "Dear {{name}}, your follow-up with {{doctor}} is due on {{date}}. You can book it at {{link}}", "Follow-up reminder (WhatsApp; numbers that opted in only)"),
        ("rpm.alert", NotificationChannel.Sms, null, "HC360 RPM alert: {{patient}} reported {{reading}} (outside set range) at {{time}}.", "Remote monitoring alert to care team"),
        ("lab.critical", NotificationChannel.Sms, null, "HC360 CRITICAL LAB: {{patient}} ({{uhid}}) {{test}} = {{value}}. Please review immediately.", "Critical lab value to doctor"),
        ("system.alert", NotificationChannel.Sms, null, "HC360 server alert ({{server}}): {{message}}", "Server Node alert to IT on-call (WiFi down, backup failed…)"),
        ("system.alert", NotificationChannel.WhatsApp, null, "HC360 server alert ({{server}}): {{message}}", "Server Node alert to IT on-call, when alerts.oncallWhatsApp is on (WhatsApp)"),
        ("auth.credentials_changed", NotificationChannel.Email, "{{hospital}} HC360: your sign-in details changed",
            "{{change}} This happened to your account {{user}} on {{time}}. If you did not do this, tell your IT administrator at once.",
            "Tells staff that their password or two-step verification changed"),
        ("auth.temporary_password", NotificationChannel.Sms, null,
            "{{hospital}} HC360: an administrator reset the password of your account {{user}}. Temporary password: {{password}} . Change it when you sign in; it stops working on {{expires}}. If you did not ask for this, tell IT at once.",
            "A temporary password an administrator made, sent to the member of staff's own mobile number"),
        ("auth.temporary_password", NotificationChannel.Email, "{{hospital}} HC360: your temporary password",
            "An administrator reset the password of your account {{user}}. Your temporary password is {{password}} . You will choose your own password when you sign in with it, and it stops working on {{expires}}. If you did not ask for this, tell your IT administrator at once.",
            "A temporary password an administrator made, sent to the member of staff's own e-mail address"),
        ("auth.contact_changed", NotificationChannel.Sms, null,
            "{{hospital}} HC360: {{change}} This happened to your account {{user}} on {{time}}. If you did not ask for this, tell IT at once.",
            "Tells staff at their old mobile number that the number or e-mail address on their account changed"),
        ("auth.contact_changed", NotificationChannel.Email, "{{hospital}} HC360: your contact details changed",
            "{{change}} This happened to your account {{user}} on {{time}}. If you did not ask for this, tell your IT administrator at once.",
            "Tells staff at their old e-mail address that the address or mobile number on their account changed"),
    ];

    /// <summary>
    /// Built-in templates stored "Not in use" when they are first seeded: WhatsApp messages Meta must approve before they
    /// can go. Until an administrator switches one on in Notification templates (once its template is approved in
    /// WhatsApp Manager), the message is skipped on WhatsApp and its other channels go as before.
    /// </summary>
    public static IReadOnlySet<(string Key, NotificationChannel Channel)> SeededNotInUse { get; } = new HashSet<(string, NotificationChannel)>
    {
        ("visit.token", NotificationChannel.WhatsApp),
        ("bill.receipt", NotificationChannel.WhatsApp),
        ("admission.admitted", NotificationChannel.WhatsApp),
        ("discharge.completed", NotificationChannel.WhatsApp),
        ("discharge.summary", NotificationChannel.WhatsApp),
        ("feedback.request", NotificationChannel.WhatsApp),
        ("followup.reminder", NotificationChannel.WhatsApp),
        ("patients.verify_code", NotificationChannel.WhatsApp),
    };

    /// <summary>
    /// Built-in WhatsApp templates seeded with "Document header" ticked (<see cref="NotificationTemplate.WhatsAppDocumentHeader"/>):
    /// their message always names a document, and Meta approves the template with that header.
    /// </summary>
    public static IReadOnlySet<(string Key, NotificationChannel Channel)> SeededWithDocumentHeader { get; } = new HashSet<(string, NotificationChannel)>
    {
        ("discharge.summary", NotificationChannel.WhatsApp),
    };
}

internal sealed class NotificationTemplateSeeder : ISeeder
{
    public int Order => 20;

    public async Task SeedAsync(HospitalDbContext db, CancellationToken cancellationToken)
    {
        var existing = await db.Set<NotificationTemplate>()
            .Where(t => t.FacilityId == null && t.Language == "en")
            .Select(t => new { t.Key, t.Channel })
            .ToListAsync(cancellationToken);

        foreach (var template in DefaultNotificationTemplates.All.Where(t => !existing.Any(e => e.Key == t.Key && e.Channel == t.Channel)))
        {
            db.Add(new NotificationTemplate
            {
                Key = template.Key,
                Channel = template.Channel,
                Subject = template.Subject,
                Body = template.Body,
                Description = template.Description,
                IsActive = !DefaultNotificationTemplates.SeededNotInUse.Contains((template.Key, template.Channel)),
                WhatsAppDocumentHeader = DefaultNotificationTemplates.SeededWithDocumentHeader.Contains((template.Key, template.Channel)),
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>A message rendered from its template (<see cref="NotificationTemplateRenderer.RenderMessageAsync"/>).</summary>
/// <param name="Template">The stored version used; null when the built-in text was.</param>
/// <param name="Placeholders">
/// Each placeholder of the template's body with the value it took, in the order they occur (a placeholder used twice
/// is listed twice).
/// </param>
public sealed record RenderedNotification(NotificationTemplate? Template, string? Subject, string Body, IReadOnlyList<TemplatePlaceholder> Placeholders);

/// <summary>
/// Resolves the best template (facility → global, language → English) and renders placeholders. A version that is
/// "Not in use" is passed over for the next one that fits; when every version that fits is not in use, the message is
/// not sent on that channel at all (<see cref="NotInUseAsync"/>).
/// </summary>
public sealed partial class NotificationTemplateRenderer(HospitalDbContext db, IMemoryCache cache)
{
    /// <summary>
    /// Why the message must not go on its channel: an administrator set every version of its template that could apply
    /// to it (this facility's or all facilities', in the patient's language or English) to "Not in use". Null when one of
    /// them is in use, and when none is stored (the built-in text is used then).
    /// </summary>
    public async Task<string?> NotInUseAsync(NotificationDelivery delivery, CancellationToken cancellationToken) =>
        await InUseAsync(delivery.TemplateKey, delivery.Channel, delivery.FacilityId, delivery.Language, cancellationToken)
            ? null
            : TemplateSwitch.NotInUseReason(delivery.Channel);

    /// <summary>
    /// Whether a message of this key would go on this channel, as far as its templates decide: a stored version that fits
    /// (this facility's or all facilities', in <paramref name="language"/> or English) is in use, or none is stored and the
    /// built-in template does not start "Not in use". For a sender that chooses between messages before it queues one.
    /// </summary>
    public async Task<bool> InUseAsync(string templateKey, NotificationChannel channel, Guid? facilityId, string language, CancellationToken cancellationToken)
    {
        var versionsInUse = await Versions(templateKey, channel, facilityId, language).Select(t => t.IsActive).ToListAsync(cancellationToken);
        return !TemplateSwitch.IsOff(templateKey, channel, versionsInUse);
    }

    public async Task<(NotificationTemplate? Template, string? Subject, string Body)> RenderAsync(NotificationDelivery delivery, CancellationToken cancellationToken)
    {
        var message = await RenderMessageAsync(delivery, cancellationToken);
        return (message.Template, message.Subject, message.Body);
    }

    /// <summary>
    /// The message as <see cref="RenderAsync"/> renders it, with the placeholders of its template's body and the values
    /// they took, for WhatsApp templates registered with those placeholders as their parameters.
    /// </summary>
    public async Task<RenderedNotification> RenderMessageAsync(NotificationDelivery delivery, CancellationToken cancellationToken)
    {
        var versions = await Versions(delivery.TemplateKey, delivery.Channel, delivery.FacilityId, delivery.Language).ToListAsync(cancellationToken);
        var candidates = versions.Where(t => t.IsActive).ToList();
        if (candidates.Count == 0 && WhatsAppOptOutPolicy.IsEssential(delivery.TemplateKey))
        {
            // A sign-in code can't be switched off (TemplateSwitch): the stored version goes, with its DLT template id,
            // rather than the built-in text without one, which the SMS gateway would refuse.
            candidates = versions;
        }

        var template = candidates
            .OrderByDescending(t => t.FacilityId == delivery.FacilityId && t.FacilityId != null)
            .ThenByDescending(t => t.Language == delivery.Language)
            .FirstOrDefault();

        var body = template?.Body ?? DefaultNotificationTemplates.All
            .FirstOrDefault(t => t.Key == delivery.TemplateKey && t.Channel == delivery.Channel).Body
            ?? throw new InvalidOperationException($"No template '{delivery.TemplateKey}' for {delivery.Channel}.");

        // The facility's name is looked up only for a message that does not give the hospital's name itself.
        var facilityName = delivery.Values.Keys.Any(key => string.Equals(key, "hospital", StringComparison.OrdinalIgnoreCase))
            ? null
            : await FacilityNameAsync(delivery.FacilityId, cancellationToken);
        return Fill(delivery, template, body, facilityName);
    }

    /// <summary>
    /// Fills the template's subject and <paramref name="body"/> with the message's values. Where the message gives none,
    /// <c>{{hospital}}</c> takes <paramref name="facilityName"/> ("Hospital" when there is none) and <c>{{name}}</c> the
    /// recipient's name; a placeholder without a value is left empty. The pass that fills the body also lists its
    /// placeholders with the values they took, so the two always agree.
    /// </summary>
    internal static RenderedNotification Fill(NotificationDelivery delivery, NotificationTemplate? template, string body, string? facilityName)
    {
        var values = new Dictionary<string, string>(delivery.Values, StringComparer.OrdinalIgnoreCase);
        values.TryAdd("hospital", facilityName ?? "Hospital");
        if (delivery.Name is not null)
        {
            values.TryAdd("name", delivery.Name);
        }

        var placeholders = new List<TemplatePlaceholder>();
        var text = Render(body, values, delivery.Channel == NotificationChannel.Email, placeholders);
        return new(template, template?.Subject is { } subject ? Render(subject, values, false) : null, text, placeholders);
    }

    /// <param name="placeholders">When given, each placeholder filled is added to it, in order, with the value it took (not encoded).</param>
    internal static string Render(
        string text, IReadOnlyDictionary<string, string> values, bool htmlEncode, ICollection<TemplatePlaceholder>? placeholders = null) =>
        PlaceholderRegex().Replace(text, m =>
        {
            var value = values.TryGetValue(m.Groups[1].Value, out var v) ? v : string.Empty;
            placeholders?.Add(new TemplatePlaceholder(m.Groups[1].Value, value));
            return htmlEncode ? WebUtility.HtmlEncode(value) : value;
        });

    /// <summary>The stored versions of a message's template on a channel that could apply to it, in use or not.</summary>
    private IQueryable<NotificationTemplate> Versions(string templateKey, NotificationChannel channel, Guid? facilityId, string language) =>
        db.Set<NotificationTemplate>().AsNoTracking()
            .Where(t => t.Key == templateKey && t.Channel == channel
                        && (t.FacilityId == null || t.FacilityId == facilityId)
                        && (t.Language == language || t.Language == "en"));

    private Task<string?> FacilityNameAsync(Guid? facilityId, CancellationToken ct) =>
        cache.GetOrCreateAsync($"facility-name:{facilityId}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            var query = db.Set<Facility>().AsNoTracking();
            return facilityId is { } id
                ? await query.Where(f => f.Id == id).Select(f => f.Name).FirstOrDefaultAsync(ct)
                : await query.OrderBy(f => f.CreatedAt).Select(f => f.Name).FirstOrDefaultAsync(ct);
        });

    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}")]
    private static partial Regex PlaceholderRegex();
}

/// <summary>
/// "In use" on a notification template: a version not in use is passed over for the next one that fits, and when no
/// version that fits the message is in use, the message is not sent on that channel. So the hospital decides, message by
/// message and channel by channel, what goes out: a WhatsApp template waiting for Meta's approval, say, or an SMS
/// whose DLT registration lapsed. Sign-in codes can't be switched off: patients would be locked out of the portal.
/// </summary>
internal static class TemplateSwitch
{
    /// <param name="versionsInUse">
    /// Whether each stored version that could apply to the message is in use. None stored: the built-in text goes, unless
    /// the built-in template starts "Not in use" (<see cref="DefaultNotificationTemplates.SeededNotInUse"/>), as it is
    /// stored when it is seeded.
    /// </param>
    public static bool IsOff(string templateKey, NotificationChannel channel, IReadOnlyCollection<bool> versionsInUse) =>
        !WhatsAppOptOutPolicy.IsEssential(templateKey)
        && (versionsInUse.Count > 0 ? !versionsInUse.Contains(true) : DefaultNotificationTemplates.SeededNotInUse.Contains((templateKey, channel)));

    public static string NotInUseReason(NotificationChannel channel) =>
        $"Not sent: this message's {ChannelName(channel)} template is set to \"Not in use\" (Administration › Notification templates). Switch it on there to send it.";

    private static string ChannelName(NotificationChannel channel) => channel switch
    {
        NotificationChannel.Sms => "SMS",
        NotificationChannel.WhatsApp => "WhatsApp",
        NotificationChannel.Email => "e-mail",
        _ => channel.ToString(),
    };
}

/// <summary>Outbox handlers that render templates and call the configured channel provider.</summary>
/// <param name="contexts">
/// For the log, read, and its sending mark and outcome each committed at once, on connections of their own, so that the outbox's
/// transaction holds no lock on the message log while the provider is called; none for a handler made by hand (tests), which
/// then uses <paramref name="db"/>, outside any outbox transaction.
/// </param>
internal abstract class NotificationDeliveryHandler(
    HospitalDbContext db, NotificationTemplateRenderer renderer, IEnumerable<INotificationDocumentSource> documents, TimeProvider time, ILogger logger,
    IDbContextFactory<HospitalDbContext>? contexts = null)
    : IOutboxHandler
{
    internal const string InterruptedWhileSending =
        "Not sent again: an earlier try stopped while it was sending, and the message may have gone. Send it again by hand if it did not arrive.";

    // A document that can't be made (the PDF browser restarting, say) is tried this many times before a message that
    // can go without it is sent without it: the patient still hears that the report is ready.
    private const int DocumentAttempts = 3;

    internal const string NoDocumentForHeader =
        "Not sent: the WhatsApp template has a document header, and this message carries no document. Untick \"Document header\" on the template to send it without one.";

    public abstract string Type { get; }

    /// <summary>The channel's provider (<see cref="OutboxProviders"/>): on the internet lane, its failures to answer counted together.</summary>
    public abstract string Provider { get; }

    protected HospitalDbContext Db => db;

    public async Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var delivery = message.Read<NotificationDelivery>();
        var log = await FindLogAsync(delivery.LogId, cancellationToken);
        if (log is { Status: NotificationStatus.Sent or NotificationStatus.Delivered })
        {
            // Sent, its outcome committed, but its message is delivered again (the outbox's commit failed, or the server stopped,
            // after the send): it is not sent twice.
            logger.LogInformation("Notification {TemplateKey} via {Channel} not sent again: it was sent", delivery.TemplateKey, delivery.Channel);
            return;
        }

        if (log is { Status: NotificationStatus.Suppressed })
        {
            // Withdrawn before it went (NotificationLogs.WithdrawAsync): a server's network cable back before the alert of
            // its loss could go, say. It is not sent, nor tried again.
            logger.LogInformation("Notification {TemplateKey} via {Channel} not sent: it was withdrawn", delivery.TemplateKey, delivery.Channel);
            return;
        }

        // Checked before anything is rendered or made (a report's PDF): the hospital chose not to send this message on
        // this channel, so it is skipped, not tried again. The message's other channels still go.
        if (await renderer.NotInUseAsync(delivery, cancellationToken) is { } notInUse)
        {
            if (log is not null)
            {
                log.Status = NotificationStatus.Skipped;
                log.Error = notInUse;
                await db.SaveChangesAsync(cancellationToken);
            }

            logger.LogInformation("Notification {TemplateKey} via {Channel} not sent: its template is not in use", delivery.TemplateKey, delivery.Channel);
            return;
        }

        if (await SuppressionReasonAsync(delivery, log?.PatientId, cancellationToken) is { } reason)
        {
            if (log is not null)
            {
                log.Status = NotificationStatus.Suppressed;
                log.Error = reason;
                await db.SaveChangesAsync(cancellationToken);
            }

            logger.LogInformation("Notification {TemplateKey} via {Channel} not sent: {Reason}", delivery.TemplateKey, delivery.Channel, reason);
            return;
        }

        var rendered = await renderer.RenderMessageAsync(delivery, cancellationToken);
        if (NeedsDocument(rendered.Template) && delivery.Document is null)
        {
            // Meta refuses a template approved with a document header when there is no document, so sending would only
            // fail and be retried (say, report PDFs are switched off but the template still has its header). It is
            // skipped instead, and the log says how to fix it. The message's other channels still go.
            if (log is not null)
            {
                log.Status = NotificationStatus.Skipped;
                log.Error = NoDocumentForHeader;
                await db.SaveChangesAsync(cancellationToken);
            }

            logger.LogWarning("Notification {TemplateKey} via {Channel} not sent: its template needs a document", delivery.TemplateKey, delivery.Channel);
            return;
        }

        var (file, missing) = await DocumentAsync(delivery, rendered.Template, message.Attempts, cancellationToken);

        // At most once (platform-integrity-4): the try is marked before the provider is called, committed at once, and a run
        // that finds a mark not cleared was interrupted after it may have sent the message. It is not sent again.
        if (log is not null && !await TakeForSendingAsync(log, cancellationToken))
        {
            await EndInterruptedAsync(log, cancellationToken);
            logger.LogWarning("Notification {TemplateKey} via {Channel} not sent again: an earlier try stopped while sending", delivery.TemplateKey, delivery.Channel);
            return;
        }

        var result = await SendAsync(delivery, rendered, file, cancellationToken);
        var now = time.GetUtcNow();

        // A message its provider asked to wait (it paces itself, or a cap was reached) is still queued, unless the wait
        // takes it past its expiry: the outbox then ends it without coming back here, so the log says now that it failed.
        var waits = result is { Success: false, Permanent: false, RetryAfter: { } wait } && now + wait < OutboxRetryPolicy.ExpiryOf(message);
        if (log is not null)
        {
            // Committed at once, not with the message, and whatever the token says: a timeout or a stop right after the send
            // must not lose that it went. A message its provider asked to wait was not sent: it stays queued, its mark
            // cleared, so that the try the provider asked for takes it again and sends it.
            await RecordOutcomeAsync(
                log,
                result.Success ? NotificationStatus.Sent : waits ? NotificationStatus.Queued : NotificationStatus.Failed,
                result.ProviderMessageId,
                // Providers quote the recipient back in their errors (Twilio: "The 'To' number +91… is not valid").
                SensitiveText.RedactOrNull(result.Error) ?? missing,
                result.Success ? now : null);
        }

        if (!result.Success)
        {
            if (!waits)
            {
                logger.LogWarning("Notification {TemplateKey} via {Channel} failed: {Error}", delivery.TemplateKey, delivery.Channel, result.Error);
            }

            // What the failure means decides what the outbox does: a provider that did not answer cools down, one that
            // refused for good is not tried again, one that asked to wait is tried when it said.
            throw result.ToException("Delivery failed.");
        }
    }

    /// <summary>
    /// The message's log, tracked by the outbox's context from here on, or null. It is read on a connection of its own, as its
    /// sending mark and outcome are written. Read in the outbox's transaction, it kept a lock on the message log until the
    /// message's outcome was committed, through the provider's call: the month's partitions, which need the table to
    /// themselves (<see cref="PartitionMaintenance"/>), waited behind every message being sent, and every message logged
    /// meanwhile waited behind them. So did the mark and the outcome, which that transaction waits for: neither went on until
    /// the partitions gave up on the table (<see cref="PartitionMaintenance.LockTimeout"/>).
    /// </summary>
    private async Task<NotificationLog?> FindLogAsync(Guid logId, CancellationToken ct)
    {
        if (contexts is null)
        {
            return await db.Set<NotificationLog>().FirstOrDefaultAsync(l => l.Id == logId, ct);
        }

        // As a tracking query would give it: the instance this context has already, when it has one.
        if (db.Set<NotificationLog>().Local.FirstOrDefault(l => l.Id == logId) is { } tracked)
        {
            return tracked;
        }

        NotificationLog? log;
        await using (var own = await contexts.CreateDbContextAsync(ct))
        {
            log = await own.Set<NotificationLog>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == logId, ct);
        }

        if (log is not null)
        {
            db.Attach(log);
        }

        return log;
    }

    /// <summary>Marks the log as being sent, committed at once; false when a try began before and recorded no outcome.</summary>
    private async Task<bool> TakeForSendingAsync(NotificationLog log, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var taken = await OnOwnConnectionAsync(
            own => own.Set<NotificationLog>()
                .Where(l => l.Id == log.Id && l.CreatedAt == log.CreatedAt && l.SendingAt == null
                            && (l.Status == NotificationStatus.Queued || l.Status == NotificationStatus.Failed))
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.SendingAt, now), ct),
            ct);
        if (taken == 1)
        {
            Accept(log, l => l.SendingAt = now);
        }

        return taken == 1;
    }

    /// <summary>An interrupted try's log, marked failed and left marked, so that no later run sends it.</summary>
    private async Task EndInterruptedAsync(NotificationLog log, CancellationToken ct)
    {
        var ended = await OnOwnConnectionAsync(
            own => own.Set<NotificationLog>()
                .Where(l => l.Id == log.Id && l.CreatedAt == log.CreatedAt && l.SendingAt != null
                            && (l.Status == NotificationStatus.Queued || l.Status == NotificationStatus.Failed))
                .ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, NotificationStatus.Failed).SetProperty(l => l.Error, InterruptedWhileSending), ct),
            ct);
        if (ended == 1)
        {
            Accept(log, l =>
            {
                l.Status = NotificationStatus.Failed;
                l.Error = InterruptedWhileSending;
            });
        }
    }

    private async Task RecordOutcomeAsync(NotificationLog log, NotificationStatus status, string? providerMessageId, string? error, DateTimeOffset? sentAt)
    {
        await OnOwnConnectionAsync(
            own => own.Set<NotificationLog>()
                .Where(l => l.Id == log.Id && l.CreatedAt == log.CreatedAt)
                .ExecuteUpdateAsync(
                    u => u.SetProperty(l => l.Status, status)
                        .SetProperty(l => l.ProviderMessageId, providerMessageId)
                        .SetProperty(l => l.Error, error)
                        .SetProperty(l => l.SentAt, sentAt)
                        .SetProperty(l => l.SendingAt, (DateTimeOffset?)null),
                    CancellationToken.None),
            CancellationToken.None);
        Accept(log, l =>
        {
            l.Status = status;
            l.ProviderMessageId = providerMessageId;
            l.Error = error;
            l.SentAt = sentAt;
            l.SendingAt = null;
        });
    }

    /// <summary>The tracked log brought in line with what was committed, so that the message's own save writes none of it again.</summary>
    private void Accept(NotificationLog log, Action<NotificationLog> committed)
    {
        committed(log);
        db.Entry(log).State = EntityState.Unchanged;
    }

    private async Task<int> OnOwnConnectionAsync(Func<HospitalDbContext, Task<int>> update, CancellationToken ct)
    {
        if (contexts is null)
        {
            return await update(db);
        }

        await using var own = await contexts.CreateDbContextAsync(ct);
        // Bookkeeping, as the outbox's own: it goes on while saving is paused (StandbyMode).
        using var bookkeeping = own.CommitLocally();
        return await update(own);
    }

    /// <summary>
    /// Why this message must not be sent at all (it is then marked suppressed, not retried), or null to send it.
    /// <paramref name="patientId"/> is the patient the message is about, as its log says, when it is about one.
    /// </summary>
    protected virtual Task<string?> SuppressionReasonAsync(NotificationDelivery delivery, Guid? patientId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    /// <summary>
    /// <see cref="PatientNumberChecks.WithheldReason"/> when a check the modules keep (<see cref="IPatientNumberCheck"/>)
    /// withholds a message about <paramref name="patientId"/> from its number now, or null. For SMS and WhatsApp, whose
    /// number may be shared: a protected record's report, queued before the record was put in its category, does not go
    /// to a family's phone once it is (DX-2).
    /// </summary>
    protected static async Task<string?> WithheldFromNumberAsync(
        IEnumerable<IPatientNumberCheck> checks, NotificationDelivery delivery, Guid? patientId, CancellationToken cancellationToken)
    {
        if (patientId is not { } patient || string.IsNullOrWhiteSpace(delivery.To))
        {
            return null;
        }

        foreach (var check in checks)
        {
            if (await check.WithholdsAsync(patient, delivery.To, delivery.TemplateKey, cancellationToken))
            {
                return PatientNumberChecks.WithheldReason;
            }
        }

        return null;
    }

    /// <summary>Whether this channel sends the message's document with this template.</summary>
    protected virtual bool CarriesDocument(NotificationTemplate? template) => false;

    /// <summary>Whether the template can't be sent without its document (a WhatsApp document header can't be left empty).</summary>
    protected virtual bool NeedsDocument(NotificationTemplate? template) => false;

    protected abstract Task<SendResult> SendAsync(
        NotificationDelivery delivery, RenderedNotification message, NotificationFile? document, CancellationToken cancellationToken);

    /// <summary>The document to send, and a note for the log when the message goes without the one it names.</summary>
    private async Task<(NotificationFile? File, string? Missing)> DocumentAsync(
        NotificationDelivery delivery, NotificationTemplate? template, int attempts, CancellationToken cancellationToken)
    {
        if (delivery.Document is not { } reference || !CarriesDocument(template))
        {
            return (null, null);
        }

        if (documents.FirstOrDefault(d => d.Kind == reference.Kind) is not { } source)
        {
            return NeedsDocument(template)
                ? throw new InvalidOperationException($"Nothing makes '{reference.Kind}' documents.")
                : (null, $"Sent without the document: nothing makes '{reference.Kind}' documents.");
        }

        try
        {
            if (await source.CreateAsync(reference.Id, cancellationToken) is { } file)
            {
                return (file, null);
            }

            return NeedsDocument(template)
                ? throw new InvalidOperationException("The document to send no longer exists.")
                : (null, "Sent without the document: it no longer exists.");
        }
        catch (PdfRenderException ex) when (attempts + 1 >= DocumentAttempts && !NeedsDocument(template))
        {
            logger.LogWarning(ex, "Notification {TemplateKey} via {Channel} goes without its document", delivery.TemplateKey, delivery.Channel);
            return (null, $"Sent without the document: {ex.Message}");
        }
    }
}

/// <param name="numberChecks">The modules' checks of messages to patients' numbers; none for a handler made by hand (tests).</param>
internal sealed class SmsDeliveryHandler(
    HospitalDbContext db, NotificationTemplateRenderer renderer, IEnumerable<INotificationDocumentSource> documents, ISmsSender sms, TimeProvider time,
    ILogger<SmsDeliveryHandler> logger, IEnumerable<IPatientNumberCheck>? numberChecks = null, IDbContextFactory<HospitalDbContext>? contexts = null)
    : NotificationDeliveryHandler(db, renderer, documents, time, logger, contexts)
{
    public override string Type => NotificationService.SmsType;

    public override string Provider => OutboxProviders.Sms;

    protected override Task<string?> SuppressionReasonAsync(NotificationDelivery delivery, Guid? patientId, CancellationToken cancellationToken) =>
        WithheldFromNumberAsync(numberChecks ?? [], delivery, patientId, cancellationToken);

    protected override Task<SendResult> SendAsync(
        NotificationDelivery delivery, RenderedNotification message, NotificationFile? document, CancellationToken cancellationToken) =>
        sms.SendAsync(new SmsMessage(delivery.To, message.Body, message.Template?.DltTemplateId, null, delivery.LogId.ToString("N"), delivery.FacilityId), cancellationToken);
}

/// <param name="numberChecks">The modules' checks of messages to patients' numbers; none for a handler made by hand (tests).</param>
internal sealed class WhatsAppDeliveryHandler(
    HospitalDbContext db, NotificationTemplateRenderer renderer, IEnumerable<INotificationDocumentSource> documents, IWhatsAppSender whatsApp,
    TimeProvider time, ILogger<WhatsAppDeliveryHandler> logger, IEnumerable<IPatientNumberCheck>? numberChecks = null,
    IDbContextFactory<HospitalDbContext>? contexts = null)
    : NotificationDeliveryHandler(db, renderer, documents, time, logger, contexts)
{
    public override string Type => NotificationService.WhatsAppType;

    public override string Provider => OutboxProviders.WhatsApp;

    /// <summary>
    /// A message about a patient that their number may no longer be sent (<see cref="IPatientNumberCheck"/>) is withheld. A
    /// number that replied STOP gets only essential messages on WhatsApp, and reminders and campaigns go only to numbers
    /// that opted in (<see cref="WhatsAppOptOutPolicy"/>). The checks run at delivery time, so messages queued before the
    /// STOP, and reminders queued for later, stop too.
    /// </summary>
    protected override async Task<string?> SuppressionReasonAsync(NotificationDelivery delivery, Guid? patientId, CancellationToken cancellationToken)
    {
        if (await WithheldFromNumberAsync(numberChecks ?? [], delivery, patientId, cancellationToken) is { } withheld)
        {
            return withheld;
        }

        if (WhatsAppOptOutPolicy.IsEssential(delivery.TemplateKey) || Phone.Normalize(delivery.To) is not { } phone)
        {
            return null;
        }

        var optedOut = await Db.Set<WhatsAppOptOut>().AnyAsync(WhatsAppOptOutPolicy.InForceFor(phone), cancellationToken);
        if (WhatsAppOptOutPolicy.Stops(delivery.Channel, delivery.TemplateKey, optedOut))
        {
            return WhatsAppOptOutPolicy.SuppressedReason;
        }

        return WhatsAppOptOutPolicy.NeedsOptIn(delivery.TemplateKey) && !await Db.Set<WhatsAppOptIn>().AnyAsync(o => o.Phone == phone, cancellationToken)
            ? WhatsAppOptOutPolicy.NotOptedInReason
            : null;
    }

    protected override bool CarriesDocument(NotificationTemplate? template) => template?.WhatsAppDocumentHeader == true;

    protected override bool NeedsDocument(NotificationTemplate? template) => template?.WhatsAppDocumentHeader == true;

    // The template is asked for in the language of the one chosen: a patient whose language has none gets the English
    // template, which Meta knows only in English. The whole text goes as the one body parameter, and the body's
    // placeholders with their values go with it, for templates registered with those as their parameters (the
    // integrations.whatsapp setting "parameters" chooses).
    protected override Task<SendResult> SendAsync(
        NotificationDelivery delivery, RenderedNotification message, NotificationFile? document, CancellationToken cancellationToken) =>
        whatsApp.SendTemplateAsync(
            new WhatsAppTemplateMessage(delivery.To, message.Template?.WhatsAppTemplateName ?? delivery.TemplateKey.Replace('.', '_'),
                message.Template?.Language ?? delivery.Language, [message.Body], delivery.LogId.ToString("N"), delivery.FacilityId,
                document is null ? null : new WhatsAppHeaderDocument(document.FileName, document.Content, document.ContentType),
                message.Placeholders),
            cancellationToken);
}

internal sealed class EmailDeliveryHandler(
    HospitalDbContext db, NotificationTemplateRenderer renderer, IEnumerable<INotificationDocumentSource> documents, IEmailSender email, TimeProvider time,
    ILogger<EmailDeliveryHandler> logger, IDbContextFactory<HospitalDbContext>? contexts = null)
    : NotificationDeliveryHandler(db, renderer, documents, time, logger, contexts)
{
    public override string Type => NotificationService.EmailType;

    public override string Provider => OutboxProviders.Email;

    protected override bool CarriesDocument(NotificationTemplate? template) => true;

    protected override Task<SendResult> SendAsync(
        NotificationDelivery delivery, RenderedNotification message, NotificationFile? document, CancellationToken cancellationToken) =>
        email.SendAsync(
            new EmailMessage(delivery.To, message.Subject ?? "Message from the hospital", message.Body,
                document is null ? null : [new EmailAttachment(document.FileName, document.Content, document.ContentType)],
                delivery.LogId.ToString("N"), delivery.FacilityId),
            cancellationToken);
}

/// <summary>Fallback channel providers used until an integration is configured: they log and report failure, never silently succeed.</summary>
internal sealed class UnconfiguredChannelSender(ILogger<UnconfiguredChannelSender> logger) : ISmsSender, IWhatsAppSender, IEmailSender
{
    public string Provider => "unconfigured";

    public Task<SendResult> SendAsync(SmsMessage message, CancellationToken cancellationToken) => NotConfigured("SMS");

    public Task<SendResult> SendTemplateAsync(WhatsAppTemplateMessage message, CancellationToken cancellationToken) => NotConfigured("WhatsApp");

    public Task<SendResult> SendDocumentAsync(WhatsAppDocumentMessage message, CancellationToken cancellationToken) => NotConfigured("WhatsApp");

    public Task<SendResult> SendTextAsync(WhatsAppTextMessage message, CancellationToken cancellationToken) => NotConfigured("WhatsApp");

    public Task<SendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken) => NotConfigured("e-mail");

    private Task<SendResult> NotConfigured(string channel)
    {
        logger.LogWarning("No {Channel} provider is configured; message not sent", channel);
        return Task.FromResult(SendResult.Fail($"No {channel} provider is configured. Set one up in Administration → Integrations."));
    }
}
