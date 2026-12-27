using System.Globalization;
using HyFib.HealthCare360.Modules.Billing.Documents;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Inpatient;

/// <summary>
/// /api/v1/billing/ip-advances — the list of IP advances the reception asked for (as their earlier system's): every advance
/// taken in a period, with the patient, the stay, the doctor and the ward, the total, and the same list as a CSV file. It is
/// read by whoever reads receipts or takes advances. Like the other billing lists it names a restricted (VIP) patient by
/// initials to anyone who may not open the record, and each look and each file is recorded as PHI access.
/// </summary>
internal static class IpAdvanceEndpoints
{
    /// <summary>The longest period one file covers.</summary>
    private const int MaxExportDays = 366;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/billing/ip-advances").WithTags("Billing - In-patient")
            .RequireAnyPermission(BillingPermissions.ChargesRead, BillingPermissions.PaymentsCollect, BillingPermissions.Deposits)
            .RequireFeature(FeatureKeys.Billing);
        group.MapGet("/", List);
        group.MapGet("/export", Export);
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query, DateOnly? from, DateOnly? to, HospitalDbContext db, IFieldProtector protector, IStayDetailsSource stays,
        PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var page = query.ToRequest();
        var advances = Matching(db, protector, Period(from, to, time), page.SearchTerm);
        var total = await advances.SumAsync(r => r.Amount, ct);
        var reversed = await db.Set<ReceiptReversal>().Where(x => advances.Select(r => r.Id).Contains(x.ReceiptId)).SumAsync(x => x.Amount, ct);
        var result = await advances.Include(r => r.Payments).OrderByDescending(r => r.ReceivedAt).ThenByDescending(r => r.Id).ToPagedResultAsync(page, ct);
        var items = await ItemsAsync(result.Items, db, stays, guard, ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "ip_advance.listed",
            page.SearchTerm is null ? "Listed IP advances" : $"Searched IP advances for \"{AadhaarCustody.AuditedTerm(page.SearchTerm)}\"")
        {
            Details = new { term = AadhaarCustody.AuditedTerm(page.SearchTerm), from, to, page = page.Page, matched = result.TotalCount, shown = items.Select(i => i.PatientId).Distinct() },
        }, ct);
        return TypedResults.Ok(new IpAdvanceList(items, result.Page, result.PageSize, result.TotalCount, total, reversed));
    }

    private static async Task<IResult> Export(
        string? search, DateOnly? from, DateOnly? to, HospitalDbContext db, IFieldProtector protector, IStayDetailsSource stays,
        PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var period = Period(from, to, time);
        if (period.To.DayNumber - period.From.DayNumber > MaxExportDays)
        {
            return Error.Field("from", "Download at most one year at a time.").ToProblem();
        }

        var advances = await Matching(db, protector, period, string.IsNullOrWhiteSpace(search) ? null : search.Trim())
            .Include(r => r.Payments).OrderBy(r => r.ReceivedAt).ThenBy(r => r.Id).ToListAsync(ct);
        var items = await ItemsAsync(advances, db, stays, guard, ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "ip_advance.exported",
            string.Create(CultureInfo.InvariantCulture, $"IP advance list downloaded ({period.From:yyyy-MM-dd} to {period.To:yyyy-MM-dd}, {items.Count} advances)"))
        {
            Severity = AuditSeverity.Warning,
        }, ct);
        return TypedResults.File(
            IpAdvanceFile.Build(items), "text/csv; charset=utf-8",
            string.Create(CultureInfo.InvariantCulture, $"ip-advances-{period.From:yyyyMMdd}-{period.To:yyyyMMdd}.csv"));
    }

    // Today when no dates are given; a period entered backwards is read the right way round.
    private static (DateOnly From, DateOnly To) Period(DateOnly? from, DateOnly? to, TimeProvider time)
    {
        var last = to ?? from ?? BillingTime.Today(time);
        var first = from ?? last;
        return first <= last ? (first, last) : (last, first);
    }

    /// <summary>The advances of the period, by advance number, admission number, or the patient's name, UHID or mobile.</summary>
    private static IQueryable<Receipt> Matching(HospitalDbContext db, IFieldProtector protector, (DateOnly From, DateOnly To) period, string? term)
    {
        var (start, end) = BillingTime.Range(period.From, period.To);
        var advances = db.Set<Receipt>().AsNoTracking()
            .Where(r => r.Purpose == ReceiptPurpose.Deposit && r.IpAccountId != null && r.ReceivedAt >= start && r.ReceivedAt < end);
        if (term is null)
        {
            return advances;
        }

        var number = term.ToUpperInvariant();
        var patients = db.Set<Patient>().Search(term, protector).Select(p => p.Id);
        var accounts = db.Set<IpAccount>().Where(a => a.AdmissionNumber == number).Select(a => (Guid?)a.Id);
        return advances.Where(r => r.ReceiptNumber == number || accounts.Contains(r.IpAccountId) || patients.Contains(r.PatientId));
    }

    internal static async Task<List<IpAdvanceListItem>> ItemsAsync(
        IReadOnlyList<Receipt> receipts, HospitalDbContext db, IStayDetailsSource stays, PatientAccessGuard guard, CancellationToken ct)
    {
        var patientIds = receipts.Select(r => r.PatientId).Distinct().ToList();
        var accountIds = receipts.Select(r => r.IpAccountId!.Value).Distinct().ToList();
        var patients = await db.Set<Patient>().AsNoTracking().Where(p => patientIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Uhid, p.FullName, p.Gender, p.DateOfBirth })
            .ToDictionaryAsync(p => p.Id, ct);
        var accounts = await db.Set<IpAccount>().AsNoTracking().Where(a => accountIds.Contains(a.Id))
            .Select(a => new
            {
                a.Id,
                a.AdmissionId,
                a.AdmissionNumber,
                Doctor = db.Set<Practitioner>().Where(p => p.Id == a.AttendingPractitionerId).Select(p => p.DisplayName).FirstOrDefault(),
            })
            .ToDictionaryAsync(a => a.Id, ct);
        var wards = await stays.WardsAsync([.. accounts.Values.Select(a => a.AdmissionId)], ct);
        var receiptIds = receipts.Select(r => r.Id).ToList();
        var reversed = await BillQueries.ReversedAsync(db, receiptIds, ct);
        var messages = await db.Set<AdvanceMessage>().Where(m => receiptIds.Contains(m.ReceiptId)).ToDictionaryAsync(m => m.ReceiptId, m => m.Status, ct);

        // A restricted (VIP) patient's name shows only to those who may open the record, as initials otherwise (R-3).
        var hidden = await guard.HiddenNamesAsync(patientIds, ct);
        return
        [
            .. receipts.Select(r =>
            {
                var patient = patients.GetValueOrDefault(r.PatientId);
                var account = accounts.GetValueOrDefault(r.IpAccountId!.Value);
                var day = BillingTime.LocalDate(r.ReceivedAt);
                var name = patient is not null && hidden.Contains(r.PatientId) ? PatientNames.Restricted(patient.FullName) : patient?.FullName;
                return new IpAdvanceListItem(
                    r.Id, r.ReceiptNumber, r.ReceivedAt, r.ReceivedByName, r.Counter, r.PatientId, patient?.Uhid, name,
                    patient?.DateOfBirth is { } born && born <= day ? Age.Format(born, day) : null, patient?.Gender,
                    r.IpAccountId!.Value, account?.AdmissionNumber ?? string.Empty, account?.Doctor,
                    account is null ? null : wards.GetValueOrDefault(account.AdmissionId), r.ModeSummary, r.Amount, reversed.GetValueOrDefault(r.Id),
                    messages.TryGetValue(r.Id, out var message) ? message : null);
            }),
        ];
    }
}
