using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Scheduling.Domain;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// The steps of the gateway reconciliation job, each run in its own unit of work. Background work has no signed-in
/// facility, so every query here names its facility (or deliberately covers all of them).
/// </summary>
public sealed class GatewayReconciliationRunner(
    HospitalDbContext db,
    PaymentGatewayService payments,
    PrepaymentChecker prepayments,
    GatewayRefundTracker refunds,
    GatewaySettlementService settlements,
    PaymentDisputeService disputes,
    ISettingsService settings,
    TimeProvider time,
    ILogger<GatewayReconciliationRunner> logger)
{
    /// <summary>
    /// Chargebacks: tells accountants of each case HC360 opened from a settlement, and reminds them daily of the cases
    /// whose deadline is near or past (<see cref="PaymentDisputeService.RemindAsync"/>).
    /// </summary>
    public Task<int> FollowChargebacksAsync(CancellationToken ct) => disputes.RemindAsync(ct);

    /// <summary>At most this many records are looked at per step and run; the rest wait for the next run.</summary>
    private const int Batch = 200;

    private int _attempted;
    private int _failed;

    /// <summary>
    /// Whether this runner's step had records or facilities to work on and every one of them failed (the gateway down, or
    /// its answers not storable): the step did not do its work, and the job's heartbeat waits (JobHeartbeats).
    /// </summary>
    public bool FailedEvery => _attempted > 0 && _failed >= _attempted;

    /// <summary>The answer the gateway gives when it cannot be reached.</summary>
    internal const string GatewayUnavailableCode = "billing.gateway_unavailable";

    /// <summary>
    /// Counts an answer returned rather than thrown as a failure when it is the gateway not answering; others (not paid
    /// yet, not configured) are the gateway's answer, not a failure of the step.
    /// </summary>
    private void CountFailure(Error? error)
    {
        if (error?.Code == GatewayUnavailableCode)
        {
            _failed++;
        }
    }

    /// <summary>
    /// Payment links and portal checkouts still waiting for payment (or whose paid receipt could not be recorded): the
    /// gateway is asked again on <see cref="GatewayPolling"/>'s schedule, a paid one is recorded, and a portal checkout
    /// nobody paid within the facility's expiry hours is marked expired.
    /// </summary>
    public async Task<int> RecheckOrdersAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var expiry = new Dictionary<Guid, int>();
        var checkedCount = 0;
        foreach (var id in await DueOrdersAsync(now, ct))
        {
            // Loaded one at a time: a step that fails clears the unit of work, and must not take the others with it.
            var order = await db.Set<GatewayOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .FirstOrDefaultAsync(o => o.Id == id, ct);
            if (order is not { IsAwaitingPayment: true })
            {
                continue;
            }

            checkedCount++;
            _attempted++;
            try
            {
                var synced = await payments.SyncAsync(order, ct);
                if (synced.IsFailure)
                {
                    // Nothing more to do with it; a gateway that did not answer is a failed check, as an exception is.
                    CountFailure(synced.Error);
                    continue;
                }

                if (synced.IsSuccess && ReferenceEquals(synced.Value, order) && order is { Kind: GatewayOrderKind.CheckoutOrder, IsAwaitingPayment: true, GatewayPaymentId: null })
                {
                    if (!expiry.TryGetValue(order.FacilityId, out var hours))
                    {
                        hours = (await GatewayReconciliationSettings.ReadAsync(settings, order.FacilityId, ct)).EffectiveCheckoutExpiryHours;
                        expiry[order.FacilityId] = hours;
                    }

                    if (now - order.CreatedAt > TimeSpan.FromHours(hours))
                    {
                        order.MarkExpired($"Nobody paid within {hours} hours.");
                        await db.SaveChangesAsync(ct);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _failed++;
                logger.LogWarning(ex, "Could not re-check gateway order {OrderId}", order.OrderId);
                db.ChangeTracker.Clear();
            }
        }

        return checkedCount;
    }

    /// <summary>
    /// The open payment links and checkouts due a check now: the newest of each of
    /// <see cref="GatewayPolling.DueWindows"/>, up to a batch each, so however many older links are open the fresh ones
    /// are always asked about.
    /// </summary>
    internal async Task<IReadOnlyList<Guid>> DueOrdersAsync(DateTimeOffset now, CancellationToken ct)
    {
        var due = new List<Guid>();
        foreach (var (after, until) in GatewayPolling.DueWindows(now))
        {
            due.AddRange(await db.Set<GatewayOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .AsNoTracking()
                .Where(o => o.Status == GatewayOrderStatus.Created || o.Status == GatewayOrderStatus.Failed)
                .Where(o => o.CreatedAt > after && o.CreatedAt <= until)
                .OrderByDescending(o => o.CreatedAt)
                .Select(o => o.Id)
                .Take(Batch)
                .ToListAsync(ct));
        }

        return due;
    }

    /// <summary>
    /// Portal bookings whose online payment was started but never confirmed (the patient closed the page after paying):
    /// asked about every run for two hours after the payment started, then hourly while the booking is recent or still
    /// ahead. A paid one is confirmed and its advance receipted.
    /// </summary>
    public async Task<int> RecheckBookingsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var bookedSince = now.AddDays(-3);
        var startsSince = now.AddDays(-1);
        var unpaid = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => a.GatewayOrderId != null && a.PaymentStatus == AppointmentPaymentStatus.Unpaid && (a.BookedAt >= bookedSince || a.StartsAt >= startsSince))
            .OrderByDescending(a => a.BookedAt)
            .Select(a => new { a.Id, StartedAt = a.UpdatedAt ?? a.BookedAt })
            .Take(Batch * 4)
            .ToListAsync(ct);
        var checkedCount = 0;
        foreach (var due in unpaid.Where(a => IsBookingDue(a.StartedAt, now)).Take(Batch))
        {
            var booking = await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(a => a.Id == due.Id, ct);
            if (booking is not { PaymentStatus: AppointmentPaymentStatus.Unpaid })
            {
                continue;
            }

            checkedCount++;
            _attempted++;
            try
            {
                CountFailure((await prepayments.ConfirmAsync(booking, ct)).Error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _failed++;
                logger.LogWarning(ex, "Could not re-check the online payment of appointment {AppointmentId}", booking.Id);
                db.ChangeTracker.Clear();
            }
        }

        return checkedCount;
    }

    /// <summary>
    /// Orders bookings had before their current one, which the patient may still pay (a checkout left open on another
    /// tab or phone): asked about like an unpaid booking's, every run for two hours after they were replaced and then
    /// hourly for three days, so money taken on one is recorded even if its webhook never comes, as the booking's
    /// payment or as a second payment kept as an advance with its refund asked for. The settlement match finds any
    /// paid later.
    /// </summary>
    public async Task<int> RecheckReplacedOrdersAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var since = now.AddDays(-3);
        var open = await db.Set<ReplacedPaymentOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(o => o.GatewayPaymentId == null && o.ReplacedAt >= since)
            .OrderByDescending(o => o.ReplacedAt)
            .Select(o => new { o.Id, o.ReplacedAt })
            .Take(Batch * 4)
            .ToListAsync(ct);
        var checkedCount = 0;
        foreach (var due in open.Where(o => IsBookingDue(o.ReplacedAt, now)).Take(Batch))
        {
            // Loaded one at a time, with its booking: a step that fails clears the unit of work.
            var order = await db.Set<ReplacedPaymentOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .FirstOrDefaultAsync(o => o.Id == due.Id && o.GatewayPaymentId == null, ct);
            var booking = order is null
                ? null
                : await db.Set<Appointment>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(a => a.Id == order.AppointmentId, ct);
            if (order is null || booking is null)
            {
                continue;
            }

            checkedCount++;
            _attempted++;
            try
            {
                CountFailure((await prepayments.ConfirmReplacedOrderAsync(booking, order, ct)).Error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _failed++;
                logger.LogWarning(ex, "Could not re-check earlier gateway order {OrderId} of appointment {AppointmentId}", order.OrderId, booking.Id);
                db.ChangeTracker.Clear();
            }
        }

        return checkedCount;
    }

    /// <summary>Gateway refunds sent in the last month (paid out or sent again) the bank has not confirmed.</summary>
    public async Task<int> FollowRefundsAsync(CancellationToken ct)
    {
        var changed = 0;
        foreach (var id in await DueRefundsAsync(time.GetUtcNow(), ct))
        {
            var refund = await db.Set<Refund>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(r => r.Id == id, ct);
            if (refund is null)
            {
                continue;
            }

            _attempted++;
            try
            {
                changed += await refunds.FollowAsync(refund, ct) ? 1 : 0;
                if (refunds.LastReadFailed)
                {
                    // The gateway did not answer about it: a failed check, though the tracker kept the exception.
                    _failed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _failed++;
                logger.LogWarning(ex, "Could not follow gateway refund {GatewayRefundId}", refund.GatewayRefundId);
                db.ChangeTracker.Clear();
            }
        }

        return changed;
    }

    /// <summary>
    /// The gateway refunds due a check now, by when the latest attempt was sent (a refund sent again weeks after it
    /// was first paid out is followed like a new one): the newest of the last two days every run, and the newest of
    /// the rest of the month every six hours, up to a batch each.
    /// </summary>
    internal async Task<IReadOnlyList<Guid>> DueRefundsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var recent = now - TimeSpan.FromDays(2);
        List<(DateTimeOffset After, DateTimeOffset Until)> windows = now.Hour % 6 == 0
            ? [(recent, now), (now - GatewayPolling.Window, recent)]
            : [(recent, now)];
        var due = new List<Guid>();
        foreach (var (after, until) in windows)
        {
            due.AddRange(await db.Set<Refund>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(r => r.GatewayRefundId != null && r.Status == RefundStatus.Paid)
                .Where(r => r.GatewayRetryStartedAt == null
                            && (r.GatewayStatus == null || r.GatewayStatus == PaymentRefundStatus.Pending))
                .Select(r => new { r.Id, SentAt = r.GatewayRefundStartedAt ?? r.PaidAt })
                .Where(r => r.SentAt > after && r.SentAt <= until)
                .OrderByDescending(r => r.SentAt)
                .Select(r => r.Id)
                .Take(Batch)
                .ToListAsync(ct));
        }

        return due;
    }

    /// <summary>
    /// Today's and yesterday's settlements for every active facility with reconciliation on, in facility-code order
    /// (so a merchant account shared by several facilities keeps its settlements under the same one), then the
    /// receipts still unsettled after the expected days.
    /// </summary>
    public async Task<int> FetchSettlementsAsync(CancellationToken ct)
    {
        var today = BillingTime.Today(time);
        var facilities = await db.Set<Facility>().AsNoTracking().Where(f => f.IsActive).OrderBy(f => f.Code).Select(f => f.Id).ToListAsync(ct);
        var added = 0;
        foreach (var facilityId in facilities)
        {
            if (!(await GatewayReconciliationSettings.ReadAsync(settings, facilityId, ct)).Enabled)
            {
                continue;
            }

            foreach (var day in new[] { today.AddDays(-1), today })
            {
                _attempted++;
                try
                {
                    var fetched = await settlements.FetchAsync(facilityId, day, ct);
                    if (fetched.IsFailure)
                    {
                        // Usually "not configured": nothing to reconcile for this facility. A gateway that did not answer is a failure.
                        CountFailure(fetched.Error);
                        logger.LogDebug("Settlements of {Day} not read for facility {FacilityId}: {Reason}", day, facilityId, fetched.Error!.Message);
                        break;
                    }

                    added += fetched.Value.Added;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _failed++;
                    logger.LogWarning(ex, "Could not store the gateway's settlements of {Day} for facility {FacilityId}", day, facilityId);
                    db.ChangeTracker.Clear();
                }
            }

            try
            {
                // Reads HC360's own records only: not a gateway check, so neither counted as one nor as its failure.
                await settlements.FindUnsettledReceiptsAsync(facilityId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not look for unsettled online receipts of facility {FacilityId}", facilityId);
                db.ChangeTracker.Clear();
            }
        }

        return added;
    }

    /// <summary>
    /// The gateway's own records of disputes, for every active facility with reconciliation on
    /// (<see cref="PaymentDisputeService.FollowGatewayDisputesAsync"/>): a dispute whose webhook never came, or could not
    /// be handled, still has its case, with the gateway's deadline and status.
    /// </summary>
    public async Task<int> FollowGatewayDisputesAsync(CancellationToken ct)
    {
        var facilities = await db.Set<Facility>().AsNoTracking().Where(f => f.IsActive).OrderBy(f => f.Code).Select(f => f.Id).ToListAsync(ct);
        var read = 0;
        foreach (var facilityId in facilities)
        {
            if (!(await GatewayReconciliationSettings.ReadAsync(settings, facilityId, ct)).Enabled)
            {
                continue;
            }

            _attempted++;
            try
            {
                // Null: no gateway's disputes could be read for a facility with reconciliation on, a failed read.
                var disputesRead = await disputes.FollowGatewayDisputesAsync(facilityId, ct);
                if (disputesRead is null)
                {
                    _failed++;
                }

                read += disputesRead ?? 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _failed++;
                logger.LogWarning(ex, "Could not follow the gateway's disputes for facility {FacilityId}", facilityId);
                db.ChangeTracker.Clear();
            }
        }

        return read;
    }

    /// <summary>Every run while the payment is fresh (two hours from when it was started), then about hourly.</summary>
    internal static bool IsBookingDue(DateTimeOffset startedAt, DateTimeOffset now)
    {
        var age = now - startedAt;
        return age >= GatewayPolling.Grace && (age < TimeSpan.FromHours(2) || GatewayPolling.IsHourly(now));
    }
}

/// <summary>
/// The gateway reconciliation job (INT-PG): every 5 minutes it asks the gateway about payments still open (links,
/// portal checkouts, prepaid bookings and the orders they had before) and tells of chargebacks; hourly, and once at
/// start, it follows gateway refunds, reads the settlements of today and yesterday, lists receipts still unsettled, and
/// reads the gateway's disputes. Runs only on nodes that
/// run jobs (<see cref="PlatformOptions.RunsJobs"/>); every step is idempotent, so a second worker does no harm.
/// </summary>
internal sealed class GatewayReconciliationJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PlatformOptions> options,
    TimeProvider time,
    JobHeartbeats heartbeats,
    ILogger<GatewayReconciliationJob> logger) : BackgroundService
{
    /// <summary>The heartbeat of the hourly steps (refunds, settlements, disputes), apart from the 5-minute payment steps'.</summary>
    internal const string HourlyHeartbeat = nameof(GatewayReconciliationJob) + ".Hourly";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunsJobs)
        {
            return;
        }

        // Two schedules, each with its own heartbeat: the payments every 5 minutes, the refunds, settlements and disputes hourly.
        // An hourly step that fails every hour stalls on its own, whatever the 5-minute steps do.
        heartbeats.Expect(nameof(GatewayReconciliationJob), GatewayPolling.Interval);
        heartbeats.Expect(HourlyHeartbeat, TimeSpan.FromHours(1));
        using var timer = new PeriodicTimer(GatewayPolling.Interval, time);
        var first = true;
        do
        {
            var hourly = first || GatewayPolling.IsHourly(time.GetUtcNow());
            first = false;
            var passed = await StepAsync("re-check open online payments", (runner, ct) => runner.RecheckOrdersAsync(ct), stoppingToken);
            passed &= await StepAsync("re-check prepaid bookings", (runner, ct) => runner.RecheckBookingsAsync(ct), stoppingToken);
            passed &= await StepAsync("re-check bookings' earlier orders", (runner, ct) => runner.RecheckReplacedOrdersAsync(ct), stoppingToken);
            passed &= await StepAsync("follow chargebacks", (runner, ct) => runner.FollowChargebacksAsync(ct), stoppingToken);
            if (hourly)
            {
                var hourlyPassed = await StepAsync("follow gateway refunds", (runner, ct) => runner.FollowRefundsAsync(ct), stoppingToken);
                hourlyPassed &= await StepAsync("read gateway settlements", (runner, ct) => runner.FetchSettlementsAsync(ct), stoppingToken);
                hourlyPassed &= await StepAsync("read the gateway's disputes", (runner, ct) => runner.FollowGatewayDisputesAsync(ct), stoppingToken);
                if (hourlyPassed)
                {
                    heartbeats.Beat(HourlyHeartbeat);
                }
            }

            if (passed)
            {
                heartbeats.Beat(nameof(GatewayReconciliationJob));
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<bool> StepAsync(string name, Func<GatewayReconciliationRunner, CancellationToken, Task<int>> step, CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var runner = scope.ServiceProvider.GetRequiredService<GatewayReconciliationRunner>();
            await step(runner, ct);
            if (runner.FailedEvery)
            {
                logger.LogWarning("Gateway reconciliation step '{Step}' failed for everything it worked on; it runs again on the next tick", name);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Gateway reconciliation step '{Step}' failed; it runs again on the next tick", name);
            return false;
        }
    }
}
