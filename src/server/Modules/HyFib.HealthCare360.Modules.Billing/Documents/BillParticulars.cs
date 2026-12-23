using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.Modules.Billing.Documents;

/// <summary>
/// What the A4 bill prints besides its <see cref="BillDetail"/>: who the patient is and which visit or stay the bill is of,
/// who billed it, and, on an IP final bill, the account of the whole stay. Read only when the bill is printed; nothing here
/// changes an amount of the bill.
/// </summary>
internal sealed record BillParticulars
{
    /// <summary>The patient's age on the day of the bill, so that a reprint says the same.</summary>
    public string? Age { get; init; }

    public Gender? Gender { get; init; }

    /// <summary>The patient's mobile number, on a bill of a stay.</summary>
    public string? Mobile { get; init; }

    /// <summary>The OP visit's number, on an OP bill. A bill of a stay has the stay's number instead: the UHID is the patient's main number on both.</summary>
    public string? OpNumber { get; init; }

    /// <summary>The visit's doctor, or the stay's consultant.</summary>
    public string? Doctor { get; init; }

    /// <summary>Who finalized the bill.</summary>
    public string? BilledBy { get; init; }

    public BillStay? Stay { get; init; }

    /// <summary>The whole stay's bills, advances and balance: on an IP final bill only.</summary>
    public StayAccount? Account { get; init; }
}

/// <summary>The stay a bill is of: its number, when it began and ended, the consultant's department, the beds in order, and the operations done.</summary>
/// <param name="DischargeAdvisedAt">When the discharge began. The final bill is usually printed after it and before the patient leaves.</param>
internal sealed record BillStay(
    string AdmissionNumber,
    DateTimeOffset AdmittedAt,
    DateTimeOffset? DischargeAdvisedAt,
    DateTimeOffset? DischargedAt,
    string? Department,
    IReadOnlyList<string> Beds,
    IReadOnlyList<string> Procedures);

/// <summary>One bill of a stay in its account: an interim bill, or the final bill itself.</summary>
internal sealed record StayBill(
    Guid Id,
    string? Number,
    DateTimeOffset Date,
    bool IsFinal,
    DateOnly? From,
    DateOnly? To,
    decimal Net,
    decimal Payer,
    decimal Patient,
    decimal Debits,
    decimal Credits,
    decimal Paid,
    decimal Refunded);

/// <summary>An advance taken for the stay, less what a reversal took back from it.</summary>
internal sealed record StayAdvance(string ReceiptNumber, DateTimeOffset ReceivedAt, string Modes, decimal Amount);

/// <summary>
/// The account of a whole stay as its final bill prints it: every bill of the stay that stands, what they come to together,
/// and what is left to pay once the advances and the other payments are taken off. The bills' payments count the advances
/// adjusted against them, so those are taken off once, as advances.
/// </summary>
internal sealed record StayAccount(
    IReadOnlyList<StayBill> Bills, IReadOnlyList<StayAdvance> Advances, decimal AdvanceReceived, decimal AdvanceAdjusted, decimal AdvanceRefunded)
{
    /// <summary>What the hospital charged for the stay: the net amounts of its bills.</summary>
    public decimal Charges => Bills.Sum(b => b.Net);

    public decimal PayerShare => Bills.Sum(b => b.Payer);

    public decimal Debits => Bills.Sum(b => b.Debits);

    public decimal Credits => Bills.Sum(b => b.Credits);

    /// <summary>What the patient paid on the bills besides the advances, less what was refunded of it.</summary>
    public decimal OtherPayments => Bills.Sum(b => b.Paid - b.Refunded) - AdvanceAdjusted;

    /// <summary>
    /// What the patient still owes for the stay; negative when the hospital owes the patient. The same as the balances due on
    /// the bills, less the advance not used yet.
    /// </summary>
    public decimal Balance =>
        Bills.Sum(b => b.Patient) + Debits - Credits - (AdvanceReceived - AdvanceRefunded) - OtherPayments;

    /// <summary>The medicines and consumables issued to the ward, among the charges of the stay's bills.</summary>
    public decimal WardMedicines { get; init; }

    /// <summary>
    /// The pharmacy counter's credit bills of the stay still owed (Nana Hospitals, 22 Dec 2026: both kinds of pharmacy, shown
    /// apart). They are the pharmacy's own invoices, so they are in no amount above, and only what is due on them is added.
    /// </summary>
    public IReadOnlyList<CounterCreditBill> PharmacyBills { get; init; } = [];

    public decimal PharmacyDue => PharmacyBills.Sum(b => b.Due);

    /// <summary>
    /// <see cref="Balance"/> with the pharmacy's credit bills: all the family has to pay, or gets back. It is settled at two
    /// counters: <see cref="Balance"/> at billing and <see cref="PharmacyDue"/> at the pharmacy. The advance pays the hospital's
    /// bills only and what is left of it is refunded (<c>IpBillingService.SettleAsync</c>), so it never lowers what the
    /// pharmacy is owed: a family can be due a refund at the one and a payment at the other.
    /// </summary>
    public decimal BalanceWithPharmacy => Balance + PharmacyDue;

    /// <summary>The family gets money back at billing while the pharmacy's credit bills are still to be paid.</summary>
    public bool RefundBesidePharmacyDue => Balance < 0 && PharmacyDue > 0;
}

