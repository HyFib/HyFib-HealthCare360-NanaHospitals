using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Documents;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// Cash back at the IP pharmacy counter for medicine returned from the ward that the patient had already been billed for
/// and paid: say five days of tablets were issued, billed on an interim bill and paid, and the fever settled after two, so
/// the ward sends three days back. The ward return already restocked the batches (or wrote off what was opened) and entered
/// any Schedule H1/X or narcotic drug in its register, and credited the IP account; this hands the patient that credit in
/// cash. A pharmacist asks (<see cref="AskAsync"/>); the hospital's administrator, or whoever else holds
/// <see cref="PharmacyPermissions.IpReturnRefundApprove"/>, approves it, which records it paid from the pharmacy till
/// (<see cref="ApprovedAsync"/>), and the pharmacist hands the cash over with the receipt. The framework refuses the one who asked.
/// Billing decides what is refundable (<see cref="IReturnRefunds"/>): only what was billed and fully paid on a bill no payer
/// or package shared, and only as far as cash came in for the stay. Medicine not billed yet comes off the bill; what an
/// insurer paid is credited to it; the rest is the billing desk's.
/// </summary>
public sealed class IpReturnRefundService(
    HospitalDbContext db,
    IReturnRefunds refunds,
    IApprovals approvals,
    PatientAccessGuard guard,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time)
{
    /// <summary>A cash refund of a paid ward return: a pharmacist asks, and the administrator's approval pays it from the pharmacy till.</summary>
    public const string Kind = "pharmacy.ip_return_refund";

    /// <summary>The counter the refund is paid at, as the day's totals and the refund show it.</summary>
    public const string Counter = "Pharmacy";

    /// <summary>Where the money for each of these ward returns stands, by the ward return's id.</summary>
    public async Task<IReadOnlyDictionary<Guid, WardReturnRefundDto>> StandingsAsync(IReadOnlyCollection<WardReturn> returns, CancellationToken ct)
    {
        var references = returns.SelectMany(CreditReferences).ToList();
        var standings = references.Count == 0
            ? new Dictionary<string, ReturnRefundStanding>()
            : await refunds.StandingsAsync(InpatientPharmacyService.ChargeReturnModule, references, ct);
        return returns.ToDictionary(r => r.Id, r => Summarize(r, standings));
    }

    /// <summary>The cash refunds of these ward returns waiting for approval.</summary>
    public async Task<IReadOnlyList<PendingApproval>> PendingAsync(IReadOnlyCollection<Guid> returnIds, CancellationToken ct)
    {
        var waiting = new List<PendingApproval>();
        foreach (var id in returnIds)
        {
            waiting.AddRange(await PendingApprovals.ForAsync(db, nameof(WardReturn), id, [Kind], currentUser.UserId, time.GetUtcNow(), ct));
        }

        return waiting;
    }

    /// <summary>
    /// Asks for approval to hand back in cash what the patient paid for a ward return. Nothing moves until then; the
    /// approver sees the medicines, the amount and why.
    /// </summary>
    public async Task<Result<ApprovalRequestDto>> AskAsync(Guid issueId, Guid returnId, string reason, CancellationToken ct)
    {
        var wardReturn = await db.Set<WardReturn>().AsNoTracking().Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == returnId && r.IpIssueId == issueId, ct);
        if (wardReturn is null)
        {
            return Error.NotFound(nameof(WardReturn), returnId);
        }

        var access = await guard.EnsureCanOpenAsync(wardReturn.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var issueNumber = await db.Set<IpIssue>().AsNoTracking().Where(i => i.Id == issueId).Select(i => i.Number).FirstAsync(ct);
        var standing = (await StandingsAsync([wardReturn], ct))[wardReturn.Id];
        if (standing.State != ReturnRefundState.Refundable)
        {
            return Error.Rule("pharmacy.ip_return_not_refundable", standing.Reason ?? "This return cannot be handed back in cash at the counter.");
        }

        var patient = await PharmacyLookups.PatientAsync(db, wardReturn.PatientId, ct);
        var party = patient is null ? "Unknown patient" : await PharmacyPrivacy.PartyAsync(guard, patient, ct);
        var credited = wardReturn.Lines.Where(l => l.ChargeReversal == ChargeReversal.Credited).ToList();
        List<ApprovalDetail> details =
        [
            new("Ward return", $"{wardReturn.Number} against issue {issueNumber}, returned {DocumentFormat.DateTime(wardReturn.ReturnedAt)}"),
            new("Patient", party),
            new("Medicines", string.Join("; ", credited.Select(l => $"{l.ItemName} × {StockErrors.Format(l.Quantity)} (batch {l.BatchNumber})"))),
            new("Hand back in cash", $"{DocumentFormat.Money(standing.Amount)}, from the pharmacy till, with a receipt"),
        ];
        var summary = Fit($"Cash refund of ward return {wardReturn.Number} ({party}): ₹{Money.FormatInr(standing.Amount)} paid for medicine that came back", 300);
        var payload = new IpReturnRefundPayload(issueId, wardReturn.Id, [.. credited.Select(l => l.Id.ToString())], standing.Amount, reason);
        return await approvals.RequestAsync(Kind, new ApprovalSubject(nameof(WardReturn), wardReturn.Id, wardReturn.Version, wardReturn.FacilityId, wardReturn.PatientId),
            payload, summary, details, reason, ct);
    }

    /// <summary>
    /// Pays the refund the administrator approved, in the approval's transaction (the approval saves): only if the return
    /// is still refundable for exactly the amount asked.
    /// </summary>
    internal async Task<Result<string>> ApprovedAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<IpReturnRefundPayload>(approval.Payload);
        var wardReturn = await db.Set<WardReturn>().AsNoTracking().Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == asked.WardReturnId, ct);
        if (wardReturn is null)
        {
            return Error.NotFound(nameof(WardReturn), asked.WardReturnId);
        }

        var access = await guard.EnsureCanOpenAsync(wardReturn.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        var standing = (await StandingsAsync([wardReturn], ct))[wardReturn.Id];
        if (standing.State != ReturnRefundState.Refundable || standing.Amount != asked.Amount
            || !CreditReferences(wardReturn).Order(StringComparer.Ordinal).SequenceEqual(asked.References.Order(StringComparer.Ordinal)))
        {
            return Error.Rule("approval.stale", standing.State == ReturnRefundState.Refunded
                ? $"Ward return {wardReturn.Number} was handed back already (refund {standing.RefundNumber}), so nothing was paid."
                : $"What ward return {wardReturn.Number} can be refunded changed after this was asked for, so nothing was paid. {standing.Reason}".TrimEnd());
        }

        var paid = await refunds.RefundInCashAsync(
            new ReturnRefundRequest(InpatientPharmacyService.ChargeReturnModule, asked.References, Counter, Fit($"Ward return {wardReturn.Number}: {asked.Reason}", 500),
                approval.RequestedBy, approval.RequestedByName, asked.Amount),
            ct);
        if (paid.IsFailure)
        {
            return paid.Error!;
        }

        var receipt = paid.Value;
        var outcome = $"Refund {receipt.RefundNumber}: ₹{Money.FormatInr(receipt.Amount)} handed back in cash at the pharmacy counter for ward return {wardReturn.Number} (bill {receipt.BillNumber})";
        audit.Add(new AuditEntry(AuditCategories.Data, "pharmacy.ip_return_refunded",
            Fit($"{outcome}. Asked for by {approval.RequestedByName}, approved and paid by {currentUser.DisplayName ?? currentUser.UserName ?? "Unknown user"}: {asked.Reason}", 1000))
        {
            PatientId = wardReturn.PatientId,
            EntityType = nameof(WardReturn),
            EntityId = wardReturn.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { wardReturn.Number, refund = receipt.RefundNumber, bill = receipt.BillNumber, receipt.Amount, approval = approval.Id, requestedBy = approval.RequestedBy, approvedBy = currentUser.UserId },
        });
        return outcome;
    }

    /// <summary>The ward return's lines that billing holds a credit of (a whole untouched line cancelled on the bill has none).</summary>
    private static IEnumerable<string> CreditReferences(WardReturn wardReturn) =>
        wardReturn.Lines.Where(l => l.ChargeReversal == ChargeReversal.Credited).Select(l => l.Id.ToString());

    private static WardReturnRefundDto Summarize(WardReturn wardReturn, IReadOnlyDictionary<string, ReturnRefundStanding> standings)
    {
        var references = CreditReferences(wardReturn).ToList();
        if (references.Count == 0)
        {
            return new WardReturnRefundDto(ReturnRefundState.OffTheBill, 0m, "It was cancelled off the patient's bill, so nothing was paid for it.", null, null, null);
        }

        var lines = references.Select(r => standings.TryGetValue(r, out var s)
                ? s
                : new ReturnRefundStanding(r, ReturnRefundState.AtTheBillingDesk, 0m, "Billing holds no credit of it; the billing desk settles it.", null, null, null))
            .ToList();
        if (lines.All(s => s.State == ReturnRefundState.Refunded))
        {
            var first = lines.OrderBy(s => s.RefundedAt).First();
            return new WardReturnRefundDto(ReturnRefundState.Refunded, lines.Sum(s => s.Amount), null, first.RefundNumber, first.BillNumber, first.RefundedAt);
        }

        if (lines.All(s => s.State == ReturnRefundState.Refundable))
        {
            // The bill of the return's lines rounds its total to the rupee, and that is what is handed back.
            return new WardReturnRefundDto(ReturnRefundState.Refundable, Math.Round(lines.Sum(s => s.Amount), 0, MidpointRounding.AwayFromZero), null, null, null, null);
        }

        var held = lines.First(s => s.State is not (ReturnRefundState.Refundable or ReturnRefundState.Refunded));
        return new WardReturnRefundDto(held.State, 0m, held.Reason, null, null, null);
    }

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>The cash refund asked for, exactly as it will be paid: the ward return, its credited lines, the amount and why.</summary>
public sealed record IpReturnRefundPayload(Guid IpIssueId, Guid WardReturnId, IReadOnlyList<string> References, decimal Amount, string Reason);

/// <summary>
/// A cash refund at the IP pharmacy counter of medicine the patient paid for and the ward sent back: a pharmacist asks,
/// and the administrator's approval pays it from the till (the framework refuses the one who asked).
/// </summary>
internal sealed class IpReturnRefundApproval(IpReturnRefundService refunds) : IApprovalAction
{
    public string Kind => IpReturnRefundService.Kind;

    public string Title => "Cash refund of returned IP medicine";

    public string ApprovePermission => PharmacyPermissions.IpReturnRefundApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => refunds.ApprovedAsync(request, ct);
}
