using System.Globalization;
using System.Text;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.Modules.Pharmacy.Features.Registers;

public sealed record ControlledRegisterRow(
    Guid Id,
    DateTimeOffset OccurredAt,
    Guid StoreId,
    string StoreName,
    Guid ItemId,
    string ItemName,
    DrugSchedule Schedule,
    bool IsControlled,
    string BatchNumber,
    DateOnly? ExpiryDate,
    StockMovementType MovementType,
    decimal QuantityIn,
    decimal QuantityOut,
    decimal BalanceAfter,
    string? PatientName,
    string? PatientUhid,
    string? PatientAddress,
    string? PrescriberName,
    string? PrescriberRegistrationNumber,
    string? PrescriptionNumber,
    string? ReferenceNumber,
    string? RecordedBy,
    string? Remarks,
    Guid? PatientId = null);

public sealed record ScheduleHRegisterRow(
    DateTimeOffset IssuedAt,
    string DocumentNumber,
    string Source,
    string? PatientName,
    string? PrescriberName,
    string? PrescriptionNumber,
    string ItemName,
    string BatchNumber,
    decimal Quantity,
    Guid? PatientId = null,
    string? PatientAddress = null,
    string? PrescriberRegistrationNumber = null,
    string? PrescriberAddress = null,
    DateOnly? PrescriptionDate = null,
    DateOnly? ExpiryDate = null);

/// <summary>
/// Minimal RFC 4180 CSV for register exports. Cells that a spreadsheet would treat as formulas are prefixed with
/// an apostrophe (CSV injection), and a UTF-8 BOM lets Excel open Indian names correctly.
/// </summary>
internal static class Csv
{
    public static byte[] Build(IEnumerable<IReadOnlyList<string?>> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows)
        {
            text.AppendJoin(',', row.Select(Cell)).Append("\r\n");
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    internal static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : value;
    }

    public static string Number(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static string Date(DateOnly? value) => value?.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture) ?? string.Empty;

    public static string Time(DateTimeOffset value) => HospitalClock.ToLocalTime(value).ToString("dd-MM-yyyy HH:mm", CultureInfo.InvariantCulture);

    public static IReadOnlyList<string?> Row(params string?[] cells) => cells;
}

/// <summary>
/// /api/v1/pharmacy/registers — statutory registers (PH-06): the controlled-drug register (Schedule H1/X and NDPS,
/// with running balances) and the Schedule H sales register, viewable and exportable. Each page read and each export is
/// audited (PRV-04). On screen a restricted (VIP) patient the reader may not open is named by the initials, without the
/// address, as the clinical controlled-drug register and the pharmacy's lists do; the export, the register the inspector
/// is given, keeps every name and address in full.
/// </summary>
internal static class RegisterEndpoints
{
    private const int MaxExportDays = 366;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/pharmacy/registers").WithTags("Pharmacy");

