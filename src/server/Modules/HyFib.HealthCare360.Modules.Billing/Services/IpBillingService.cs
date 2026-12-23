using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Billing.Services.EventHandlers;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// In-patient billing (IPB-01..08). The IP account opens on PatientAdmitted, follows bed transfers (room-category
/// pricing), drafts the final bill on DischargeInitiated (package vs actuals, insurance/patient split) and records the
/// discharge. Staff use it for the running bill, interim bills, packages, final settlement with the advance and refund of
/// any excess, and the discharge clearance the ward checks before the patient leaves.
/// </summary>
public sealed class IpBillingService(
    HospitalDbContext db,
    ChargeService charges,
    BillService bills,
    PayerCoverageService coverage,
    ReceiptService receipts,
    RefundService refunds,
    TariffService tariffs,
    StayPlanApprovals stays,
    PackageChoiceApprovals packageChoices,
    INotificationService notifications,
    IAuditLogger audit,
    ICurrentUser currentUser,
    IPayerDirectory payers,
    IOutbox outbox,
    TimeProvider time,
    ILogger<IpBillingService> logger,
    PatientAccessGuard guard,
    ICounterCreditSource credits)
{
    private const string WaitingCode = "approval.already_requested";

    // ------------------------------------------------------------------ admission events
    // These run inside the Inpatient module's SaveChanges (same transaction): they stage changes and never save.

    internal async Task OpenAccountAsync(PatientAdmitted admitted, CancellationToken ct)
    {
        if (await charges.FindAccountAsync(admitted.AdmissionId, ct) is not null)
        {
            return;
        }

        var visit = await db.Set<Visit>().FindAsync([admitted.VisitId], ct);
        var payerId = visit?.PayerId;
        var plan = await tariffs.ResolvePlanAsync(admitted.PayerType, payerId, admitted.FacilityId, ct);
        Guid? policyId = null;
        if (payerId is { } id && admitted.PayerType is PayerType.Insurance or PayerType.Corporate or PayerType.GovernmentScheme)
        {
            var onDate = BillingTime.LocalDate(admitted.AdmittedAt);
            policyId = await db.Set<PatientPolicy>()
                .Where(p => p.PatientId == admitted.PatientId && p.PayerId == id && p.IsActive && p.ValidFrom <= onDate && p.ValidTo >= onDate)
                .OrderByDescending(p => p.ValidTo)
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync(ct);
        }

        var account = IpAccount.Open(admitted, payerId, plan?.Id, policyId);
        db.Add(account);

        // Charges posted for this admission earlier in the same transaction were priced before the account existed.
        var staged = db.ChangeTracker.Entries<Charge>()
            .Where(e => e.State == EntityState.Added && e.Entity.AdmissionId == admitted.AdmissionId)
            .Select(e => e.Entity)
            .ToList();
        foreach (var charge in staged)
        {
            charge.FacilityId = account.FacilityId;
        }

        await charges.RepriceAsync(staged, plan, account.BedServiceItemId, ct);
    }

    internal async Task MoveBedAsync(PatientTransferred transferred, CancellationToken ct)
    {
        var account = await charges.FindAccountAsync(transferred.AdmissionId, ct);
        account?.MoveToBed(transferred.ToBedId, transferred.ToBedServiceItemId);
    }

    internal async Task DischargeInitiatedAsync(DischargeInitiated initiated, CancellationToken ct)
    {
        var account = await charges.FindAccountAsync(initiated.AdmissionId, ct);
        if (account is null)
        {
            return;
        }

        account.MarkDischargeInitiated(initiated.InitiatedAt);
        if (await HasFinalizedFinalBillAsync(account.AdmissionId, ct))
        {
            return;
        }

        var bill = await StageFinalBillAsync(account, ct);

        // Returns of what the patient paid on interim bills wait on a self-pay bill of their own when a payer or a package shares
        // the final bill. Finalized, it leaves the patient a refundable balance: nothing is paid out until a refund is asked
        // for and approved, as for any bill.
        var ofReturns = await RefundDraftAsync(account.AdmissionId, ct) is { Lines.Count: > 0 }
            ? "Returns of services the patient paid on interim bills wait on a bill of returns: finalize it before settling the account. " +
              "It leaves the patient a refundable balance, paid back through a refund request that a second person approves."
            : null;
        if (bill.Lines.Count == 0)
        {
            // Nothing is left for a final bill: the interim bills of a stay billed in parts took every service, or none
            // was charged. An empty bill cannot be finalized, so none is drafted; the advance is settled against the
            // interim bills.
            Discard(bill);
            var charged = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .AnyAsync(c => c.AdmissionId == account.AdmissionId && c.Status != ChargeStatus.Cancelled, ct);
            var next = await HasDraftInterimBillAsync(account.AdmissionId, billOfReturns: false, ct)
                ? "Finalize the draft interim bill, then settle the account."
                : account.DepositBalance > 0 ? $"Settle the advance of ₹{Money.FormatInr(account.DepositBalance)}." : "No advance is held.";
            next = ofReturns is null ? next : $"{ofReturns} {next}";
            await notifications.NotifyPermissionHoldersAsync(
                BillingPermissions.IpManage,
                account.FacilityId,
                "Discharge initiated — nothing left to bill",
                $"Admission {account.AdmissionNumber}: {(charged ? "every service is on an interim bill" : "no service was charged")}, so there is no final bill. {next}",
                $"/billing/ip-accounts/{account.Id}",
                "billing",
                "info",
                ct);
            return;
        }

        await notifications.NotifyPermissionHoldersAsync(
            BillingPermissions.IpManage,
            account.FacilityId,
            "Discharge initiated — final bill drafted",
            $"Admission {account.AdmissionNumber}: the draft final bill (₹{Money.FormatInr(bill.NetAmount)}) is ready for review."
                + (await HasDraftInterimBillAsync(account.AdmissionId, billOfReturns: false, ct) ? " A draft interim bill holds services too: finalize it before settling the account." : string.Empty)
                + (ofReturns is null ? string.Empty : $" {ofReturns}"),
            $"/billing/ip-accounts/{account.Id}",
            "billing",
            "info",
            ct);
    }

    /// <summary>
    /// The discharge was revoked: the account is open again, so the stay is not settled while the patient is in a bed, and
    /// the billing desk is told what becomes of the final bill: a draft waits for the next discharge, and services after
    /// a finalized one go on a supplementary bill.
    /// </summary>
    internal async Task DischargeRevokedAsync(DischargeRevoked revoked, CancellationToken ct)
    {
        var account = await charges.FindAccountAsync(revoked.AdmissionId, ct);
        if (account is not { Status: IpAccountStatus.DischargeInitiated })
        {
            return;
        }

        var approval = new { account.DischargeApprovedBy, account.DischargeApprovalReason, account.DischargeApprovedAt };
        var withdrawn = account.ReopenAfterRevokedDischarge();
        if (withdrawn)
        {
            audit.Add(new AuditEntry(AuditCategories.Data, "billing.discharge_with_dues.withdrawn",
                $"Discharge with dues approval withdrawn for admission {account.AdmissionNumber}: the discharge was revoked")
            {
                PatientId = account.PatientId,
                EntityType = nameof(IpAccount),
                EntityId = account.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = approval,
            });
        }

        var finalBill = await HasFinalizedFinalBillAsync(account.AdmissionId, ct)
            ? "The final bill is finalized already, so services from now on go on a supplementary bill."
            : "A final bill already drafted stays a draft until the next discharge.";
        var dues = withdrawn ? " The approval to discharge with dues is withdrawn: the next discharge needs a new one." : string.Empty;
        await notifications.NotifyPermissionHoldersAsync(
            BillingPermissions.IpManage,
            account.FacilityId,
            "Discharge revoked — the stay goes on",
            $"Admission {account.AdmissionNumber}: the discharge was revoked, so the account is settled once the discharge begins again. {finalBill}{dues}",
            $"/billing/ip-accounts/{account.Id}",
            "billing",
            "info",
            ct);
    }

    internal async Task DischargedAsync(PatientDischarged discharged, CancellationToken ct)
    {
        var account = await charges.FindAccountAsync(discharged.AdmissionId, ct);
        if (account is null)
        {
            return;
        }

        account.MarkDischarged(discharged.DischargedAt, discharged.DischargeType);
        var position = await BillingStatusProvider.PositionAsync(db, discharged.AdmissionId, ct);
        var clearance = DischargeClearanceRules.Evaluate(position);

        // Every service is on a finalized bill (the final bill, or the interim bills that took them all), nothing is due,
        // no advance is held and no return waits to be credited on the final bill.
        if (clearance.Outstanding <= 0 && position.UnbilledCount == 0 && account.DepositBalance <= 0 && position.ReturnsToCreditCount == 0)
        {
            account.Close();
            return;
        }

        if (clearance.Outstanding > 0)
        {
            await notifications.NotifyPermissionHoldersAsync(
                BillingPermissions.IpManage,
                account.FacilityId,
                "Patient discharged with dues",
                $"Admission {account.AdmissionNumber} was discharged with ₹{Money.FormatInr(clearance.Outstanding)} outstanding. {clearance.Reason}",
                $"/billing/ip-accounts/{account.Id}",
                "billing",
                "warning",
                ct);
        }
    }

    // ------------------------------------------------------------------ queries

    public async Task<Result<IpAccountDetail>> DetailAsync(Guid id, CancellationToken ct)
    {
        var a = await db.Set<IpAccount>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        var patient = (await PatientQueries.SummariesAsync(db, [a.PatientId], BillingTime.Today(time), fullContacts: false, ct)).GetValueOrDefault(a.PatientId);
        var payerName = a.PayerId is { } payerId ? await db.Set<Payer>().Where(p => p.Id == payerId).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;
        var planName = a.TariffPlanId is { } planId ? await db.Set<TariffPlan>().Where(p => p.Id == planId).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;
        var doctor = a.AttendingPractitionerId is { } doctorId
            ? await db.Set<Practitioner>().Where(p => p.Id == doctorId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        var bedCode = a.BedServiceItemId is { } bedId ? await db.Set<ServiceItem>().Where(s => s.Id == bedId).Select(s => s.Code).FirstOrDefaultAsync(ct) : null;
        var packageName = a.PackageId is { } packageId ? await db.Set<Package>().Where(p => p.Id == packageId).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;

        return new IpAccountDetail(
            a.Id, a.AdmissionId, a.AdmissionNumber, a.PatientId, patient?.Uhid, patient?.FullName, a.VisitId, a.PayerType, a.PayerId, payerName,
            a.TariffPlanId, planName, a.PolicyId, a.AttendingPractitionerId, doctor, a.BedServiceItemId, bedCode, a.AdmittedAt, a.DischargeInitiatedAt,
            a.DischargedAt, a.Status, a.EstimatedAmount, a.DepositReceived, a.DepositAdjusted, a.DepositRefunded, a.DepositBalance, a.PackageId,
            packageName, a.DischargeWithDuesApproved, a.DischargeApprovalReason, a.Notes, a.Version, await BillFreeTreatment.ReasonAsync(db, a.VisitId, ct),
            (await tariffs.ResolvePlanAsync(a.PayerType, a.PayerId, a.FacilityId, ct))?.Id, a.IsActive ? await stays.PendingAsync(a.Id, ct) : null,
            a.DischargeWithDuesApproved ? a.DischargeApprovedDues : null,
            a.IsActive ? await packageChoices.PendingForStayAsync(a.Id, time.GetUtcNow(), ct) : null,
            a.SurgeryEstimate);
    }

    public async Task<Result<RunningBill>> RunningBillAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        var all = await db.Set<Charge>().AsNoTracking()
            .Where(c => c.AdmissionId == account.AdmissionId && c.Status != ChargeStatus.Cancelled)
            .OrderBy(c => c.ServiceDate)
            .ToListAsync(ct);
        var practitionerIds = all.Where(c => c.PractitionerId is not null).Select(c => c.PractitionerId!.Value).Distinct().ToList();
        var doctors = await db.Set<Practitioner>().Where(p => practitionerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        var paidOnBills = await db.Set<Bill>().AsNoTracking()
            .Where(b => b.AdmissionId == account.AdmissionId && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded)
            .SumAsync(b => b.PaidAmount - b.RefundedAmount, ct);

        var services = all.Where(c => c.SourceModule != ChargeService.PackageSource).ToList();
        var package = await EvaluatePackageAsync(account, services, ct);
        var terms = await coverage.ForAccountAsync(account, ct);
        var free = await BillFreeTreatment.ReasonAsync(db, account.VisitId, ct);
        var estimate = await EstimateAsync(services, package, terms, free is not null, ct);
        var payerName = terms.HasPayer ? await db.Set<Payer>().Where(p => p.Id == terms.PayerId).Select(p => p.Name).FirstOrDefaultAsync(ct) : null;
        var cancelAbove = await charges.CancelApprovalAboveAsync(account.FacilityId, ct);
        var cancelsAsked = await charges.CancellationsAskedAsync(all.Where(c => c.Status == ChargeStatus.Unbilled).Select(c => c.Id).ToList(), ct);

        var heads = BillHeads.Assign([.. all.Select(c => new ClaimLine(c.ServiceCode, c.Category, c.Room, c.ServiceDate))]);

        return new RunningBill(
            account.Id,
            account.AdmissionNumber,
            account.Status,
            all.GroupBy(c => c.Category).OrderBy(g => g.Key)
                .Select(g => new RunningBillCategory(g.Key, g.Count(), g.Sum(c => c.GrossAmount), g.Sum(c => c.DiscountAmount), g.Sum(c => c.TaxAmount), g.Sum(c => c.NetAmount)))
                .ToList(),
            all.GroupBy(c => BillingTime.LocalDate(c.ServiceDate)).OrderBy(g => g.Key)
                .Select(g => new RunningBillDay(g.Key, g.Count(), g.Sum(c => c.NetAmount)))
                .ToList(),
            all.Select((c, i) => new RunningBillLine(
                c.Id, c.ServiceDate, c.ServiceCode, c.Description, c.Category, c.Quantity, c.UnitPrice, c.NetAmount, c.Status, c.BillId,
                c.PractitionerId is { } pid ? doctors.GetValueOrDefault(pid) : null, c.IsCredit, c.Device,
                ChargeService.CancelNeedsApproval(c, cancelAbove), cancelsAsked.TryGetValue(c.Id, out var asked) ? asked : null,
                heads[i])).ToList(),
            GrossTotal: all.Sum(c => c.GrossAmount),
            DiscountTotal: all.Sum(c => c.DiscountAmount),
            TaxTotal: all.Sum(c => c.TaxAmount),
            NetTotal: all.Sum(c => c.NetAmount),
            UnbilledNet: all.Where(c => c.Status == ChargeStatus.Unbilled).Sum(c => c.NetAmount),
            BilledNet: all.Where(c => c.Status == ChargeStatus.Billed).Sum(c => c.NetAmount),
            EstimatedPatientPayable: estimate.PatientAmount,
            PaidOnBills: paidOnBills,
            DepositBalance: account.DepositBalance,
            EstimatedBalance: estimate.PatientAmount - paidOnBills - account.DepositBalance,
            EstimatedAmount: account.EstimatedAmount,
            Package: package?.Status,
            Insurance: terms.HasPayer
                ? new InsuranceEstimate(terms.PayerId, payerName, terms.CoverageLimit, terms.CoPayPercent, estimate.PayerAmount, estimate.PatientAmount,
                    await OtherPolicyNoteAsync(account, terms, ct))
                : null,
            ReturnsNet: all.Where(c => c.IsCredit).Sum(c => c.NetAmount),
            FreeTreatmentReason: free,
            PharmacyCredits: await credits.OwedAsync(account.PatientId, account.AdmittedAt, account.DischargedAt, ct));
    }

    public async Task<Result<PackageStatus?>> PackageStatusAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        var services = await db.Set<Charge>().AsNoTracking()
            .Where(c => c.AdmissionId == account.AdmissionId && c.Status != ChargeStatus.Cancelled && c.SourceModule != ChargeService.PackageSource)
            .ToListAsync(ct);
        return Result<PackageStatus?>.Ok((await EvaluatePackageAsync(account, services, ct))?.Status);
    }

    public async Task<Result<ClearanceDto>> ClearanceAsync(Guid id, CancellationToken ct)
    {
        var admissionId = await db.Set<IpAccount>().Where(a => a.Id == id).Select(a => (Guid?)a.AdmissionId).FirstOrDefaultAsync(ct);
        if (admissionId is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        var position = await BillingStatusProvider.PositionAsync(db, admissionId.Value, ct);
        var clearance = DischargeClearanceRules.Evaluate(position);
        var finalBillId = await db.Set<Bill>()
            .Where(b => b.AdmissionId == admissionId && b.IsFinalBill && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);
        // An approval given for less than the stay has come to owe does not clear it, and may be given again: shown as none.
        return new ClearanceDto(
            clearance.Cleared, clearance.Outstanding, clearance.Reason, position.UnbilledCount, position.UnbilledAmount, position.HasFinalBill,
            position.PatientDue, position.DepositBalance, position.ApprovalCoversDues, position.BilledOnInterimBills,
            position.ReturnsToCreditCount, position.ReturnsToCreditAmount, finalBillId, position.DischargeApprovedDues);
    }

    /// <summary>
    /// When the approval that caps the payer's share is under another policy of the patient with the payer than the stay's
    /// own (a renewal, a second policy), what the running bill says of it; null otherwise.
    /// </summary>
    private async Task<string?> OtherPolicyNoteAsync(IpAccount account, BillPayerTerms terms, CancellationToken ct)
    {
        if (PayerCoverageService.OtherPolicyPreAuth(account.PolicyId, terms) is not { } applied)
        {
            return null;
        }

        var numbers = await db.Set<PatientPolicy>().AsNoTracking().Where(p => p.Id == applied || p.Id == account.PolicyId)
            .ToDictionaryAsync(p => p.Id, p => p.PolicyNumberMasked, ct);
        return $"The payer's approval is under policy {numbers.GetValueOrDefault(applied)}, not the stay's policy {numbers.GetValueOrDefault(account.PolicyId!.Value)}: " +
               "the final bill and its claim name that policy. Change the stay's policy if it is wrong.";
    }

    /// <summary>
    /// Whether the stay has a finalized interim bill: the package would bill on the final bill the services it covers, those
    /// the interim bill billed already among them.
    /// </summary>
    private Task<bool> InterimBilledAsync(Guid admissionId, CancellationToken ct) =>
        db.Set<Bill>().AnyAsync(b => b.AdmissionId == admissionId && !b.IsFinalBill && b.Status != BillStatus.Draft
                                     && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded, ct);

    private static Error InterimBilled(IpAccount account) =>
        Error.Rule("billing.interim_billed",
            $"Admission {account.AdmissionNumber} has a finalized interim bill: a package would bill its services again on the final bill. Cancel the interim bill first, or bill the stay without a package.");

    // ------------------------------------------------------------------ commands

    /// <summary>
    /// Changes a stay's payer, policy and plan, and the estimate given to the patient. A stay is billed on its payer's plan:
    /// the payer terms change at once when the payer stays of the same kind and they put it on that plan, or keep the plan it
    /// has while its payer stays the same. Another kind of payer (a stay moved to staff or charity, whose plans are
    /// concessions nobody verifies, as much as cash converted to cashless) or any other plan (a concession, or a dearer plan)
    /// is asked for, with the payer and policy asked with it, and a second person decides (maker-checker), as for a visit's
    /// payer: the request is returned. The estimate and notes are saved at once.
    /// </summary>
    public async Task<Result<ApprovalRequestDto?>> UpdateAsync(Guid id, UpdateIpAccountRequest request, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        if (!account.IsActive)
        {
            return Error.Rule("billing.ip_account_inactive", "The patient has been discharged; the account's payer can no longer change.");
        }

        db.SetExpectedVersion(account, request.Version);
        if (request.PayerId is { } payerId && !await db.Set<Payer>().AnyAsync(p => p.Id == payerId && p.IsActive, ct))
        {
            return Error.Field("payerId", "Choose an active payer.");
        }

        if (request.TariffPlanId is { } planId && !await db.Set<TariffPlan>().AnyAsync(p => p.Id == planId && p.IsActive, ct))
        {
            return Error.Field("tariffPlanId", "Choose an active tariff plan.");
        }

        if (request.PolicyId is { } policyId
            && !await db.Set<PatientPolicy>().AnyAsync(p => p.Id == policyId && p.PatientId == account.PatientId && p.PayerId == request.PayerId, ct))
        {
            return Error.Field("policyId", "Choose one of this patient's policies with the payer.");
        }

        if (request.RepriceUnbilledCharges && await db.Set<Bill>().AnyAsync(b => b.AdmissionId == account.AdmissionId && b.Status == BillStatus.Draft, ct))
        {
            return Error.Rule("billing.draft_bill_exists", "Discard the admission's draft bill before re-pricing its services.");
        }

        // Only a third party is a payer of the payer master: the patient, staff and charity price on their own plans.
        var askedPayerId = PayerChoice.IsThirdParty(request.PayerType) ? request.PayerId : null;
        var payerPlanId = (await tariffs.ResolvePlanAsync(request.PayerType, askedPayerId, account.FacilityId, ct))?.Id;
        var before = StayPayerTerms.Of(account);
        var asked = new StayPayerTerms(request.PayerType, askedPayerId, request.PolicyId, request.TariffPlanId ?? payerPlanId);

        // Putting the stay on another third party rests on a second person, as at the admission desk (PayerChoice): the
        // patient's policy or membership with it, in date and verified by someone other than whoever recorded it.
        if (PayerChoice.IsThirdParty(asked.PayerType) && (asked.PayerType, asked.PayerId) != (before.PayerType, before.PayerId))
        {
            var standing = askedPayerId is { } newPayerId ? await payers.StandingAsync(account.PatientId, newPayerId, BillingTime.Today(time), ct) : null;
            if (PayerChoice.Refusal(asked.PayerType, askedPayerId, standing) is { } refused)
            {
                return refused;
            }
        }
        var waiting = asked == before ? null : await stays.PendingAsync(account.Id, ct);
        if (waiting is not null && waiting.Asked != asked)
        {
            return Error.Conflict(WaitingCode,
                $"A change to admission {account.AdmissionNumber}'s payer and plan, asked for by {waiting.RequestedBy}, is waiting for approval. Withdraw it in Approvals first, or wait for its decision.");
        }

        account.EstimatedAmount = request.EstimatedAmount;
        account.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (waiting is not null)
        {
            // The same payer and plan are already asked for: they wait as they are.
            await db.SaveChangesAsync(ct);
            return Result<ApprovalRequestDto?>.Ok(null);
        }

        if (!StayPlanApprovals.AtOnce(before, asked, payerPlanId))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.SaveChangesAsync(ct);
            var approval = await stays.AskAsync(account, asked, request.RepriceUnbilledCharges, payerPlanId, request.Reason, ct);
            if (approval.IsFailure)
            {
                return approval.Error!;
            }

            await transaction.CommitAsync(ct);
            return approval.Value;
        }

        account.PayerType = asked.PayerType;
        account.PayerId = asked.PayerId;
        account.PolicyId = asked.PolicyId;
        account.TariffPlanId = asked.TariffPlanId;
        if (request.RepriceUnbilledCharges)
        {
            var plan = await tariffs.FindPlanAsync(account.TariffPlanId, ct);
            var unbilled = await db.Set<Charge>()
                .Where(c => c.AdmissionId == account.AdmissionId && c.Status == ChargeStatus.Unbilled && c.BillId == null)
                .ToListAsync(ct);
            await charges.RepriceAsync(unbilled, plan, null, ct);
        }

        await db.SaveChangesAsync(ct);
        return Result<ApprovalRequestDto?>.Ok(null);
    }

    /// <summary>
    /// Bills the stay at a package, or no longer (<c>null</c>). A package is a concession (the services it covers are billed
    /// at its price), so it is asked for and a second person decides (<see cref="PackageChoiceApprovals"/>): the request is
    /// returned, and nothing changes until it is approved. Taking the package off, which bills every service at its own price
    /// again, is made at once: the old package's charge is cancelled and a draft final bill prepared again.
    /// </summary>
    public async Task<Result<ApprovalRequestDto?>> AssignPackageAsync(Guid id, AssignPackageRequest request, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        db.SetExpectedVersion(account, request.Version);
        var package = request.PackageId is { } packageId ? await StayPackageAsync(account, packageId, ct) : null;
        if (package is { IsFailure: true } refused)
        {
            return refused.Error!;
        }

        if (account.PackageId == request.PackageId)
        {
            return Result<ApprovalRequestDto?>.Ok(null);
        }

        if (package is { Value: { } chosen })
        {
            if (!account.IsActive)
            {
                return Error.Rule("billing.ip_account_inactive", "Packages can be changed only while the patient is admitted.");
            }

            // Asked for on the account as the desk read it: a stale screen is refused rather than asked over.
            if (account.Version != request.Version)
            {
                return Error.ConcurrencyConflict;
            }

            if (await HasFinalizedFinalBillAsync(account.AdmissionId, ct))
            {
                return Error.Rule("billing.final_bill_finalized", $"Admission {account.AdmissionNumber}'s final bill is finalized: a package can no longer price it.");
            }

            if (await InterimBilledAsync(account.AdmissionId, ct))
            {
                return InterimBilled(account);
            }

            // A package is a concession: the approver reads why it is asked for.
            if (request.Reason?.Trim() is not { Length: >= 5 })
            {
                return Error.Rule("billing.package_reason", "Say why the package is asked for, in a few words (at least 5 characters): the approver reads it.");
            }

            var asked = await packageChoices.AskForStayAsync(account, chosen, request.Reason?.Trim(), ct);
            return asked.IsSuccess ? asked.Value : asked.Error!;
        }

        var removed = await StagePackageAsync(account, null, ct);
        if (removed.IsFailure)
        {
            return removed.Error!;
        }

        await db.SaveChangesAsync(ct);
        return Result<ApprovalRequestDto?>.Ok(null);
    }

    /// <summary>
    /// Bills an approved stay at the package asked, in the approval's transaction (the approval saves), if the stay is still
    /// admitted, its final bill not finalized, its package still the one the request replaces, and the package still one
    /// that may price the stay.
    /// </summary>
    internal async Task<Result<string>> PackageApprovedAsync(ApprovalRequest request, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<StayPackagePayload>(request.Payload);
        var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == asked.AccountId, ct);
        if (account is null)
        {
            return Error.Rule("billing.ip_account_gone", "The in-patient account no longer exists, so nothing was set.");
        }

        // The stay's package prices the patient's account: set only by an approver who may open the record, as asking was
        // (EHR-07). A refusal leaves the request waiting for one who may.
        var access = await guard.EnsureCanOpenAsync(account.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        if (!account.IsActive)
        {
            return Error.Rule("billing.ip_account_inactive", "The patient has been discharged; the stay's package can no longer change.");
        }

        if (account.PackageId != asked.Replaced)
        {
            return Error.Rule(TariffApprovals.ChangedCode, $"Admission {account.AdmissionNumber}'s package changed after this was asked for, so nothing was set. Ask again.");
        }

        if (await HasFinalizedFinalBillAsync(account.AdmissionId, ct))
        {
            return Error.Rule("billing.final_bill_finalized", $"Admission {account.AdmissionNumber}'s final bill was finalized after this was asked for, so nothing was set.");
        }

        if (await InterimBilledAsync(account.AdmissionId, ct))
        {
            return Error.Rule("billing.interim_billed", InterimBilled(account).Message + " Nothing was set.");
        }

        var package = await StayPackageAsync(account, asked.PackageId, ct);
        if (package.IsFailure)
        {
            return Error.Rule(package.Error!.Code, package.Error.Message + " Nothing was set.");
        }

        var staged = await StagePackageAsync(account, asked.PackageId, ct);
        if (staged.IsFailure)
        {
            return staged.Error!;
        }

        var words = $"admission {account.AdmissionNumber} billed at package {package.Value.Code} {package.Value.Name} (₹{Money.FormatInr(package.Value.Price)})";
        audit.Add(new AuditEntry(AuditCategories.Data, "billing.ip.package_changed",
            $"{words} (asked for by {request.RequestedByName}, approved by {currentUser.DisplayName ?? currentUser.UserName})")
        {
            EntityType = nameof(IpAccount),
            EntityId = account.Id.ToString(),
            PatientId = account.PatientId,
            Severity = AuditSeverity.Warning,
            Details = new { replaced = asked.Replaced, package = asked.PackageId, package.Value.Price, approval = request.Id, requestedBy = request.RequestedBy },
        });
        return words;
    }

    /// <summary>The package asked for a stay, when it may price it: in use, for admissions, and priced for the stay's plan or any.</summary>
    private async Task<Result<Package>> StayPackageAsync(IpAccount account, Guid packageId, CancellationToken ct)
    {
        var package = await db.Set<Package>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == packageId && p.IsActive, ct);
        if (package is null)
        {
            return Error.Field("packageId", "Choose an active package.");
        }

        if (!package.CanBill(BillType.InPatient))
        {
            return Error.Field("packageId", $"{package.Name} is a package for out-patient visits.");
        }

        // As an out-patient bill takes only a package for its plan or any plan: the plan a package is approved for
        // decides which patients it prices.
        if (package.TariffPlanId is { } planId && planId != account.TariffPlanId)
        {
            return Error.Field("packageId", $"{package.Name} is priced for another tariff plan than this stay's.");
        }

        return package;
    }

    /// <summary>
    /// Puts the stay on <paramref name="packageId"/> (or none): the old package's charge is cancelled and a draft final bill
    /// prepared again. Does not save.
    /// </summary>
    private async Task<Result> StagePackageAsync(IpAccount account, Guid? packageId, CancellationToken ct)
    {
        foreach (var old in await db.Set<Charge>()
                     .Where(c => c.AdmissionId == account.AdmissionId && c.SourceModule == ChargeService.PackageSource && c.Status != ChargeStatus.Cancelled)
                     .ToListAsync(ct))
        {
            var cancelled = await charges.CancelChargeAsync(old, "Package changed", ct);
            if (cancelled.IsFailure)
            {
                return cancelled;
            }
        }

        var assigned = account.AssignPackage(packageId, time.GetUtcNow());
        if (assigned.IsFailure)
        {
            return assigned;
        }

        if (await db.Set<Bill>().AnyAsync(b => b.AdmissionId == account.AdmissionId && b.IsFinalBill && b.Status == BillStatus.Draft, ct))
        {
            await StageFinalBillAsync(account, ct);
        }

        return Result.Success();
    }

    /// <summary>
    /// Interim bill (IPB-05) of the unbilled services up to a date, for self-paying patients during a long stay.
    /// Package and insured/credit admissions are billed once, on the final bill, so their split stays correct.
    /// </summary>
    public async Task<Result<Guid>> CreateInterimBillAsync(Guid id, CreateInterimBillRequest request, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        if (!account.IsActive)
        {
            return Error.Rule("billing.ip_account_inactive", "Interim bills are raised only during the stay.");
        }

        if (account.PackageId is not null)
        {
            return Error.Rule("billing.interim_package", "Package admissions are settled on the final bill.");
        }

        // Nor while a package waits for approval: approved, it bills the services it covers on the final bill.
        if (await packageChoices.WaitingAsync(PackageChoiceApprovals.StayKind, nameof(IpAccount), account.Id, ct))
        {
            return Error.Rule("billing.package_pending",
                "A package for this stay is waiting for approval, and a package stay is billed on its final bill. Wait for its decision, or withdraw it, before raising an interim bill.");
        }

        var terms = await coverage.ForAccountAsync(account, ct);
        if (terms.HasPayer)
        {
            return Error.Rule("billing.interim_insured", "Insured and credit admissions are billed on the final bill; use the running bill meanwhile.");
        }

        var cutoff = BillingTime.StartOfDay((request.UpTo ?? BillingTime.Today(time)).AddDays(1));
        var available = await AvailableChargesAsync(account.AdmissionId, cutoff, ct);
        if (available.Count == 0)
        {
            return Error.Rule("billing.nothing_to_bill", "There are no unbilled services up to that date.");
        }

        var bill = Bill.Draft(account.FacilityId, BillType.InPatient, false, account.PatientId, account.VisitId, account.AdmissionId, account.Id, terms);
        await BillPlaceOfSupply.ApplyAsync(db, bill, ct);
        await BillFreeTreatment.ApplyAsync(db, bill, ct);
        db.Add(bill);
        await bills.AttachAsync(bill, available, ct);
        await db.SaveChangesAsync(ct);
        return bill.Id;
    }

    /// <summary>
    /// Prepares (or refreshes) the draft final bill with every unbilled service, package cover and the payer split.
    /// Once the final bill is finalized, late services go on a supplementary bill for the patient. Late returns go there
    /// too after a self-paying final bill, and are refunded to the patient; after a final bill a payer or a package
    /// shared they are credited on the final bill instead (<see cref="ReturnCredits"/>), which knows what the payer and the
    /// package paid of them, and never go on the supplementary bill. A return follows the charge it returns as that charge
    /// stands each time the bill is prepared (<see cref="PlaceReturnsAsync"/>): with it while it is on a draft or waits, and,
    /// once it is on a finalized interim bill, to the patient: before the final bill, on a self-pay bill of its own when a payer
    /// or a package shares the final bill and on the self-paying final bill otherwise; after it, on the supplementary bill.
    /// When the returns are all there is to bill, the draft that holds them is the bill this returns.
    /// </summary>
    public async Task<Result<Guid>> PrepareFinalBillAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        // A closed stay takes no new services; but medicine returned from the ward after its final bill was settled is still
        // the patient's to get back, and would otherwise wait for a bill for ever: its supplementary bill of returns is prepared.
        if (account.Status == IpAccountStatus.Closed && !await OnlyLateReturnsAsync(account, ct))
        {
            return Error.Rule("billing.ip_account_closed", "This in-patient account is closed.");
        }

        Bill bill;
        if (await FinalizedFinalBillAsync(account.AdmissionId, ct) is { } finalized)
        {
            var placed = await PlaceReturnsAsync(account, null, ct);
            var available = await AvailableChargesAsync(account.AdmissionId, null, ct);
            var late = available.Any(c => c.IsCredit)
                ? ReturnCredits.ForNewBill(
                    finalized, available, await ReturnCreditService.ChargedElsewhereAsync(db, finalized, ct), await ReturnCreditService.BillsOfReturnedAsync(db, available, ct))
                : available;
            if (late.Count == 0)
            {
                // A return went with its service onto a draft (its interim bill was cancelled since, say): that is the bill now.
                if (placed is { Moved: true, On: { } draft })
                {
                    await db.SaveChangesAsync(ct);
                    return draft.Id;
                }

                return available.Count == 0
                    ? Error.Rule("billing.nothing_to_bill", "The final bill is finalized and there are no new services.")
                    : Error.Rule("billing.returns_to_credit",
                        $"What came back after final bill {finalized.BillNumber} ({Returns(available)}) was charged on it to the payer or the package: " +
                        "credit it on the final bill (Credit the returns), so the patient gets back only what the patient paid.");
            }

            bill = Bill.Draft(
                account.FacilityId, BillType.InPatient, false, account.PatientId, account.VisitId, account.AdmissionId, account.Id,
                BillPayerTerms.SelfPay(account.PayerType, account.TariffPlanId));
            bill.Notes = "Supplementary bill for services charged after the final bill.";
            await BillPlaceOfSupply.ApplyAsync(db, bill, ct);
            await BillFreeTreatment.ApplyAsync(db, bill, ct);
            db.Add(bill);
            await bills.AttachAsync(bill, late, ct);
        }
        else
        {
            (bill, var returnsOn) = await StageFinalBillAndReturnsAsync(account, ct);
            if (bill.Lines.Count == 0)
            {
                Discard(bill);

                // What came back was all there was: the returns are on a bill of their own (those of items the patient paid on
                // interim bills, a payer or a package sharing the final bill) or on the draft interim bill of the services they
                // return, which is the bill to finalize now.
                if (returnsOn is { Lines.Count: > 0 } refund)
                {
                    await db.SaveChangesAsync(ct);
                    return refund.Id;
                }

                return await db.Set<Charge>().AnyAsync(c => c.AdmissionId == account.AdmissionId && c.Status != ChargeStatus.Cancelled, ct)
                    ? Error.Rule("billing.billed_on_interim_bills",
                        "Every service of this stay is on an interim bill, so a final bill would hold nothing. Finalize any draft interim bill, then settle the advance.")
                    : Error.Rule("billing.nothing_to_bill", "No services have been charged to this admission yet.");
            }
        }

        await db.SaveChangesAsync(ct);
        return bill.Id;
    }

    /// <summary>
    /// Whether all a closed stay has left to bill is returns that came back after its final bill was finalized: no services,
    /// only credits, which go on a supplementary bill and are refunded there.
    /// </summary>
    private async Task<bool> OnlyLateReturnsAsync(IpAccount account, CancellationToken ct)
    {
        if (!await HasFinalizedFinalBillAsync(account.AdmissionId, ct))
        {
            return false;
        }

        var available = await AvailableChargesAsync(account.AdmissionId, null, ct);
        return available.Count > 0 && available.All(c => c.IsCredit);
    }

    /// <summary>
    /// Final settlement (IPB-08): adjusts the advance against the admission's open bills, oldest first; when nothing is
    /// due any more, the unused advance becomes a refund request (approved and paid like any refund). The account is
    /// settled once the discharge has begun, as more services may come until then (a revoked discharge opens it again),
    /// and once every draft interim bill is finalized, as the advance pays finalized bills only. It follows the final bill;
    /// a stay with nothing for a final bill (its interim bills took every service, or none was charged) needs none.
    /// </summary>
    public async Task<Result<SettlementResult>> SettleAsync(Guid id, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        if (account.Status == IpAccountStatus.Open)
        {
            return Error.Rule("billing.discharge_not_initiated",
                "The patient is still in, and more services may come. Settle the account once the discharge has been initiated.");
        }

        if (await HasDraftInterimBillAsync(account.AdmissionId, billOfReturns: true, ct))
        {
            return Error.Rule("billing.interim_bill_draft", "A draft interim bill holds services of this stay. Finalize it before settling the account.");
        }

        var finalBill = await db.Set<Bill>()
            .Where(b => b.AdmissionId == account.AdmissionId && b.IsFinalBill && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded)
            .OrderByDescending(b => b.FinalizedAt)
            .FirstOrDefaultAsync(ct);
        if (finalBill is null && (await BillingStatusProvider.PositionAsync(db, account.AdmissionId, ct)).UnbilledCount > 0)
        {
            return Error.Rule("billing.final_bill_missing", "Finalize the final bill before settling the account.");
        }

        var openBills = await db.Set<Bill>()
            .Where(b => b.AdmissionId == account.AdmissionId && (b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid))
            .OrderBy(b => b.FinalizedAt)
            .ToListAsync(ct);

        await using var transaction = await db.BeginOwnedTransactionAsync(ct);
        var pendingRefunds = await refunds.OutstandingForAccountAsync(account.Id, ct);
        var adjusted = 0m;
        foreach (var bill in openBills)
        {
            var amount = Math.Min(bill.DueAmount, account.DepositBalance - pendingRefunds);
            if (amount <= 0)
            {
                break;
            }

            var receipt = await receipts.AdjustAdvanceAsync(bill, account, amount, ct);
            if (receipt.IsFailure)
            {
                return receipt.Error!;
            }

            adjusted += amount;
        }

        var remainingDue = openBills.Sum(b => b.DueAmount);
        var excess = account.DepositBalance - pendingRefunds;
        Refund? refund = null;
        if (remainingDue == 0 && excess > 0)
        {
            refund = await refunds.StageRequestAsync(
                account.FacilityId, RefundPurpose.Deposit, account.PatientId, null, account.Id, excess,
                $"Unused advance after final settlement of admission {account.AdmissionNumber}", ct);
        }

        if (remainingDue == 0 && excess <= 0)
        {
            account.Close();
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new SettlementResult(finalBill?.Id, adjusted, remainingDue, refund?.Id, refund?.Amount ?? 0m);
    }

    public async Task<Result> ApproveDischargeWithDuesAsync(Guid id, string reason, uint version, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
        {
            return Error.NotFound(nameof(IpAccount), id);
        }

        if (currentUser.UserId is not { } approverId)
        {
            return BillingDb.SignInRequired;
        }

        // Made on the account as the approver read it: a discharge revoked since withdrew any approval, and one made from
        // the screen as it was then is refused (409) rather than carried, unseen, to the next discharge. It covers the dues
        // as they are now: grown past them later, it is withdrawn (RecheckDischargeApprovalAsync).
        db.SetExpectedVersion(account, version);
        var dues = DischargeClearanceRules.Evaluate(await BillingStatusProvider.PositionAsync(db, account.AdmissionId, ct)).Outstanding;
        var approved = account.ApproveDischargeWithDues(approverId, reason, dues, time.GetUtcNow());
        if (approved.IsFailure)
        {
            return approved;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "billing.discharge_with_dues.approved",
            $"Discharge with dues approved for admission {account.AdmissionNumber}, for ₹{Money.FormatInr(dues)} due: {reason.Trim()}")
        {
            PatientId = account.PatientId,
            EntityType = nameof(IpAccount),
            EntityId = account.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { dues },
        });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// The stay's charges changed while management's approval to discharge it with dues stood (<see cref="StayChargesChanged"/>),
    /// and that unit of work has committed: the approval is checked against what the stay owes now, as the clearance counts
    /// it (<see cref="AdmissionBillingPosition.Outstanding"/>, the one measure the approval's amount and the clearance use too).
    /// More than it was given for withdraws it, audited, and the IP desk's notice is queued in the same unit of work, so it
    /// goes out once the withdrawal has committed and never for one rolled back; a charge reversed and charged again for
    /// less, or a final bill drafted with the stay's package, leaves it. Runs after the commit (the outbox), in a unit of work
    /// of its own; an approval made or withdrawn meanwhile is judged as it is then.
    /// </summary>
    internal async Task RecheckDischargeApprovalAsync(Guid accountId, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is not { DischargeWithDuesApproved: true, IsActive: true, DischargeApprovedDues: { } covered })
        {
            return;
        }

        var dues = DischargeClearanceRules.Evaluate(await BillingStatusProvider.PositionAsync(db, account.AdmissionId, ct)).Outstanding;
        var approval = new { account.DischargeApprovedBy, account.DischargeApprovalReason, account.DischargeApprovedAt, covered };
        if (!account.RecheckDischargeWithDues(dues))
        {
            return;
        }

        audit.Add(new AuditEntry(AuditCategories.Data, "billing.discharge_with_dues.withdrawn",
            $"Discharge with dues approval withdrawn: admission {account.AdmissionNumber} owes ₹{Money.FormatInr(dues)}, more than the ₹{Money.FormatInr(covered)} it was approved for")
        {
            PatientId = account.PatientId,
            EntityType = nameof(IpAccount),
            EntityId = account.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { approval, dues },
        });
        outbox.Enqueue(
            DischargeApprovalWithdrawnNoticeHandler.Type,
            new DischargeApprovalWithdrawnNotice(account.FacilityId, account.Id, account.AdmissionNumber, dues, covered),
            account.FacilityId);
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Creates or refreshes the draft final bill (does not save; safe inside an event handler).</summary>
    internal async Task<Bill> StageFinalBillAsync(IpAccount account, CancellationToken ct) => (await StageFinalBillAndReturnsAsync(account, ct)).Final;

    /// <summary>
    /// Creates or refreshes the draft final bill, placing the stay's returns first (<see cref="PlaceReturnsAsync"/>); with the
    /// draft other than the final bill that holds returns now, if any (a bill of returns, or the draft interim bill of the
    /// services they return). Does not save.
    /// </summary>
    private async Task<(Bill Final, Bill? ReturnsOn)> StageFinalBillAndReturnsAsync(IpAccount account, CancellationToken ct)
    {
        var bill = db.Set<Bill>().Local.FirstOrDefault(b => b.AdmissionId == account.AdmissionId && b.IsFinalBill && b.Status == BillStatus.Draft)
            ?? await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(b => b.Lines)
                .FirstOrDefaultAsync(b => b.AdmissionId == account.AdmissionId && b.IsFinalBill && b.Status == BillStatus.Draft, ct);
        var terms = await coverage.ForAccountAsync(account, ct);
        if (bill is null)
        {
            bill = Bill.Draft(account.FacilityId, BillType.InPatient, true, account.PatientId, account.VisitId, account.AdmissionId, account.Id, terms);
            db.Add(bill);
        }
        else
        {
            var lines = db.Entry(bill).Collection(b => b.Lines);
            if (!lines.IsLoaded && db.Entry(bill).State != EntityState.Added)
            {
                await lines.LoadAsync(ct);
            }

            // The payer may have changed since the draft was made (for example cash converted to cashless).
            bill.ApplyPayerTerms(terms);
            var isNonPayable = await coverage.NonPayableMatcherAsync(bill.HasPayer ? bill.PayerId : null, ct);
            foreach (var line in bill.Lines)
            {
                line.IsPayerPayable = !isNonPayable(line.ServiceItemId, line.Category);
            }
        }

        await BillPlaceOfSupply.ApplyAsync(db, bill, ct);
        await BillFreeTreatment.ApplyAsync(db, bill, ct);
        var packageCharge = await StagePackageChargeAsync(account, ct);
        var placed = await PlaceReturnsAsync(account, bill, ct);
        await bills.AttachAsync(bill, await AvailableChargesAsync(account.AdmissionId, null, ct), ct);
        await ApplyPackageAsync(bill, account, packageCharge, ct);
        return (bill, placed.On);
    }

    /// <summary>What a draft self-pay bill of returns of items an interim bill charged says of itself.</summary>
    internal const string InterimReturnsNote = "Returns of services charged on an interim bill: credited to the patient, who paid them there.";

    /// <summary>
    /// Puts each return of the stay that is on no finalized bill where it belongs, as the charge it returns stands now
    /// (<see cref="ReturnCredits.Place"/>), before the final bill takes the stay's unbilled services:
    /// <list type="bullet">
    /// <item>while that charge is on a draft, the return goes on that draft and reduces it (a draft interim bill, as a whole
    /// line that comes back is cancelled off it); while it waits for a bill, the return waits with it and the final bill
    /// takes both;</item>
    /// <item>once it is on a finalized interim bill, which the patient paid whatever payer or package the stay has since, the
    /// return is the patient's. When a payer or a package shares the final bill, it goes on a self-pay draft bill of its own
    /// (<see cref="InterimReturnsNote"/>), which the billing desk finalizes as any other: the final bill's payer share and
    /// package cover never take it, and the patient is left a refundable balance there, paid back through a refund request.
    /// A self-paying stay's final bill takes it instead, with the discount its sale had, so the patient pays that bill less
    /// what came back; should the stay gain a payer or a package later, the return goes to the bill of its own then.</item>
    /// </list>
    /// Every time the final bill is prepared, each such return is placed again, so one whose interim bill was cancelled or
    /// discarded since follows its charge to the bill that takes it now, and a bill of returns left with none is discarded.
    /// <paramref name="finalDraft"/> is the draft final bill, with its payer terms as they are now, or null once the final bill
    /// is finalized (a return of what a finalized interim bill charged then goes on the supplementary bill). A return that names
    /// no charge (older data, one the migration could not link) is placed by its name (<see cref="ReturnCredits.PlaceByName"/>):
    /// waiting, on the draft final bill or on the bill of returns, where only the name rule ever put it. Says which draft other
    /// than the final bill holds returns now, if any, and whether any return moved. Does not save.
    /// </summary>
    private async Task<ReturnsPlaced> PlaceReturnsAsync(IpAccount account, Bill? finalDraft, CancellationToken ct)
    {
        var admissionId = account.AdmissionId;
        var credits = (await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                .Where(c => c.AdmissionId == admissionId && c.Quantity < 0m && c.Status == ChargeStatus.Unbilled)
                .ToListAsync(ct))
            .Concat(db.ChangeTracker.Entries<Charge>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).Where(c => c.AdmissionId == admissionId && c.IsCredit))
            .Where(c => c.Status == ChargeStatus.Unbilled)
            .Distinct()
            .ToList();
        if (credits.Count == 0)
        {
            return new ReturnsPlaced(null, Moved: false);
        }

        var chargedOn = await ReturnCreditService.BillsOfReturnedAsync(db, credits, ct);
        var holders = await ReturnCreditService.HoldersAsync(
            db, credits.Where(c => c.BillId is not null).Select(c => c.BillId!.Value).Concat(chargedOn.Values.Where(b => b is not null).Select(b => b!.Value)), ct);
        BillHolder? On(Guid? billId) => billId is { } id && holders.TryGetValue(id, out var holder) ? holder : null;

        // A payer or a package shares the final bill: a return of what the patient paid on an interim bill is not for it.
        var shared = finalDraft is not null && (finalDraft.HasPayer || account.PackageId is not null);

        // Where each return goes: on a bill of its own, or with its charge (onto the charge's draft, or, the charge waiting
        // for a bill or on the final bill, onto the final bill with it).
        var onItsOwn = new List<Charge>();
        var withItsCharge = new List<(Charge Return, Guid? Draft)>();
        void Follow(Charge credit, BillHolder? chargeOn, ReturnPlace place)
        {
            switch (place)
            {
                case ReturnPlace.WithItsCharge:
                    withItsCharge.Add((credit, chargeOn is { IsDraft: true, IsFinalBill: false } draft ? draft.BillId : null));
                    break;
                case ReturnPlace.OnItsOwn when finalDraft is not null:
                    onItsOwn.Add(credit);
                    break;
            }
        }

        foreach (var credit in credits.Where(c => c.ReturnOfChargeId is { } original && chargedOn.ContainsKey(original)))
        {
            var chargeOn = On(chargedOn[credit.ReturnOfChargeId!.Value]);
            Follow(credit, chargeOn, ReturnCredits.Place(On(credit.BillId), chargeOn, shared));
        }

        // A return that names no charge is placed by its name where only the name rule ever put it: waiting, on the draft final
        // bill (as one posted before returns named their charge was), or on the bill of returns. One on another draft stays.
        var unreferenced = credits.Where(c => c.ReturnOfChargeId is not { } original || !chargedOn.ContainsKey(original)).ToList();
        if (unreferenced.Count > 0)
        {
            var refundDraftId = (await RefundDraftAsync(admissionId, ct))?.Id;
            var named = unreferenced.Where(c => c.BillId is null || c.BillId == finalDraft?.Id || c.BillId == refundDraftId).ToList();
            var byName = named.Count > 0 ? await ReturnCreditService.InterimBilledByNameAsync(db, admissionId, named, ct) : [];
            foreach (var credit in named)
            {
                Follow(credit, null, ReturnCredits.PlaceByName(On(credit.BillId), byName.Contains(credit.Id), shared));
            }
        }

        // Each return that moves leaves the draft it is on.
        var emptied = new List<Bill>();
        var released = 0;
        foreach (var credit in onItsOwn.Concat(withItsCharge.Select(w => w.Return)).Where(c => c.BillId is not null))
        {
            if (await DraftWithLinesAsync(credit.BillId!.Value, ct) is { } leaving && leaving.Lines.FirstOrDefault(l => l.ChargeId == credit.Id) is { } line)
            {
                leaving.RemoveLine(line.Id);
                leaving.Recalculate();
                released++;
                if (leaving.Notes == InterimReturnsNote && leaving.Lines.Count == 0 && !emptied.Contains(leaving))
                {
                    emptied.Add(leaving);
                }
            }

            credit.Release();
        }

        // A bill of returns left with none is discarded (it would refund nothing), unless returns go on it again; before any
        // return is put on another bill, as discarding lets go of what the bill held when it was read.
        if (onItsOwn.Count == 0)
        {
            foreach (var empty in emptied)
            {
                if (db.Entry(empty).State == EntityState.Added)
                {
                    db.Entry(empty).State = EntityState.Detached;
                }
                else
                {
                    await bills.StageDiscardAsync(empty, "Its returns went with the services they return, to another bill", ct);
                }
            }
        }

        Bill? returnsOn = null;
        foreach (var group in withItsCharge.Where(w => w.Draft is not null).GroupBy(w => w.Draft!.Value))
        {
            if (await DraftWithLinesAsync(group.Key, ct) is { } draft)
            {
                await bills.AttachAsync(draft, group.Select(w => w.Return).ToList(), ct);
                returnsOn = draft;
            }
        }

        if (onItsOwn.Count > 0)
        {
            var refund = await RefundDraftAsync(admissionId, ct);
            if (refund is null)
            {
                refund = Bill.Draft(
                    account.FacilityId, BillType.InPatient, false, account.PatientId, account.VisitId, admissionId, account.Id,
                    BillPayerTerms.SelfPay(account.PayerType, account.TariffPlanId));
                refund.Notes = InterimReturnsNote;
                await BillPlaceOfSupply.ApplyAsync(db, refund, ct);
                await BillFreeTreatment.ApplyAsync(db, refund, ct);
                db.Add(refund);
            }

            await bills.AttachAsync(refund, onItsOwn, ct);
            return new ReturnsPlaced(refund, Moved: true);
        }

        return new ReturnsPlaced(returnsOn ?? (await RefundDraftAsync(admissionId, ct) is { Lines.Count: > 0 } waiting ? waiting : null), released > 0 || returnsOn is not null);
    }

    /// <summary>
    /// Where <see cref="PlaceReturnsAsync"/> left the stay's returns: the draft other than the final bill that holds returns
    /// (one that took returns now first, else a bill of returns that waits), and whether any moved.
    /// </summary>
    private readonly record struct ReturnsPlaced(Bill? On, bool Moved);

    /// <summary>
    /// The stay's draft bill of returns (<see cref="InterimReturnsNote"/>) with its lines, as this unit of work holds it (one
    /// discarded in it is gone); null when there is none.
    /// </summary>
    private async Task<Bill?> RefundDraftAsync(Guid admissionId, CancellationToken ct)
    {
        var tracked = db.ChangeTracker.Entries<Bill>().FirstOrDefault(e =>
            e.Entity.AdmissionId == admissionId && !e.Entity.IsFinalBill && e.Entity.Status == BillStatus.Draft && e.Entity.Notes == InterimReturnsNote);
        if (tracked is not null)
        {
            return tracked.State == EntityState.Deleted ? null : await DraftWithLinesAsync(tracked.Entity.Id, ct);
        }

        var id = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.AdmissionId == admissionId && !b.IsFinalBill && b.Status == BillStatus.Draft && b.Notes == InterimReturnsNote)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(ct);
        return id is { } refund ? await DraftWithLinesAsync(refund, ct) : null;
    }

    /// <summary>A draft bill of any facility with its lines, as this unit of work holds it; null when it is no draft (or gone).</summary>
    private async Task<Bill?> DraftWithLinesAsync(Guid billId, CancellationToken ct)
    {
        var bill = db.Set<Bill>().Local.FirstOrDefault(b => b.Id == billId)
            ?? await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).FirstOrDefaultAsync(b => b.Id == billId, ct);
        if (bill is not { Status: BillStatus.Draft })
        {
            return null;
        }

        var lines = db.Entry(bill).Collection(b => b.Lines);
        if (!lines.IsLoaded && db.Entry(bill).State != EntityState.Added)
        {
            await lines.LoadAsync(ct);
        }

        return bill;
    }

    /// <summary>
    /// Unbilled, unreserved charges of an admission — including ones staged in this unit of work, and ones a draft let go of
    /// in it (a return placed again, <see cref="PlaceReturnsAsync"/>).
    /// </summary>
    internal async Task<List<Charge>> AvailableChargesAsync(Guid admissionId, DateTimeOffset? before, CancellationToken ct)
    {
        var query = db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => c.AdmissionId == admissionId && c.Status == ChargeStatus.Unbilled && c.BillId == null);
        if (before is { } cutoff)
        {
            query = query.Where(c => c.ServiceDate < cutoff);
        }

        // A charge a draft bill reserved in this unit of work is not saved yet, so the query still finds it: it is not available.
        // One a draft let go of is not saved either, so the query does not find it: it is.
        var available = (await query.OrderBy(c => c.ServiceDate).ToListAsync(ct)).Where(c => c.IsAvailableForBilling).ToList();
        available.AddRange(db.ChangeTracker.Entries<Charge>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .Select(e => e.Entity)
            .Where(c => c.AdmissionId == admissionId && c.IsAvailableForBilling && (before is null || c.ServiceDate < before) && !available.Contains(c)));
        return available;
    }

    internal static string PackageReference(IpAccount account) =>
        $"{account.AdmissionId:N}:{account.PackageId:N}:{(account.PackageAssignedAt ?? account.AdmittedAt).ToUnixTimeSeconds()}";

    /// <summary>Drops a final bill drafted with nothing on it, unless it was saved before: an empty bill cannot be finalized.</summary>
    private void Discard(Bill bill)
    {
        if (db.Entry(bill).State == EntityState.Added)
        {
            db.Entry(bill).State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Whether a draft interim bill holds services of the admission: they are not billed until it is finalized. A draft bill
    /// of returns (<see cref="InterimReturnsNote"/>) counts when <paramref name="billOfReturns"/> is true.
    /// </summary>
    private Task<bool> HasDraftInterimBillAsync(Guid admissionId, bool billOfReturns, CancellationToken ct)
    {
        var drafts = db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.AdmissionId == admissionId && !b.IsFinalBill && b.Status == BillStatus.Draft && (billOfReturns || b.Notes != InterimReturnsNote))
            .Select(b => (Guid?)b.Id);
        return db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .AnyAsync(c => c.AdmissionId == admissionId && c.Status == ChargeStatus.Unbilled && drafts.Contains(c.BillId), ct);
    }

    /// <summary>The stay's finalized final bill (not cancelled) with its lines; null when it has none.</summary>
    private Task<Bill?> FinalizedFinalBillAsync(Guid admissionId, CancellationToken ct) =>
        db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(b => b.Lines).FirstOrDefaultAsync(
            b => b.AdmissionId == admissionId && b.IsFinalBill && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded,
            ct);

    /// <summary>How many returns, and worth how much as charged, for a message: "1 return worth ₹3,000.00".</summary>
    private static string Returns(IReadOnlyCollection<Charge> credits) =>
        $"{(credits.Count == 1 ? "1 return" : $"{credits.Count} returns")} worth ₹{Money.FormatInr(-credits.Sum(c => c.NetAmount))}";

    private Task<bool> HasFinalizedFinalBillAsync(Guid admissionId, CancellationToken ct) =>
        db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(
            b => b.AdmissionId == admissionId && b.IsFinalBill && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded,
            ct);

    private async Task<Charge?> StagePackageChargeAsync(IpAccount account, CancellationToken ct)
    {
        if (account.PackageId is not { } packageId)
        {
            return null;
        }

        var package = await db.Set<Package>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == packageId, ct);
        if (package is null)
        {
            return null;
        }

        var staged = await charges.StageAsync(new ChargeRequest
        {
            PatientId = account.PatientId,
            VisitId = account.VisitId,
            AdmissionId = account.AdmissionId,
            ServiceItemId = package.ServiceItemId,
            UnitPriceOverride = package.Price,
            Description = package.Name,
            SourceModule = ChargeService.PackageSource,
            SourceReference = PackageReference(account),
            PractitionerId = account.AttendingPractitionerId,
            ServiceDate = account.AdmittedAt,
        }, isFreeFollowUp: false, ct);
        if (staged.IsFailure)
        {
            logger.LogWarning("Package charge for admission {AdmissionNumber} was not posted: {Error}", account.AdmissionNumber, staged.Error!.Message);
            return null;
        }

        return staged.Value;
    }

    private async Task ApplyPackageAsync(Bill bill, IpAccount account, Charge? packageCharge, CancellationToken ct)
    {
        var package = account.PackageId is { } id
            ? await db.Set<Package>().AsNoTracking().Include(p => p.Inclusions).FirstOrDefaultAsync(p => p.Id == id, ct)
            : null;
        if (package is null)
        {
            bill.ApplyPackageCoverage(new Dictionary<Guid, decimal>());
            bill.Recalculate();
            return;
        }

        var usages = bill.Lines
            .Where(l => l.ChargeId != packageCharge?.Id && l.Category != ServiceCategory.Package)
            .Select(l => new PackageUsage(l.Id, l.ServiceItemId, l.Category, l.Quantity, l.UnitPrice, l.GrossAmount, l.ServiceDate));
        var outcome = PackageCalculator.Allocate(package.Price, package.Rules(), usages);
        bill.ApplyPackageCoverage(outcome.Lines.ToDictionary(a => a.Key, a => a.Covered));
        bill.Recalculate();
    }

    private async Task<PackageEvaluation?> EvaluatePackageAsync(IpAccount account, IReadOnlyList<Charge> services, CancellationToken ct)
    {
        if (account.PackageId is not { } packageId)
        {
            return null;
        }

        var package = await db.Set<Package>().AsNoTracking().Include(p => p.Inclusions).FirstOrDefaultAsync(p => p.Id == packageId, ct);
        if (package is null)
        {
            return null;
        }

        var taxRate = await db.Set<ServiceItem>().Where(s => s.Id == package.ServiceItemId).Select(s => s.TaxRate).FirstOrDefaultAsync(ct);
        var outcome = PackageCalculator.Allocate(
            package.Price, package.Rules(), services.Select(c => new PackageUsage(c.Id, c.ServiceItemId, c.Category, c.Quantity, c.UnitPrice, c.GrossAmount, c.ServiceDate)));
        var byId = services.ToDictionary(c => c.Id);
        var status = new PackageStatus(
            package.Id, package.Code, package.Name, outcome.PackagePrice, outcome.Actuals, outcome.Covered, outcome.Excess, outcome.Variance,
            outcome.Lines.Select(l => new PackageLineStatus(l.Key, byId[l.Key].ServiceCode, byId[l.Key].Description, l.Covered + l.Excess, l.Covered, l.Excess)).ToList());
        return new PackageEvaluation(package.Price, taxRate, outcome, status);
    }

    /// <summary>
    /// What the stay would cost if billed now (package cover and payer split applied, no staff discounts): nothing, when it
    /// is free of cost by law.
    /// </summary>
    private async Task<BillTotals> EstimateAsync(
        IReadOnlyList<Charge> services, PackageEvaluation? package, BillPayerTerms terms, bool freeTreatment, CancellationToken ct)
    {
        var isNonPayable = await coverage.NonPayableMatcherAsync(terms.HasPayer ? terms.PayerId : null, ct);
        var covered = package?.Outcome.Lines.ToDictionary(l => l.Key, l => l.Covered) ?? new Dictionary<Guid, decimal>();
        var inputs = services
            .Select(c => new BillLineInput(c.GrossAmount, covered.GetValueOrDefault(c.Id), c.DiscountPercent, 0m, c.IsDiscountAllowed, c.TaxRate, !isNonPayable(c.ServiceItemId, c.Category)))
            .ToList();
        if (package is not null)
        {
            inputs.Add(new BillLineInput(package.Price, 0m, 0m, 0m, false, package.TaxRate, true));
        }

        return BillTotalsCalculator.Calculate(inputs, BillDiscountInput.None, new SplitTerms(terms.HasPayer, terms.CoPayPercent, terms.CoverageLimit), freeTreatment);
    }

    private sealed record PackageEvaluation(decimal Price, decimal TaxRate, PackageOutcome Outcome, PackageStatus Status);
}
