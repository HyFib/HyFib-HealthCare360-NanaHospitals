using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Localization;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>A receipt that could not be sent, and why. It stays on the list.</summary>
public sealed record AdvanceMessageNotSent(Guid ReceiptId, string ReceiptNumber, string Reason);

/// <summary>
/// The WhatsApp receipts of in-patient advances, which someone checks and approves every hour before they go (Nana
/// Hospitals, 22 Dec 2026). An advance's SMS goes when the money is taken, as for every receipt; its WhatsApp message waits here
/// (<see cref="AdvanceMessage"/>) until a holder of <see cref="BillingPermissions.AdvancesSend"/> who did not take the
/// money approves it. <see cref="AdvanceMessageReminderJob"/> tells them every hour how many wait.
/// <para>
/// A receipt waits only while the WhatsApp message "bill.receipt" is in use. Like any receipt it is a service message, so
/// it needs no opt-in; a number that replied STOP is skipped when the message goes out.
/// </para>
/// </summary>
public sealed class AdvanceMessageService(
    HospitalDbContext db,
    INotificationService notifications,
    NotificationTemplateRenderer templates,
    ISettingsService settings,
    PatientAccessGuard guard,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time)
{
    public const string Template = "bill.receipt";

    /// <summary>How often the people who check the advances are told that receipts wait, in minutes.</summary>
    public const string EveryMinutesSetting = "billing.advances.whatsapp.everyMinutes";

    /// <summary>Once an hour, as the hospital asked.</summary>
    public const int DefaultEveryMinutes = 60;

    /// <summary>The times to choose from.</summary>
    public static readonly IReadOnlyList<int> EveryMinutesChoices = [30, 60, 120, 240];

    /// <summary>Whether the message is in use on WhatsApp at the facility, in the patient's language or English.</summary>
    public Task<bool> InUseAsync(Guid? facilityId, string? preferredLanguage, CancellationToken ct) =>
        templates.InUseAsync(Template, NotificationChannel.WhatsApp, facilityId, PatientLanguages.FromPreference(preferredLanguage) ?? PatientLanguages.Default, ct);

    public async Task<int> EveryMinutesAsync(Guid? facilityId, CancellationToken ct) =>
        await settings.GetAsync<int?>(EveryMinutesSetting, facilityId, ct) is { } minutes && EveryMinutesChoices.Contains(minutes) ? minutes : DefaultEveryMinutes;

    /// <summary>Saves how often for the signed-in facility, over the setting as it was read (<paramref name="version"/>; none before the first save).</summary>
    public async Task SetEveryMinutesAsync(int minutes, uint? version, CancellationToken ct)
    {
        var before = await EveryMinutesAsync(currentUser.FacilityId, ct);
        await settings.SetAsync(EveryMinutesSetting, minutes, currentUser.FacilityId, false, version, ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.Admin, "billing.advance_messages.interval_changed",
            string.Create(CultureInfo.InvariantCulture, $"Advance receipts for WhatsApp are looked through every {minutes} minutes (was {before})")), ct);
    }

    /// <summary>
    /// Sends the receipts chosen, each one that can go; the others stay on the list, with the reason. Saves.
    /// </summary>
    public async Task<(int Sent, IReadOnlyList<AdvanceMessageNotSent> NotSent)> SendAsync(IReadOnlyCollection<Guid> receiptIds, CancellationToken ct)
    {
        var messages = await db.Set<AdvanceMessage>().Where(m => receiptIds.Contains(m.ReceiptId)).OrderBy(m => m.CreatedAt).ToListAsync(ct);
        var ids = messages.Select(m => m.ReceiptId).ToList();
        var receipts = await db.Set<Receipt>().AsNoTracking().Where(r => ids.Contains(r.Id))
            .Select(r => new
            {
                r.Id,
                r.ReceiptNumber,
                r.Amount,
                r.PatientId,
                AdmissionNumber = db.Set<IpAccount>().Where(a => a.Id == r.IpAccountId).Select(a => a.AdmissionNumber).FirstOrDefault(),
            })
            .ToDictionaryAsync(r => r.Id, ct);
        var patientIds = receipts.Values.Select(r => r.PatientId).Distinct().ToList();
        var patients = await db.Set<Patient>().IgnoreQueryFilters().AsNoTracking().Where(p => patientIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Phone, p.FullName, p.IsDeceased, p.PreferredLanguage })
            .ToDictionaryAsync(p => p.Id, ct);
        var reversed = await BillQueries.ReversedAsync(db, ids, ct);
        var closed = new HashSet<Guid>();
        foreach (var patientId in patientIds)
        {
            if ((await guard.EnsureCanOpenAsync(patientId, ct)).IsFailure)
            {
                closed.Add(patientId);
            }
        }

        var notSent = new List<AdvanceMessageNotSent>();
        var sent = 0;
        foreach (var message in messages)
        {
            var receipt = receipts[message.ReceiptId];
            var patient = patients.GetValueOrDefault(receipt.PatientId);
            var refused =
                closed.Contains(receipt.PatientId) ? "The patient's record is restricted: someone who may open it sends this one."
                : reversed.GetValueOrDefault(receipt.Id) > 0 ? "Money of this advance was reversed as not received."
                : patient is not { Phone: { } phone, IsDeceased: false } ? "The patient has no mobile number to send it to."
                : !await InUseAsync(message.FacilityId, patient.PreferredLanguage, ct) ? "The WhatsApp message \"Payment receipt\" is not in use. Switch it on in Administration › Notification templates."
                : message.Send(currentUser.UserId, currentUser.DisplayName ?? currentUser.UserName, time.GetUtcNow()) is { IsFailure: true } failed ? failed.Error!.Message
                : null;
            if (refused is not null)
            {
                notSent.Add(new AdvanceMessageNotSent(receipt.Id, receipt.ReceiptNumber, refused));
                continue;
            }

            notifications.Queue(
                Template,
                NotificationRecipient.Patient(patient!.Phone!, null, receipt.PatientId, patient.FullName, patient.PreferredLanguage),
                ReceiptValues(receipt.Amount, $"advance, admission {receipt.AdmissionNumber}", receipt.ReceiptNumber),
                [NotificationChannel.WhatsApp],
                TimeSpan.FromDays(1),
                message.FacilityId);
            await audit.WriteAsync(new AuditEntry(AuditCategories.Data, "billing.advance_message.sent",
                $"Approved advance receipt {receipt.ReceiptNumber} for WhatsApp")
            { PatientId = receipt.PatientId }, ct);
            sent++;
        }

        await db.SaveChangesAsync(ct);
        return (sent, notSent);
    }

    /// <summary>Holds one receipt back, with the reason. Saves.</summary>
    public async Task<Result> HoldAsync(Guid receiptId, string reason, CancellationToken ct)
    {
        var message = await db.Set<AdvanceMessage>().FirstOrDefaultAsync(m => m.ReceiptId == receiptId, ct);
        if (message is null)
        {
            return Error.NotFound(nameof(AdvanceMessage), receiptId);
        }

        var receipt = await db.Set<Receipt>().Where(r => r.Id == receiptId).Select(r => new { r.ReceiptNumber, r.PatientId }).FirstAsync(ct);
        var access = await guard.EnsureCanOpenAsync(receipt.PatientId, ct);
        if (access.IsFailure)
        {
            return access;
        }

        var held = message.Hold(reason, currentUser.UserId, currentUser.DisplayName ?? currentUser.UserName, time.GetUtcNow());
        if (held.IsFailure)
        {
            return held;
        }

        await audit.WriteAsync(new AuditEntry(AuditCategories.Data, "billing.advance_message.held",
            $"Held advance receipt {receipt.ReceiptNumber} back from WhatsApp: {message.HeldReason}")
        { PatientId = receipt.PatientId }, ct);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>Tells the people who check the advances of the facility how many receipts wait; nothing when none does.</summary>
    internal async Task<int> RemindAsync(Guid facilityId, CancellationToken ct)
    {
        var waiting = await db.Set<AdvanceMessage>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .CountAsync(m => m.FacilityId == facilityId && m.Status == AdvanceMessageStatus.Waiting, ct);
        if (waiting > 0)
        {
            await notifications.NotifyPermissionHoldersAsync(
                BillingPermissions.AdvancesSend, facilityId,
                waiting == 1 ? "1 IP advance receipt to check" : $"{waiting} IP advance receipts to check",
                "Check each one, then send it to the patient on WhatsApp or hold it back.", "/billing/advances?view=whatsapp", "billing", "info", ct);
        }

        return waiting;
    }

    internal static Dictionary<string, string> ReceiptValues(decimal amount, string paidFor, string receiptNumber) => new()
    {
        ["amount"] = Money.FormatInr(amount),
        ["billNumber"] = paidFor,
        ["receiptNumber"] = receiptNumber,
    };
}

