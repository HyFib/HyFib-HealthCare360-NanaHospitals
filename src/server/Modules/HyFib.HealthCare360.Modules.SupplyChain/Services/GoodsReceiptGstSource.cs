using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>
/// The stores' posted goods receipts as purchase invoices for GSTR-3B table 4 (input tax credit), by the day the goods
/// were received (CGST Act s.16(2)(b): credit follows receipt), with the transportation the supplier charged GST on, and the
/// supplier's GSTIN from the vendor master; and the
/// posted debit notes for goods sent back to suppliers, by the day they were posted, as returns that reduce the credit.
/// </summary>
internal sealed class GoodsReceiptGstSource(HospitalDbContext db, ISettingsService settings) : IGstPurchaseSource
{
    public async Task<IReadOnlyList<GstPurchase>> InwardAsync(IReadOnlyCollection<Guid> facilityIds, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var receipts = await db.Set<GoodsReceiptNote>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(g => facilityIds.Contains(g.FacilityId) && g.Status == GoodsReceiptStatus.Posted && g.ReceivedOn >= from && g.ReceivedOn <= to)
            .Select(g => new { g.Id, g.FacilityId, g.StoreId, g.VendorId, g.VendorInvoiceNumber, g.VendorInvoiceDate, g.ReceivedOn, Taxable = g.TaxableAmount + (g.TransportGstRate > 0 ? g.TransportAmount : 0m), g.IgstAmount, g.CgstAmount, g.SgstAmount })
            .ToListAsync(cancellationToken);

        var (start, end) = HospitalClock.Range(from, to);
        var returns = await db.Set<VendorDebitNote>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(n => facilityIds.Contains(n.FacilityId) && n.Status == VendorDocumentStatus.Posted && n.PostedAt >= start && n.PostedAt < end)
            .Select(n => new { n.Id, n.FacilityId, n.StoreId, n.GoodsReceiptId, n.VendorId, n.Number, n.PostedAt, n.TaxableAmount, n.IgstAmount, n.CgstAmount, n.SgstAmount })
            .ToListAsync(cancellationToken);

        // A vendor deleted since still supplied these goods: its GSTIN is read without the soft-delete filter, on its own.
        var vendorIds = receipts.Select(g => g.VendorId).Concat(returns.Select(n => n.VendorId)).Distinct().ToList();
        var vendors = await db.Set<Vendor>().AsNoTracking().IgnoreQueryFilters()
            .Where(v => vendorIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => (v.Gstin, v.Name), cancellationToken);
        // Goods received into a pharmacy store once the pharmacy buys under its own GSTIN are its purchases, and their credit
        // its own; a debit note follows the receipt it returns goods of (or, with none named, its own day).
        var storeIds = receipts.Select(g => g.StoreId).Concat(returns.Select(n => n.StoreId)).Distinct().ToList();
        var pharmacyStores = (await db.Set<Store>().AsNoTracking().IgnoreQueryFilters()
            .Where(s => storeIds.Contains(s.Id) && s.Type == StoreType.Pharmacy).Select(s => s.Id).ToListAsync(cancellationToken)).ToHashSet();
        var returnedReceipts = returns.Where(n => n.GoodsReceiptId != null).Select(n => n.GoodsReceiptId!.Value).Distinct().ToList();
        var receivedOn = await db.Set<GoodsReceiptNote>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(g => returnedReceipts.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.ReceivedOn, cancellationToken);
        var registrations = new Dictionary<Guid, PharmacyGstRegistration?>();
        async Task<string?> BuyerAsync(Guid facilityId, Guid storeId, DateOnly day)
        {
            if (!pharmacyStores.Contains(storeId))
            {
                return null;
            }

            if (!registrations.TryGetValue(facilityId, out var registration))
            {
                registrations[facilityId] = registration = await PharmacyGstRegistrations.GetAsync(settings, facilityId, cancellationToken);
            }

            return registration?.SellerOn(day)?.Gstin;
        }

        var purchases = new List<GstPurchase>();
        foreach (var g in receipts)
        {
            var vendor = vendors.GetValueOrDefault(g.VendorId);
            purchases.Add(new GstPurchase("grn", g.Id, vendor.Gstin, vendor.Name ?? string.Empty, g.VendorInvoiceNumber, g.VendorInvoiceDate ?? g.ReceivedOn,
                g.Taxable, g.IgstAmount, g.CgstAmount, g.SgstAmount)
            {
                BuyerGstin = await BuyerAsync(g.FacilityId, g.StoreId, g.ReceivedOn),
            });
        }

        foreach (var n in returns)
        {
            var vendor = vendors.GetValueOrDefault(n.VendorId);
            var postedOn = HospitalClock.ToLocalDate(n.PostedAt!.Value);
            var day = n.GoodsReceiptId is { } receipt && receivedOn.TryGetValue(receipt, out var received) ? received : postedOn;
            purchases.Add(new GstPurchase("vendor_debit_note", n.Id, vendor.Gstin, vendor.Name ?? string.Empty, n.Number, postedOn,
                n.TaxableAmount, n.IgstAmount, n.CgstAmount, n.SgstAmount, IsReturn: true)
            {
                BuyerGstin = await BuyerAsync(n.FacilityId, n.StoreId, day),
            });
        }

        // The pharmacy's supplies to the hospital under its own GSTIN are the hospital's purchases from the pharmacy (and
        // goods sent back, its returns): the hospital's inward side of PharmacyStoreSupplySource.
        var (start2, end2) = HospitalClock.Range(from, to);
        var issued = await db.Set<IndentIssue>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(i => i.Lines)
            .Where(i => facilityIds.Contains(i.FacilityId) && i.SellerGstin != null && i.IssuedAt >= start2 && i.IssuedAt < end2)
            .ToListAsync(cancellationToken);
        var transferred = await db.Set<StockTransfer>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(t => t.Lines)
            .Where(t => facilityIds.Contains(t.FacilityId) && t.SellerGstin != null && t.ReceivedAt >= start2 && t.ReceivedAt < end2)
            .ToListAsync(cancellationToken);
        foreach (var issue in issued)
        {
            var name = await PharmacyNameAsync(issue.FacilityId);
            purchases.Add(new GstPurchase(PharmacyStoreSupplySource.IssueKey, issue.Id, issue.SellerGstin, name, issue.Number, HospitalClock.ToLocalDate(issue.IssuedAt),
                issue.TaxableAmount, 0m, issue.Lines.Sum(l => l.CgstAmount), issue.Lines.Sum(l => l.SgstAmount)));
        }

        foreach (var transfer in transferred)
        {
            var name = await PharmacyNameAsync(transfer.FacilityId);
            purchases.Add(new GstPurchase(PharmacyStoreSupplySource.TransferKey, transfer.Id, transfer.SellerGstin, name, transfer.Number,
                HospitalClock.ToLocalDate(transfer.ReceivedAt!.Value), transfer.TaxableAmount, 0m, transfer.Lines.Sum(l => l.CgstAmount), transfer.Lines.Sum(l => l.SgstAmount),
                IsReturn: transfer.IsPharmacyReturn));
        }

        return purchases;

        async Task<string> PharmacyNameAsync(Guid facilityId)
        {
            if (!registrations.TryGetValue(facilityId, out var registration))
            {
                registrations[facilityId] = registration = await PharmacyGstRegistrations.GetAsync(settings, facilityId, cancellationToken);
            }

            return registration?.LegalName?.Trim() ?? "Pharmacy";
        }
    }
}
