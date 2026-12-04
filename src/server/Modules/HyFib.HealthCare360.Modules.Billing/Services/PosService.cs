using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>What an electronic payment is for: a bill's balance or an IP advance.</summary>
internal sealed record PaymentTarget(Guid FacilityId, Guid PatientId, ReceiptPurpose Purpose, Guid? BillId, Guid? IpAccountId, decimal Due, string Description);

internal static class PaymentTargets
{
    public static async Task<Result<PaymentTarget>> ResolveAsync(HospitalDbContext db, Guid? billId, Guid? ipAccountId, decimal? amount, CancellationToken ct)
    {
        if (billId is { } id)
        {
            var bill = await db.Set<Bill>().AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct);
            if (bill is null)
            {
                return Error.NotFound(nameof(Bill), id);
            }

            if (!bill.IsOpenForPayment)
            {
                return Error.Rule("billing.bill_not_payable", "This bill has no balance to pay.");
            }

            if (amount is { } requested && requested > bill.DueAmount)
            {
                return Error.Rule("billing.overpayment", $"The balance on this bill is ₹{Money.FormatInr(bill.DueAmount)}.");
            }

            return new PaymentTarget(bill.FacilityId, bill.PatientId, ReceiptPurpose.BillPayment, bill.Id, null, bill.DueAmount, $"Bill {bill.BillNumber}");
        }

        if (ipAccountId is { } accountId)
        {
            var account = await db.Set<IpAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct);
            if (account is null)
            {
                return Error.NotFound(nameof(IpAccount), accountId);
            }

            if (!account.IsActive)
            {
                return Error.Rule("billing.ip_account_inactive", "Advances can be collected only while the patient is admitted.");
            }

            // No advance is asked of a victim treated free of cost by law (BNSS 2023, s.397), by terminal or by link.
            if (await BillFreeTreatment.ReasonAsync(db, account.VisitId, ct) is { } free)
            {
                return Error.Rule("billing.free_treatment", $"This stay is free of cost by law ({free}), so no advance is taken.");
            }

            if (amount is not > 0)
            {
                return Error.Field("amount", "Enter the advance amount.");
            }

            return new PaymentTarget(account.FacilityId, account.PatientId, ReceiptPurpose.Deposit, null, account.Id, amount.Value, $"Advance for admission {account.AdmissionNumber}");
        }

        return Error.Field("billId", "Choose a bill or an IP account.");
    }
}