/// <summary>Outbox payload: the reminder of advance receipts waiting to be checked, for one facility.</summary>
public sealed record AdvanceMessageReminder(Guid FacilityId);

/// <summary>Delivers <c>billing.advance_messages.reminder</c>, counting what waits then.</summary>
internal sealed class AdvanceMessageReminderHandler(AdvanceMessageService messages) : IOutboxHandler
{
    public const string MessageType = "billing.advance_messages.reminder";

    public string Type => MessageType;

    public OutboxLane Lane => OutboxLane.Local;

    public async Task HandleAsync(OutboxMessage message, CancellationToken cancellationToken) =>
        await messages.RemindAsync(message.Read<AdvanceMessageReminder>().FacilityId, cancellationToken);
}

/// <summary>
/// Every hour (or as often as <see cref="AdvanceMessageService.EveryMinutesSetting"/> says) while advance receipts wait to
/// be checked, queues the reminder for the facility: one outbox message, written under a cluster-wide lock, once the
/// oldest has waited that long and the last reminder is that old. Only from <see cref="From"/> to <see cref="Until"/> (the
/// hospital's time): what is taken at night is looked through in the morning. Runs only on nodes that run jobs.
/// </summary>
internal sealed class AdvanceMessageReminderJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PlatformOptions> options,
    TimeProvider time,
    JobHeartbeats heartbeats,
    ILogger<AdvanceMessageReminderJob> logger) : BackgroundService
{
    internal const long LockKey = 4_247_202;

    internal static readonly TimeOnly From = new(8, 0);
    internal static readonly TimeOnly Until = new(21, 0);

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        heartbeats.Expect(nameof(AdvanceMessageReminderJob), Interval);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                var clock = TimeOnly.FromDateTime(BillingTime.LocalNow(time).DateTime);
                if (clock >= From && clock < Until)
                {
                    await QueueAsync(time.GetUtcNow(), stoppingToken);
                }

                heartbeats.Beat(nameof(AdvanceMessageReminderJob));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not queue the reminder of advance receipts waiting to be checked");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Queues the reminder of every facility due one at <paramref name="now"/>; how many were queued.</summary>
    internal async Task<int> QueueAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var messages = scope.ServiceProvider.GetRequiredService<AdvanceMessageService>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutbox>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({LockKey}) AS \"Value\"").SingleAsync(ct))
        {
            return 0;
        }

        var waiting = await db.Set<AdvanceMessage>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(m => m.Status == AdvanceMessageStatus.Waiting)
            .GroupBy(m => m.FacilityId)
            .Select(g => new { FacilityId = g.Key, Since = g.Min(m => m.CreatedAt) })
            .ToListAsync(ct);
        var queued = 0;
        foreach (var facility in waiting)
        {
            var due = now.AddMinutes(-await messages.EveryMinutesAsync(facility.FacilityId, ct));
            if (facility.Since > due || await db.Set<OutboxMessage>().AnyAsync(
                    m => m.Type == AdvanceMessageReminderHandler.MessageType && m.FacilityId == facility.FacilityId && m.CreatedAt > due, ct))
            {
                continue;
            }

            outbox.Enqueue(AdvanceMessageReminderHandler.MessageType, new AdvanceMessageReminder(facility.FacilityId), facility.FacilityId, expiresIn: TimeSpan.FromHours(1));
            queued++;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return queued;
    }
}
