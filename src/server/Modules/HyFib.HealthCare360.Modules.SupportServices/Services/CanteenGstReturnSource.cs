using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// The canteen's outward documents for Billing's GST returns, through the Platform contract <see cref="IGstReturnSource"/>:
/// every canteen bill is a supply to a consumer (the canteen records no buyer GSTIN), so it reaches GSTR-1 as B2CS by
/// place of supply and rate and in the HSN summary, and GSTR-3B 3.1(a) with its tax. A line at 0% is an exempt supply
/// (table 8, 3.1(c)), not a taxable one. A bill cancelled (the same day, with the money given back) is a cancelled
/// invoice: it counts only in the documents issued and takes nothing from the month.
/// </summary>
internal sealed class CanteenGstReturnSource(HospitalDbContext db) : IGstReturnSource
{
    public const string Key = "canteen";
    public const string Series = "Canteen bills";

    public async Task<IReadOnlyList<GstReturnDocument>> OutwardAsync(IReadOnlyCollection<Guid> facilityIds, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var sales = await db.Set<CanteenSale>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(s => s.Lines)
            .Where(s => facilityIds.Contains(s.FacilityId) && s.BusinessDate >= from && s.BusinessDate <= to)
            .ToListAsync(cancellationToken);
        if (sales.Count == 0)
        {
            return [];
        }

        var gstins = await db.Set<Facility>().AsNoTracking().IgnoreQueryFilters().Where(f => facilityIds.Contains(f.Id)).Select(f => new { f.Id, f.Gstin })
            .ToDictionaryAsync(f => f.Id, f => f.Gstin, cancellationToken);
        return CanteenGstReturns.Documents(sales, facilityId => Gstin.StateCode(gstins.GetValueOrDefault(facilityId)));
    }
}

/// <summary>The canteen's bills as GST return documents (pure, unit-tested).</summary>
internal static class CanteenGstReturns
{
    public static IReadOnlyList<GstReturnDocument> Documents(IEnumerable<CanteenSale> sales, Func<Guid, string?> stateOf) =>
        sales.OrderBy(s => s.BusinessDate).ThenBy(s => s.BillNumber, StringComparer.Ordinal)
            .Select(s => new GstReturnDocument(
                CanteenGstReturnSource.Key, s.Id, GstDocumentKind.Invoice, s.BillNumber, s.BusinessDate, null, "Consumer", stateOf(s.FacilityId) ?? string.Empty,
                s.NetAmount, s.Status == CanteenSaleStatus.Cancelled,
                s.Lines.OrderBy(l => l.ItemName, StringComparer.Ordinal).Select(Line).ToList(), CanteenGstReturnSource.Series))
            .ToList();

    /// <summary>A code starting with 99 is a SAC, a service: GSTN's table 12 takes UQC NA and no quantity for it. An HSN (goods) keeps NOS and the quantity.</summary>
    private static GstReturnLine Line(CanteenSaleLine l)
    {
        var service = l.HsnSac?.StartsWith("99", StringComparison.Ordinal) == true;
        return new(l.HsnSac, l.ItemName, service, service ? "NA" : "NOS", service ? 0m : l.Quantity, l.GstRate, l.GstRate > 0m ? GstSupplyKind.Taxable : GstSupplyKind.Exempt, l.TaxableAmount, 0m,
            l.CgstAmount, l.SgstAmount);
    }
}
