using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// A stay's provisional bill for its insurer or TPA (docs/design/insurance-claim-documents.md, section 4; gap G11): the
/// stay's charges at a stated time, computed by the final bill's own code. The final bill is staged in this request's unit of
/// work as the billing desk would prepare it now (<see cref="IpBillingService.StageFinalBillAsync"/>: the payer's terms and
/// non-payable rules, the package, the returns, GST and rounding), read, and thrown away before anything is saved, so for
/// the same stay and time the provisional bill's lines and totals are the final bill's, and neither the running bill nor
/// the draft final bill changes.
/// </summary>
public sealed class ProvisionalBillService(
    HospitalDbContext db,
    IpBillingService ip,
    IStayDetailsSource stays,
    IVerifiedCodingSource coding,
    ICurrentUser currentUser,
    TimeProvider time)
{
    /// <summary>The provisional bill the stay would get now, unnumbered: what the desk checks before sending it.</summary>
    public Task<Result<ProvisionalBillDto>> PreviewAsync(Guid accountId, ProvisionalBillPurpose purpose, CancellationToken ct) =>
        ComputeAsync(accountId, purpose, ct);

    /// <summary>
    /// The provisional bill as it would be now. The final bill is staged on a tracked copy of the account and read, then every
    /// change of this unit of work is thrown away (the draft final bill, if there is one, stays as it was saved), and only then
    /// is the rest read. Call it before anything else of the request is tracked: it clears the change tracker.
    /// </summary>
    internal async Task<Result<ProvisionalBillDto>> ComputeAsync(Guid accountId, ProvisionalBillPurpose purpose, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), accountId);
        }

        if (account.Status is IpAccountStatus.Closed or IpAccountStatus.Cancelled)
        {
            return Error.Rule("billing.ip_account_closed", "This in-patient account is closed: there is nothing more to ask the payer to approve.");
        }

        if (account.PayerType == PayerType.Self || account.PayerId is null)
        {
            return Error.Rule("billing.provisional_bill_no_payer",
                "This stay is self-paying: a provisional bill is for an insurer, TPA or other payer to approve. Print the running bill for the family instead.");
        }

        if (await FinalBillFinalizedAsync(account.AdmissionId, ct))
        {
            return Error.Rule("billing.provisional_bill_after_final_bill",
                "The final bill of this stay is finalized: send the final bill to the payer, not a provisional bill.");
        }

        var asAt = time.GetUtcNow();
        Staged staged;
        try
        {
            var tracked = await db.Set<IpAccount>().FirstAsync(a => a.Id == accountId, ct);
            var final = await ip.StageFinalBillAsync(tracked, ct);
            staged = new Staged(
                final.HasPayer, final.PayerId, final.PolicyId, final.PreAuthorizationId, final.TariffPlanId, final.CoPayPercent,
                [.. final.Lines.OrderBy(l => l.SortOrder).Select(l => BillQueries.LineDto(l, null))],
                await BillQueries.PackageSummaryAsync(db, final, ct),
                new ProvisionalTotals(
                    final.GrossAmount, final.PackageCoveredAmount, final.TariffDiscountAmount, final.LineDiscountAmount, final.BillDiscountAmount,
                    final.TaxAmount, final.RoundOffAmount, final.FreeTreatmentAmount, final.NetAmount, final.PayerAmount, final.PatientAmount,
                    final.CoPayAmount, final.NonPayableAmount, 0m, 0m, 0m, 0m, 0m));
        }
        finally
        {
            db.ChangeTracker.Clear();
        }

        if (!staged.HasPayer || staged.PayerId is not { } payerId)
        {
            return Error.Rule("billing.provisional_bill_no_payer",
                "This stay's payer does not cover it now (its policy is not verified or not valid): there is no one to send a provisional bill to.");
        }

        if (staged.Lines.Count == 0)
        {
            return Error.Rule("billing.nothing_to_bill", "No services of this stay are waiting for the final bill: there is nothing to put on a provisional bill.");
        }

        var lines = await NamedAsync(staged.Lines, ct);
        var provisional = ProvisionalStatement.Lines(lines, await RoomsAsync(lines, ct), await NonPayableReasonsAsync(payerId, ct));
        var preAuth = await PreAuthAsync(account.AdmissionId, staged.PreAuthorizationId, payerId, ct);
        var approvedSoFar = preAuth is { IsApproved: true } ? preAuth.EffectiveApprovedAmount : 0m;
        var (a, b, c, d, e) = ProvisionalStatement.Amounts(provisional, approvedSoFar);
        var earlier = await EarlierAsync(account.Id, ct);
        var patient = (await PatientQueries.SummariesAsync(db, [account.PatientId], BillingTime.Today(time), fullContacts: false, ct))
            .GetValueOrDefault(account.PatientId);
        var stay = await stays.FindAsync(account.AdmissionId, asAt, ct);
        var coded = await coding.FindAsync(account.PatientId, account.AdmissionId, null, ct);

        return new ProvisionalBillDto(
            account.Id,
            account.AdmissionId,
            account.FacilityId,
            await db.Set<Facility>().AsNoTracking().Where(f => f.Id == account.FacilityId).Select(f => f.HfrId).FirstOrDefaultAsync(ct),
            Number: null,
            Sequence: earlier.Count == 0 ? 1 : earlier.Max(p => p.Sequence) + 1,
            purpose,
            asAt,
            new ProvisionalPatient(account.PatientId, patient?.Uhid, patient?.FullName, patient?.Age, patient?.Gender),
            new ProvisionalStay(
                account.AdmissionNumber,
                account.AdmittedAt,
                stay?.AdmissionKind,
                account.DischargeInitiatedAt ?? stay?.DischargeInitiatedAt,
                preAuth?.ExpectedStayDays is { } days ? BillingTime.LocalDate(account.AdmittedAt).AddDays(days) : null,
                stay?.Beds ?? [],
                stay?.Days,
                await PractitionerAsync(account.AttendingPractitionerId, ct),
                coded?.Diagnoses ?? [],
                coded?.Procedures is { Count: > 0 } procedures ? procedures : PreAuthProcedures(preAuth),
                coded?.VerifiedAt,
                coded is null ? preAuth?.DiagnosisCodes : null),
            await CoverAsync(account, staged, payerId, preAuth, approvedSoFar, ct),
            provisional,
            ProvisionalStatement.Heads(provisional),
            staged.Totals with { NetCharges = a, NonPayable = b, Presented = c, ApprovedSoFar = d, FurtherRequested = e },
            ProvisionalStatement.Share(b, c, staged.CoPayPercent, account.DepositBalance),
            staged.Package,
            earlier,
            currentUser.DisplayName ?? currentUser.UserName);
    }

    /// <summary>The provisional bills recorded for the stay, in the order sent.</summary>
    internal async Task<IReadOnlyList<ProvisionalBillSummary>> EarlierAsync(Guid accountId, CancellationToken ct) =>
        [.. (await db.Set<ProvisionalBill>().AsNoTracking().Where(b => b.IpAccountId == accountId).OrderBy(b => b.Sequence).ToListAsync(ct))
            .Select(Summary)];

    internal static ProvisionalBillSummary Summary(ProvisionalBill b) => new(
        b.Id, b.Number, b.Sequence, b.Purpose, b.AsAt, b.NetCharges, b.NonPayable, b.Presented, b.ApprovedSoFar, b.FurtherRequested, b.FileId, b.FileName,
        b.CreatedBy);

    private Task<bool> FinalBillFinalizedAsync(Guid admissionId, CancellationToken ct) =>
        db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(
            b => b.AdmissionId == admissionId && b.IsFinalBill && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded,
            ct);

    // The doctors of the lines, by name, as the bill's own screens name them.
    private async Task<IReadOnlyList<BillLineDto>> NamedAsync(IReadOnlyList<BillLineDto> lines, CancellationToken ct)
    {
        var ids = lines.Where(l => l.PractitionerId is not null).Select(l => l.PractitionerId!.Value).Distinct().ToList();
        var names = await db.Set<Practitioner>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        return [.. lines.Select(l => l.PractitionerId is { } id ? l with { PractitionerName = names.GetValueOrDefault(id) } : l)];
    }

    // Which beds billing charged as critical-care rooms: the claim heads put those, and that day's nursing, under ICU.
    private async Task<IReadOnlyDictionary<Guid, RoomCharge?>> RoomsAsync(IReadOnlyList<BillLineDto> lines, CancellationToken ct)
    {
        var ids = lines.Select(l => l.ChargeId).Distinct().ToList();
        return await db.Set<Charge>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => ids.Contains(c.Id) && c.Room != null)
            .ToDictionaryAsync(c => c.Id, c => c.Room, ct);
    }

    /// <summary>
    /// Why a line the payer's rules exclude is excluded: the note of the rule that excludes it (the rules are those the final
    /// bill applies, <see cref="PayerCoverageService.NonPayableMatcherAsync"/>), the payer's own rule before one for every
    /// payer and a rule for the service before one for its category; a rule with no note says only which list it is on.
    /// </summary>
    private async Task<Func<BillLineDto, string>> NonPayableReasonsAsync(Guid payerId, CancellationToken ct)
    {
        var rules = (await db.Set<NonPayableItem>().AsNoTracking().Where(n => n.PayerId == null || n.PayerId == payerId).ToListAsync(ct))
            .OrderBy(r => r.PayerId is null)
            .ThenBy(r => r.ServiceItemId is null)
            .ToList();
        return line => rules.FirstOrDefault(r => r.Matches(payerId, line.ServiceItemId, line.Category)) switch
        {
            { Notes: { } notes } when !string.IsNullOrWhiteSpace(notes) => notes.Trim(),
            { PayerId: null } => "On the hospital's non-payable list for every payer",
            not null => "On the payer's non-payable list",
            null => "Not payable by the payer",
        };
    }

    /// <summary>
    /// The pre-auth the final bill takes (approved or partly approved); failing one, the stay's newest pre-auth with the payer
    /// that was sent, to show what was asked.
    /// </summary>
    private async Task<PreAuthorization?> PreAuthAsync(Guid admissionId, Guid? preAuthorizationId, Guid payerId, CancellationToken ct)
    {
        var preAuths = db.Set<PreAuthorization>().AsNoTracking().Include(p => p.Enhancements).Include(p => p.Procedures);
        return preAuthorizationId is { } id
            ? await preAuths.FirstOrDefaultAsync(p => p.Id == id, ct)
            : await preAuths
                .Where(p => p.AdmissionId == admissionId && p.PayerId == payerId && p.Status != PreAuthStatus.Draft)
                .OrderByDescending(p => p.SubmittedAt)
                .FirstOrDefaultAsync(ct);
    }

    private async Task<ProvisionalCover> CoverAsync(
        IpAccount account, Staged staged, Guid payerId, PreAuthorization? preAuth, decimal approvedSoFar, CancellationToken ct)
    {
        var policyId = staged.PolicyId ?? preAuth?.PolicyId;
        var policy = policyId is { } id
            ? await db.Set<PatientPolicy>().AsNoTracking().Where(p => p.Id == id)
                .Select(p => new { p.PolicyNumberMasked, p.MemberId, p.SumInsured, p.TpaId }).FirstOrDefaultAsync(ct)
            : null;
        var tpaId = preAuth?.TpaId ?? policy?.TpaId;
        var names = await db.Set<Payer>().AsNoTracking().Where(p => p.Id == payerId || p.Id == tpaId).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var plan = staged.TariffPlanId is { } planId
            ? await db.Set<TariffPlan>().AsNoTracking().Where(p => p.Id == planId).Select(p => p.Name).FirstOrDefaultAsync(ct)
            : null;
        return new ProvisionalCover(
            account.PayerType,
            names.GetValueOrDefault(payerId),
            tpaId is { } tpa ? names.GetValueOrDefault(tpa) : null,
            policy?.PolicyNumberMasked,
            policy?.MemberId,
            policy?.SumInsured,
            staged.CoPayPercent,
            plan,
            preAuth is null
                ? null
                : new ProvisionalPreAuth(
                    preAuth.Id, preAuth.Number, preAuth.Status, preAuth.RequestedAmount, preAuth.SubmittedAt, preAuth.ApprovedAmount, preAuth.ApprovedAt,
                    preAuth.ApprovalReference,
                    [.. preAuth.Enhancements.OrderBy(x => x.RequestedAt).Select(x => new ProvisionalEnhancement(
                        x.RequestedAmount, x.RequestedAt, x.Status, x.ApprovedAmount, x.RespondedAt, x.Reference))],
                    preAuth.FinalApprovedAmount, preAuth.FinalApprovedAt, approvedSoFar));
    }

    private async Task<string?> PractitionerAsync(Guid? id, CancellationToken ct) => id is { } practitionerId
        ? await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == practitionerId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct)
        : null;

    // Before the medical records department verifies the stay's coding, the procedures are the pre-auth's.
    private static IReadOnlyList<CodedEntry> PreAuthProcedures(PreAuthorization? preAuth) => preAuth is null
        ? []
        : [.. preAuth.Procedures.OrderBy(p => p.LineNumber).Select((p, i) => new CodedEntry(p.Code, p.Name, i == 0))];

    /// <summary>The final bill as staged, read before the unit of work is thrown away.</summary>
    private sealed record Staged(
        bool HasPayer,
        Guid? PayerId,
        Guid? PolicyId,
        Guid? PreAuthorizationId,
        Guid? TariffPlanId,
        decimal CoPayPercent,
        IReadOnlyList<BillLineDto> Lines,
        BillPackageSummary? Package,
        ProvisionalTotals Totals);
}