        group.MapGet("/controlled", Controlled).RequirePermission(PharmacyPermissions.Registers);
        group.MapGet("/controlled/export", ExportControlled).RequirePermission(PharmacyPermissions.Registers);
        group.MapGet("/schedule-h", ScheduleH).RequirePermission(PharmacyPermissions.Registers);
        group.MapGet("/schedule-h/export", ExportScheduleH).RequirePermission(PharmacyPermissions.Registers);
    }

    private static async Task<IResult> Controlled(
        [AsParameters] PageQuery query, Guid? storeId, Guid? itemId, DrugSchedule? schedule, DateOnly? from, DateOnly? to, HospitalDbContext db,
        PatientAccessGuard guard, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var page = query.ToRequest();
        var range = Range(from, to, time);
        var result = await ControlledQuery(db, storeId, itemId, schedule, range).ToPagedResultAsync(page, ct);
        await ViewedAsync(audit, "Controlled-drug register", range, page.Page, result.Items.Count, ct);
        var hidden = await PharmacyPrivacy.HiddenAsync(guard, result.Items.Select(r => r.PatientId), ct);
        return TypedResults.Ok(result.Map(r => r.PatientId is { } id && hidden.Contains(id)
            ? r with { PatientName = PharmacyPrivacy.OptionalName(r.PatientName, r.PatientId, hidden), PatientAddress = null }
            : r));
    }

    /// <summary>A page of a register read on screen, recorded as the exports are.</summary>
    private static Task ViewedAsync(IAuditLogger audit, string register, (DateOnly From, DateOnly To) range, int page, int lines, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "pharmacy.register.viewed",
            string.Create(CultureInfo.InvariantCulture, $"{register} viewed ({range.From:yyyy-MM-dd} to {range.To:yyyy-MM-dd}, page {page}, {lines} lines)")), ct);

    private static async Task<IResult> ExportControlled(
        Guid? storeId, Guid? itemId, DrugSchedule? schedule, DateOnly? from, DateOnly? to, HospitalDbContext db, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var range = Range(from, to, time);
        if (range.To.DayNumber - range.From.DayNumber > MaxExportDays)
        {
            return Error.Field("from", "Export at most one year at a time.").ToProblem();
        }

        var rows = await ControlledQuery(db, storeId, itemId, schedule, range).Take(50_000).ToListAsync(ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "pharmacy.register.exported",
            $"Controlled-drug register exported ({range.From:yyyy-MM-dd} to {range.To:yyyy-MM-dd}, {rows.Count} lines)")
        {
            Severity = AuditSeverity.Warning,
        }, ct);

        var lines = rows.Select(r => Csv.Row(
                Csv.Time(r.OccurredAt), r.StoreName, r.ItemName, r.IsControlled ? $"{r.Schedule} / NDPS" : r.Schedule.ToString(), r.BatchNumber,
                Csv.Date(r.ExpiryDate), r.MovementType.ToString(), Csv.Number(r.QuantityIn), Csv.Number(r.QuantityOut), Csv.Number(r.BalanceAfter),
                r.PatientName, r.PatientUhid, r.PatientAddress, r.PrescriberName, r.PrescriberRegistrationNumber, r.PrescriptionNumber,
                r.ReferenceNumber, r.RecordedBy, r.Remarks))
            .Prepend(Csv.Row("Date/time", "Store", "Drug", "Schedule", "Batch", "Expiry", "Movement", "In", "Out", "Balance", "Patient", "UHID",
                "Address", "Prescriber", "Reg. no.", "Prescription", "Reference", "Recorded by", "Remarks"));
        return TypedResults.File(Csv.Build(lines), "text/csv; charset=utf-8", string.Create(CultureInfo.InvariantCulture, $"controlled-drug-register-{range.From:yyyyMMdd}-{range.To:yyyyMMdd}.csv"));
    }

    private static async Task<IResult> ScheduleH(
        [AsParameters] PageQuery query, Guid? storeId, DateOnly? from, DateOnly? to, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit,
        TimeProvider time, CancellationToken ct)
    {
        var page = query.ToRequest();
        var range = Range(from, to, time);
        var rows = await ScheduleHRowsAsync(db, storeId, range, ct);
        var shown = rows.Skip(page.Skip).Take(page.Take).ToList();
        await ViewedAsync(audit, "Schedule H register", range, page.Page, shown.Count, ct);
        var hidden = await PharmacyPrivacy.HiddenAsync(guard, shown.Select(r => r.PatientId), ct);
        shown = [.. shown.Select(r => r with
        {
            PatientName = PharmacyPrivacy.OptionalName(r.PatientName, r.PatientId, hidden),
            PatientAddress = r.PatientId is { } id && hidden.Contains(id) ? null : r.PatientAddress,
        })];
        return TypedResults.Ok(new PagedResult<ScheduleHRegisterRow>(shown, page.Page, page.Take, rows.Count));
    }

    private static async Task<IResult> ExportScheduleH(
        Guid? storeId, DateOnly? from, DateOnly? to, HospitalDbContext db, IAuditLogger audit, TimeProvider time, CancellationToken ct)
    {
        var range = Range(from, to, time);
        if (range.To.DayNumber - range.From.DayNumber > MaxExportDays)
        {
            return Error.Field("from", "Export at most one year at a time.").ToProblem();
        }

        var rows = await ScheduleHRowsAsync(db, storeId, range, ct);
        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, "pharmacy.register.exported",
            $"Schedule H register exported ({range.From:yyyy-MM-dd} to {range.To:yyyy-MM-dd}, {rows.Count} lines)")
        {
            Severity = AuditSeverity.Warning,
        }, ct);

        // Rule 65: the date of supply, the patient's and the prescriber's name and address, the drug, batch and quantity.
        var lines = rows.Select(r => Csv.Row(
                Csv.Time(r.IssuedAt), r.DocumentNumber, r.Source, r.PatientName, r.PatientAddress, r.PrescriberName, r.PrescriberRegistrationNumber,
                r.PrescriberAddress, r.PrescriptionNumber, Csv.Date(r.PrescriptionDate), r.ItemName, r.BatchNumber, Csv.Date(r.ExpiryDate), Csv.Number(r.Quantity)))
            .Prepend(Csv.Row("Date/time", "Document", "Source", "Patient", "Patient address", "Prescriber", "Prescriber reg. no.", "Prescriber address",
                "Prescription", "Prescription date", "Drug", "Batch", "Expiry", "Quantity"));
        return TypedResults.File(Csv.Build(lines), "text/csv; charset=utf-8", string.Create(CultureInfo.InvariantCulture, $"schedule-h-register-{range.From:yyyyMMdd}-{range.To:yyyyMMdd}.csv"));
    }

    private static IQueryable<ControlledRegisterRow> ControlledQuery(
        HospitalDbContext db, Guid? storeId, Guid? itemId, DrugSchedule? schedule, (DateOnly From, DateOnly To) range)
    {
        var (start, end) = HospitalClock.Range(range.From, range.To);
        var entries = db.Set<ControlledDrugRegisterEntry>().AsNoTracking().Where(r => r.OccurredAt >= start && r.OccurredAt < end);
        if (storeId is not null)
        {
            entries = entries.Where(r => r.StoreId == storeId);
        }

        if (itemId is not null)
        {
            entries = entries.Where(r => r.ItemId == itemId);
        }

        if (schedule is not null)
        {
            entries = entries.Where(r => r.Schedule == schedule);
        }

        // Register order: by drug, then chronologically, so each drug's running balance reads top-down.
        return entries.OrderBy(r => r.ItemName).ThenBy(r => r.StoreId).ThenBy(r => r.OccurredAt).ThenBy(r => r.Id)
            .Select(r => new ControlledRegisterRow(
                r.Id, r.OccurredAt, r.StoreId,
                db.Set<Store>().Where(s => s.Id == r.StoreId).Select(s => s.Name).FirstOrDefault() ?? string.Empty,
                r.ItemId, r.ItemName, r.Schedule, r.IsControlled, r.BatchNumber, r.ExpiryDate, r.MovementType, r.QuantityIn, r.QuantityOut,
                r.BalanceAfter, r.PatientName, r.PatientUhid, r.PatientAddress, r.PrescriberName, r.PrescriberRegistrationNumber,
                r.PrescriptionNumber, r.ReferenceNumber,
                db.Set<User>().Where(u => u.Id == r.RecordedByUserId).Select(u => u.DisplayName).FirstOrDefault(),
                r.Remarks, r.PatientId));
    }

    /// <summary>
    /// Schedule H medicines handed out at the counters and to the wards in the period (Rule 65: record of H sales), with the
    /// patient's address and where the prescriber practises (<see cref="ScheduleHRegisterQuery"/>, which the Schedule H report shares).
    /// </summary>
    private static async Task<List<ScheduleHRegisterRow>> ScheduleHRowsAsync(HospitalDbContext db, Guid? storeId, (DateOnly From, DateOnly To) range, CancellationToken ct)
    {
        var (start, end) = HospitalClock.Range(range.From, range.To);
        var sold = await ScheduleHRegisterQuery.Sales(db, start, end, storeId).Take(20_000).ToListAsync(ct);
        var issued = await ScheduleHRegisterQuery.WardIssues(db, start, end, storeId).Take(20_000).ToListAsync(ct);
        var lines = sold.Concat(issued).OrderBy(r => r.IssuedAt).ToList();
        var addresses = await ScheduleHRegisterQuery.PatientAddressesAsync(db, lines.Select(l => l.PatientId), ct);
        var practices = await ScheduleHRegisterQuery.FacilityAddressesAsync(db, lines.Select(l => l.FacilityId), ct);
        return lines
            .Select(l => new ScheduleHRegisterRow(
                l.IssuedAt, l.DocumentNumber, l.Source, l.PatientName, l.PrescriberName, l.PrescriptionNumber, l.ItemName, l.BatchNumber, l.Quantity, l.PatientId,
                l.PatientId is { } patient ? addresses.GetValueOrDefault(patient) : null,
                l.PrescriberRegistrationNumber,
                l.PrescriberName is null ? null : practices.GetValueOrDefault(l.FacilityId),
                l.PrescriptionDate,
                l.ExpiryDate))
            .ToList();
    }

    private static (DateOnly From, DateOnly To) Range(DateOnly? from, DateOnly? to, TimeProvider time)
    {
        var today = HospitalClock.Today(time);
        var end = to ?? today;
        var start = from ?? new DateOnly(end.Year, end.Month, 1);
        return start > end ? (end, end) : (start, end);
    }
}
