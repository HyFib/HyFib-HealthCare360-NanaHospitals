using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Organization;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>
/// The patients a pharmacy report names, read field by field (never the whole row: the ABHA cipher stays in the database) and
/// shown as the person running the report may see them: a restricted (VIP) patient by initials and without an address unless the
/// viewer opens restricted records (<see cref="PatientView"/>).
/// </summary>
internal sealed record PharmacyPatient(Guid Id, string Uhid, string FullName, bool IsVip, string? Line1, string? Line2, string? City, string? District, string? State, string? PinCode)
{
    public string AddressText() => new Address { Line1 = Line1, Line2 = Line2, City = City, District = District, State = State, PinCode = PinCode }.ToString();

    public static async Task<Dictionary<Guid, PharmacyPatient>> LoadAsync(ReportContext ctx, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.OfType<Guid>().Distinct().ToList();
        return (await ctx.LookupAsync(
                ctx.Db.Set<Patient>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking().Where(p => list.Contains(p.Id))
                    .Select(p => new PharmacyPatient(p.Id, p.Uhid, p.FullName, p.IsVip, p.Address.Line1, p.Address.Line2, p.Address.City, p.Address.District, p.Address.State, p.Address.PinCode)),
                ct))
            .ToDictionary(p => p.Id);
    }
}

/// <summary>
/// RPT-15: the Schedule H register. Rule 65 of the Drugs and Cosmetics Rules 1945 asks the pharmacy to keep, for every supply of a
/// Schedule H medicine, the date, the patient's name and address, the prescriber's name, registration number and address, the drug,
/// batch and quantity. Reads the same rows as the pharmacy's register screen and CSV (<see cref="ScheduleHRegisterQuery"/>), so the
/// two never differ. Patient-level: every view and export is audited per patient and the report is never scheduled.
/// </summary>
internal sealed class ScheduleHRegisterReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "schedule-h-register",
        "Schedule H register",
        ReportCategory.Sales,
        "Every Schedule H medicine supplied in the period, in the form Rule 65 asks the pharmacy to keep: date, patient and address, prescriber with registration number and address, drug, batch, expiry and quantity.",
        "Schedule H lines of the pharmacy invoices (cancelled invoices and fully returned lines left out) and of the ward issues in the period, oldest first; quantity is what was kept after returns. " +
        "The patient's address is the one on the patient record; a counter customer who is not registered has none on file. The prescriber's address is where the prescriber practises, the facility's address; an outside prescriber's own address is not taken at the counter. " +
        "A restricted patient's name shows as initials and the address is withheld unless you may open restricted records. Lists patient identifiers: opening or exporting it is recorded in the audit trail for each patient.",
        Audience.PharmacyPatients,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.DateTime("date", "Date and time"),
            C.Text("document", "Invoice / issue no."),
            C.Text("source", "Source"),
            C.Patient("uhid", "UHID"),
            C.Patient("patient", "Patient name"),
            C.Text("address", "Patient address"),
            C.Text("prescriber", "Prescriber"),
            C.Text("registration", "Prescriber reg. no."),
            C.Text("prescriberAddress", "Prescriber address"),
            C.Text("prescription", "Prescription no."),
            C.Date("prescriptionDate", "Prescription date"),
            C.Text("drug", "Drug"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Dec("quantity", "Quantity"),
        ],
        null,
        DefaultSort: "date",
        ContainsPatientIdentifiers: true,
        PatientPermission: AnalyticsPermissions.PharmacyPatientsRead);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        var sold = await ctx.ListAsync(ScheduleHRegisterQuery.Sales(ctx.Db, start, end, storeId), ct);
        var issued = await ctx.ListAsync(ScheduleHRegisterQuery.WardIssues(ctx.Db, start, end, storeId), ct);
        var lines = sold.Concat(issued).OrderBy(l => l.IssuedAt).ThenBy(l => l.DocumentNumber, StringComparer.Ordinal).ToList();

        var patients = await PharmacyPatient.LoadAsync(ctx, lines.Select(l => l.PatientId), ct);
        var facilityIds = lines.Select(l => l.FacilityId).Distinct().ToList();
        var practices = (await ctx.LookupAsync(
                ctx.Db.Set<Facility>().AsNoTracking().Where(f => facilityIds.Contains(f.Id))
                    .Select(f => new { f.Id, f.Name, f.Address.Line1, f.Address.Line2, f.Address.City, f.Address.District, f.Address.State, f.Address.PinCode }),
                ct))
            .ToDictionary(
                f => f.Id,
                f => string.Join(", ", new[] { f.Name, new Address { Line1 = f.Line1, Line2 = f.Line2, City = f.City, District = f.District, State = f.State, PinCode = f.PinCode }.ToString() }
                    .Where(part => !string.IsNullOrWhiteSpace(part))));

        var view = PatientView.Of(ctx);
        var rows = lines
            .Select(l =>
            {
                var patient = l.PatientId is { } id ? patients.GetValueOrDefault(id) : null;
                var name = patient is null ? l.PatientName : view.Name(patient.FullName, patient.IsVip);
                var mayRead = patient is null || view.ReadRestricted || !patient.IsVip;
                var address = patient is null ? null : mayRead ? NullIfEmpty(patient.AddressText()) : PatientView.Withheld;
                return new object?[]
                {
                    l.IssuedAt, l.DocumentNumber, l.Source, patient?.Uhid, name, address, l.PrescriberName, l.PrescriberRegistrationNumber,
                    l.PrescriberName is null ? null : practices.GetValueOrDefault(l.FacilityId), l.PrescriptionNumber, l.PrescriptionDate, l.ItemName, l.BatchNumber, l.ExpiryDate, l.Quantity,
                };
            })
            .ToList();
        var noAddress = rows.Count(r => r[5] is null);

        return new ReportData(rows)
        {
            RowPatientIds = lines.Select(l => l.PatientId).ToList(),
            Totals = ["Total", null, null, null, null, null, null, null, null, null, null, null, null, null, lines.Sum(l => l.Quantity)],
            Summary =
            [
                new("lines", "Lines", lines.Count, ReportValueType.Integer),
                new("quantity", "Quantity supplied", lines.Sum(l => l.Quantity), ReportValueType.Decimal),
            ],
            Notes = noAddress == 0 ? [] : [$"{noAddress} line(s) have no patient address on file (a counter customer who is not a registered patient)."],
        };
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}