/// <summary>Reads what a printed bill says of its patient, visit and stay (<see cref="BillParticulars"/>).</summary>
internal sealed class BillParticularsSource(
    HospitalDbContext db, IStayDetailsSource stays, IStayOperationsSource operations, ICounterCreditSource credits)
{
    public async Task<BillParticulars> LoadAsync(BillDetail bill, CancellationToken cancellationToken)
    {
        var patient = await db.Set<Patient>().AsNoTracking().Where(p => p.Id == bill.PatientId)
            .Select(p => new { p.Gender, p.DateOfBirth, p.Phone })
            .FirstOrDefaultAsync(cancellationToken);
        var billedOn = BillingTime.LocalDate(bill.FinalizedAt ?? bill.CreatedAt);
        var finalizedBy = await db.Set<Bill>().AsNoTracking().Where(b => b.Id == bill.Id).Select(b => b.FinalizedBy).FirstOrDefaultAsync(cancellationToken);
        var particulars = new BillParticulars
        {
            Age = patient?.DateOfBirth is { } born && born <= billedOn ? Age.Format(born, billedOn) : null,
            Gender = patient?.Gender,
            BilledBy = finalizedBy is { } user
                ? await db.Set<User>().AsNoTracking().IgnoreQueryFilters().Where(u => u.Id == user).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken)
                : null,
        };

        if (bill.Type == BillType.InPatient)
        {
            return bill.IpAccountId is { } accountId
                ? await StayAsync(particulars with { Mobile = patient?.Phone }, bill, accountId, cancellationToken)
                : particulars;
        }

        var visit = bill.VisitId is { } visitId
            ? await db.Set<Visit>().AsNoTracking().Where(v => v.Id == visitId).Select(v => new { v.VisitNumber, v.PractitionerId }).FirstOrDefaultAsync(cancellationToken)
            : null;
        return particulars with
        {
            OpNumber = visit?.VisitNumber,
            Doctor = (await DoctorAsync(db, visit?.PractitionerId, cancellationToken)).Name,
        };
    }

    private async Task<BillParticulars> StayAsync(BillParticulars particulars, BillDetail bill, Guid accountId, CancellationToken ct)
    {
        var account = await db.Set<IpAccount>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
        {
            return particulars;
        }

        var stay = await stays.FindAsync(account.AdmissionId, null, ct);
        var (doctor, department) = await DoctorAsync(db, account.AttendingPractitionerId, ct);
        var done = await operations.CompletedAsync(account.AdmissionId, ct);
        return particulars with
        {
            Doctor = doctor,
            Stay = new BillStay(
                account.AdmissionNumber,
                account.AdmittedAt,
                account.DischargeInitiatedAt ?? stay?.DischargeInitiatedAt,
                account.DischargedAt ?? stay?.DischargedAt,
                department,
                [.. (stay?.Beds ?? []).Select(b => string.Join(" · ", new[] { b.Ward, b.Bed }.Where(part => part.Length > 0))).Where(bed => bed.Length > 0)],
                [.. done.Select(o => string.IsNullOrWhiteSpace(o.Side) ? o.Procedure : $"{o.Procedure} ({o.Side.ToLowerInvariant()})").Distinct(StringComparer.OrdinalIgnoreCase)]),
            // A cancelled bill is no part of the stay's account, so its print has none.
            Account = bill.IsFinalBill && bill.Status is not (BillStatus.Cancelled or BillStatus.Refunded)
                ? await AccountAsync(bill, account, ct)
                : null,
        };
    }

    private async Task<StayAccount> AccountAsync(BillDetail bill, IpAccount account, CancellationToken ct)
    {
        var bills = await db.Set<Bill>().AsNoTracking()
            .Where(b => b.IpAccountId == account.Id
                && (b.Id == bill.Id || b.Status == BillStatus.Finalized || b.Status == BillStatus.PartiallyPaid || b.Status == BillStatus.Paid))
            .Select(b => new
            {
                b.Id,
                b.BillNumber,
                b.FinalizedAt,
                b.CreatedAt,
                b.IsFinalBill,
                b.NetAmount,
                b.PayerAmount,
                b.PatientAmount,
                b.DebitAmount,
                b.CreditAmount,
                b.PaidAmount,
                b.RefundedAmount,
                From = b.Lines.Min(l => (DateTimeOffset?)l.ServiceDate),
                To = b.Lines.Max(l => (DateTimeOffset?)l.ServiceDate),
            })
            .ToListAsync(ct);
        var billIds = bills.Select(b => b.Id).ToList();
        var wardLines = await db.Set<BillLine>().AsNoTracking().Where(l => billIds.Contains(l.BillId))
            .GroupBy(l => l.ServiceCode)
            .Select(g => new { ServiceCode = g.Key, Net = g.Sum(l => l.NetAmount) })
            .ToListAsync(ct);
        var receipts = await db.Set<Receipt>().AsNoTracking().Include(r => r.Payments)
            .Where(r => r.IpAccountId == account.Id && r.Purpose == ReceiptPurpose.Deposit)
            .OrderBy(r => r.ReceivedAt)
            .ToListAsync(ct);
        var reversed = await BillQueries.ReversedAsync(db, [.. receipts.Select(r => r.Id)], ct);
        return new StayAccount(
            [
                .. bills.OrderBy(b => b.FinalizedAt ?? b.CreatedAt).ThenBy(b => b.BillNumber).Select(b => new StayBill(
                    b.Id, b.BillNumber, b.FinalizedAt ?? b.CreatedAt, b.IsFinalBill,
                    b.From is { } from ? BillingTime.LocalDate(from) : null, b.To is { } to ? BillingTime.LocalDate(to) : null,
                    b.NetAmount, b.PayerAmount, b.PatientAmount, b.DebitAmount, b.CreditAmount, b.PaidAmount, b.RefundedAmount)),
            ],
            [
                .. receipts.Select(r => new StayAdvance(r.ReceiptNumber, r.ReceivedAt, r.ModeSummary, r.Amount - reversed.GetValueOrDefault(r.Id)))
                    .Where(a => a.Amount > 0),
            ],
            account.DepositReceived,
            account.DepositAdjusted,
            account.DepositRefunded)
        {
            WardMedicines = wardLines.Where(l => BillHeads.IsWardIssue(l.ServiceCode)).Sum(l => l.Net),
            PharmacyBills = await credits.OwedAsync(account.PatientId, account.AdmittedAt, account.DischargedAt, ct),
        };
    }

    private static async Task<(string? Name, string? Department)> DoctorAsync(HospitalDbContext db, Guid? practitionerId, CancellationToken ct)
    {
        if (practitionerId is not { } id)
        {
            return (null, null);
        }

        var doctor = await db.Set<Practitioner>().AsNoTracking().Where(p => p.Id == id)
            .Select(p => new { p.DisplayName, Department = db.Set<Department>().Where(d => d.Id == p.DepartmentId).Select(d => d.Name).FirstOrDefault() })
            .FirstOrDefaultAsync(ct);
        return (doctor?.DisplayName, doctor?.Department);
    }
}
