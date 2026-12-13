using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Numbering;

namespace HyFib.HealthCare360.Modules.Billing.Services;

/// <summary>The credit of returns asked for: the bill, the returns it credits, and the split they were asked with.</summary>
public sealed record ReturnCreditPayload(Guid BillId, string Reason, IReadOnlyList<Guid> ChargeIds, decimal Payer, decimal Patient);

/// <summary>
/// Returns that came back after a bill a payer or a package shared was finalized (<see cref="ReturnCredits"/>): they are
/// kept off any later bill, where the patient would be refunded what the payer or the package paid, and credited on the
/// bill that charged them, which splits the credit as it split the sale. The billing desk asks; an approver, never the
/// same person, issues it (<see cref="ReturnCreditApproval"/>), through the credit-note flow: the patient's share as a
/// credit note to the patient, the payer's share as a payer return credit note (<see cref="CreditNoteKind.PayerReturn"/>),
/// each naming the services that came back with their GST. The returns are then billed on that bill, and leave the stay's
/// or the visit's unbilled services.
/// </summary>
public sealed class ReturnCreditService(
    HospitalDbContext db,
    PayerCoverageService coverage,
    INumberSeries numbers,
    IApprovals approvals,
    IEInvoiceQueue einvoices,
    IAuditLogger audit,
    ICurrentUser currentUser,
    TimeProvider time,
    DoctorFeeService fees,
    PatientAccessGuard guard)
{
    /// <summary>
    /// The returns waiting to be credited on <paramref name="bill"/>: credits of its stay (a final bill) or its visit (an
    /// OP bill), on no bill yet, of what the bill charged (<see cref="ReturnCredits.IsCreditedOn"/>). None unless the bill
    /// is finalized and a payer or a package shared it.
    /// </summary>
    internal static async Task<List<Charge>> PendingAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        if (bill.Status is not (BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid) || !ReturnCredits.CreditedOnTheBill(bill))
        {
            return [];
        }

        var services = bill.Lines.Where(l => l.Quantity > 0m).Select(l => l.ServiceItemId).Distinct().ToList();
        var credits = await OfTheBillsCare(bill, db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]))
            .Where(c => c.Status == ChargeStatus.Unbilled && c.BillId == null && c.Quantity < 0m && services.Contains(c.ServiceItemId))
            .OrderBy(c => c.ServiceDate).ThenBy(c => c.Id)
            .ToListAsync(ct);
        if (credits.Count == 0)
        {
            return credits;
        }

        var elsewhere = await ChargedElsewhereAsync(db, bill, ct);
        var billOf = await BillsOfReturnedAsync(db, credits, ct);
        return credits.Where(c => ReturnCredits.IsCreditedOn(bill, c, elsewhere, billOf)).ToList();
    }

    /// <summary>
    /// For each return that names the charge it returns (<see cref="Charge.ReturnOfChargeId"/>), the bill that holds that
    /// charge (none while it waits for one): which bill charged the returned unit (<see cref="ReturnCredits.IsCreditedOn"/>).
    /// </summary>
    internal static async Task<Dictionary<Guid, Guid?>> BillsOfReturnedAsync(HospitalDbContext db, IEnumerable<Charge> credits, CancellationToken ct)
    {
        var ids = credits.Where(c => c.ReturnOfChargeId is not null).Select(c => c.ReturnOfChargeId!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var held = (await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(c => ids.Contains(c.Id))
                .Select(c => new { c.Id, c.BillId })
                .ToListAsync(ct))
            .ToDictionary(c => c.Id, c => c.BillId);
        foreach (var staged in db.Set<Charge>().Local.Where(c => ids.Contains(c.Id)))
        {
            held[staged.Id] = staged.BillId;
        }

        return held.ToDictionary(h => h.Key, h => h.Value);
    }

    /// <summary>
    /// The discount each return gives back when it goes on a bill other than its sale's (<paramref name="targetBillId"/>), as a
    /// negative line discount (<see cref="BillTotalsCalculator"/>): what its sale had off on the finalized bill that charged the
    /// returned units, its share of the sale line's staff line discount and of that bill's bill discount
    /// (<see cref="ReturnCredits.DiscountGivenBack"/>), as <see cref="ReturnCredits.Split"/> works it out for a bill a payer
    /// shared. Without it the patient is refunded the units' price, more than was paid after a discount. Only returns that name
    /// their charge have one; one of a charge on a draft has none (it goes on that draft, <see cref="ReturnCredits.Place"/>).
    /// </summary>
    internal static async Task<Dictionary<Guid, decimal>> DiscountSharesAsync(
        HospitalDbContext db, Guid targetBillId, IEnumerable<Charge> returns, CancellationToken ct)
    {
        var credits = returns.Where(c => c.IsCredit && c.IsDiscountAllowed && c.ReturnOfChargeId is not null).ToList();
        if (credits.Count == 0)
        {
            return [];
        }

        var billOf = await BillsOfReturnedAsync(db, credits, ct);
        var billIds = billOf.Values.Where(b => b is { } id && id != targetBillId).Select(b => b!.Value).Distinct().ToList();
        if (billIds.Count == 0)
        {
            return [];
        }

        var originals = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Include(b => b.Lines)
            .Where(b => billIds.Contains(b.Id) && (b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid || b.Status == BillStatus.Paid))
            .ToDictionaryAsync(b => b.Id, ct);
        var shares = new Dictionary<Guid, decimal>();
        var returnsOf = new Dictionary<Guid, List<Charge>>();
        foreach (var credit in credits)
        {
            if (billOf.GetValueOrDefault(credit.ReturnOfChargeId!.Value) is not { } billId || !originals.TryGetValue(billId, out var original))
            {
                continue;
            }

            if (!returnsOf.TryGetValue(billId, out var others))
            {
                returnsOf[billId] = others = [.. (await ReturnsOfAsync(db, original, ct)).UnionBy(credits, c => c.Id)];
            }

            var share = ReturnCredits.DiscountGivenBack(original, credit, others);
            if (share < 0m)
            {
                shares[credit.Id] = share;
            }
        }

        return shares;
    }

    /// <summary>
    /// Every return of what <paramref name="sale"/> charged that is not cancelled, wherever it is: a line of the bill itself (it
    /// came back while the bill was a draft), credited on it, on another bill or waiting for one; those this unit of work
    /// tracks as they are now. A sale's discounts are shared out over its returns in turn (<see cref="ReturnCredits.DiscountsReturned"/>).
    /// An older return that names no charge is among them once it is on the bill.
    /// </summary>
    internal static async Task<List<Charge>> ReturnsOfAsync(HospitalDbContext db, Bill sale, CancellationToken ct)
    {
        var charged = sale.Lines.Where(l => l.Quantity > 0m).Select(l => l.ChargeId).ToHashSet();
        var ids = charged.ToList();
        var saved = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => c.Quantity < 0m && (c.BillId == sale.Id || (c.ReturnOfChargeId != null && ids.Contains(c.ReturnOfChargeId.Value))))
            .ToListAsync(ct);
        var tracked = db.Set<Charge>().Local.ToDictionary(c => c.Id);
        return saved.Select(c => tracked.GetValueOrDefault(c.Id) ?? c)
            .Concat(tracked.Values)
            .DistinctBy(c => c.Id)
            .Where(c => c.Quantity < 0m && c.Status != ChargeStatus.Cancelled
                        && (c.BillId == sale.Id || (c.ReturnOfChargeId is { } returned && charged.Contains(returned))))
            .ToList();
    }

    /// <summary>
    /// The returns among <paramref name="named"/>, which name no charge (older data, one the migration could not link), that
    /// by their name return what a finalized interim bill charged (<see cref="ReturnCredits.ReturnsInterimBilled"/>): a finalized
    /// interim bill of the stay charged that service under that name, and nothing else of the stay did. What the database holds
    /// is read, as saved.
    /// </summary>
    internal static async Task<HashSet<Guid>> InterimBilledByNameAsync(HospitalDbContext db, Guid admissionId, IEnumerable<Charge> named, CancellationToken ct)
    {
        var interimBills = db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(b => b.AdmissionId == admissionId && !b.IsFinalBill
                        && (b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid || b.Status == BillStatus.Paid))
            .Select(b => b.Id);
        var charged = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => c.AdmissionId == admissionId && c.Quantity > 0m && c.Status != ChargeStatus.Cancelled)
            .Select(c => new { c.Id, c.ServiceItemId, c.Description, OnInterim = c.BillId != null && interimBills.Contains(c.BillId.Value) })
            .ToListAsync(ct);
        var interimBilled = charged.Where(c => c.OnInterim).Select(c => c.Id).ToHashSet();
        var interimItems = charged.Where(c => c.OnInterim).Select(c => new ChargedItem(c.ServiceItemId, c.Description)).ToHashSet();
        var waiting = charged.Where(c => !c.OnInterim).Select(c => new ChargedItem(c.ServiceItemId, c.Description)).ToHashSet();
        return named.Where(c => ReturnCredits.ReturnsInterimBilled(c, interimBilled, interimItems, waiting)).Select(c => c.Id).ToHashSet();
    }

    /// <summary>
    /// The bills <paramref name="billIds"/> as <see cref="ReturnCredits.Place"/> sees them: a draft or finalized, the final
    /// bill or another. A cancelled bill, or a draft discarded in this unit of work, holds nothing and is left out. Bills
    /// this unit of work tracks are taken as they are now.
    /// </summary>
    internal static async Task<Dictionary<Guid, BillHolder>> HoldersAsync(HospitalDbContext db, IEnumerable<Guid> billIds, CancellationToken ct)
    {
        var ids = billIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var bills = (await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(b => ids.Contains(b.Id))
                .Select(b => new { b.Id, b.Status, b.IsFinalBill })
                .ToListAsync(ct))
            .ToDictionary(b => b.Id, b => (b.Status, b.IsFinalBill, Discarded: false));
        foreach (var tracked in db.ChangeTracker.Entries<Bill>().Where(e => ids.Contains(e.Entity.Id)))
        {
            bills[tracked.Entity.Id] = (tracked.Entity.Status, tracked.Entity.IsFinalBill, tracked.State is EntityState.Deleted or EntityState.Detached);
        }

        return bills.Where(b => !b.Value.Discarded && b.Value.Status is not (BillStatus.Cancelled or BillStatus.Refunded))
            .ToDictionary(b => b.Key, b => new BillHolder(b.Key, b.Value.Status == BillStatus.Draft, b.Value.IsFinalBill));
    }

    /// <summary>
    /// A return on <paramref name="bill"/>, an in-patient draft, that is no longer where it belongs because the charge it
    /// returns has moved since the bill was prepared (<see cref="ReturnCredits.Place"/>): an interim bill holding that charge
    /// was finalized, cancelled or discarded, or the stay has gained a payer or a package that shares its final bill. A return
    /// that names no charge, on the final bill or on the bill of returns where only the name rule put it, is checked by its
    /// name (<see cref="ReturnCredits.PlaceByName"/>). The first such return with where its charge is, for the refusal
    /// (<see cref="ReturnCredits.Refusal"/>); null when every return on the bill is where it belongs. What the database holds
    /// is read, as committed: in the finalizing transaction, once the charges are locked (<see cref="LockReturnedAsync"/>), it
    /// sees what a cancellation of their interim bill saved.
    /// </summary>
    internal static async Task<MisplacedReturn?> MisplacedReturnAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        var returned = bill.Lines.Where(l => l.Quantity < 0m).Select(l => l.ChargeId).ToList();
        if (returned.Count == 0)
        {
            return null;
        }

        var credits = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => returned.Contains(c.Id))
            .OrderBy(c => c.ServiceDate).ThenBy(c => c.Id)
            .ToListAsync(ct);
        var chargedOn = await BillsOfReturnedAsync(db, credits, ct);
        var holders = await HoldersAsync(db, chargedOn.Values.Where(b => b is not null).Select(b => b!.Value), ct);
        var on = new BillHolder(bill.Id, IsDraft: true, bill.IsFinalBill);

        // A payer or a package shares the final bill: a return of what the patient paid on an interim bill is not for it.
        var shared = bill.IsFinalBill && ReturnCredits.CreditedOnTheBill(bill);
        foreach (var credit in credits.Where(c => c.ReturnOfChargeId is { } original && chargedOn.ContainsKey(original)))
        {
            var chargeOn = chargedOn[credit.ReturnOfChargeId!.Value] is { } id && holders.TryGetValue(id, out var holder) ? holder : (BillHolder?)null;
            if (ReturnCredits.Place(on, chargeOn, shared) != ReturnPlace.Stays)
            {
                return new MisplacedReturn(credit.Description, chargeOn, await NamedAsync(db, chargeOn, ct), ByName: false, await PatientInAsync(db, bill, ct),
                    await SelfPayingAsync(db, bill, ct));
            }
        }

        var named = credits.Where(c => c.ReturnOfChargeId is not { } original || !chargedOn.ContainsKey(original)).ToList();
        if (named.Count == 0 || bill.AdmissionId is not { } admissionId || !(bill.IsFinalBill || bill.Notes == IpBillingService.InterimReturnsNote))
        {
            return null;
        }

        var byName = await InterimBilledByNameAsync(db, admissionId, named, ct);
        var moved = named.FirstOrDefault(c => ReturnCredits.PlaceByName(on, byName.Contains(c.Id), shared) != ReturnPlace.Stays);
        return moved is null
            ? null
            : new MisplacedReturn(moved.Description, byName.Contains(moved.Id) ? ReturnCredits.InterimBillByName : null, null, ByName: true, await PatientInAsync(db, bill, ct),
                await SelfPayingAsync(db, bill, ct));
    }

    /// <summary>
    /// A bill as the stay's bills show it to the billing desk, for a refusal: its number once finalized; a draft, which has no
    /// number yet, by its kind and the day it was drafted. None for none.
    /// </summary>
    private static async Task<string?> NamedAsync(HospitalDbContext db, BillHolder? holder, CancellationToken ct)
    {
        if (holder is not { } bill)
        {
            return null;
        }

        var row = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(b => b.Id == bill.BillId)
            .Select(b => new { b.BillNumber, b.CreatedAt })
            .FirstOrDefaultAsync(ct);
        return !bill.IsDraft ? row?.BillNumber
            : bill.IsFinalBill ? "the draft final bill"
            : row is null ? "another draft interim bill"
            : $"the draft interim bill of {BillingTime.LocalDate(row.CreatedAt).ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
    }

    /// <summary>Whether the patient of <paramref name="bill"/>'s stay is still in: the discharge is not initiated, so no final bill is due yet.</summary>
    /// <summary>Whether the stay of <paramref name="bill"/> has neither a payer nor a package, so an interim bill can still be drafted.</summary>
    private static async Task<bool> SelfPayingAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        if (bill.IpAccountId is not { } accountId)
        {
            return true;
        }

        var account = await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId, ct);
        // As drafting an interim bill judges it (IpBillingService): a package, or a third party that pays (BillPayerTerms.HasPayer).
        return account is null
               || (account.PackageId is null
                   && !(account.PayerId is not null && account.PayerType is PayerType.Insurance or PayerType.Corporate or PayerType.GovernmentScheme));
    }

    private static async Task<bool> PatientInAsync(HospitalDbContext db, Bill bill, CancellationToken ct) =>
        bill.IpAccountId is { } accountId
        && await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .AnyAsync(a => a.Id == accountId && a.Status == IpAccountStatus.Open, ct);

    /// <summary>
    /// Locks, until the caller's transaction ends, the rows of the charges <paramref name="bill"/>'s returns return: those they
    /// name, and, for a return that names none, the charges of the stay of the same service, any of which its name may return.
    /// A cancellation of the interim bill that holds them locks them too (<see cref="LockChargesOnAsync"/>), so a finalization
    /// and a cancellation at the same moment cannot both pass their check: the second waits for the first to commit, and its
    /// check then sees what the first saved. Rows are locked in the order of their ids, so two callers never wait on each other.
    /// </summary>
    internal static async Task LockReturnedAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        var returned = bill.Lines.Where(l => l.Quantity < 0m).Select(l => l.ChargeId).ToList();
        var credits = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => returned.Contains(c.Id))
            .Select(c => new { c.ReturnOfChargeId, c.ServiceItemId })
            .ToListAsync(ct);
        var originals = credits.Where(c => c.ReturnOfChargeId is not null).Select(c => c.ReturnOfChargeId!.Value).Distinct().ToArray();
        var services = credits.Where(c => c.ReturnOfChargeId is null).Select(c => c.ServiceItemId).Distinct().ToArray();
        var admissionId = bill.AdmissionId ?? Guid.Empty;
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM billing.charges
            WHERE id = ANY({originals}) OR (admission_id = {admissionId} AND service_item_id = ANY({services}) AND quantity > 0)
            ORDER BY id FOR UPDATE
            """, ct);
    }

    /// <summary>
    /// Locks, until the caller's transaction ends, the rows of the charges on the bill <paramref name="billId"/>, as cancelling
    /// it frees them: a finalization of a bill with a return of one of them waits for the cancellation, or the cancellation
    /// for it (<see cref="LockReturnedAsync"/>). Rows are locked in the order of their ids.
    /// </summary>
    internal static Task LockChargesOnAsync(HospitalDbContext db, Guid billId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM billing.charges WHERE bill_id = {billId} ORDER BY id FOR UPDATE", ct);

    /// <summary>
    /// A return of a charge on <paramref name="bill"/> that another bill has credited (finalized on it): its description and
    /// that bill's number, or null when there is none. Cancelling the bill would free the charge to be billed again, to a
    /// payer the stay has moved onto since, say, while the patient keeps the credit. A return that names no charge (older
    /// data, one the migration could not link) is the bill's by its name: the bill charged that service under that name, and
    /// nothing else of the stay did (<see cref="ReturnCredits.ReturnsInterimBilled"/>). What the database holds is read, as
    /// committed: in the cancelling transaction, once the bill's charges are locked (<see cref="LockChargesOnAsync"/>), it sees
    /// what a finalization of the bill of returns saved.
    /// </summary>
    internal static async Task<(string Description, string? BillNumber)?> CreditedElsewhereAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        var onTheBill = db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(c => c.BillId == bill.Id).Select(c => c.Id);
        var credited = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => c.Quantity < 0m && c.Status == ChargeStatus.Billed && c.BillId != bill.Id && c.ReturnOfChargeId != null
                        && onTheBill.Contains(c.ReturnOfChargeId.Value))
            .Select(c => new { c.Description, c.BillId })
            .FirstOrDefaultAsync(ct);
        var found = credited is null ? null : ((string Description, Guid? BillId)?)(credited.Description, credited.BillId);
        if (found is null && bill.AdmissionId is { } admissionId)
        {
            found = await CreditedElsewhereByNameAsync(db, bill, admissionId, ct);
        }

        if (found is not { } elsewhere)
        {
            return null;
        }

        var number = await db.Set<Bill>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(b => b.Id == elsewhere.BillId)
            .Select(b => b.BillNumber).FirstOrDefaultAsync(ct);
        return (elsewhere.Description, number);
    }

    /// <summary>
    /// A return of the stay that names no charge, credited on a bill other than <paramref name="bill"/>, that is the bill's by
    /// its name (<see cref="ReturnCredits.ReturnsInterimBilled"/>): the bill charged that service under that name, and nothing
    /// else of the stay did. Its description and bill; null when there is none.
    /// </summary>
    private static async Task<(string Description, Guid? BillId)?> CreditedElsewhereByNameAsync(HospitalDbContext db, Bill bill, Guid admissionId, CancellationToken ct)
    {
        var named = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => c.AdmissionId == admissionId && c.Quantity < 0m && c.Status == ChargeStatus.Billed && c.BillId != bill.Id && c.ReturnOfChargeId == null)
            .OrderBy(c => c.ServiceDate).ThenBy(c => c.Id)
            .ToListAsync(ct);
        if (named.Count == 0)
        {
            return null;
        }

        var charged = await db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => c.AdmissionId == admissionId && c.Quantity > 0m && c.Status != ChargeStatus.Cancelled)
            .Select(c => new { c.Id, c.ServiceItemId, c.Description, OnTheBill = c.BillId == bill.Id })
            .ToListAsync(ct);
        var onTheBill = charged.Where(c => c.OnTheBill).Select(c => c.Id).ToHashSet();
        var itemsOnTheBill = charged.Where(c => c.OnTheBill).Select(c => new ChargedItem(c.ServiceItemId, c.Description)).ToHashSet();
        var elsewhere = charged.Where(c => !c.OnTheBill).Select(c => new ChargedItem(c.ServiceItemId, c.Description)).ToHashSet();
        var credited = named.FirstOrDefault(c => ReturnCredits.ReturnsInterimBilled(c, onTheBill, itemsOnTheBill, elsewhere));
        return credited is null ? null : (credited.Description, credited.BillId);
    }

    /// <summary>
    /// What the stay (of a final bill) or the visit (of an OP bill) was charged and <paramref name="bill"/> does not hold:
    /// each service under the name its charge gave it, billed on another bill or waiting for one. A return of one of them
    /// goes with it, not on this bill (<see cref="ReturnCredits.IsCreditedOn"/>).
    /// </summary>
    internal static async Task<List<ChargedItem>> ChargedElsewhereAsync(HospitalDbContext db, Bill bill, CancellationToken ct)
    {
        var charged = await OfTheBillsCare(bill, db.Set<Charge>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]))
            .Where(c => c.Quantity > 0m && c.Status != ChargeStatus.Cancelled && c.BillId != bill.Id)
            .Select(c => new { c.ServiceItemId, c.Description })
            .Distinct()
            .ToListAsync(ct);
        return charged.Select(c => new ChargedItem(c.ServiceItemId, c.Description)).ToList();
    }

    /// <summary>The charges of <paramref name="bill"/>'s stay (a final bill) or visit (an OP bill); none for any other bill.</summary>
    private static IQueryable<Charge> OfTheBillsCare(Bill bill, IQueryable<Charge> charges) =>
        bill.IsFinalBill && bill.AdmissionId is { } admissionId ? charges.Where(c => c.AdmissionId == admissionId)
        : bill.Type == BillType.OutPatient && bill.VisitId is { } visitId ? charges.Where(c => c.AdmissionId == null && c.VisitId == visitId)
        : charges.Where(_ => false);

    /// <summary>
    /// Asks for the returns waiting on a finalized bill to be credited on it. Nothing changes until an approver, someone
    /// other than whoever asks, approves; the approver sees each return and what the payer and the patient get back.
    /// </summary>
    public async Task<Result<ApprovalRequestDto>> RequestAsync(Guid billId, CreditReturnsRequest request, CancellationToken ct)
    {
        var bill = await db.Set<Bill>().AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == billId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), billId);
        }

        var worked = await WorkOutAsync(bill, ct);
        if (worked.IsFailure)
        {
            return worked.Error!;
        }

        var (returns, credit) = worked.Value;
        var details = new List<ApprovalDetail> { new("Bill", bill.BillNumber ?? bill.Id.ToString()) };
        foreach (var (charge, part) in returns.Zip(credit.Returns))
        {
            details.Add(new(Shorten(charge.Description), part.Amount == 0m
                ? "Absorbed by the package: its allowance comes back, and nobody is paid"
                : $"₹{Money.FormatInr(part.Amount)}: the payer's ₹{Money.FormatInr(part.Payer)}, the patient's ₹{Money.FormatInr(part.Patient)}"));
        }

        details.Add(new("Off what the payer owes", $"₹{Money.FormatInr(credit.Payer)}"));
        details.Add(new("Off what the patient owes", $"₹{Money.FormatInr(credit.Patient)}"));
        var payload = new ReturnCreditPayload(bill.Id, request.Reason.Trim(), returns.Select(c => c.Id).ToList(), credit.Payer, credit.Patient);
        return await approvals.RequestAsync(
            ReturnCreditApproval.Key,
            new ApprovalSubject(nameof(Bill), bill.Id, bill.Version, bill.FacilityId, bill.PatientId),
            payload,
            $"Credit of ₹{Money.FormatInr(credit.Amount)} for {Count(returns.Count)} on bill {bill.BillNumber}",
            details,
            request.Reason,
            ct);
    }

    /// <summary>
    /// Issues an approved credit of returns, in the approval's transaction (the approval saves), on the bill as it was asked
    /// against and for the same returns and split; <c>approval.stale</c> otherwise.
    /// </summary>
    internal async Task<Result<string>> IssueApprovedAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<ReturnCreditPayload>(approval.Payload);
        var bill = await db.Set<Bill>().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == asked.BillId, ct);
        if (bill is null)
        {
            return Error.NotFound(nameof(Bill), asked.BillId);
        }

        // The credit changes the patient's account: issued only by an approver who may open the record, as asking was
        // (EHR-07). A refusal leaves the request waiting for one who may.
        var access = await guard.EnsureCanOpenAsync(bill.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!;
        }

        if (bill.Version != approval.SubjectVersion)
        {
            return Stale(bill);
        }

        var worked = await WorkOutAsync(bill, ct);
        if (worked.IsFailure)
        {
            return worked.Error!;
        }

        var (returns, credit) = worked.Value;
        if (!returns.Select(c => c.Id).Order().SequenceEqual(asked.ChargeIds.Order()) || credit.Payer != asked.Payer || credit.Patient != asked.Patient)
        {
            return Stale(bill);
        }

        var timeBarred = BillingTime.Today(time) > GstCreditNotes.LastDay(BillingTime.LocalDate(bill.FinalizedAt ?? bill.CreatedAt));
        var before = await CreditedBeforeAsync(bill, ct);
        var issued = new List<CreditNote>();
        if (credit.Patient > 0m)
        {
            var applied = bill.ApplyCredit(credit.Patient);
            if (applied.IsFailure)
            {
                return applied.Error!;
            }

            issued.Add(await IssueAsync(bill, CreditNoteKind.CreditNote, credit.Patient, credit.Lines.Select(l => (l.BillLineId, l.Patient)), before, asked.Reason,
                approval, timeBarred, ct));
        }

        if (credit.Payer > 0m)
        {
            var applied = bill.ApplyPayerCredit(credit.Payer);
            if (applied.IsFailure)
            {
                return applied.Error!;
            }

            issued.Add(await IssueAsync(bill, CreditNoteKind.PayerReturn, credit.Payer, credit.Lines.Select(l => (l.BillLineId, l.Payer)), before, asked.Reason,
                approval, timeBarred, ct));
        }

        // The returns are billed on the bill that charged them, with nothing left to bill; the bill's version moves, so a
        // second credit asked against the bill as it was is stale.
        foreach (var charge in returns)
        {
            var reserved = charge.ReserveFor(bill.Id);
            if (reserved.IsFailure)
            {
                return reserved.Error!;
            }

            charge.MarkBilled();
        }

        db.Entry(bill).State = EntityState.Modified;

        // What came back comes off the doctors' shares of the lines that charged it, pro rata.
        if (issued.Count > 0)
        {
            await fees.FollowCreditsAsync(bill, ct);
        }

        foreach (var note in issued.Where(n => n.Lines.Count > 0 && !timeBarred && bill.TaxAmount != 0m && bill.PayerId is not null))
        {
            // A credit note on a B2B bill is an e-invoice too (GST rule 48(4)): its IRN is asked for once it is issued.
            await einvoices.QueueAsync(CreditNoteEInvoiceSource.Key, note.Id, note.FacilityId, BillingTime.LocalDate(note.IssuedAt), ct);
        }

        var outcome = issued.Count == 0
            ? $"{Count(returns.Count)} absorbed by the package on bill {bill.BillNumber}: nothing to credit"
            : string.Join(" and ", issued.Select(n => $"{n.Number} (₹{Money.FormatInr(n.Amount)} {(n.Kind == CreditNoteKind.PayerReturn ? "to the payer" : "to the patient")})"));
        audit.Add(new AuditEntry(AuditCategories.Data, "billing.returns.credited",
            Fit($"Returns credited on bill {bill.BillNumber}: {outcome} — {asked.Reason} (asked for by {approval.RequestedByName}, approved by {CheckerName()})", 1000))
        {
            PatientId = bill.PatientId,
            EntityType = nameof(Bill),
            EntityId = bill.Id.ToString(),
            Severity = AuditSeverity.Warning,
            Details = new { asked.ChargeIds, credit.Payer, credit.Patient, notes = issued.Select(n => n.Number).ToList() },
        });
        return outcome;
    }

    /// <summary>
    /// The returns waiting on the bill and what crediting them takes off the payer and the patient, if they can be credited
    /// on it now: the bill finalized and shared by a payer or a package, the patient's share within what the patient owes
    /// on it, and the payer's within what the payer still owes, with no claim of the bill under way.
    /// </summary>
    private async Task<Result<(List<Charge> Returns, ReturnCredit Credit)>> WorkOutAsync(Bill bill, CancellationToken ct)
    {
        if (bill.Status is not (BillStatus.Finalized or BillStatus.PartiallyPaid or BillStatus.Paid))
        {
            return Error.Rule("billing.bill_not_creditable", "Returns are credited on a finalized bill that is not cancelled.");
        }

        if (!ReturnCredits.CreditedOnTheBill(bill))
        {
            return Error.Rule("billing.returns_not_credited_here",
                $"No payer or package shared bill {bill.BillNumber}: a return after it goes on a bill of its own, and the patient is refunded.");
        }

        var returns = await PendingAsync(db, bill, ct);
        if (returns.Count == 0)
        {
            return Error.Rule("billing.no_returns_to_credit", $"No returns wait to be credited on bill {bill.BillNumber}.");
        }

        // Each return gives back what the package absorbed of it, the share of its sale line's staff discount that came with the
        // units (a negative line discount) and its share of the bill discount, each in turn with the bill's other returns, those
        // credited on it before included, so that together they give back no more than the package and the discounts did.
        var ofTheBill = (await ReturnsOfAsync(db, bill, ct)).UnionBy(returns, c => c.Id).ToList();
        var cover = await PackageCoverAsync(bill, [.. ofTheBill.Where(c => bill.Lines.All(l => l.ChargeId != c.Id))], ct);
        var isNonPayable = await coverage.NonPayableMatcherAsync(bill.HasPayer ? bill.PayerId : null, ct);
        var discounts = ReturnCredits.DiscountsReturned(bill, ofTheBill, cover);
        var late = returns.Select(c => new LateReturn(c.Id, c.ServiceItemId, c.Description, c.UnitPrice,
                new BillLineInput(c.GrossAmount, cover.GetValueOrDefault(c.Id), c.DiscountPercent,
                    -discounts.GetValueOrDefault(c.Id).Line, c.IsDiscountAllowed, c.TaxRate, !isNonPayable(c.ServiceItemId, c.Category)),
                discounts.GetValueOrDefault(c.Id).ValueBefore))
            .ToList();
        var split = ReturnCredits.Split(bill, late, await CreditedBeforeAsync(bill, ct));
        if (split.IsFailure)
        {
            return split.Error!;
        }

        var credit = split.Value;
        if (credit.Patient > 0m && bill.CanCredit(credit.Patient) is { IsFailure: true } patient)
        {
            return patient.Error!;
        }

        if (credit.Payer > 0m)
        {
            var claim = await db.Set<InsuranceClaim>().AsNoTracking()
                .Where(c => c.BillId == bill.Id && c.Status != ClaimStatus.Rejected && c.Status != ClaimStatus.Settled)
                .Select(c => c.ClaimNumber)
                .FirstOrDefaultAsync(ct);
            if (claim is not null)
            {
                return Error.Rule("billing.return_claim_open",
                    $"Claim {claim} is under way for the payer's share of bill {bill.BillNumber}, which the returns lower by ₹{Money.FormatInr(credit.Payer)}. " +
                    "Credit them once the insurer has settled or rejected the claim; tell the insurer meanwhile, so it pays for what was used.");
            }

            if (credit.Payer > bill.PayerOutstanding)
            {
                return Error.Rule("billing.payer_credit_exceeds_owed",
                    $"The payer owes ₹{Money.FormatInr(bill.PayerOutstanding)} on bill {bill.BillNumber}, less than its ₹{Money.FormatInr(credit.Payer)} share of what came back. " +
                    "Its claim was settled already: what it paid for the returns is taken up with it through the claim desk.");
            }
        }

        return (returns, credit);
    }

    /// <summary>
    /// What the bill's package gives back of each of its returns after it, <paramref name="late"/> (negative): the stay's
    /// package on a final bill, the bill's own on an OP bill, worked out over the bill's services and all those returns in turn,
    /// those credited on it before included (<see cref="ReturnCredits.PackageCover"/>).
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, decimal>> PackageCoverAsync(Bill bill, IReadOnlyCollection<Charge> late, CancellationToken ct)
    {
        var packageId = bill.PackageId ?? (bill.IsFinalBill && bill.IpAccountId is { } accountId
            ? await db.Set<IpAccount>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Where(a => a.Id == accountId).Select(a => a.PackageId).FirstOrDefaultAsync(ct)
            : null);
        var package = packageId is { } id
            ? await db.Set<Package>().AsNoTracking().Include(p => p.Inclusions).FirstOrDefaultAsync(p => p.Id == id, ct)
            : null;
        return package is null ? new Dictionary<Guid, decimal>() : ReturnCredits.PackageCover(bill, package.Price, package.Rules(), late);
    }

    /// <summary>What earlier credit notes took off each of the bill's lines.</summary>
    private async Task<Dictionary<Guid, decimal>> CreditedBeforeAsync(Bill bill, CancellationToken ct)
    {
        var ids = bill.Lines.Select(l => l.Id).ToList();
        return await db.Set<CreditNoteLine>().AsNoTracking()
            .Where(l => ids.Contains(l.BillLineId))
            .GroupBy(l => l.BillLineId)
            .Select(g => new { g.Key, Amount = g.Sum(l => l.Amount) })
            .ToDictionaryAsync(g => g.Key, g => g.Amount, ct);
    }

    /// <summary>A credit note of the bill for <paramref name="amount"/>, crediting each line its part at the line's own GST.</summary>
    private async Task<CreditNote> IssueAsync(
        Bill bill, CreditNoteKind kind, decimal amount, IEnumerable<(Guid BillLineId, decimal Amount)> lines, Dictionary<Guid, decimal> before, string reason,
        ApprovalRequest approval, bool timeBarred, CancellationToken ct)
    {
        var note = new CreditNote
        {
            FacilityId = bill.FacilityId,
            Number = await numbers.NextAsync(BillingNumberSeries.CreditNote, bill.FacilityId, ct),
            Kind = kind,
            BillId = bill.Id,
            PatientId = bill.PatientId,
            Amount = amount,
            Reason = Fit($"Returned after the bill: {reason}", 300),
            RequestedBy = approval.RequestedBy,
            RequestedByName = approval.RequestedByName,
            IssuedBy = currentUser.UserId,
            IssuedByName = CheckerName(),
            IssuedAt = time.GetUtcNow(),
        };
        foreach (var (lineId, credited) in lines.Where(l => l.Amount > 0m))
        {
            var line = bill.Lines.Single(l => l.Id == lineId);
            note.Credit(line, before.GetValueOrDefault(lineId), credited, bill.IsInterState, timeBarred);
            before[lineId] = before.GetValueOrDefault(lineId) + credited;
        }

        db.Add(note);
        return note;
    }

    private static Error Stale(Bill bill) => Error.Rule("approval.stale",
        $"Bill {bill.BillNumber} or the returns waiting on it changed after this was asked for (a payment, a credit, another return). Ask again, against the bill as it is now.");

    private string CheckerName() => currentUser.DisplayName ?? currentUser.UserName ?? "Unknown user";

    private static string Count(int returns) => returns == 1 ? "1 return" : string.Create(CultureInfo.InvariantCulture, $"{returns} returns");

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..59] + "…";

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>
/// Returns credited on the finalized bill that charged them (<see cref="ReturnCreditService"/>): the billing desk asks, and
/// an approver, never the same person, issues the credit notes, as with any credit note.
/// </summary>
internal sealed class ReturnCreditApproval(ReturnCreditService returns) : IApprovalAction
{
    public const string Key = "billing.return_credit";

    public string Kind => Key;

    public string Title => "Returns credited on a bill";

    public string ApprovePermission => BillingPermissions.RefundsApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => returns.IssueApprovedAsync(request, ct);
}