/// <summary>
/// The pharmacy's sales as the hospital hands them over on paper: a line for each medicine on each bill, with the doctor, the
/// patient, the batch and expiry, the manufacturer and the drug's schedule, and a line for the pharmacist to sign. Patient-level:
/// every view and export is audited per patient and the report is never scheduled.
/// </summary>
internal sealed class PharmacySalesReport : ReportDefinition
{
    public const string NoManufacturer = "Not mentioned";

    public override ReportDescriptor Descriptor { get; } = new(
        "pharmacy-sales-report",
        "Pharmacy sales report",
        ReportCategory.Sales,
        "Every medicine on every pharmacy bill of the period, newest bill first: bill number and date, doctor, patient, drug, quantity, batch, expiry, manufacturer and schedule, with a line for the pharmacist's signature on the download.",
        "Lines of the pharmacy bills in the period; cancelled bills and lines returned in full are left out, and quantity is what was kept after returns. Issues to the wards are not bills and are not listed. " +
        "The schedule (G, H, H1 or X) is the drug's when it was sold; it is empty for what is not a scheduled drug. " +
        "A restricted patient's name shows as initials unless you may open restricted records. Lists patient identifiers: opening or exporting it is recorded in the audit trail for each patient.",
        Audience.PharmacyPatients,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Int("serial", "S.No."),
            C.Text("bill", "Bill no."),
            C.Date("date", "Bill date"),
            C.Text("doctor", "Doctor name"),
            C.Patient("patient", "Patient name"),
            C.Text("drug", "Drug name"),
            C.Dec("quantity", "Qty."),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry date"),
            C.Text("manufacturer", "Manufacturer"),
            C.Text("schedule", "Schedule"),
        ],
        null,
        DefaultSort: "serial",
        ContainsPatientIdentifiers: true,
        PatientPermission: AnalyticsPermissions.PharmacyPatientsRead)
    {
        SignedBy = "Pharmacist",
    };

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var lines = await ctx.ListAsync(
            from si in ctx.Db.Set<PharmacySaleItem>().AsNoTracking()
            join s in SalesBooks.Invoices(ctx) on si.PharmacySaleId equals s.Id
            join i in PurchaseBooks.Items(ctx) on si.ItemId equals i.Id
            where si.Quantity - si.ReturnedQuantity > 0
            orderby s.SoldAt descending, s.InvoiceNumber descending, si.ItemName, si.BatchNumber
            select new LineRow(
                s.Id, s.InvoiceNumber, s.SoldAt, s.PrescriberName, s.PatientId, s.CustomerName, si.ItemName, si.Quantity - si.ReturnedQuantity, si.BatchNumber, si.ExpiryDate,
                i.Manufacturer, si.Schedule),
            ct);
        var patients = await PharmacyPatient.LoadAsync(ctx, lines.Select(l => l.PatientId), ct);
        var view = PatientView.Of(ctx);
        var rows = lines
            .Select((l, index) =>
            {
                var patient = l.PatientId is { } id ? patients.GetValueOrDefault(id) : null;
                return new object?[]
                {
                    index + 1, l.Bill, AnalyticsClock.LocalDate(l.SoldAt), l.Doctor, patient is null ? l.Customer : view.Name(patient.FullName, patient.IsVip), l.Drug, l.Quantity, l.Batch, l.Expiry,
                    string.IsNullOrWhiteSpace(l.Manufacturer) ? NoManufacturer : l.Manufacturer, Schedule(l.Schedule),
                };
            })
            .ToList();

        return new ReportData(rows)
        {
            RowPatientIds = lines.Select(l => l.PatientId).ToList(),
            Summary =
            [
                new("bills", "Bills", lines.Select(l => l.SaleId).Distinct().Count(), ReportValueType.Integer),
                new("lines", "Medicines on them", lines.Count, ReportValueType.Integer),
            ],
        };
    }

    /// <summary>"H1"; null for what is not a scheduled drug.</summary>
    internal static string? Schedule(DrugSchedule schedule) => schedule is DrugSchedule.None or DrugSchedule.Otc ? null : schedule.ToString();

    private sealed record LineRow(
        Guid SaleId, string Bill, DateTimeOffset SoldAt, string? Doctor, Guid? PatientId, string? Customer, string Drug, decimal Quantity, string Batch, DateOnly? Expiry, string? Manufacturer,
        DrugSchedule Schedule);
}

