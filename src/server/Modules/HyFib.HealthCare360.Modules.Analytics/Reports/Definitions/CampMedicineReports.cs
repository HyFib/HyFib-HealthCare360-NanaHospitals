using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>The camps' words and the lines both camp reports read.</summary>
internal static class CampBooks
{
    public static string Status(MedicalCampStatus status) => status switch
    {
        MedicalCampStatus.Open => "Open",
        MedicalCampStatus.Closed => "Closed",
        MedicalCampStatus.Cancelled => "Cancelled",
        _ => Labels.Humanize(status.ToString()),
    };

    /// <summary>A line issued to a camp held in the period, with its camp.</summary>
    public sealed class CampLine
    {
        public Guid CampId { get; init; }
        public DateOnly CampDate { get; init; }
        public string CampNumber { get; init; } = string.Empty;
        public string CampName { get; init; } = string.Empty;
        public string Place { get; init; } = string.Empty;
        public Guid IssueId { get; init; }
        public Guid StoreId { get; init; }
        public string? SellerGstin { get; init; }
        public Guid ItemId { get; init; }
        public string ItemName { get; init; } = string.Empty;
        public string BatchNumber { get; init; } = string.Empty;
        public DateOnly? ExpiryDate { get; init; }
        public decimal Quantity { get; init; }
        public decimal Returned { get; init; }
        public decimal UnitCost { get; init; }
        public decimal UnitMrp { get; init; }
        public decimal GstRate { get; init; }
    }

    /// <summary>
    /// The lines issued to camps held in the period (by the camp's day, not the day the medicines left), from the chosen store
    /// and of the chosen item when given. Not yet run: each report sums it in the database, so the row cap applies to the
    /// rows it shows and never cuts the lines a row adds up.
    /// </summary>
    public static IQueryable<CampLine> Lines(ReportContext ctx)
    {
        var (first, last, storeId, itemId) = (ctx.Args.From, ctx.Args.To, ctx.Args.StoreId, ctx.Args.ItemId);
        return from l in ctx.Db.Set<CampIssueLine>().AsNoTracking()
               join i in ctx.Db.Set<CampIssue>().NotRemoved().AsNoTracking() on l.CampIssueId equals i.Id
               join c in ctx.Db.Set<MedicalCamp>().NotRemoved().AsNoTracking() on i.CampId equals c.Id
               where c.CampDate >= first && c.CampDate <= last && (storeId == null || i.StoreId == storeId) && (itemId == null || l.ItemId == itemId)
               select new CampLine
               {
                   CampId = c.Id,
                   CampDate = c.CampDate,
                   CampNumber = c.Number,
                   CampName = c.Name,
                   Place = c.Place,
                   IssueId = i.Id,
                   StoreId = i.StoreId,
                   SellerGstin = i.SellerGstin,
                   ItemId = l.ItemId,
                   ItemName = l.ItemName,
                   BatchNumber = l.BatchNumber,
                   ExpiryDate = l.ExpiryDate,
                   Quantity = l.Quantity,
                   Returned = l.ReturnedQuantity,
                   UnitCost = l.UnitCost,
                   UnitMrp = l.UnitMrp,
                   GstRate = l.GstRate,
               };
    }

    /// <summary>GST at <paramref name="rate"/>% on a cost of <paramref name="cost"/>, as the camp screens work it out.</summary>
    public static decimal InputGst(decimal cost, decimal rate) => CampMedicines.InputGst(cost, rate);
}

