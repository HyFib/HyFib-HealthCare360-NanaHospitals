using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Payments;

/// <summary>
/// Money in and out (MB-04/05, OPB-05/06, IPB-01/08, OA-03): /api/v1/billing/receipts (split payments), IP advances,
/// patient advances (online appointment prepayments), patient dues and /api/v1/billing/refunds (request → approve → pay).
/// A receipt, a refund or an advance names the patient and what they paid for, so it is opened as the patient's bills are:
/// a restricted (VIP) patient's only by those who may open the record (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>),
/// checked before anything is read or taken, and each look or payment is recorded as access to the record. The receipt and
/// refund lists name a restricted patient by initials to anyone else.
/// </summary>
internal static class PaymentEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var receipts = app.MapGroup("/api/v1/billing/receipts").WithTags("Billing - Payments");
        receipts.MapGet("/", ListReceipts).RequireAnyPermission(BillingPermissions.ChargesRead, BillingPermissions.PaymentsCollect);
        receipts.MapGet("/{id:guid}", GetReceipt).RequireAnyPermission(BillingPermissions.ChargesRead, BillingPermissions.PaymentsCollect);
        receipts.MapPost("/", Collect).RequirePermission(BillingPermissions.PaymentsCollect).WithValidation<CollectPaymentRequest>();
        receipts.MapPost("/{id:guid}/reversal", ReverseReceipt).RequirePermission(BillingPermissions.RefundsRequest).WithValidation<ReverseReceiptRequest>();

        app.MapPost("/api/v1/billing/ip-accounts/{id:guid}/deposits", CollectDeposit)
            .WithTags("Billing - Payments")
            .RequirePermission(BillingPermissions.Deposits)
            .WithValidation<CollectDepositRequest>();
        app.MapGet("/api/v1/billing/patients/{patientId:guid}/dues", Dues)
            .WithTags("Billing - Payments")
            .RequireAnyPermission(BillingPermissions.PaymentsCollect, BillingPermissions.ChargesRead);
        app.MapGet("/api/v1/billing/patients/{patientId:guid}/advances", ListAdvances)
            .WithTags("Billing - Payments")
            .RequireAnyPermission(BillingPermissions.PaymentsCollect, BillingPermissions.ChargesRead);
        app.MapPost("/api/v1/billing/bills/{id:guid}/adjust-advance", AdjustAdvance)
            .WithTags("Billing - Payments")
            .RequirePermission(BillingPermissions.PaymentsCollect)
            .WithValidation<AdjustAdvanceRequest>();

        var refunds = app.MapGroup("/api/v1/billing/refunds").WithTags("Billing - Refunds");
        refunds.MapGet("/", ListRefunds).RequireAnyPermission(BillingPermissions.RefundsRequest, BillingPermissions.RefundsApprove, BillingPermissions.ChargesRead);
        refunds.MapGet("/{id:guid}", GetRefund).RequireAnyPermission(BillingPermissions.RefundsRequest, BillingPermissions.RefundsApprove, BillingPermissions.ChargesRead);
        refunds.MapPost("/", RequestRefund).RequirePermission(BillingPermissions.RefundsRequest).WithValidation<RequestRefundRequest>();
        refunds.MapPost("/{id:guid}/approve", ApproveRefund).RequirePermission(BillingPermissions.RefundsApprove).WithValidation<ApproveRefundRequest>();
        refunds.MapPost("/{id:guid}/reject", RejectRefund).RequirePermission(BillingPermissions.RefundsApprove).WithValidation<RejectRefundRequest>();
        refunds.MapPost("/{id:guid}/pay", PayRefund).RequirePermission(BillingPermissions.PaymentsCollect).WithValidation<PayRefundRequest>();
        refunds.MapPost("/{id:guid}/not-paid", ReverseRefund).RequirePermission(BillingPermissions.RefundsRequest).WithValidation<ReverseRefundRequest>();
    }

    private static async Task<IResult> ListReceipts(
        [AsParameters] PageQuery query,
        DateOnly? from,
        DateOnly? to,
        Guid? patientId,
        Guid? billId,
        Guid? ipAccountId,
        ReceiptPurpose? purpose,
        string? counter,
        HospitalDbContext db,
        PatientAccessGuard guard,
        TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var today = BillingTime.Today(time);
        var (start, end) = BillingTime.Range(from ?? (patientId is null && billId is null && ipAccountId is null ? today : DateOnly.MinValue.AddDays(1)), to ?? today);
        var rows = db.Set<Receipt>().AsNoTracking().Where(r => r.ReceivedAt >= start && r.ReceivedAt < end);
        if (patientId is not null)
        {
            rows = rows.Where(r => r.PatientId == patientId);
        }

        if (billId is not null)
        {
            rows = rows.Where(r => r.BillId == billId);
        }

        if (ipAccountId is not null)
        {
            rows = rows.Where(r => r.IpAccountId == ipAccountId);
        }

        if (purpose is not null)
        {
            rows = rows.Where(r => r.Purpose == purpose);
        }

        if (!string.IsNullOrWhiteSpace(counter))
        {
            rows = rows.Where(r => r.Counter == counter);
        }

        if (page.SearchTerm is { } term)
        {
            var number = term.ToUpperInvariant();
            rows = rows.Where(r => r.ReceiptNumber == number);
        }

        var result = await rows.Include(r => r.Payments).OrderByDescending(r => r.ReceivedAt).ToPagedResultAsync(page, ct);
        var patients = await PatientQueries.SummariesAsync(db, result.Items.Select(r => r.PatientId), today, fullContacts: false, ct);
        var reversed = await BillQueries.ReversedAsync(db, result.Items.Select(r => r.Id).ToList(), ct);

        // A restricted (VIP) patient's name shows only to those who may open the record, as initials otherwise (R-3).
        var hidden = await guard.HiddenNamesAsync(result.Items.Select(r => r.PatientId), ct);
        return TypedResults.Ok(result.Map(r =>
        {
            var patient = patients.GetValueOrDefault(r.PatientId);
            return new ReceiptListItem(
                r.Id, r.ReceiptNumber, r.Purpose, r.PatientId, patient?.Uhid, ShownName(patient, r.PatientId, hidden), r.BillId, r.Amount, r.ModeSummary, r.Counter,
                r.ReceivedByName, r.ReceivedAt, reversed.GetValueOrDefault(r.Id));
        }));
    }

    private static async Task<IResult> GetReceipt(
        Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var receipt = await db.Set<Receipt>().AsNoTracking().Include(r => r.Payments).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (receipt is null)
        {
            return Error.NotFound(nameof(Receipt), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(receipt.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(receipt.PatientId, $"Viewed receipt {receipt.ReceiptNumber}", ct);
        return TypedResults.Ok(await ToDtoAsync(db, receipt, time, ct));
    }

    private static async Task<IResult> Collect(
        CollectPaymentRequest request, ReceiptService receipts, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        CancellationToken ct)
    {
        var patientId = await db.Set<Bill>().Where(b => b.Id == request.BillId).Select(b => (Guid?)b.PatientId).FirstOrDefaultAsync(ct);
        return await GuardedReceiptAsync(patientId, () => receipts.CollectForBillAsync(request, ct), "Collected a payment", db, guard, audit, time, ct);
    }

    private static async Task<IResult> CollectDeposit(
        Guid id, CollectDepositRequest request, ReceiptService receipts, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        CancellationToken ct)
    {
        var patientId = await db.Set<IpAccount>().Where(a => a.Id == id).Select(a => (Guid?)a.PatientId).FirstOrDefaultAsync(ct);
        return await GuardedReceiptAsync(patientId, () => receipts.CollectDepositAsync(id, request, ct), "Collected an in-patient advance", db, guard, audit, time, ct);
    }

    /// <summary>
    /// A patient's bills still owing and the advances they hold: what the patient owes, and what for, is opened as the bills
    /// are, a restricted (VIP) patient's only by those who may open the record (<see cref="PatientAccessGuard.EnsureCanOpenAsync"/>),
    /// and each look is recorded as access to the record.
    /// </summary>
    private static async Task<IResult> Dues(
        Guid patientId, HospitalDbContext db, AdvanceService advances, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(patientId, "Viewed the patient's dues", ct);
        var rows = await BillQueries.Rows(db.Set<Bill>().AsNoTracking()
                .Where(b => b.PatientId == patientId && b.DueAmount > 0 && (b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid))
                .OrderBy(b => b.FinalizedAt))
            .ToListAsync(ct);
        var deposits = await db.Set<IpAccount>().AsNoTracking()
            .Where(a => a.PatientId == patientId && a.Status != IpAccountStatus.Closed)
            .SumAsync(a => a.DepositReceived - a.DepositAdjusted - a.DepositRefunded, ct);
        var open = await advances.ListAsync(patientId, openOnly: true, ct);
        var bills = await BillQueries.ToListItemsAsync(db, rows, time, ct);
        return TypedResults.Ok(new PatientDues(patientId, bills.Sum(b => b.DueAmount), deposits + open.Sum(a => a.Balance), bills, open));
    }

    /// <summary>
    /// A patient's advances: what they paid ahead and for which appointment, opened as their dues are (the list carries no
    /// name to mask, so a restricted patient's is refused to those who may not open the record).
    /// </summary>
    private static async Task<IResult> ListAdvances(
        Guid patientId, bool? openOnly, AdvanceService advances, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var access = await guard.EnsureCanOpenAsync(patientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(patientId, "Viewed the patient's advances", ct);
        return TypedResults.Ok(await advances.ListAsync(patientId, openOnly ?? false, ct));
    }

    private static async Task<IResult> AdjustAdvance(
        Guid id, AdjustAdvanceRequest request, AdvanceService advances, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        CancellationToken ct)
    {
        var patientId = await db.Set<Bill>().Where(b => b.Id == id).Select(b => (Guid?)b.PatientId).FirstOrDefaultAsync(ct);
        return await GuardedReceiptAsync(patientId, () => advances.AdjustAsync(id, request, ct), "Adjusted an advance against a bill", db, guard, audit, time, ct);
    }

    private static async Task<IResult> ListRefunds(
        [AsParameters] PageQuery query, RefundStatus? status, Guid? patientId, Guid? billId, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time,
        CancellationToken ct)
    {
        var page = query.ToRequest();
        var rows = db.Set<Refund>().AsNoTracking();
        if (status is not null)
        {
            rows = rows.Where(r => r.Status == status);
        }

        if (patientId is not null)
        {
            rows = rows.Where(r => r.PatientId == patientId);
        }

        if (billId is not null)
        {
            rows = rows.Where(r => r.BillId == billId);
        }

        var result = await rows.OrderByDescending(r => r.RequestedAt).ToPagedResultAsync(page, ct);
        var patients = await PatientQueries.SummariesAsync(db, result.Items.Select(r => r.PatientId), BillingTime.Today(time), fullContacts: false, ct);
        var reversals = await RefundReversalsAsync(db, result.Items, ct);
        var hidden = await guard.HiddenNamesAsync(result.Items.Select(r => r.PatientId), ct);
        return TypedResults.Ok(result.Map(r =>
            ToDto(r, patients.GetValueOrDefault(r.PatientId), reversals.GetValueOrDefault(r.Id)) with
            {
                PatientName = ShownName(patients.GetValueOrDefault(r.PatientId), r.PatientId, hidden),
            }));
    }

    private static async Task<IResult> GetRefund(
        Guid id, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var refund = await db.Set<Refund>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (refund is null)
        {
            return Error.NotFound(nameof(Refund), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(refund.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        await audit.PatientRecordAccessedAsync(refund.PatientId, $"Viewed refund {refund.RefundNumber}", ct);

        var patients = await PatientQueries.SummariesAsync(db, [refund.PatientId], BillingTime.Today(time), fullContacts: false, ct);
        var reversals = await RefundReversalsAsync(db, [refund], ct);
        return TypedResults.Ok(ToDto(refund, patients.GetValueOrDefault(refund.PatientId), reversals.GetValueOrDefault(refund.Id)));
    }

    private static async Task<IResult> ReverseReceipt(
        Guid id, ReverseReceiptRequest request, ReversalService reversals, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var receipt = await db.Set<Receipt>().AsNoTracking().Where(r => r.Id == id).Select(r => new { r.PatientId, r.ReceiptNumber }).FirstOrDefaultAsync(ct);
        return await GuardedAsync(receipt?.PatientId, $"Asked to reverse receipt {receipt?.ReceiptNumber}", async () =>
            (await reversals.RequestReceiptReversalAsync(id, request, ct)).ToHttpResult(approval => TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval)),
            guard, audit, ct);
    }

    private static async Task<IResult> ReverseRefund(
        Guid id, ReverseRefundRequest request, ReversalService reversals, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var refund = await RefundOfAsync(db, id, ct);
        return await GuardedAsync(refund?.PatientId, $"Asked to record refund {refund?.RefundNumber} as not paid out", async () =>
            (await reversals.RequestRefundReversalAsync(id, request, ct)).ToHttpResult(approval => TypedResults.Accepted($"/api/v1/approvals/{approval.Id}", approval)),
            guard, audit, ct);
    }

    /// <summary>The not-paid-out record of each of these refunds that has one.</summary>
    private static async Task<Dictionary<Guid, RefundReversalDto>> RefundReversalsAsync(HospitalDbContext db, IReadOnlyCollection<Refund> refunds, CancellationToken ct)
    {
        var ids = refunds.Where(r => r.PayoutReversedAt is not null).Select(r => r.Id).ToList();
        return ids.Count == 0
            ? []
            : await db.Set<RefundReversal>().AsNoTracking().Where(x => ids.Contains(x.RefundId))
                .ToDictionaryAsync(
                    x => x.RefundId,
                    x => new RefundReversalDto(x.Id, x.Number, x.Amount, x.Reason, x.Note, x.RequestedByName, x.ApprovedByName, x.ReversedAt),
                    ct);
    }

    private static async Task<IResult> RequestRefund(
        RequestRefundRequest request, RefundService refunds, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        // The bill, stay or advance names the patient; one not found is left to the service to say.
        var patientId = request.BillId is { } billId
            ? await db.Set<Bill>().Where(b => b.Id == billId).Select(b => (Guid?)b.PatientId).FirstOrDefaultAsync(ct)
            : request.IpAccountId is { } accountId
                ? await db.Set<IpAccount>().Where(a => a.Id == accountId).Select(a => (Guid?)a.PatientId).FirstOrDefaultAsync(ct)
                : request.AdvanceId is { } advanceId
                    ? await db.Set<PatientAdvance>().Where(a => a.Id == advanceId).Select(a => (Guid?)a.PatientId).FirstOrDefaultAsync(ct)
                    : null;
        return await GuardedAsync(patientId, "Asked for a refund", async () =>
        {
            var requested = await refunds.RequestAsync(request, ct);
            return requested.IsSuccess ? TypedResults.Created($"/api/v1/billing/refunds/{requested.Value}", new { id = requested.Value }) : requested.Error!.ToProblem();
        }, guard, audit, ct);
    }

    private static async Task<IResult> ApproveRefund(
        Guid id, ApproveRefundRequest request, RefundService refunds, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var refund = await RefundOfAsync(db, id, ct);
        return await GuardedAsync(refund?.PatientId, $"Approved refund {refund?.RefundNumber}", async () => (await refunds.ApproveAsync(id, request.Remarks, ct)).ToNoContent(),
            guard, audit, ct);
    }

    private static async Task<IResult> RejectRefund(
        Guid id, RejectRefundRequest request, RefundService refunds, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var refund = await RefundOfAsync(db, id, ct);
        return await GuardedAsync(refund?.PatientId, $"Rejected refund {refund?.RefundNumber}", async () => (await refunds.RejectAsync(id, request.Reason, ct)).ToNoContent(),
            guard, audit, ct);
    }

    private static async Task<IResult> PayRefund(
        Guid id, PayRefundRequest request, RefundService refunds, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var refund = await RefundOfAsync(db, id, ct);
        return await GuardedAsync(refund?.PatientId, $"Paid out refund {refund?.RefundNumber}", async () => (await refunds.PayAsync(id, request, ct)).ToNoContent(),
            guard, audit, ct);
    }

    private static Task<RefundOf?> RefundOfAsync(HospitalDbContext db, Guid id, CancellationToken ct) =>
        db.Set<Refund>().AsNoTracking().Where(r => r.Id == id).Select(r => new RefundOf(r.PatientId, r.RefundNumber)).FirstOrDefaultAsync(ct);

    private sealed record RefundOf(Guid PatientId, string RefundNumber);

    /// <summary>
    /// Acts on a patient's money only if the user may open the patient's record, checked before anything is done, and records
    /// a successful action as access to it. A record not found is left to the action to say.
    /// </summary>
    private static async Task<IResult> GuardedAsync(
        Guid? patientId, string what, Func<Task<IResult>> act, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        if (patientId is { } known)
        {
            var access = await guard.EnsureCanOpenAsync(known, ct);
            if (access.IsFailure)
            {
                return access.Error!.ToProblem();
            }
        }

        var result = await act();
        if (patientId is { } acted && result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            await audit.PatientRecordAccessedAsync(acted, what, ct);
        }

        return result;
    }

    /// <summary>
    /// Takes money for a patient only if the user may open the patient's record (the receipt answered names them and what was
    /// paid for), and records it as access. A bill or stay not found is left to the service to say.
    /// </summary>
    private static async Task<IResult> GuardedReceiptAsync(
        Guid? patientId, Func<Task<Result<Guid>>> take, string what, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, TimeProvider time,
        CancellationToken ct)
    {
        if (patientId is { } known)
        {
            var access = await guard.EnsureCanOpenAsync(known, ct);
            if (access.IsFailure)
            {
                return access.Error!.ToProblem();
            }
        }

        var created = await take();
        if (created.IsSuccess && patientId is { } paid)
        {
            await audit.PatientRecordAccessedAsync(paid, what, ct);
        }

        return await CreatedReceiptAsync(created, db, time, ct);
    }

    private static string? ShownName(PatientSummary? patient, Guid patientId, IReadOnlySet<Guid> hidden) =>
        patient?.FullName is { } fullName && hidden.Contains(patientId) ? PatientNames.Restricted(fullName) : patient?.FullName;

    private static async Task<IResult> CreatedReceiptAsync(Result<Guid> created, HospitalDbContext db, TimeProvider time, CancellationToken ct)
    {
        if (created.IsFailure)
        {
            return created.Error!.ToProblem();
        }

        var receipt = await db.Set<Receipt>().AsNoTracking().Include(r => r.Payments).FirstAsync(r => r.Id == created.Value, ct);
        return TypedResults.Created($"/api/v1/billing/receipts/{receipt.Id}", await ToDtoAsync(db, receipt, time, ct));
    }

    private static async Task<ReceiptDto> ToDtoAsync(HospitalDbContext db, Receipt r, TimeProvider time, CancellationToken ct)
    {
        var patient = (await PatientQueries.SummariesAsync(db, [r.PatientId], BillingTime.Today(time), fullContacts: false, ct)).GetValueOrDefault(r.PatientId);
        var billNumber = r.BillId is { } billId ? await db.Set<Bill>().Where(b => b.Id == billId).Select(b => b.BillNumber).FirstOrDefaultAsync(ct) : null;
        var reversals = await db.Set<ReceiptReversal>().AsNoTracking().Include(x => x.Lines).Where(x => x.ReceiptId == r.Id).OrderBy(x => x.ReversedAt).ToListAsync(ct);
        var reversed = reversals.SelectMany(x => x.Lines).GroupBy(l => l.ReceiptPaymentId).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));
        return new ReceiptDto(
            r.Id, r.ReceiptNumber, r.Purpose, r.PatientId, patient?.Uhid, patient?.FullName, r.BillId, billNumber, r.IpAccountId, r.Amount, r.Source,
            r.Counter, r.ReceivedByName, r.ReceivedAt, r.Notes,
            r.Payments.Select(p => new ReceiptPaymentDto(
                p.Mode, p.Amount, p.Reference, p.CardLast4, p.CardNetwork, p.ChequeNumber, p.ChequeBank, p.ChequeDate, p.Id, reversed.GetValueOrDefault(p.Id))).ToList(),
            reversals.Select(x => new ReceiptReversalDto(x.Id, x.Number, x.Amount, x.Reason, x.Note, x.RequestedByName, x.ApprovedByName, x.ReversedAt, x.CausedById)).ToList(),
            reversals.Sum(x => x.Amount),
            r.IpAccountId is { } accountId
                ? await db.Set<IpAccount>().Where(a => a.Id == accountId).Select(a => a.AdmissionNumber).FirstOrDefaultAsync(ct)
                : null,
            r.SurgeryEstimate,
            await AdvancesPaidAsync(db, r, ct));
    }

    /// <summary>
    /// What the family had paid in advances for the stay when <paramref name="r"/> was taken, this one included and money
    /// reversed by then left out: a reprint says what the receipt said. None for any other receipt.
    /// </summary>
    private static async Task<decimal?> AdvancesPaidAsync(HospitalDbContext db, Receipt r, CancellationToken ct)
    {
        if (r.Purpose != ReceiptPurpose.Deposit || r.IpAccountId is not { } accountId)
        {
            return null;
        }

        var advances = db.Set<Receipt>().Where(x => x.IpAccountId == accountId && x.Purpose == ReceiptPurpose.Deposit && x.ReceivedAt <= r.ReceivedAt);
        return await advances.SumAsync(x => x.Amount, ct)
               - await db.Set<ReceiptReversal>().Where(x => x.ReversedAt <= r.ReceivedAt && advances.Any(a => a.Id == x.ReceiptId)).SumAsync(x => x.Amount, ct);
    }

    private static RefundDto ToDto(Refund r, PatientSummary? patient, RefundReversalDto? notPaidOut) => new(
        r.Id, r.RefundNumber, r.Purpose, r.PatientId, patient?.Uhid, patient?.FullName, r.BillId, r.IpAccountId, r.Amount, r.Reason, r.Status,
        r.RequestedByName, r.RequestedAt, r.DecidedBy, r.DecidedAt, r.DecisionRemarks, r.Mode, r.Reference, r.PaidAt, r.AdvanceId,
        r.GatewayStatus, r.GatewayReference, r.GatewayError, notPaidOut);
}
