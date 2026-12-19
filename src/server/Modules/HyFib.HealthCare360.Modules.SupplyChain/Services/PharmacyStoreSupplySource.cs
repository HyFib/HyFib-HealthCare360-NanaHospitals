using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>
/// The pharmacy's supplies to the hospital under its own GSTIN (<see cref="PharmacyStoreSupplies"/>): indent issues out of a
/// pharmacy store by the day they were issued, and transfers across, by the day they were received. In the pharmacy's GST
/// returns they are its B2B invoices (and credit notes) to the hospital's GSTIN (<see cref="IGstReturnSource"/>); in the
/// Tally day book, a sale in the pharmacy's books and a purchase in the hospital's (<see cref="IPharmacyStoreSupplySource"/>).
/// The hospital's input side is in <see cref="GoodsReceiptGstSource"/>.
/// </summary>
internal sealed class PharmacyStoreSupplySource(HospitalDbContext db) : IGstReturnSource, IPharmacyStoreSupplySource
{
    public const string IssueKey = "indentissue";
    public const string TransferKey = "stocktransfer";

    public async Task<IReadOnlyList<GstReturnDocument>> OutwardAsync(IReadOnlyCollection<Guid> facilityIds, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var (start, end) = HospitalClock.Range(from, to);
        var issues = await db.Set<IndentIssue>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Include(i => i.Lines)
            .Where(i => facilityIds.Contains(i.FacilityId) && i.SellerGstin != null && i.IssuedAt >= start && i.IssuedAt < end)
            .ToListAsync(cancellationToken);
        var transfers = await db.Set<StockTransfer>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Include(t => t.Lines)
            .Where(t => facilityIds.Contains(t.FacilityId) && t.SellerGstin != null && t.ReceivedAt >= start && t.ReceivedAt < end)
            .ToListAsync(cancellationToken);
        if (issues.Count == 0 && transfers.Count == 0)
        {
            return [];
        }

        var hospitals = await db.Set<Facility>().IgnoreQueryFilters().AsNoTracking()
            .Where(f => facilityIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => (f.Gstin, Name: f.LegalName ?? f.Name), cancellationToken);
        var units = await UnitsAsync(issues.SelectMany(i => i.Lines.Select(l => l.ItemId)).Concat(transfers.SelectMany(t => t.Lines.Select(l => l.ItemId))), cancellationToken);

        var documents = new List<GstReturnDocument>();
        foreach (var issue in issues)
        {
            var (gstin, name) = hospitals.GetValueOrDefault(issue.FacilityId);
            documents.Add(new GstReturnDocument(
                IssueKey, issue.Id, GstDocumentKind.Invoice, issue.Number, HospitalClock.ToLocalDate(issue.IssuedAt), Gstin.Normalize(gstin), name ?? "Hospital",
                Gstin.StateCode(issue.SellerGstin) ?? string.Empty, issue.InvoiceAmount, IsCancelled: false,
                issue.Lines.OrderBy(l => l.ItemName, StringComparer.Ordinal)
                    .Select(l => Line(l.HsnCode, l.ItemName, units.GetValueOrDefault(l.ItemId, GstUqc.Default), l.Quantity, l.GstRate, l.TaxableAmount, l.CgstAmount, l.SgstAmount))
                    .ToList(),
                "Pharmacy supplies to the hospital")
            { SellerGstin = issue.SellerGstin });
        }

        foreach (var transfer in transfers)
        {
            var (gstin, name) = hospitals.GetValueOrDefault(transfer.FacilityId);
            documents.Add(new GstReturnDocument(
                TransferKey, transfer.Id, transfer.IsPharmacyReturn ? GstDocumentKind.CreditNote : GstDocumentKind.Invoice, transfer.Number,
                HospitalClock.ToLocalDate(transfer.ReceivedAt!.Value), Gstin.Normalize(gstin), name ?? "Hospital",
                Gstin.StateCode(transfer.SellerGstin) ?? string.Empty, transfer.InvoiceAmount, IsCancelled: false,
                transfer.Lines.OrderBy(l => l.ItemName, StringComparer.Ordinal)
                    .Select(l => Line(l.HsnCode, l.ItemName, units.GetValueOrDefault(l.ItemId, GstUqc.Default), l.ReceivedQuantity ?? l.Quantity, l.GstRate, l.TaxableAmount,
                        l.CgstAmount, l.SgstAmount))
                    .ToList(),
                transfer.IsPharmacyReturn ? "Pharmacy returns from the hospital" : "Pharmacy supplies to the hospital")
            { SellerGstin = transfer.SellerGstin });
        }

        return documents;
    }