/// <summary>The medicines each camp gave free of cost, by item and batch, at cost and at MRP, with the GST paid on them.</summary>
internal sealed class CampMedicinesIssuedReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "camp-medicines-issued",
        "Camp medicines given free",
        ReportCategory.Stock,
        "For each medical camp held in the period: every medicine and batch sent to it, what came back unused, and what was given free of cost, valued at cost and at MRP, with the GST paid on it.",
        "Camps held in the period (by the camp's day), every issue to them from the chosen store or every store. Issued = what left the store for the camp; came back = what was taken back unused into the batch; given = issued less came back. " +
        "Value at cost = given × the batch's cost before GST; value at MRP = given × the batch's MRP, what the patients would have paid. GST on cost = value at cost × the item's GST rate on the day it was issued: the input tax paid on what was given away, " +
        "which the accountant may have to reverse (CGST Act s.17(5)(h), goods given free). Under = the pharmacy's own GSTIN when it was in force that day, else the hospital's. No bill, sale or invoice is made for a camp.",
        Audience.Camps,
        [P.Period(), P.Facility(), P.Store(), P.Item("Medicine")],
        [
            C.Date("campDate", "Camp day"),
            C.Text("camp", "Camp no."),
            C.Text("name", "Camp"),
            C.Text("place", "Place"),
            C.Text("item", "Medicine"),
            C.Text("batch", "Batch"),
            C.Date("expiry", "Expiry"),
            C.Dec("issued", "Issued"),
            C.Dec("returned", "Came back"),
            C.Dec("given", "Given"),
            C.Money("cost", "Value at cost"),
            C.Money("mrp", "Value at MRP"),
            C.Pct("gstRate", "GST rate"),
            C.Money("inputGst", "GST on cost"),
            C.Text("under", "Under"),
            C.Text("store", "From store"),
        ],
        null,
        DefaultSort: "campDate");

    private sealed record Row(
        DateOnly CampDate, string CampNumber, string CampName, string Place, string ItemName, string BatchNumber, DateOnly? ExpiryDate, decimal GstRate,
        string? SellerGstin, Guid StoreId, decimal Issued, decimal Returned, decimal Cost, decimal Mrp);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        // One row per camp, medicine and batch (the same batch issued twice to a camp is one row), summed in the database.
        var groups = await ctx.ListAsync(
            CampBooks.Lines(ctx)
                .GroupBy(l => new { l.CampId, l.CampDate, l.CampNumber, l.CampName, l.Place, l.ItemId, l.ItemName, l.BatchNumber, l.ExpiryDate, l.GstRate, l.SellerGstin, l.StoreId })
                .OrderBy(g => g.Key.CampDate).ThenBy(g => g.Key.CampNumber).ThenBy(g => g.Key.ItemName).ThenBy(g => g.Key.ExpiryDate).ThenBy(g => g.Key.BatchNumber)
                .Select(g => new Row(
                    g.Key.CampDate, g.Key.CampNumber, g.Key.CampName, g.Key.Place, g.Key.ItemName, g.Key.BatchNumber, g.Key.ExpiryDate, g.Key.GstRate, g.Key.SellerGstin,
                    g.Key.StoreId, g.Sum(l => l.Quantity), g.Sum(l => l.Returned), g.Sum(l => (l.Quantity - l.Returned) * l.UnitCost),
                    g.Sum(l => (l.Quantity - l.Returned) * l.UnitMrp))),
            ct);
        var stores = await Names.StoresAsync(ctx, groups.Select(g => (Guid?)g.StoreId), ct);
        var shown = groups
            .Select(g => (Row: g, Given: g.Issued - g.Returned, Cost: Figures.Round2(g.Cost), Mrp: Figures.Round2(g.Mrp), Gst: CampBooks.InputGst(g.Cost, g.GstRate)))
            .ToList();
        var rows = shown
            .Select(g => new object?[]
            {
                g.Row.CampDate, g.Row.CampNumber, g.Row.CampName, g.Row.Place, g.Row.ItemName, g.Row.BatchNumber, g.Row.ExpiryDate, g.Row.Issued, g.Row.Returned,
                g.Given, g.Cost, g.Mrp, g.Row.GstRate, g.Gst, g.Row.SellerGstin is { } gstin ? $"Pharmacy GSTIN {gstin}" : "Hospital GSTIN",
                Labels.Name(stores, g.Row.StoreId),
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals =
            [
                "Total", null, null, null, null, null, null, shown.Sum(g => g.Row.Issued), shown.Sum(g => g.Row.Returned), shown.Sum(g => g.Given), shown.Sum(g => g.Cost),
                shown.Sum(g => g.Mrp), null, shown.Sum(g => g.Gst), null, null,
            ],
            Summary =
            [
                new("camps", "Camps", shown.Select(g => g.Row.CampNumber).Distinct().Count(), ReportValueType.Integer),
                new("cost", "Given at cost", shown.Sum(g => g.Cost), ReportValueType.Money),
                new("mrp", "Given at MRP", shown.Sum(g => g.Mrp), ReportValueType.Money),
                new("inputGst", "GST on cost", shown.Sum(g => g.Gst), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>Each medical camp of the period with what it gave free: people seen, medicines, value at cost and at MRP.</summary>
internal sealed class CampSummaryReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "camp-summary",
        "Medical camp summary",
        ReportCategory.Stock,
        "The medical camps held in the period, one row each: where, who organised it and the doctor, how many people it saw, and the medicines it gave free of cost, valued at cost and at MRP.",
        "Camps held in the period (by the camp's day), whatever their state: open, closed or cancelled. Medicines = the different medicines given; quantity given = issued less taken back unused, in base units (tablets, ml); " +
        "value at cost, at MRP and GST on cost as in the report Camp medicines given free. Cost per person = value at cost ÷ people seen, for a camp with a count: the number staff entered, or the people recorded by name when those are more. " +
        "With a store chosen, only what went from that store is counted.",
        Audience.Camps,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Date("campDate", "Camp day"),
            C.Text("camp", "Camp no."),
            C.Text("name", "Camp"),
            C.Text("place", "Place"),
            C.Text("organiser", "Organiser"),
            C.Text("doctor", "Doctor"),
            C.Text("status", "Status"),
            C.Int("people", "People seen"),
            C.Int("issues", "Issues"),
            C.Int("medicines", "Medicines"),
            C.Dec("given", "Quantity given"),
            C.Money("cost", "Value at cost"),
            C.Money("mrp", "Value at MRP"),
            C.Money("inputGst", "GST on cost"),
            C.Money("perPerson", "Cost per person"),
        ],
        new ReportChartHint(ReportChartType.Bar, "name", ["cost", "mrp"]),
        DefaultSort: "campDate");

    private sealed record Camp(Guid Id, DateOnly CampDate, string Number, string Name, string Place, string? Organiser, string? Doctor, MedicalCampStatus Status, int? Counted, int Recorded)
    {
        /// <summary>The count staff wrote, or the people recorded by name when those are more, as the camp screen shows it.</summary>
        public int? People => MedicalCamp.CountSeen(Counted, Recorded);
    }

    private sealed record Given(Guid CampId, int Issues, int Medicines, decimal Quantity, decimal Cost, decimal Mrp, decimal Gst);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (from, to) = (ctx.Args.From, ctx.Args.To);
        var recorded = ctx.Db.Set<CampVisitor>().NotRemoved().Where(v => !v.IsEnteredInError);
        var camps = await ctx.ListAsync(
            ctx.Db.Set<MedicalCamp>().NotRemoved().AsNoTracking()
                .Where(c => c.CampDate >= from && c.CampDate <= to)
                .OrderBy(c => c.CampDate).ThenBy(c => c.Number)
                .Select(c => new Camp(c.Id, c.CampDate, c.Number, c.Name, c.Place, c.Organiser, c.DoctorName, c.Status, c.PeopleSeen, recorded.Count(v => v.CampId == c.Id))),
            ct);

        // What each camp gave, summed in the database: one row a camp, whatever the number of lines behind it.
        var given = (await ctx.ListAsync(
                CampBooks.Lines(ctx)
                    .GroupBy(l => l.CampId)
                    .Select(g => new Given(
                        g.Key, g.Select(l => l.IssueId).Distinct().Count(), g.Where(l => l.Quantity > l.Returned).Select(l => l.ItemId).Distinct().Count(),
                        g.Sum(l => l.Quantity - l.Returned), g.Sum(l => (l.Quantity - l.Returned) * l.UnitCost), g.Sum(l => (l.Quantity - l.Returned) * l.UnitMrp),
                        g.Sum(l => (l.Quantity - l.Returned) * l.UnitCost * l.GstRate) / 100m)),
                ct))
            .ToDictionary(g => g.CampId);
        var none = new Given(Guid.Empty, 0, 0, 0m, 0m, 0m, 0m);

        var totals = camps
            .Select(c =>
            {
                var of = given.GetValueOrDefault(c.Id) ?? none;
                var cost = Figures.Round2(of.Cost);
                return (Camp: c, of.Issues, of.Medicines, Given: of.Quantity, Cost: cost, Mrp: Figures.Round2(of.Mrp), Gst: Figures.Round2(of.Gst),
                    PerPerson: c.People is > 0 ? Figures.Round2(cost / c.People.Value) : (decimal?)null);
            })
            .ToList();
        var rows = totals
            .Select(t => new object?[]
            {
                t.Camp.CampDate, t.Camp.Number, t.Camp.Name, t.Camp.Place, t.Camp.Organiser, t.Camp.Doctor, CampBooks.Status(t.Camp.Status), t.Camp.People, t.Issues,
                t.Medicines, t.Given, t.Cost, t.Mrp, t.Gst, t.PerPerson,
            })
            .ToList();
        var people = totals.Sum(t => t.Camp.People ?? 0);
        var counted = totals.Where(t => t.Camp.People is > 0).ToList();

        return new ReportData(rows)
        {
            Totals =
            [
                "Total", null, null, null, null, null, null, people, totals.Sum(t => t.Issues), null, totals.Sum(t => t.Given), totals.Sum(t => t.Cost), totals.Sum(t => t.Mrp),
                totals.Sum(t => t.Gst), counted.Sum(t => t.Camp.People!.Value) is > 0 and var seen ? Figures.Round2(counted.Sum(t => t.Cost) / seen) : null,
            ],
            Summary =
            [
                new("camps", "Camps held", totals.Count(t => t.Camp.Status != MedicalCampStatus.Cancelled), ReportValueType.Integer),
                new("people", "People seen", people, ReportValueType.Integer),
                new("cost", "Given at cost", totals.Sum(t => t.Cost), ReportValueType.Money),
                new("mrp", "Given at MRP", totals.Sum(t => t.Mrp), ReportValueType.Money),
            ],
        };
    }
}
