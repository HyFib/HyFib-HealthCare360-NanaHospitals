using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// The pharmacy's outward documents for Billing's GST returns, each under the GSTIN it was issued under (the hospital's,
/// or the pharmacy's own once its registration applied): counter sales (B2B to a buyer registered for GST, else to
/// patients) and their returns, which are credit notes (CGST Act s.34(1)(b)). A medicine with GST is taxable; one sold at
/// 0% is nil-rated. A return's taxable value and GST are carved out of its refund at the sale line's rate, as the
/// pharmacy's day book and its e-invoice carve them; a return after the sale's GST could be reduced lowers no GST. A return
/// that gives nothing back (the last paisa of an invoice rounded down) reduces nothing, and is no credit note.
/// </summary>
internal sealed class PharmacyGstReturnSource(HospitalDbContext db) : IGstReturnSource
{
    public async Task<IReadOnlyList<GstReturnDocument>> OutwardAsync(IReadOnlyCollection<Guid> facilityIds, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var start = HospitalClock.StartOfDayUtc(from);
        var end = HospitalClock.StartOfDayUtc(to.AddDays(1));
        var documents = new List<GstReturnDocument>();
        var codes = new Dictionary<Guid, string>();
        var sales = await db.Set<PharmacySale>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(s => s.Items)
            .Where(s => facilityIds.Contains(s.FacilityId) && s.SoldAt >= start && s.SoldAt < end)
            .ToListAsync(cancellationToken);
        await AddCodesAsync(codes, sales.SelectMany(s => s.Items.Select(i => i.ItemId)), cancellationToken);
        foreach (var sale in sales)
        {
            documents.Add(new GstReturnDocument(
                PharmacyEInvoiceSource.Key, sale.Id, GstDocumentKind.Invoice, sale.InvoiceNumber, HospitalClock.ToLocalDate(sale.SoldAt), sale.BuyerGstin,
                sale.BuyerLegalName ?? sale.CustomerName ?? "Patient", sale.PlaceOfSupply ?? string.Empty, sale.NetAmount, sale.Status == SaleStatus.Cancelled,
                sale.Items.OrderBy(i => i.ItemName, StringComparer.Ordinal)
                    .Select(i => Line(i.HsnCode, i.ItemName, Unit(codes, i.ItemId), i.Quantity, i.GstRate, i.TaxableAmount, i.IgstAmount, i.CgstAmount, i.SgstAmount))
                    .ToList(),
                "Pharmacy invoices")
            { SellerGstin = sale.SellerGstin });
        }

        var returns = await db.Set<PharmacySaleReturn>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(r => r.Items)
            .Where(r => facilityIds.Contains(r.FacilityId) && r.RefundAmount > 0 && r.ReturnedAt >= start && r.ReturnedAt < end)
            .ToListAsync(cancellationToken);
        var saleIds = returns.Select(r => r.SaleId).Distinct().ToList();
        var sold = await db.Set<PharmacySale>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(s => s.Items)
            .Where(s => saleIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, cancellationToken);
        await AddCodesAsync(codes, returns.SelectMany(r => r.Items.Select(i => i.ItemId)), cancellationToken);
        foreach (var saleReturn in returns)
        {
            var sale = sold.GetValueOrDefault(saleReturn.SaleId);
            var returnedOn = HospitalClock.ToLocalDate(saleReturn.ReturnedAt);
            var soldOn = sale is null ? returnedOn : HospitalClock.ToLocalDate(sale.SoldAt);
            var lines = sale is null || returnedOn > GstCreditNotes.LastDay(soldOn)
                ? []
                : saleReturn.Items.OrderBy(i => i.ItemName, StringComparer.Ordinal).Select(i =>
                {
                    var line = sale.Items.FirstOrDefault(s => s.Id == i.SaleItemId);
                    var rate = line?.GstRate ?? 0m;
                    var split = GstCalculator.FromInclusive(i.RefundAmount, rate, sale.IsInterState);
                    return Line(line?.HsnCode, i.ItemName, Unit(codes, i.ItemId), i.Quantity, rate, split.Taxable, split.Igst, split.Cgst, split.Sgst);
                }).ToList();
            documents.Add(new GstReturnDocument(
                PharmacyReturnEInvoiceSource.Key, saleReturn.Id, GstDocumentKind.CreditNote, saleReturn.ReturnNumber, returnedOn, sale?.BuyerGstin,
                sale?.BuyerLegalName ?? sale?.CustomerName ?? "Patient", sale?.PlaceOfSupply ?? string.Empty, saleReturn.RefundAmount, IsCancelled: false, lines,
                "Pharmacy returns", sale?.InvoiceNumber, sale is null ? null : soldOn, sale?.NetAmount, sale?.PlaceOfSupply)
            {
                // A credit note is issued under the GSTIN its invoice was.
                SellerGstin = sale?.SellerGstin,
            });
        }

        return documents;
    }

    /// <summary>The GST unit quantity code of each item sold (its own, else the one its base unit stands for).</summary>
    private async Task AddCodesAsync(Dictionary<Guid, string> codes, IEnumerable<Guid> itemIds, CancellationToken cancellationToken)
    {
        var wanted = itemIds.Distinct().Where(id => !codes.ContainsKey(id)).ToList();
        var items = await db.Set<Item>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter])
            .Where(i => wanted.Contains(i.Id)).Select(i => new { i.Id, i.Uqc, i.BaseUnit }).ToListAsync(cancellationToken);
        foreach (var item in items)
        {
            codes[item.Id] = GstUqc.Resolve(item.Uqc, item.BaseUnit);
        }
    }

    private static string Unit(Dictionary<Guid, string> codes, Guid itemId) => codes.GetValueOrDefault(itemId, GstUqc.Default);

    private static GstReturnLine Line(string? hsn, string name, string unit, decimal quantity, decimal rate, decimal taxable, decimal igst, decimal cgst, decimal sgst) =>
        new(hsn, name, IsService: false, unit, quantity, rate, rate > 0m ? GstSupplyKind.Taxable : GstSupplyKind.NilRated, taxable, igst, cgst, sgst);
}
