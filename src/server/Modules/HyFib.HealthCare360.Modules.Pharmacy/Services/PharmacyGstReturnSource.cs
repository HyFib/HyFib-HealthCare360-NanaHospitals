using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// The pharmacy's outward documents for Billing's GST returns, each under the GSTIN it was issued under (the hospital's,
/// or the pharmacy's own once its registration applied): counter sales (B2B to a buyer registered for GST, else to
/// patients) and their returns, which are credit notes (CGST Act s.34(1)(b)). A medicine with GST is taxable; one sold at
/// 0% is nil-rated. A return's taxable value and GST are carved out of its refund at the sale line's rate, as the
/// pharmacy's day book and its e-invoice carve them; a return after the sale's GST could be reduced lowers no GST. A return
/// that gives nothing back (the last paisa of an invoice rounded down) reduces nothing, and is no credit note.
/// </summary>
internal sealed class PharmacyGstReturnSource(HospitalDbContext db, ISettingsService settings) : IGstReturnSource
{
    /// <summary>The source keys of the pharmacy's in-patient invoices and credit notes in the returns.</summary>
    public const string IpIssueKey = "pharmacyipissue";

    public const string WardReturnKey = "pharmacywardreturn";

    /// <summary>GSTR-1 table 13's name for the pharmacy's own invoice series, which its counter and its ward issues share.</summary>
    private const string TaxInvoices = "Pharmacy tax invoices";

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
        var onOldNumbers = await OnOldNumbersAsync(sales, cancellationToken);
        foreach (var sale in sales)
        {
            documents.Add(new GstReturnDocument(
                PharmacyEInvoiceSource.Key, sale.Id, GstDocumentKind.Invoice, sale.InvoiceNumber, HospitalClock.ToLocalDate(sale.SoldAt), sale.BuyerGstin,
                sale.BuyerLegalName ?? sale.CustomerName ?? "Patient", sale.PlaceOfSupply ?? string.Empty, sale.NetAmount, sale.Status == SaleStatus.Cancelled,
                sale.Items.OrderBy(i => i.ItemName, StringComparer.Ordinal)
                    .Select(i => Line(i.HsnCode, i.ItemName, Unit(codes, i.ItemId), i.Quantity, i.GstRate, i.TaxableAmount, i.IgstAmount, i.CgstAmount, i.SgstAmount))
                    .ToList(),
                sale.SellerGstin is null || onOldNumbers.Contains(sale.InvoiceNumber) ? "Pharmacy invoices" : TaxInvoices)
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

        await AddInpatientAsync(documents, codes, facilityIds, start, end, cancellationToken);
        return documents;
    }

    /// <summary>
    /// The invoice numbers of paper sales dated under the pharmacy's own GSTIN whose block was issued before it applied: they
    /// are of the series the counter had then, and are counted apart from the pharmacy's own.
    /// </summary>
    private async Task<HashSet<string>> OnOldNumbersAsync(List<PharmacySale> sales, CancellationToken cancellationToken)
    {
        var paper = sales.Where(s => s.SellerGstin is not null && s.EnteredFromPaperAt is not null).Select(s => s.InvoiceNumber).ToList();
        var old = new HashSet<string>(StringComparer.Ordinal);
        if (paper.Count == 0)
        {
            return old;
        }

        var issued = await (
                from n in db.Set<DowntimeNumber>().AsNoTracking()
                join b in db.Set<DowntimeNumberBlock>().AsNoTracking() on n.BlockId equals b.Id
                where b.Kind == DowntimeNumberKind.PharmacySale && paper.Contains(n.Number)
                select new { n.Number, b.FacilityId, b.CreatedAt })
            .ToListAsync(cancellationToken);
        foreach (var number in issued)
        {
            if (await PharmacyGstRegistrations.SellerOnAsync(settings, number.FacilityId, HospitalClock.ToLocalDate(number.CreatedAt), cancellationToken) is null)
            {
                old.Add(number.Number);
            }
        }

        return old;
    }

    /// <summary>
    /// The IP pharmacy's issues to the wards made under the pharmacy's own GSTIN, and their returns: each issue is its tax
    /// invoice to the patient (B2C, supplied in the hospital's state, where the ward is), numbered by the issue, and each
    /// return its credit note. Issues under the hospital's GSTIN were the hospital's care and are not here.
    /// </summary>
    private async Task AddInpatientAsync(
        List<GstReturnDocument> documents, Dictionary<Guid, string> codes, IReadOnlyCollection<Guid> facilityIds, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        var issues = await db.Set<IpIssue>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(i => i.Lines)
            .Where(i => facilityIds.Contains(i.FacilityId) && i.SellerGstin != null && i.IssuedAt >= start && i.IssuedAt < end)
            .ToListAsync(cancellationToken);
        await AddCodesAsync(codes, issues.SelectMany(i => i.Lines.Select(l => l.ItemId)), cancellationToken);
        foreach (var issue in issues)
        {
            var state = Gstin.StateCode(issue.SellerGstin) ?? string.Empty;
            documents.Add(new GstReturnDocument(
                IpIssueKey, issue.Id, GstDocumentKind.Invoice, issue.Number, HospitalClock.ToLocalDate(issue.IssuedAt), null, "Patient", state, issue.TotalAmount,
                IsCancelled: false,
                issue.Lines.OrderBy(l => l.ItemName, StringComparer.Ordinal)
                    .Select(l => Line(l.HsnCode, l.ItemName, Unit(codes, l.ItemId), l.Quantity, l.GstRate, l.TaxableAmount, 0m, l.CgstAmount, l.SgstAmount))
                    .ToList(),
                TaxInvoices)
            {
                SellerGstin = issue.SellerGstin,
            });
        }

        var returns = await db.Set<WardReturn>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(r => r.Lines)
            .Where(r => facilityIds.Contains(r.FacilityId) && r.SellerGstin != null && r.CreditAmount > 0 && r.ReturnedAt >= start && r.ReturnedAt < end)
            .ToListAsync(cancellationToken);
        var issueIds = returns.Select(r => r.IpIssueId).Distinct().ToList();
        var returned = await db.Set<IpIssue>().AsNoTracking().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(i => i.Lines)
            .Where(i => issueIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, cancellationToken);
        await AddCodesAsync(codes, returns.SelectMany(r => r.Lines.Select(l => l.ItemId)), cancellationToken);
        foreach (var wardReturn in returns)
        {
            var issue = returned.GetValueOrDefault(wardReturn.IpIssueId);
            var state = Gstin.StateCode(wardReturn.SellerGstin) ?? string.Empty;
            documents.Add(new GstReturnDocument(
                WardReturnKey, wardReturn.Id, GstDocumentKind.CreditNote, wardReturn.Number, HospitalClock.ToLocalDate(wardReturn.ReturnedAt), null, "Patient",
                state, wardReturn.CreditAmount, IsCancelled: false,
                wardReturn.Lines.OrderBy(l => l.ItemName, StringComparer.Ordinal).Select(l =>
                {
                    var issued = issue?.Lines.FirstOrDefault(i => i.Id == l.IpIssueLineId);
                    return Line(issued?.HsnCode, l.ItemName, Unit(codes, l.ItemId), l.Quantity, l.GstRate, l.TaxableAmount, 0m, l.CgstAmount, l.SgstAmount);
                }).ToList(),
                "Pharmacy IP returns", issue?.Number, issue is null ? null : HospitalClock.ToLocalDate(issue.IssuedAt), issue?.TotalAmount, state)
            {
                SellerGstin = wardReturn.SellerGstin,
            });
        }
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
