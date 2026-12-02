using HyFib.HealthCare360.Modules.Billing.Domain;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>
/// Read-only billing facts for lower modules (<see cref="IBillingStatusProvider"/>): whether an order line is paid
/// (for example "collect the sample once paid"), a patient's outstanding dues, IP discharge clearance, and the stays with
/// an automatic charge refused.
/// </summary>
internal sealed class BillingStatusProvider(HospitalDbContext db, ChargeRefusals refusals) : IBillingStatusProvider
{
    /// <summary>
    /// State of each source line (any source key, for example "supportservices.diet" with "{dietOrderId}:{date}"), in every
    /// facility. Charges posted or cancelled earlier in the caller's unit of work count, so a job that checks and posts in
    /// one pass (a mid-day diet change) never charges the same day twice. The result is keyed by the caller's strings.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, ChargeBillingState>> GetStatesAsync(
        string sourceModule, IReadOnlyCollection<string> sourceReferences, CancellationToken cancellationToken)
    {
        var module = sourceModule.Trim();
        var requested = sourceReferences.Where(r => r is not null).Distinct(StringComparer.Ordinal).ToList();
        var references = requested.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var rows = await (
                from c in db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                where c.SourceModule == module && references.Contains(c.SourceReference)
                join b in db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on c.BillId equals (Guid?)b.Id into bills
                from b in bills.DefaultIfEmpty()
                select new { c.SourceReference, c.Status, BillStatus = b == null ? (BillStatus?)null : b.Status })
            .ToListAsync(cancellationToken);

        var states = rows.ToDictionary(r => r.SourceReference, r => ToState(r.Status, r.BillStatus), StringComparer.Ordinal);
        var wanted = references.ToHashSet(StringComparer.Ordinal);
        foreach (var staged in db.Set<Charge>().Local.Where(c => c.SourceModule == module && wanted.Contains(c.SourceReference)))
        {
            var billStatus = staged.BillId is { } billId
                ? db.Set<Bill>().Local.FirstOrDefault(b => b.Id == billId)?.Status ?? rows.FirstOrDefault(r => r.SourceReference == staged.SourceReference)?.BillStatus
                : null;
            states[staged.SourceReference] = ToState(staged.Status, billStatus);
        }

        return requested.ToDictionary(r => r, r => states.GetValueOrDefault(r.Trim(), ChargeBillingState.NotFound), StringComparer.Ordinal);
    }

    /// <summary>Patient's unpaid share of finalized bills across all facilities of the group (UHIDs are shared).</summary>
    public Task<decimal> GetOutstandingAsync(Guid patientId, CancellationToken cancellationToken) =>
        db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.PatientId == patientId && (b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid))
            .SumAsync(b => b.DueAmount, cancellationToken);

    /// <summary>
    /// What the patient owes in every facility of the group, as the discharge clearance counts it, and whether management approved
    /// leaving with it. Each stay whose account is not closed counts its unbilled services (a final bill not yet finalized included:
    /// a reserved charge is still unbilled) and the patient's due on its bills (<see cref="DischargeClearanceRules.Evaluate"/>);
    /// dues on finalized or part-paid bills of a closed stay and of the outpatient department count too. A stay's approval is its IP
    /// account's "discharge with dues" approval, for no less than the stay owes now (<see cref="AdmissionBillingPosition.ApprovalCoversDues"/>);
    /// an outpatient bill has none, and a stay that still owes without one is not approved.
    /// </summary>
    public async Task<PatientBillStanding> GetBillStandingAsync(Guid patientId, CancellationToken cancellationToken)
    {
        var openStays = await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => a.PatientId == patientId && a.Status != IpAccountStatus.Closed && a.Status != IpAccountStatus.Cancelled)
            .Select(a => a.AdmissionId)
            .ToListAsync(cancellationToken);
        var outstanding = 0m;
        var approved = true;
        foreach (var admissionId in openStays)
        {
            var position = await PositionAsync(db, admissionId, cancellationToken);
            var owed = DischargeClearanceRules.Evaluate(position).Outstanding;
            if (owed > 0)
            {
                outstanding += owed;
                approved &= position.ApprovalCoversDues;
            }
        }

        var due = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(b => b.PatientId == patientId && (b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid) && b.DueAmount > 0
                        && (b.AdmissionId == null || !openStays.Contains(b.AdmissionId.Value)))
            .Select(b => new { b.AdmissionId, b.DueAmount })
            .ToListAsync(cancellationToken);
        if (due.Count > 0)
        {
            var stays = due.Where(d => d.AdmissionId != null).Select(d => d.AdmissionId!.Value).Distinct().ToList();
            var withApproval = await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(a => stays.Contains(a.AdmissionId) && a.DischargeWithDuesApproved)
                .Select(a => a.AdmissionId)
                .ToListAsync(cancellationToken);
            outstanding += due.Sum(d => d.DueAmount);
            approved &= due.All(d => d.AdmissionId is { } id && withApproval.Contains(id));
        }

        return outstanding > 0 ? new PatientBillStanding(Money.Round(outstanding), approved) : new PatientBillStanding(0m, false);
    }

    /// <summary>
    /// Whether the stay may be discharged, as billing sees it. Never while an automatic charge of it stands refused
    /// (<see cref="ChargeRefusals"/>): the day would go unbilled, whatever else clears the stay (its services all on
    /// interim bills, say), as its final bill is not finalized over it.
    /// </summary>
    public async Task<DischargeClearance> GetDischargeClearanceAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        var clearance = DischargeClearanceRules.Evaluate(await PositionAsync(db, admissionId, cancellationToken));
        return await refusals.ForAdmissionAsync(admissionId, cancellationToken) is { Count: > 0 } refused
            ? clearance with { Cleared = false, Reason = ChargeRefusals.FinalBillHeld(refused).Message }
            : clearance;
    }

    public async Task<IReadOnlyList<Guid>> GetStaysWithRefusedChargesAsync(IReadOnlyCollection<string> sourceModules, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceModules);
        var modules = sourceModules.Select(m => m.Trim()).Distinct(StringComparer.Ordinal).ToList();
        return await db.Set<ChargeRefusal>().AsNoTracking()
            .Where(r => r.AdmissionId != null && modules.Contains(r.SourceModule))
            .Select(r => r.AdmissionId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// The last 20 devices charged to the patient, in every facility of the group (UHIDs are shared, and a device implanted
    /// at one hospital may fail at another). An implant is one billed under an implant service (<see cref="ChargeService.ImplantServiceCodes"/>).
    /// </summary>
    public async Task<IReadOnlyList<ChargedDevice>> GetDevicesAsync(Guid patientId, CancellationToken cancellationToken)
    {
        var rows = await db.Set<Charge>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => c.PatientId == patientId && c.Status != ChargeStatus.Cancelled && c.Device != null && c.Quantity > 0)
            .OrderByDescending(c => c.ServiceDate)
            .Take(20)
            .Select(c => new { c.Description, c.Device, c.ServiceCode, c.ServiceDate })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new ChargedDevice(
                r.Description, r.Device!, ChargeService.ImplantServiceCodes.Contains(r.ServiceCode),
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.ServiceDate, HospitalTimeZone.Zone).DateTime)))
            .ToList();
    }

    /// <summary>
    /// Unbilled services, final bill and patient dues of an admission. A charge reserved by a draft bill still counts as
    /// unbilled: only a finalized bill clears a service. Returns of what a final bill a payer or a package shared charged,
    /// come back after it, are not unbilled services: they wait to be credited on that bill (<see cref="ReturnCredits"/>).
    /// With management's approval to discharge with dues, the dues it was given for, which it covers no more than while the
    /// patient is admitted.
    /// </summary>
    internal static async Task<AdmissionBillingPosition> PositionAsync(HospitalDbContext db, Guid admissionId, CancellationToken ct)
    {
        var charges = db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(c => c.AdmissionId == admissionId && c.Status != ChargeStatus.Cancelled);
        var hasCharges = await charges.AnyAsync(ct);
        var unbilled = charges.Where(c => c.Status == ChargeStatus.Unbilled);
        var finalBill = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Include(b => b.Lines)
            .FirstOrDefaultAsync(b => b.AdmissionId == admissionId && b.IsFinalBill && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled
                                      && b.Status != BillStatus.Refunded, ct);
        var returns = finalBill is not null ? await ReturnCreditService.PendingAsync(db, finalBill, ct) : [];
        var returnIds = returns.Select(c => c.Id).ToList();
        unbilled = unbilled.Where(c => !returnIds.Contains(c.Id));
        var unbilledCount = await unbilled.CountAsync(ct);
        var unbilledAmount = await unbilled.SumAsync(c => c.NetAmount, ct);

        var bills = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.AdmissionId == admissionId && b.Status != BillStatus.Draft && b.Status != BillStatus.Cancelled && b.Status != BillStatus.Refunded)
            .Select(b => new { b.IsFinalBill, b.DueAmount })
            .ToListAsync(ct);

        var account = await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(a => a.AdmissionId == admissionId)
            .Select(a => new
            {
                Balance = a.DepositReceived - a.DepositAdjusted - a.DepositRefunded,
                a.DischargeWithDuesApproved,
                a.DischargeApprovedDues,
                Admitted = a.Status == IpAccountStatus.Open || a.Status == IpAccountStatus.DischargeInitiated,
            })
            .FirstOrDefaultAsync(ct);

        // The approval is held to its amount while the patient is admitted, as it is withdrawn only then: once the patient has
        // left it has served its purpose (IpAccount.RecheckDischargeWithDues).
        return new AdmissionBillingPosition(
            unbilledCount, unbilledAmount, hasCharges, bills.Any(b => b.IsFinalBill), bills.Sum(b => b.DueAmount),
            account?.Balance ?? 0m, account?.DischargeWithDuesApproved ?? false, returns.Count, -returns.Sum(c => c.NetAmount),
            account is { DischargeWithDuesApproved: true, Admitted: true } ? account.DischargeApprovedDues : null);
    }

    internal static ChargeBillingState ToState(ChargeStatus status, BillStatus? billStatus) => status switch
    {
        ChargeStatus.Cancelled => ChargeBillingState.Cancelled,
        ChargeStatus.Unbilled => ChargeBillingState.Unbilled,
        _ => billStatus == BillStatus.Paid ? ChargeBillingState.Paid : ChargeBillingState.Billed,
    };
}