/// <summary>
/// Card/UPI terminal sales (INT-POS): push the amount to the terminal, poll its status, and record the receipt once when
/// the terminal approves — keyed on the terminal transaction id, so concurrent polls cannot record it twice. When the
/// bill or admission refuses an approved sale's receipt, the money taken is kept on the sale and in the reconciliation
/// exceptions, and the accountants are alerted, as for an online payment. The counters that bill their own sales (the
/// pharmacy, the canteen) take their payments through the same lifecycle (<see cref="CounterTerminalService"/>): their
/// approved sale is recorded by the counter's own payment instead (<see cref="UseAsync"/>), and one that no payment
/// records is kept in the exceptions the same way.
/// </summary>
public sealed class PosService(
    HospitalDbContext db,
    ReceiptService receipts,
    ShiftService shifts,
    GatewayDiscrepancyService discrepancies,
    INotificationService notifications,
    IServiceProvider services,
    IRealtimePublisher realtime,
    ICurrentUser currentUser,
    IAuditLogger audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<PosService> logger)
{
    /// <summary>The start of the message an approved sale carries while its receipt could not be recorded.</summary>
    internal const string NotRecordedPrefix = "Paid on the terminal, but no receipt could be recorded";

    /// <summary>The start of the message a counter's approved sale carries while no payment of the counter records it.</summary>
    internal const string NotUsedPrefix = "Paid on the terminal, but no invoice records it yet";

    private static readonly Error NotConfigured =
        Error.Rule("billing.pos_not_configured", "No card/UPI terminal integration is configured. Record the payment with the slip details instead.");

    public async Task<Result<PosSaleDto>> StartAsync(StartPosSaleRequest request, CancellationToken ct)
    {
        var terminal = services.GetService<IPosTerminal>();
        if (terminal is null)
        {
            return NotConfigured;
        }

        var target = await PaymentTargets.ResolveAsync(db, request.BillId, request.IpAccountId, request.Amount, ct);
        if (target.IsFailure)
        {
            return target.Error!;
        }

        var shift = await shifts.RequireOpenShiftAsync(ct);
        if (shift.IsFailure)
        {
            return shift.Error!;
        }

        var sale = new PosTransaction
        {
            FacilityId = target.Value.FacilityId,
            Purpose = target.Value.Purpose,
            BillId = target.Value.BillId,
            IpAccountId = target.Value.IpAccountId,
            PatientId = target.Value.PatientId,
            ShiftId = shift.Value?.Id,
            Counter = shift.Value?.Counter,
        };
        var pushed = await PushAsync(terminal, sale, request.TerminalId, request.Amount, request.Mode, ct);
        if (pushed.IsFailure)
        {
            return pushed.Error!;
        }

        if (sale.Status == PosTransactionStatus.Approved)
        {
            await TryRecordAsync(sale, ct);
        }

        return await ToDtoAsync(sale, ct);
    }

    /// <summary>
    /// Pushes a counter's card or UPI amount to the terminal (<see cref="CounterTerminalService"/>): the counter that bills
    /// its own sales takes no Billing shift and gets no receipt; it records the approved sale itself (<see cref="UseAsync"/>).
    /// </summary>
    internal async Task<Result<PosTransaction>> StartForCounterAsync(
        string owner, decimal amount, string terminalId, PaymentMode mode, Guid? patientId, CancellationToken ct)
    {
        var terminal = services.GetService<IPosTerminal>();
        if (terminal is null)
        {
            return NotConfigured;
        }

        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var sale = new PosTransaction { FacilityId = facilityId, Owner = owner, PatientId = patientId };
        var pushed = await PushAsync(terminal, sale, terminalId, amount, mode, ct);
        return pushed.IsFailure ? pushed.Error! : sale;
    }

    /// <summary>
    /// Asks the terminal to take the amount and keeps the sale, whatever the terminal answered. The sale is saved first,
    /// pending, and updated with the answer: a crash or an aborted request after the push then leaves a visible sale
    /// rather than money on a terminal HC360 knows nothing about. A new sale is refused while an earlier one on the same
    /// terminal may still be on it (<see cref="PosUnconfirmed"/>): the customer could pay twice.
    /// </summary>
    private async Task<Result> PushAsync(IPosTerminal terminal, PosTransaction sale, string terminalId, decimal amount, PaymentMode mode, CancellationToken ct)
    {
        var id = terminalId.Trim();
        var window = await PosAutoCancelSettings.WindowAsync(settings, sale.FacilityId, ct);
        if (await BlockingSaleAsync(sale.FacilityId, id, time.GetUtcNow(), window, ct) is { } last)
        {
            return PosUnconfirmed.Refusal(last, window);
        }

        var reference = Guid.CreateVersion7().ToString("N");
        sale.Provider = "pending";
        sale.TerminalId = id;
        sale.TransactionId = PosUnconfirmed.PendingPrefix + reference;
        sale.Reference = reference;
        sale.Amount = Money.Round(amount);
        sale.Mode = mode;
        sale.Status = PosTransactionStatus.Initiated;
        sale.InitiatedBy = currentUser.UserId;
        db.Add(sale);
        await db.SaveChangesAsync(ct);

        PosTransactionResult result;
        try
        {
            result = await terminal.StartSaleAsync(new PosSaleRequest(id, sale.Amount, reference, mode.ToString()), sale.FacilityId, ct);
        }
        catch (OperationCanceledException)
        {
            // The sale stays pending: it blocks the terminal, and the re-check settles it.
            throw;
        }
        catch (Exception ex)
        {
            // The id was typed at the counter: no line break in it may start a log line of its own.
            logger.LogWarning(ex, "Could not start a sale on terminal {TerminalId}", id.Replace('\r', ' ').Replace('\n', ' '));
            await KeepUnconfirmedAfterFailureAsync(sale);
            return Error.Rule("billing.pos_unavailable", "The terminal could not be reached. Check that it is online and that its screen shows no sale before trying again.");
        }

        sale.Provider = terminal.Provider;
        sale.TransactionId = result.TransactionId;
        sale.Apply(result, time.GetUtcNow());
        if (sale.Status == PosTransactionStatus.Unconfirmed)
        {
            sale.Message = PosUnconfirmed.UnconfirmedMessage(result.Message);
            logger.LogWarning("The answer to the upload of sale {TransactionId} on terminal {TerminalId} was lost; the sale may be on the terminal",
                sale.TransactionId, id.Replace('\r', ' ').Replace('\n', ' '));
        }

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// A call to the terminal that threw: whether it left the sale there is not known, so the sale is kept as unconfirmed.
    /// Best effort: when it cannot be saved either, the pending sale blocks the terminal all the same.
    /// </summary>
    private async Task KeepUnconfirmedAfterFailureAsync(PosTransaction sale)
    {
        try
        {
            sale.MarkUnconfirmed(PosUnconfirmed.UnconfirmedMessage(null));
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not keep sale {TransactionId} as unconfirmed", sale.TransactionId);
        }
    }

    /// <summary>
    /// The sale on <paramref name="terminalId"/> (any case, as Pine Labs reads it) that may still be on the terminal: one
    /// whose upload answer was lost, or never saved, and whose window has not passed.
    /// </summary>
    private async Task<PosTransaction?> BlockingSaleAsync(Guid facilityId, string terminalId, DateTimeOffset now, TimeSpan window, CancellationToken ct)
    {
        var lower = terminalId.ToLowerInvariant();
        var since = now - window;
        var candidates = await db.Set<PosTransaction>().AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.TerminalId.ToLower() == lower && s.CreatedAt > since
                        && (s.Status == PosTransactionStatus.Unconfirmed || s.Status == PosTransactionStatus.Initiated))
            .OrderByDescending(s => s.CreatedAt)
            .Take(20)
            .ToListAsync(ct);
        return candidates.FirstOrDefault(s => s.BlocksTerminal(now, window));
    }

    /// <summary>When a sale whose answer was lost may be tried again: the end of its window; null for any other sale.</summary>
    internal async Task<DateTimeOffset?> RetryAfterAsync(PosTransaction sale, CancellationToken ct) =>
        sale.Status == PosTransactionStatus.Unconfirmed || sale.IsAwaitingProvider
            ? sale.CreatedAt + await PosAutoCancelSettings.WindowAsync(settings, sale.FacilityId, ct)
            : null;

    /// <summary>
    /// A sale whose answer was lost, or never saved, as time passes: a pending one the server dropped (older than
    /// <see cref="PosUnconfirmed.PendingStale"/>) becomes unconfirmed, and an unconfirmed one past its window lapses, which
    /// keeps it in the reconciliation exceptions. Returns false when a concurrent request changed the sale first.
    /// </summary>
    internal async Task<bool> ResolveUnconfirmedAsync(PosTransaction sale, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (sale.IsAwaitingProvider)
        {
            if (now - sale.CreatedAt < PosUnconfirmed.PendingStale)
            {
                return true;
            }

            sale.MarkUnconfirmed(PosUnconfirmed.UnconfirmedMessage("HC360 stopped before the terminal's answer was saved."));
        }

        var window = await PosAutoCancelSettings.WindowAsync(settings, sale.FacilityId, ct);
        var lapsed = sale.Status == PosTransactionStatus.Unconfirmed && now >= sale.CreatedAt + window;
        if (lapsed)
        {
            sale.Lapse(now, PosUnconfirmed.LapsedMessage(sale.CreatedAt));
        }

        // A sale the cashier recorded from the slip is not money no record holds: it lapses without an exception.
        var exception = lapsed && sale.ReceiptId is null ? await RaiseLapsedAsync(sale, ct) : null;
        var isNew = exception is not null && db.Entry(exception).State == EntityState.Added;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // The counter polled at the same moment as the re-check: whichever saved first has settled it.
            logger.LogInformation(ex, "Terminal sale {TransactionId} changed while it was settled as unconfirmed", sale.TransactionId);
            db.ChangeTracker.Clear();
            return false;
        }

        if (lapsed && sale.ReceiptId is null)
        {
            await AfterLapsedAsync(sale, isNew, ct);
        }

        return true;
    }

    /// <summary>
    /// A sale that lapsed without news from the terminal: the customer may or may not have paid, so it goes to the
    /// reconciliation exceptions (as money that no record holds does), for the accountants to check against the acquirer's
    /// settlement. A counter's own sale is kept the same way, so the counters' exceptions read as Billing's.
    /// </summary>
    private async Task<GatewayDiscrepancy> RaiseLapsedAsync(PosTransaction sale, CancellationToken ct, bool neverFinished = false)
    {
        var where = sale.Owner is null ? $"card/UPI terminal {sale.TerminalId}" : $"card/UPI terminal {sale.TerminalId} at the {CounterWords(sale.Owner)}";
        var why = neverFinished
            ? "the terminal never finished it, nor confirmed HC360's cancel, so the outcome is unknown"
            : "the terminal's answer was lost and the outcome is unknown";
        return await discrepancies.RaiseAsync(
            DiscrepancyKind.UnrecordedPayment, sale.TransactionId, sale.FacilityId,
            $"A sale of ₹{Money.FormatInr(sale.Amount)} sent to {where} at {PosUnconfirmed.Clock(sale.CreatedAt)} was never confirmed (reference {sale.Reference}): {why}. Check it against the settlement: if it settled, record the payment; if not, mark this resolved with a note.",
            d =>
            {
                d.BillId = sale.BillId;
                d.IpAccountId = sale.IpAccountId;
                d.GatewayAmount = sale.Amount;
                d.GatewayAt = sale.CreatedAt;
            },
            ct);
    }

    /// <summary>
    /// A sale the terminal never finished, at the end of the re-check's window: it lapses with its outcome unknown and is
    /// kept in the reconciliation exceptions, as one whose answer was lost is (<see cref="RaiseLapsedAsync"/>).
    /// </summary>
    private async Task LapseNeverFinishedAsync(PosTransaction sale, DateTimeOffset now, CancellationToken ct)
    {
        sale.MarkUnconfirmed(PosUnconfirmed.UnconfirmedMessage("The terminal neither finished the sale nor confirmed HC360's cancel."));
        sale.Lapse(now, PosUnconfirmed.LapsedMessage(sale.CreatedAt));
        if (sale.ReceiptId is not null)
        {
            // Recorded from the slip by the cashier: the money has its receipt, and nobody will ask the terminal again.
            sale.Message = PosUnconfirmed.Clip($"{RecordedFromSlipPrefix}; the terminal never confirmed it.");
            await db.SaveChangesAsync(ct);
            return;
        }

        var exception = await RaiseLapsedAsync(sale, ct, neverFinished: true);
        var isNew = db.Entry(exception).State == EntityState.Added;
        await db.SaveChangesAsync(ct);
        await AfterLapsedAsync(sale, isNew, ct);
    }

    private async Task AfterLapsedAsync(PosTransaction sale, bool isNew, CancellationToken ct)
    {
        logger.LogWarning("Unconfirmed terminal sale {TransactionId} lapsed with its outcome unknown", sale.TransactionId);
        if (sale.Owner is null)
        {
            await AfterSaveAsync("tell the counter", sale,
                () => realtime.ToFacilityAsync(sale.FacilityId, "billing.pos.changed", new { sale.Id, sale.Status, sale.BillId }, ct));
        }

        if (isNew)
        {
            var counter = sale.Owner is null ? "billing" : CounterWords(sale.Owner);
            await AfterSaveAsync("alert the accountants", sale, () => notifications.NotifyPermissionHoldersAsync(
                BillingPermissions.GatewayReconcile, sale.FacilityId, "Card/UPI sale never confirmed",
                $"A sale of ₹{Money.FormatInr(sale.Amount)} sent to terminal {sale.TerminalId} ({counter}) was never confirmed: the terminal's answer was lost, so it is not known whether the customer paid. Check it against the settlement in Gateway reconciliation.",
                "/billing/reconciliation", "billing", "warning", ct));
        }
    }

    /// <summary>
    /// The cashier confirms that the terminal shows no sale, which frees the terminal before the window passes. The
    /// cashier's note is required and audited: if the customer did pay, it says who decided it had not happened.
    /// </summary>
    private async Task<Result<PosTransaction>> ClearUnconfirmedAsync(PosTransaction sale, string? note, CancellationToken ct)
    {
        var text = note?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length < 3)
        {
            return Error.Field("note", "Say what you checked: for example, that the terminal's screen shows no sale.");
        }

        text = text.Length > 200 ? text[..200] : text;
        sale.ClearUnconfirmed(time.GetUtcNow(), $"The cashier confirmed that the terminal shows no sale: {text}");
        audit.Add(new AuditEntry(
            AuditCategories.Data, "billing.pos.unconfirmed_cleared",
            $"Terminal {sale.TerminalId}: unconfirmed sale of ₹{Money.FormatInr(sale.Amount)} cleared. The cashier confirmed the terminal shows no sale. Note: {text}")
        {
            PatientId = sale.PatientId,
            EntityType = nameof(PosTransaction),
            EntityId = sale.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        return sale;
    }

    /// <summary>Polls the terminal (the counter calls this every few seconds while the customer pays).</summary>
    public async Task<Result<PosSaleDto>> RefreshAsync(Guid id, CancellationToken ct)
    {
        var sale = await RefreshSaleAsync(id, null, ct);
        return sale.IsFailure ? sale.Error! : await ToDtoAsync(sale.Value, ct);
    }

    /// <summary>
    /// Cancels the sale on the terminal. For a sale whose answer was lost (it is not on any terminal HC360 can reach) it is
    /// the cashier's confirmation that the terminal shows no sale, and <paramref name="note"/> says what they checked.
    /// </summary>
    public async Task<Result<PosSaleDto>> CancelAsync(Guid id, string? note, CancellationToken ct)
    {
        var sale = await CancelSaleAsync(id, null, note, ct);
        return sale.IsFailure ? sale.Error! : await ToDtoAsync(sale.Value, ct);
    }

    /// <summary>
    /// The sale of <paramref name="owner"/> (null: Billing's own) as the terminal has it now; an approval of Billing's own
    /// is recorded as its receipt once.
    /// </summary>
    /// <remarks>
    /// The background re-check follows the same sales: when it saves the sale while this follow does, the follow reads the
    /// sale again and follows it once more, rather than telling the cashier someone else changed it.
    /// </remarks>
    internal async Task<Result<PosTransaction>> RefreshSaleAsync(Guid id, string? owner, CancellationToken ct)
    {
        try
        {
            return await FollowSaleAsync(id, owner, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return await FollowSaleAsync(id, owner, ct);
        }
    }

    private async Task<Result<PosTransaction>> FollowSaleAsync(Guid id, string? owner, CancellationToken ct)
    {
        var sale = await db.Set<PosTransaction>().FirstOrDefaultAsync(s => s.Id == id && s.Owner == owner, ct);
        if (sale is null)
        {
            return Error.NotFound(nameof(PosTransaction), id);
        }

        if (sale.Status == PosTransactionStatus.Unconfirmed || sale.IsAwaitingProvider)
        {
            // Nothing can be asked of the terminal: it has no reference to the sale. Time settles it.
            return await ResolveUnconfirmedAsync(sale, ct)
                ? sale
                : await db.Set<PosTransaction>().AsNoTracking().FirstAsync(s => s.Id == id, ct);
        }

        if (sale.IsComplete && (sale.Status != PosTransactionStatus.Approved || sale.Owner is not null || sale.ReceiptId is not null))
        {
            return sale;
        }

        if (!sale.IsComplete)
        {
            var terminal = services.GetService<IPosTerminal>();
            if (terminal is null)
            {
                return Error.Rule("billing.pos_not_configured", "No card/UPI terminal integration is configured.");
            }

            // Another provider knows nothing of this sale, and its answer would decline a sale the customer may yet pay: it is
            // not asked at all.
            if (await terminal.ConfiguredProviderAsync(sale.FacilityId, ct) is var configured && configured != sale.Provider)
            {
                return ProviderChanged(sale, configured);
            }

            var status = await terminal.GetStatusAsync(sale.TransactionId, sale.FacilityId, ct);
            if (status.TerminalUnusable)
            {
                return TerminalUnavailable(sale, status);
            }

            sale.Apply(status, time.GetUtcNow());
            var tell = await KeepNotPaidAfterSlipAsync(sale, ct);
            await db.SaveChangesAsync(ct);
            await (tell?.Invoke() ?? Task.CompletedTask);
        }

        if (sale.Owner is null && sale.Status == PosTransactionStatus.Approved && sale.ReceiptId is null && !await TryRecordAsync(sale, ct))
        {
            return await db.Set<PosTransaction>().AsNoTracking().FirstAsync(s => s.Id == id, ct);
        }

        return sale;
    }

    /// <summary>
    /// Cancels the sale of <paramref name="owner"/> (null: Billing's own) on the terminal. A sale whose answer was lost
    /// cannot be cancelled there; the cashier clears it instead, with a <paramref name="note"/> (<see cref="ClearUnconfirmedAsync"/>).
    /// </summary>
    internal async Task<Result<PosTransaction>> CancelSaleAsync(Guid id, string? owner, string? note, CancellationToken ct)
    {
        var sale = await db.Set<PosTransaction>().FirstOrDefaultAsync(s => s.Id == id && s.Owner == owner, ct);
        if (sale is null)
        {
            return Error.NotFound(nameof(PosTransaction), id);
        }

        if (sale.ReceiptId is not null && sale.Status != PosTransactionStatus.Approved)
        {
            // Recorded from the slip (RecordFromSlipAsync): the cashier said the customer paid, so it is neither cleared as
            // not on the terminal nor cancelled there; the accountants settle a slip that was wrong.
            return Error.Rule("pos.sale_recorded", "This sale was recorded from the slip, so it cannot be cleared or cancelled. If the slip was wrong, the accountants correct the receipt.");
        }

        if (sale.IsAwaitingProvider && time.GetUtcNow() - sale.CreatedAt >= PosUnconfirmed.PendingStale)
        {
            sale.MarkUnconfirmed(PosUnconfirmed.UnconfirmedMessage("HC360 stopped before the terminal's answer was saved."));
        }

        if (sale.Status == PosTransactionStatus.Unconfirmed)
        {
            return await ClearUnconfirmedAsync(sale, note, ct);
        }

        if (sale.IsAwaitingProvider)
        {
            return Error.Rule("pos.sale_sending", "This sale is still being sent to the terminal. Wait a minute, then check the terminal's screen.");
        }

        if (sale.IsComplete)
        {
            return Error.Rule("billing.pos_complete", "This terminal sale is already complete.");
        }

        var terminal = services.GetService<IPosTerminal>();
        if (terminal is null)
        {
            return Error.Rule("billing.pos_not_configured", "No card/UPI terminal integration is configured.");
        }

        if (await terminal.ConfiguredProviderAsync(sale.FacilityId, ct) is var configured && configured != sale.Provider)
        {
            return ProviderChanged(sale, configured);
        }

        var cancelled = await terminal.CancelAsync(sale.TransactionId, sale.FacilityId, ct);
        if (cancelled.TerminalUnusable)
        {
            return TerminalUnavailable(sale, cancelled);
        }

        sale.Apply(cancelled, time.GetUtcNow());
        var tell = await KeepNotPaidAfterSlipAsync(sale, ct);
        await db.SaveChangesAsync(ct);
        await (tell?.Invoke() ?? Task.CompletedTask);
        if (sale.Owner is null && sale.Status == PosTransactionStatus.Approved && sale.ReceiptId is null)
        {
            // The customer completed the payment before the cancel reached the terminal: the money is ours to record.
            await TryRecordAsync(sale, ct);
        }

        return sale;
    }

    /// <summary>
    /// A sale started with another terminal integration than the one configured now: HC360 cannot ask about it or cancel
    /// it, so the cashier checks the terminal's screen and slip. The background re-check keeps the sale in the exceptions at
    /// the end of its window.
    /// </summary>
    private Error ProviderChanged(PosTransaction sale, string configured)
    {
        logger.LogWarning("Terminal sale {TransactionId} was started with {Started}, and POS is now set to {Now}: it is not asked about",
            sale.TransactionId, sale.Provider, configured);
        return Error.Rule("billing.pos_provider_changed",
            "This sale was sent through a card/UPI terminal integration that is no longer the one configured, so HC360 cannot follow it. Check the terminal's screen and the slip: if the customer paid, record the payment from the slip.");
    }

    /// <summary>
    /// A sale whose terminal cannot be asked as configured now (taken out of the settings, an unusable address, a call the
    /// service refuses): nothing is known of the payment and the sale stays as it was; the counter is not held by it.
    /// </summary>
    private Error TerminalUnavailable(PosTransaction sale, PosTransactionResult answer)
    {
        logger.LogWarning("Terminal sale {TransactionId} could not be asked about: its terminal cannot be reached as configured", sale.TransactionId);
        return Error.Rule("pos.terminal_unavailable",
            $"{answer.Message} HC360 cannot follow this sale: check the terminal's screen and the slip, and if the customer paid, record the payment from the slip.".Trim());
    }

    private const string RecordedFromSlipPrefix = "Recorded from the slip by the cashier";

    /// <summary>
    /// Records a sale HC360 cannot follow (its terminal cannot be asked, another provider, an answer lost) from the terminal's
    /// slip, as the sale's own receipt: the payment line carries the sale's transaction id, as the terminal's approval would,
    /// so the sale and its receipt are one. The sale keeps being followed: if the terminal later approves it, it is recorded
    /// already (<see cref="TryRecordAsync"/> and the receipt's own dedupe both refuse a second receipt); if it later declines,
    /// cancels or times out, the receipt may be wrong, and the accountants are told (<see cref="KeepNotPaidAfterSlipAsync"/>).
    /// </summary>
    public async Task<Result<PosSaleDto>> RecordFromSlipAsync(Guid id, RecordPosSaleFromSlipRequest request, CancellationToken ct)
    {
        var sale = await db.Set<PosTransaction>().FirstOrDefaultAsync(s => s.Id == id && s.Owner == null, ct);
        if (sale is null)
        {
            return Error.NotFound(nameof(PosTransaction), id);
        }

        if (sale.ReceiptId is not null)
        {
            // Recorded already (from the slip, or from the terminal's approval): nothing is recorded twice.
            return await ToDtoAsync(sale, ct);
        }

        if (sale.IsAwaitingProvider)
        {
            return Error.Rule("pos.sale_sending", "This sale is still being sent to the terminal. Wait a minute, then check the terminal's screen.");
        }

        if (sale.Status == PosTransactionStatus.Approved)
        {
            return Error.Rule("pos.sale_approved", "The terminal approved this sale: HC360 records its receipt itself. Do not record it from the slip.");
        }

        if (sale.IsComplete && sale.Status != PosTransactionStatus.Lapsed)
        {
            return Error.Rule("pos.sale_not_paid", $"The terminal reported this sale {StatusWords(sale.Status)}: there is no payment to record. Take the payment again.");
        }

        if (sale.Purpose is not { } purpose || sale.PatientId is not { } patientId)
        {
            return Error.Rule("pos.sale_unknown", "This terminal sale is not one of Billing's.");
        }

        var reference = request.SlipReference.Trim();
        var approval = string.IsNullOrWhiteSpace(request.ApprovalCode) ? null : request.ApprovalCode.Trim();
        await using var transaction = await db.BeginOwnedTransactionAsync(ct);
        var shift = sale.ShiftId is { } shiftId ? await db.Set<CashierShift>().FirstOrDefaultAsync(s => s.Id == shiftId, ct) : null;
        var receipt = await receipts.RecordExternalAsync(new ExternalPayment(
            sale.FacilityId, purpose, patientId, sale.BillId, sale.IpAccountId, sale.Mode, sale.Amount, sale.TransactionId, reference,
            request.CardLast4 ?? sale.CardLast4, ReceiptSource.PosTerminal, shift), ct);
        if (receipt.Error is { } refused)
        {
            return refused;
        }

        sale.ReceiptId = receipt.Value.Id;
        sale.Rrn ??= reference.Length > 32 ? reference[..32] : reference;
        sale.ApprovalCode ??= approval;
        sale.Message = PosUnconfirmed.Clip($"{RecordedFromSlipPrefix} (reference {reference}); HC360 keeps asking the terminal and tells the accountants if it reports the sale not paid.");
        await discrepancies.ClearAsync(DiscrepancyKind.UnrecordedPayment, sale.TransactionId, $"Recorded from the slip on receipt {receipt.Value.ReceiptNumber}.", ct);
        audit.Add(new AuditEntry(
            AuditCategories.Data, "billing.pos.recorded_from_slip",
            $"Terminal {sale.TerminalId}: sale of ₹{Money.FormatInr(sale.Amount)} recorded from the slip (reference {reference}) on receipt {receipt.Value.ReceiptNumber}")
        {
            PatientId = sale.PatientId,
            EntityType = nameof(PosTransaction),
            EntityId = sale.Id.ToString(),
            Severity = AuditSeverity.Warning,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await ToDtoAsync(sale, ct);
    }

    /// <summary>
    /// A sale the cashier recorded from the slip that the terminal now reports not paid (declined, cancelled, timed out): the
    /// receipt may record money that never came. Kept in the exceptions for the accountants, with the receipt. Staged; the
    /// caller saves, then runs what is returned (the accountants' alert, for a new exception) once the save has committed.
    /// </summary>
    private async Task<Func<Task>?> KeepNotPaidAfterSlipAsync(PosTransaction sale, CancellationToken ct)
    {
        if (sale.ReceiptId is not { } receiptId || !sale.IsComplete || sale.Status is PosTransactionStatus.Approved or PosTransactionStatus.Lapsed)
        {
            return null;
        }

        var isNew = await db.Set<GatewayDiscrepancy>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .AllAsync(d => !(d.Kind == DiscrepancyKind.AmountMismatch && d.Key == sale.TransactionId), ct);
        await discrepancies.RaiseAsync(
            DiscrepancyKind.AmountMismatch, sale.TransactionId, sale.FacilityId,
            $"A sale of ₹{Money.FormatInr(sale.Amount)} on card/UPI terminal {sale.TerminalId} was recorded from the slip, but the terminal now reports it {StatusWords(sale.Status)}: the receipt may record money that never came. Check it against the settlement: if it did not settle, refund or reverse the receipt; if it did, mark this resolved with a note.",
            d =>
            {
                d.BillId = sale.BillId;
                d.IpAccountId = sale.IpAccountId;
                d.ReceiptId = receiptId;
                d.RecordedAmount = sale.Amount;
                d.GatewayAmount = 0m;
                d.GatewayAt = sale.CompletedAt ?? sale.CreatedAt;
            },
            ct);
        logger.LogWarning("Terminal sale {TransactionId}, recorded from the slip, is now reported {Status}", sale.TransactionId, sale.Status);
        if (!isNew)
        {
            return null;
        }

        var words = StatusWords(sale.Status);
        return () => AfterSaveAsync("alert the accountants", sale, () => notifications.NotifyPermissionHoldersAsync(
            BillingPermissions.GatewayReconcile, sale.FacilityId, "Card/UPI sale recorded from the slip, reported not paid",
            $"A sale of ₹{Money.FormatInr(sale.Amount)} on terminal {sale.TerminalId} was recorded from the slip, but the terminal now reports it {words}. Check it in Gateway reconciliation.",
            "/billing/reconciliation", "billing", "warning", ct));
    }

    /// <summary>
    /// How long before the end of the re-check's window (<see cref="PosRecheckRunner.Window"/>) a sale the terminal never
    /// finished is kept in the exceptions: after the window nobody asks about it again.
    /// </summary>
    internal static readonly TimeSpan LastRecheck = TimeSpan.FromHours(1);

    /// <summary>
    /// A counter's approved sales that no payment of the counter records yet, newest first, within the re-check's window:
    /// money taken on the terminal for a sale the counter did not finish (the screen was closed, the invoice refused).
    /// One the accountants closed in the reconciliation (refunded on the terminal, say) is no longer the counter's to use.
    /// </summary>
    internal async Task<IReadOnlyList<PosTransaction>> UnusedAsync(string owner, CancellationToken ct)
    {
        var since = time.GetUtcNow() - PosRecheckRunner.Window;
        var closed = ClosedExceptions();
        return await db.Set<PosTransaction>().AsNoTracking()
            .Where(s => s.Owner == owner && s.Status == PosTransactionStatus.Approved && s.OwnerPaymentId == null && s.CreatedAt > since)
            .Where(s => !closed.Any(d => d.Key == s.TransactionId))
            .OrderByDescending(s => s.CreatedAt)
            .Take(MaxUnused)
            .ToListAsync(ct);
    }

    /// <summary>
    /// The counter's own card or UPI payment (not refunded, not cancelled, other than <paramref name="paymentId"/>) that already
    /// carries this sale's RRN or approval code, typed from the slip while the terminal could not be followed: the sale is
    /// that payment's money. Read through the counter's <see cref="ICounterSalesSource"/>, from shortly before the sale.
    /// </summary>
    private async Task<CounterCardPayment?> TypedFromTheSlipAsync(PosTransaction sale, string owner, Guid paymentId, CancellationToken ct)
    {
        var references = new[] { sale.Rrn, sale.ApprovalCode }.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!.Trim()).ToList();
        if (references.Count == 0 || services.GetServices<ICounterSalesSource>().FirstOrDefault(c => c.Counter == owner) is not { } counter)
        {
            return null;
        }

        var payments = await counter.GetCardPaymentsAsync(sale.FacilityId, sale.CreatedAt - TimeSpan.FromMinutes(10), time.GetUtcNow() + TimeSpan.FromMinutes(1), ct);
        return payments.FirstOrDefault(p => !p.IsRefund && !p.Cancelled && p.PaymentId != paymentId
            && (references.Any(r => string.Equals(p.Reference?.Trim(), r, StringComparison.OrdinalIgnoreCase))
                || (sale.ApprovalCode is { } approval && string.Equals(p.ApprovalCode?.Trim(), approval.Trim(), StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>More approved sales than this left off invoices within two days is a counter to look at, not a list to scroll.</summary>
    internal const int MaxUnused = 200;

    /// <summary>
    /// The signed-in facility's unrecorded-payment exceptions a person resolved: the money was dealt with outside HC360.
    /// Read with the facility filter, as the counter's own sales are: a query that ignored it for the exceptions would
    /// ignore it for the sales too.
    /// </summary>
    private IQueryable<GatewayDiscrepancy> ClosedExceptions() =>
        db.Set<GatewayDiscrepancy>()
            .Where(d => d.Kind == DiscrepancyKind.UnrecordedPayment && d.Status == DiscrepancyStatus.Resolved && !d.ResolvedAutomatically);

    /// <summary>
    /// Marks a counter's approved sale as recorded by the counter's payment <paramref name="paymentId"/>, on its invoice or
    /// bill <paramref name="document"/>, and clears its exception. Staged in the caller's unit of work: the counter saves
    /// it with its invoice, and the sale's version refuses a second invoice saved at the same time. The same payment may
    /// use its sale again (a retried save).
    /// </summary>
    internal async Task<Result<PosTransaction>> UseAsync(
        string owner, Guid id, Guid paymentId, string document, PaymentMode mode, decimal amount, CancellationToken ct)
    {
        var sale = await db.Set<PosTransaction>().FirstOrDefaultAsync(s => s.Id == id && s.Owner == owner, ct);
        if (sale is null)
        {
            return Error.Rule("pos.sale_unknown", "This terminal payment was not taken at this counter.");
        }

        if (sale.Status == PosTransactionStatus.Unconfirmed || sale.IsAwaitingProvider)
        {
            return Error.Rule("pos.sale_unconfirmed",
                "HC360 never heard whether the terminal took this payment. Check the terminal's screen and the slip: if the customer paid, record the payment from the slip instead.");
        }

        if (sale.Status != PosTransactionStatus.Approved)
        {
            return sale.IsComplete
                ? Error.Rule("pos.sale_not_paid", $"The terminal did not take this payment ({StatusWords(sale.Status)}). Take the payment again.")
                : Error.Rule("pos.sale_pending", "The customer has not paid on the terminal yet. Wait for the terminal to approve the payment.");
        }

        if (sale.OwnerPaymentId is { } used)
        {
            return used == paymentId
                ? sale
                : Error.Conflict("pos.sale_used", $"This terminal payment is already recorded on {sale.OwnerDocument}. Take a new payment for this one.");
        }

        if (await TypedFromTheSlipAsync(sale, owner, paymentId, ct) is { } typed)
        {
            // The terminal could not be followed, so the cashier typed the slip on a payment of the counter's own; the
            // terminal's later approval is that payment, not another one.
            return Error.Rule("pos.sale_recorded_by_slip",
                $"This terminal payment (reference {typed.Reference}) is already on {typed.Document}, typed from the slip. Take a new payment for this one.");
        }

        if (sale.Mode != mode)
        {
            return Error.Rule("pos.sale_mode", $"The terminal took this payment by {ModeWords(sale.Mode)}: record it as a {ModeWords(sale.Mode)} payment.");
        }

        if (await ClosedExceptions().AsNoTracking().FirstOrDefaultAsync(d => d.Key == sale.TransactionId, ct) is { } closed)
        {
            // Refunded on the terminal, or otherwise settled by the accountants: recording it now would count money twice.
            return Error.Rule("pos.sale_closed",
                $"The accountants closed this payment in Gateway reconciliation ({closed.Resolution}), so it cannot be put on an invoice. Take a new payment.");
        }

        if (sale.Amount != Money.Round(amount))
        {
            return Error.Rule("pos.sale_amount",
                $"The terminal took ₹{Money.FormatInr(sale.Amount)}, but this payment is ₹{Money.FormatInr(amount)}. Record ₹{Money.FormatInr(sale.Amount)} on the terminal payment and take the rest another way.");
        }

        sale.OwnerPaymentId = paymentId;
        sale.OwnerDocument = document.Length > 64 ? document[..64] : document;
        sale.Message = sale.Message?.StartsWith(NotUsedPrefix, StringComparison.Ordinal) == true ? null : sale.Message;
        await discrepancies.ClearAsync(DiscrepancyKind.UnrecordedPayment, sale.TransactionId, $"Recorded on {sale.OwnerDocument}.", ct);
        return sale;
    }

    /// <summary>
    /// The background re-check of a sale the counter left open (<see cref="PosRecheckRunner"/>): the terminal is asked
    /// with the sale's facility's settings, an approval is recorded once, and a sale still waiting for the customer after
    /// <paramref name="timeout"/> is cancelled on the terminal and marked timed out. A counter's approved sale that no
    /// payment of the counter records within <paramref name="timeout"/> of its approval is kept in the exceptions. An answer from a provider other than
    /// the one that started the sale (POS switched off, or another provider chosen since) is not applied: it would decline
    /// a sale the customer may yet pay. A cancel the terminal does not confirm leaves the sale open, to be tried again, until
    /// the last hour of the re-check's window (<see cref="LastRecheck"/>): a sale still open then lapses into the
    /// reconciliation exceptions, as one whose answer was lost does, for the accountants to check against the settlement.
    /// </summary>
    internal async Task RecheckAsync(PosTransaction sale, TimeSpan timeout, CancellationToken ct)
    {
        if (sale.Status == PosTransactionStatus.Unconfirmed || sale.IsAwaitingProvider)
        {
            // The terminal has no reference to ask about: once the window has passed, the accountants take over.
            await ResolveUnconfirmedAsync(sale, ct);
            return;
        }

        if (!sale.IsComplete && services.GetService<IPosTerminal>() is { } terminal)
        {
            var now = time.GetUtcNow();
            var configured = await terminal.ConfiguredProviderAsync(sale.FacilityId, ct);
            var status = configured == sale.Provider ? await terminal.GetStatusAsync(sale.TransactionId, sale.FacilityId, ct) : null;
            if (status is null or { TerminalUnusable: true })
            {
                logger.LogWarning("Terminal sale {TransactionId} was not re-checked: it was started with {Started}, POS is now set to {Now}, and its terminal {Usable}",
                    sale.TransactionId, sale.Provider, configured, status is null ? "was not asked" : "cannot be reached as configured");
                if (now - sale.CreatedAt >= PosRecheckRunner.Window - LastRecheck)
                {
                    await LapseNeverFinishedAsync(sale, now, ct);
                }

                return;
            }

            sale.Apply(status, now);
            if (!sale.IsComplete && now - sale.CreatedAt >= timeout)
            {
                var cancelled = await terminal.CancelAsync(sale.TransactionId, sale.FacilityId, ct);
                if (!cancelled.TerminalUnusable)
                {
                    sale.Apply(cancelled, now);
                    if (sale.Status == PosTransactionStatus.Cancelled)
                    {
                        // Told apart from a cashier's cancel: nobody at the counter decided this.
                        sale.Status = PosTransactionStatus.TimedOut;
                        sale.Message = string.Create(CultureInfo.InvariantCulture,
                            $"Nobody completed the payment within {timeout.TotalMinutes:0} minutes; HC360 cancelled the sale on the terminal.");
                    }
                }
            }

            if (!sale.IsComplete && now - sale.CreatedAt >= PosRecheckRunner.Window - LastRecheck)
            {
                // The terminal neither finished the sale nor confirmed its cancel, and nobody will ask again after the window.
                await LapseNeverFinishedAsync(sale, now, ct);
                return;
            }

            var tell = await KeepNotPaidAfterSlipAsync(sale, ct);
            await db.SaveChangesAsync(ct);
            await (tell?.Invoke() ?? Task.CompletedTask);
            if (sale.Owner is null && sale.IsComplete && sale.Status != PosTransactionStatus.Approved)
            {
                await realtime.ToFacilityAsync(sale.FacilityId, "billing.pos.changed", new { sale.Id, sale.Status, sale.BillId }, ct);
            }
        }

        if (sale.Status != PosTransactionStatus.Approved)
        {
            return;
        }

        if (sale.Owner is null)
        {
            if (sale.ReceiptId is null)
            {
                await TryRecordAsync(sale, ct);
            }
        }
        else if (sale.OwnerPaymentId is null && time.GetUtcNow() - (sale.CompletedAt ?? sale.CreatedAt) >= timeout)
        {
            await KeepUnusedAsync(sale, timeout, ct);
        }
    }

    internal async Task<PosSaleDto> ToDtoAsync(PosTransaction s, CancellationToken ct) => ToDto(s, await RetryAfterAsync(s, ct));

    internal static PosSaleDto ToDto(PosTransaction s, DateTimeOffset? retryAfter = null) => new(
        s.Id, s.Provider, s.TerminalId, s.TransactionId, s.Amount, s.Mode, s.Status, s.ApprovalCode, s.CardLast4, s.Rrn, s.Message, s.ReceiptId,
        s.CreatedAt, s.CompletedAt, retryAfter);

    /// <summary>
    /// Records the approved sale's receipt; returns false when a concurrent poll recorded it first. When the bill or
    /// admission refuses it, the attempt is rolled back (so its receipt number goes back to the series) and the failure is
    /// kept: on the sale, for the counter, and as an exception for the accountants, who are alerted the first time. The
    /// next re-check tries again, and a receipt recorded later clears the exception.
    /// </summary>
    private async Task<bool> TryRecordAsync(PosTransaction sale, CancellationToken ct)
    {
        if (sale.ReceiptId is not null)
        {
            // Already recorded: by an earlier answer, or by the cashier from the slip (RecordFromSlipAsync).
            return true;
        }

        if (sale.Purpose is not { } purpose || sale.PatientId is not { } patientId)
        {
            // Only a counter's own sale has neither, and the counter records it as its payment (UseAsync).
            return false;
        }

        string? refused = null;
        await using (var transaction = await db.BeginOwnedTransactionAsync(ct))
        {
            try
            {
                var shift = sale.ShiftId is { } shiftId ? await db.Set<CashierShift>().FirstOrDefaultAsync(s => s.Id == shiftId, ct) : null;
                var receipt = await receipts.RecordExternalAsync(new ExternalPayment(
                    sale.FacilityId, purpose, patientId, sale.BillId, sale.IpAccountId, sale.Mode, sale.Amount, sale.TransactionId, sale.Rrn,
                    sale.CardLast4, ReceiptSource.PosTerminal, shift), ct);
                if (receipt.Error is { } error)
                {
                    // Not committed: the transaction rolls back when it is disposed.
                    refused = error.Message;
                }
                else
                {
                    sale.ReceiptId = receipt.Value.Id;
                    sale.Message = sale.Message?.StartsWith(NotRecordedPrefix, StringComparison.Ordinal) == true ? null : sale.Message;
                    await discrepancies.ClearAsync(DiscrepancyKind.UnrecordedPayment, sale.TransactionId, $"Receipt {receipt.Value.ReceiptNumber} recorded.", ct);
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                }
            }
            catch (DbUpdateException ex)
            {
                logger.LogInformation(ex, "Terminal sale {TransactionId} was recorded by a concurrent request", sale.TransactionId);
                db.ChangeTracker.Clear();
                return false;
            }
        }

        if (refused is not null)
        {
            await KeepRecordFailureAsync(sale, refused, ct);
            return true;
        }

        await AfterSaveAsync("tell the counter", sale,
            () => realtime.ToFacilityAsync(sale.FacilityId, "billing.pos.changed", new { sale.Id, sale.Status, sale.BillId }, ct));
        return true;
    }

    /// <summary>The terminal took money that HC360 could not record yet: kept on the sale and in the exceptions.</summary>
    private async Task KeepRecordFailureAsync(PosTransaction sale, string reason, CancellationToken ct)
    {
        logger.LogError("Approved terminal sale {TransactionId} could not be recorded: {Error}", sale.TransactionId, reason);
        var message = $"{NotRecordedPrefix}: {reason} The accountants have been told; do not take the money again.";
        sale.Message = message.Length > 300 ? message[..300] : message;
        var reference = sale.Rrn is { } rrn ? $", RRN {rrn}" : sale.ApprovalCode is { } approval ? $", approval {approval}" : string.Empty;
        var exception = await discrepancies.RaiseAsync(
            DiscrepancyKind.UnrecordedPayment, sale.TransactionId, sale.FacilityId,
            $"₹{Money.FormatInr(sale.Amount)} was paid on card/UPI terminal {sale.TerminalId}{reference}, but the receipt could not be recorded: {reason}",
            d =>
            {
                d.BillId = sale.BillId;
                d.IpAccountId = sale.IpAccountId;
                d.GatewayAmount = sale.Amount;
                d.GatewayAt = sale.CompletedAt;
            },
            ct);
        var isNew = db.Entry(exception).State == EntityState.Added;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // A concurrent check kept the same failure first; it alerts the accountants.
            logger.LogInformation(ex, "The failure to record terminal sale {TransactionId} was kept by a concurrent request", sale.TransactionId);
            db.ChangeTracker.Clear();
            return;
        }

        await AfterSaveAsync("tell the counter", sale,
            () => realtime.ToFacilityAsync(sale.FacilityId, "billing.pos.changed", new { sale.Id, sale.Status, sale.BillId }, ct));
        if (isNew)
        {
            await AfterSaveAsync("alert the accountants", sale, () => notifications.NotifyPermissionHoldersAsync(
                BillingPermissions.GatewayReconcile, sale.FacilityId, "Card/UPI payment not recorded",
                $"₹{Money.FormatInr(sale.Amount)} was paid on terminal {sale.TerminalId}, but no receipt could be recorded. Open Gateway reconciliation to see why, then record it or refund it on the terminal.",
                "/billing/reconciliation", "billing", "warning", ct));
        }
    }

    /// <summary>
    /// A counter's approved sale that no payment of the counter recorded within <paramref name="timeout"/>: the customer
    /// paid, but no invoice says so. Kept on the sale, for the counter, and as an exception for the accountants, who are
    /// alerted once; the counter can still record it on the sale, which clears the exception.
    /// </summary>
    private async Task KeepUnusedAsync(PosTransaction sale, TimeSpan timeout, CancellationToken ct)
    {
        var counter = CounterWords(sale.Owner);
        var minutes = timeout.TotalMinutes.ToString("0", CultureInfo.InvariantCulture);
        logger.LogWarning("Approved terminal sale {TransactionId} at the {Counter} is not recorded on an invoice", sale.TransactionId, sale.Owner);
        var message = $"{NotUsedPrefix}: the {counter} did not record it within {minutes} minutes. Record it on the sale, or refund it on the terminal; do not take the money again.";
        sale.Message = message.Length > 300 ? message[..300] : message;
        var reference = sale.Rrn is { } rrn ? $", RRN {rrn}" : sale.ApprovalCode is { } approval ? $", approval {approval}" : string.Empty;
        var exception = await discrepancies.RaiseAsync(
            DiscrepancyKind.UnrecordedPayment, sale.TransactionId, sale.FacilityId,
            $"₹{Money.FormatInr(sale.Amount)} was paid at the {counter} on card/UPI terminal {sale.TerminalId}{reference}, but no {counter} invoice records it within {minutes} minutes of the payment.",
            d =>
            {
                d.GatewayAmount = sale.Amount;
                d.GatewayAt = sale.CompletedAt;
            },
            ct);
        var isNew = db.Entry(exception).State == EntityState.Added;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // The counter recorded it meanwhile, or a concurrent check kept it first: the next check sees which.
            logger.LogInformation(ex, "Terminal sale {TransactionId} changed while it was kept as not recorded", sale.TransactionId);
            db.ChangeTracker.Clear();
            return;
        }

        if (isNew)
        {
            await AfterSaveAsync("alert the accountants", sale, () => notifications.NotifyPermissionHoldersAsync(
                BillingPermissions.GatewayReconcile, sale.FacilityId, $"Card/UPI payment not recorded at the {counter}",
                $"₹{Money.FormatInr(sale.Amount)} was paid on terminal {sale.TerminalId}, but no {counter} invoice records it. Ask the {counter} to record it on the sale, or refund it on the terminal; see Gateway reconciliation.",
                "/billing/reconciliation", "billing", "warning", ct));
        }
    }

    /// <summary>The counter that bills its own sales, in words: "pharmacy", "canteen".</summary>
    private static string CounterWords(string? owner) => owner?.ToLowerInvariant() ?? "counter";

    private static string ModeWords(PaymentMode mode) => mode == PaymentMode.Upi ? "UPI" : "card";

    private static string StatusWords(PosTransactionStatus status) => status switch
    {
        PosTransactionStatus.Declined => "declined",
        PosTransactionStatus.Cancelled => "cancelled",
        PosTransactionStatus.TimedOut => "timed out",
        PosTransactionStatus.Lapsed => "never confirmed, so the outcome is unknown",
        _ => status.ToString(),
    };

    /// <summary>
    /// Tells the counter or the accountants once the sale is saved. Best effort: the money and the sale are recorded by
    /// then, and a failure here must not turn the cashier's request into an error, which lets them start the sale again
    /// and charge the customer twice. The exception stays in Gateway reconciliation even when its alert could not go.
    /// </summary>
    private async Task AfterSaveAsync(string what, PosTransaction sale, Func<Task> tell)
    {
        try
        {
            await tell();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not {What} about terminal sale {TransactionId}", what, sale.TransactionId);
        }
    }
}