    public async Task<IReadOnlyList<PharmacyStoreSupplyEntry>> GetDayAsync(Guid facilityId, DateOnly date, CancellationToken cancellationToken)
    {
        var (start, end) = HospitalClock.Range(date, date);
        var issues = await db.Set<IndentIssue>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Include(i => i.Lines)
            .Where(i => i.FacilityId == facilityId && i.SellerGstin != null && i.IssuedAt >= start && i.IssuedAt < end)
            .OrderBy(i => i.IssuedAt)
            .ToListAsync(cancellationToken);
        var transfers = await db.Set<StockTransfer>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Include(t => t.Lines)
            .Where(t => t.FacilityId == facilityId && t.SellerGstin != null && t.ReceivedAt >= start && t.ReceivedAt < end)
            .OrderBy(t => t.ReceivedAt)
            .ToListAsync(cancellationToken);
        if (issues.Count == 0 && transfers.Count == 0)
        {
            return [];
        }

        // Who the goods went to (or came back from), for the narration: the department, or the store.
        var storeIds = issues.Select(i => i.ToStoreId).OfType<Guid>().Concat(transfers.SelectMany(t => new[] { t.FromStoreId, t.ToStoreId })).Distinct().ToList();
        var stores = await db.Set<Store>().IgnoreQueryFilters().AsNoTracking().Where(s => storeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);
        var departmentIds = issues.Select(i => i.DepartmentId).OfType<Guid>().Distinct().ToList();
        var departments = await db.Set<Department>().IgnoreQueryFilters().AsNoTracking().Where(d => departmentIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);

        var entries = issues.Select(i => new PharmacyStoreSupplyEntry(
                i.Number, date,
                (i.ToStoreId is { } store ? stores.GetValueOrDefault(store) : i.DepartmentId is { } department ? departments.GetValueOrDefault(department) : null) ?? "Hospital",
                i.SellerGstin!, IsReturn: false,
                SupplierTax.ByRate(i.Lines.Select(l => (l.GstRate, l.TaxableAmount, l.CgstAmount, l.SgstAmount, 0m)))))
            .Concat(transfers.Select(t => new PharmacyStoreSupplyEntry(
                t.Number, date, stores.GetValueOrDefault(t.IsPharmacyReturn ? t.FromStoreId : t.ToStoreId) ?? "Hospital", t.SellerGstin!, t.IsPharmacyReturn,
                SupplierTax.ByRate(t.Lines.Select(l => (l.GstRate, l.TaxableAmount, l.CgstAmount, l.SgstAmount, 0m))))))
            .ToList();
        return entries;
    }

    private async Task<Dictionary<Guid, string>> UnitsAsync(IEnumerable<Guid> itemIds, CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToList();
        return (await db.Set<Item>().IgnoreQueryFilters().AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.Uqc, i.BaseUnit }).ToListAsync(cancellationToken))
            .ToDictionary(i => i.Id, i => GstUqc.Resolve(i.Uqc, i.BaseUnit));
    }

    private static GstReturnLine Line(string? hsn, string name, string unit, decimal quantity, decimal rate, decimal taxable, decimal cgst, decimal sgst) =>
        new(hsn, name, IsService: false, unit, quantity, rate, rate > 0m ? GstSupplyKind.Taxable : GstSupplyKind.NilRated, taxable, 0m, cgst, sgst);
}