/// <summary>RPT-16: what each patient bought from the pharmacy and gave back.</summary>
internal sealed class SalesPatientWiseReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "sales-patient-wise",
        "Sales - sales return patient wise report",
        ReportCategory.Sales,
        "Pharmacy sales and sales returns in the period for each patient: invoices and value bought, returns and value given back, and the net.",
        "Invoices sold and returns made in the period (cancelled invoices left out), added up by patient; net = sales − returns. Sales to customers who are not registered patients are on one line, \"Counter customers\", so the total is the Sales report's net less the Sales return report's refunds. " +
        "A restricted patient's name shows as initials unless you may open restricted records. Lists patient identifiers: opening or exporting it is recorded in the audit trail for each patient.",
        Audience.PharmacyPatients,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Patient("uhid", "UHID"),
            C.Patient("patient", "Patient name"),
            C.Int("invoices", "Invoices"),
            C.Money("sales", "Sales"),
            C.Int("returns", "Returns"),
            C.Money("returned", "Returned"),
            C.Money("net", "Net"),
        ],
        null,
        DefaultSort: "net",
        DefaultSortDescending: true,
        ContainsPatientIdentifiers: true,
        PatientPermission: AnalyticsPermissions.PharmacyPatientsRead);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var sales = await ctx.ListAsync(
            SalesBooks.Invoices(ctx).GroupBy(s => s.PatientId).Select(g => new Side(g.Key, g.Count(), g.Sum(s => s.NetAmount))), ct);
        var returns = await ctx.ListAsync(
            SalesBooks.Returns(ctx).GroupBy(r => r.PatientId).Select(g => new Side(g.Key, g.Count(), g.Sum(r => r.Refund))), ct);

        var keys = sales.Select(s => s.PatientId).Concat(returns.Select(r => r.PatientId)).Distinct().ToList();
        var patients = await PharmacyPatient.LoadAsync(ctx, keys, ct);
        var view = PatientView.Of(ctx);
        var combined = keys
            .Select(key => (Key: key, Sale: sales.FirstOrDefault(s => s.PatientId == key), Return: returns.FirstOrDefault(r => r.PatientId == key)))
            .Select(x =>
            {
                var patient = x.Key is { } id ? patients.GetValueOrDefault(id) : null;
                return (x.Key, Patient: patient, Invoices: x.Sale?.Count ?? 0, Sales: x.Sale?.Value ?? 0m, Returns: x.Return?.Count ?? 0, Returned: x.Return?.Value ?? 0m);
            })
            .OrderByDescending(x => x.Sales - x.Returned)
            .ToList();
        var rows = combined
            .Select(x => new object?[]
            {
                x.Patient?.Uhid, x.Key is null ? "Counter customers (not registered patients)" : x.Patient is null ? "Unknown patient" : view.Name(x.Patient.FullName, x.Patient.IsVip), x.Invoices, x.Sales, x.Returns,
                x.Returned, x.Sales - x.Returned,
            })
            .ToList();

        return new ReportData(rows)
        {
            RowPatientIds = combined.Select(x => x.Key).ToList(),
            Totals = ["Total", null, combined.Sum(x => x.Invoices), combined.Sum(x => x.Sales), combined.Sum(x => x.Returns), combined.Sum(x => x.Returned), combined.Sum(x => x.Sales - x.Returned)],
            Summary =
            [
                new("patients", "Patients", combined.Count(x => x.Key is not null), ReportValueType.Integer),
                new("sales", "Sales", combined.Sum(x => x.Sales), ReportValueType.Money),
                new("net", "Net of returns", combined.Sum(x => x.Sales - x.Returned), ReportValueType.Money),
            ],
        };
    }

    private sealed record Side(Guid? PatientId, int Count, decimal Value);
}
