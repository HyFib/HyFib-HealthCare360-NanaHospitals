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
    public sealed record CampLine(
        Guid CampId, DateOnly CampDate, string CampNumber, string CampName, string Place, string IssueNumber, Guid StoreId, string? SellerGstin, Guid ItemId,
        string ItemName, string BatchNumber, DateOnly? ExpiryDate, decimal Quantity, decimal Returned, decimal UnitCost, decimal UnitMrp, decimal GstRate)
    {
        public decimal Given => Quantity - Returned;
    }

    /// <summary>
    /// The lines issued to camps held in the period (by the camp's day, not the day the medicines left), from the chosen store
    /// and of the chosen item when given.
    /// </summary>
    public static Task<List<CampLine>> LinesAsync(ReportContext ctx, CancellationToken ct)
    {
        var (first, last, storeId, itemId) = (ctx.Args.From, ctx.Args.To, ctx.Args.StoreId, ctx.Args.ItemId);
        return ctx.ListAsync(
            from l in ctx.Db.Set<CampIssueLine>().AsNoTracking()
            join i in ctx.Db.Set<CampIssue>().NotRemoved().AsNoTracking() on l.CampIssueId equals i.Id
            join c in ctx.Db.Set<MedicalCamp>().NotRemoved().AsNoTracking() on i.CampId equals c.Id
            where c.CampDate >= first && c.CampDate <= last && (storeId == null || i.StoreId == storeId) && (itemId == null || l.ItemId == itemId)
            orderby c.CampDate, c.Number, l.ItemName, l.ExpiryDate, l.BatchNumber
            select new CampLine(
                c.Id, c.CampDate, c.Number, c.Name, c.Place, i.Number, i.StoreId, i.SellerGstin, l.ItemId, l.ItemName, l.BatchNumber, l.ExpiryDate, l.Quantity,
                l.ReturnedQuantity, l.UnitCost, l.UnitMrp, l.GstRate),
            ct);
    }

    public static decimal Cost(CampLine line) => line.Given * line.UnitCost;

    public static decimal Mrp(CampLine line) => line.Given * line.UnitMrp;

    public static decimal InputGst(CampLine line) => CampMedicines.InputGst(Cost(line), line.GstRate);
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
        Audience.Stock,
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

    private sealed record Key(Guid CampId, Guid ItemId, string Batch, DateOnly? Expiry, decimal UnitCost, decimal UnitMrp, decimal Rate, string? Gstin, Guid StoreId);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var lines = await CampBooks.LinesAsync(ctx, ct);
        var stores = await Names.StoresAsync(ctx, lines.Select(l => (Guid?)l.StoreId), ct);

        // One row per camp, medicine and batch (the same batch issued twice to a camp is one row).
        var groups = lines
            .GroupBy(l => new Key(l.CampId, l.ItemId, l.BatchNumber, l.ExpiryDate, l.UnitCost, l.UnitMrp, l.GstRate, l.SellerGstin, l.StoreId))
            .Select(g => (First: g.First(), Issued: g.Sum(l => l.Quantity), Returned: g.Sum(l => l.Returned), Given: g.Sum(l => l.Given),
                Cost: Figures.Round2(g.Sum(CampBooks.Cost)), Mrp: Figures.Round2(g.Sum(CampBooks.Mrp)), Gst: g.Sum(CampBooks.InputGst)))
            .ToList();
        var rows = groups
            .Select(g => new object?[]
            {
                g.First.CampDate, g.First.CampNumber, g.First.CampName, g.First.Place, g.First.ItemName, g.First.BatchNumber, g.First.ExpiryDate, g.Issued, g.Returned,
                g.Given, g.Cost, g.Mrp, g.First.GstRate, g.Gst, g.First.SellerGstin is { } gstin ? $"Pharmacy GSTIN {gstin}" : "Hospital GSTIN",
                Labels.Name(stores, g.First.StoreId),
            })
            .ToList();

        return new ReportData(rows)
        {
            Totals =
            [
                "Total", null, null, null, null, null, null, groups.Sum(g => g.Issued), groups.Sum(g => g.Returned), groups.Sum(g => g.Given), groups.Sum(g => g.Cost),
                groups.Sum(g => g.Mrp), null, groups.Sum(g => g.Gst), null, null,
            ],
            Summary =
            [
                new("camps", "Camps", lines.Select(l => l.CampId).Distinct().Count(), ReportValueType.Integer),
                new("cost", "Given at cost", groups.Sum(g => g.Cost), ReportValueType.Money),
                new("mrp", "Given at MRP", groups.Sum(g => g.Mrp), ReportValueType.Money),
                new("inputGst", "GST on cost", groups.Sum(g => g.Gst), ReportValueType.Money),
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
        "value at cost, at MRP and GST on cost as in the report Camp medicines given free. Cost per person = value at cost ÷ people seen, for a camp whose count was entered. " +
        "With a store chosen, only what went from that store is counted.",
        Audience.Stock,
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

    private sealed record Camp(Guid Id, DateOnly CampDate, string Number, string Name, string Place, string? Organiser, string? Doctor, MedicalCampStatus Status, int? People);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (from, to) = (ctx.Args.From, ctx.Args.To);
        var camps = await ctx.ListAsync(
            ctx.Db.Set<MedicalCamp>().NotRemoved().AsNoTracking()
                .Where(c => c.CampDate >= from && c.CampDate <= to)
                .OrderBy(c => c.CampDate).ThenBy(c => c.Number)
                .Select(c => new Camp(c.Id, c.CampDate, c.Number, c.Name, c.Place, c.Organiser, c.DoctorName, c.Status, c.PeopleSeen)),
            ct);
        var lines = (await CampBooks.LinesAsync(ctx, ct)).ToLookup(l => l.CampId);

        var totals = camps
            .Select(c =>
            {
                var of = lines[c.Id].ToList();
                var cost = Figures.Round2(of.Sum(CampBooks.Cost));
                return (Camp: c, Issues: of.Select(l => l.IssueNumber).Distinct().Count(), Medicines: of.Where(l => l.Given > 0).Select(l => l.ItemId).Distinct().Count(),
                    Given: of.Sum(l => l.Given), Cost: cost, Mrp: Figures.Round2(of.Sum(CampBooks.Mrp)), Gst: of.Sum(CampBooks.InputGst),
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
