using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>
/// The indent reports' words. HC360 has no transfers between hospitals: a "branch" in these reports is one of the hospital's stores
/// (the central store, a pharmacy, a ward sub-store), and an indent is a store's requisition to another store. Several facilities run
/// together consolidate their stores.
/// </summary>
internal static class IndentWords
{
    public static string Status(IndentStatus status) => status switch
    {
        IndentStatus.Pending => "Waiting for approval",
        IndentStatus.Approved => "Approved, not issued",
        IndentStatus.PartiallyIssued => "Partly issued",
        IndentStatus.Issued => "Issued",
        IndentStatus.Rejected => "Rejected",
        IndentStatus.Cancelled => "Cancelled",
        IndentStatus.Closed => "Short-closed",
        _ => Labels.Humanize(status.ToString()),
    };

    public static bool IsOpen(IndentStatus status) => status is IndentStatus.Pending or IndentStatus.Approved or IndentStatus.PartiallyIssued;

    public static string Priority(IndentPriority priority) => priority == IndentPriority.Urgent ? "Urgent" : "Routine";
}

/// <summary>RPT-44: the indents raised in the period.</summary>
internal sealed class IndentReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "indent-report",
        "Indent report",
        ReportCategory.Indent,
        "The indents (store requisitions) raised in the period: who asked whom, how urgently, the state they are in, and the quantity asked, approved, issued and still pending.",
        "Indents raised in the period, by the day raised, in the chosen store (as the store asking or the store issuing) or in every store. Quantity asked = what the requesting store asked for; approved = what the issuing store agreed to (what was asked until it decides); " +
        "issued = what has been handed over; pending = approved less issued, for an indent still open (waiting, approved or partly issued), and nought for one that is done, rejected, cancelled or short-closed. " +
        "A branch is one of the hospital's stores; HC360 has no transfers between hospitals.",
        Audience.PharmacyOperations,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Text("indent", "Indent no."),
            C.Date("raisedOn", "Raised on"),
            C.Text("from", "Issuing store"),
            C.Text("to", "Requesting store"),
            C.Text("priority", "Priority"),
            C.Text("status", "Status"),
            C.Int("lines", "Lines"),
            C.Dec("asked", "Quantity asked"),
            C.Dec("approved", "Quantity approved"),
            C.Dec("issued", "Quantity issued"),
            C.Dec("pending", "Quantity pending"),
            C.Days("age", "Open for (days)"),
        ],
        null,
        DefaultSort: "raisedOn");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var rows = await IndentBooks.LoadAsync(ctx, ct);
        var stores = await Names.StoresAsync(ctx, rows.SelectMany(r => new[] { (Guid?)r.FromStoreId, r.ToStoreId }), ct);
        var today = ctx.Today;
        var data = rows
            .Select(r => new object?[]
            {
                r.Number, AnalyticsClock.LocalDate(r.RequestedAt), Labels.Name(stores, r.FromStoreId), r.ToStoreId is null ? "Direct to a department" : Labels.Name(stores, r.ToStoreId),
                IndentWords.Priority(r.Priority), IndentWords.Status(r.Status), r.Lines, r.Asked, r.Approved, r.Issued, r.Pending, r.Age(today),
            })
            .ToList();

        return new ReportData(data)
        {
            Totals = ["Total", null, null, null, null, null, rows.Sum(r => r.Lines), rows.Sum(r => r.Asked), rows.Sum(r => r.Approved), rows.Sum(r => r.Issued), rows.Sum(r => r.Pending), null],
            Summary =
            [
                new("indents", "Indents", rows.Count, ReportValueType.Integer),
                new("open", "Still open", rows.Count(r => IndentWords.IsOpen(r.Status)), ReportValueType.Integer),
                new("pending", "Quantity pending", rows.Sum(r => r.Pending), ReportValueType.Decimal),
            ],
        };
    }
}

/// <summary>An indent of the period with its quantities.</summary>
internal sealed record IndentRow(
    string Number, DateTimeOffset RequestedAt, Guid FromStoreId, Guid? ToStoreId, IndentPriority Priority, IndentStatus Status, int Lines, decimal Asked, decimal Approved, decimal Issued, DateTimeOffset? LastIssuedAt)
{
    /// <summary>What is still to be issued: only an indent that is still open has anything pending.</summary>
    public decimal Pending => IndentWords.IsOpen(Status) ? Math.Max(Approved - Issued, 0m) : 0m;

    /// <summary>Days since it was raised, for an indent still open.</summary>
    public int? Age(DateOnly today) => IndentWords.IsOpen(Status) ? Math.Max(today.DayNumber - AnalyticsClock.LocalDate(RequestedAt).DayNumber, 0) : null;
}

internal static class IndentBooks
{
    /// <summary>The indents raised in the period; the store, when chosen, is the one asking (the sub-store the goods go to) or the one issuing.</summary>
    public static Task<List<IndentRow>> LoadAsync(ReportContext ctx, CancellationToken ct, bool askingStoreOnly = false)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        return ctx.ListAsync(
            ctx.Db.Set<Indent>().NotRemoved().AsNoTracking()
                .Where(i => i.RequestedAt >= start && i.RequestedAt < end
                            && (storeId == null || i.ToStoreId == storeId || (!askingStoreOnly && i.FromStoreId == storeId)))
                .OrderBy(i => i.RequestedAt).ThenBy(i => i.Number)
                .Select(i => new IndentRow(
                    i.Number, i.RequestedAt, i.FromStoreId, i.ToStoreId, i.Priority, i.Status, i.Lines.Count(), i.Lines.Sum(l => l.RequestedQuantity),
                    i.Lines.Sum(l => l.ApprovedQuantity ?? l.RequestedQuantity), i.Lines.Sum(l => l.IssuedQuantity), i.LastIssuedAt)),
            ct);
    }
}

/// <summary>RPT-45: stock transfers between stores, by sending and receiving store.</summary>
internal sealed class InterBranchTransferSummaryReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "inter-branch-transfer-summary",
        "Inter-branch transfer summary report",
        ReportCategory.Indent,
        "Stock transfers between the hospital's stores in the period, by sending store and receiving store: documents, and the quantity and value sent, received and still in transit.",
        "Transfers dispatched in the period, in the chosen store (as the sender or the receiver) or in every store. Sent = what was dispatched (a cancelled transfer sent nothing: it is counted apart); received = what the receiving store counted in; " +
        "in transit = dispatched and not yet received; short = sent less received on the transfers that have been received. Value is at cost: quantity × the batch purchase rate carried on the transfer. " +
        "A branch is one of the hospital's stores; HC360 has no transfers between hospitals.",
        Audience.PharmacyOperations,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Text("from", "From store"),
            C.Text("to", "To store"),
            C.Int("documents", "Transfers"),
            C.Int("cancelled", "Cancelled"),
            C.Dec("sentQuantity", "Quantity sent"),
            C.Money("sentValue", "Value sent"),
            C.Dec("receivedQuantity", "Quantity received"),
            C.Money("receivedValue", "Value received"),
            C.Dec("shortQuantity", "Short on receipt"),
            C.Dec("transitQuantity", "Quantity in transit"),
            C.Money("transitValue", "Value in transit"),
        ],
        new ReportChartHint(ReportChartType.Bar, "to", ["sentValue", "receivedValue", "transitValue"]),
        DefaultSort: "from");

    private sealed record TransferRow(Guid Id, Guid FromStoreId, Guid ToStoreId, TransferStatus Status, decimal Quantity, decimal Value, decimal Received, decimal ReceivedValue);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        var transfers = await ctx.ListAsync(
            (from l in ctx.Db.Set<StockTransferLine>().AsNoTracking()
             join t in ctx.Db.Set<StockTransfer>().NotRemoved().AsNoTracking() on l.StockTransferId equals t.Id
             where t.DispatchedAt >= start && t.DispatchedAt < end && (storeId == null || t.FromStoreId == storeId || t.ToStoreId == storeId)
             select new { t.Id, t.FromStoreId, t.ToStoreId, t.Status, l.Quantity, l.PurchaseRate, Received = l.ReceivedQuantity ?? l.Quantity })
            .GroupBy(x => new { x.Id, x.FromStoreId, x.ToStoreId, x.Status })
            .Select(g => new TransferRow(g.Key.Id, g.Key.FromStoreId, g.Key.ToStoreId, g.Key.Status, g.Sum(x => x.Quantity), g.Sum(x => x.Quantity * x.PurchaseRate), g.Sum(x => x.Received),
                g.Sum(x => x.Received * x.PurchaseRate))),
            ct);
        var stores = await Names.StoresAsync(ctx, transfers.SelectMany(t => new[] { (Guid?)t.FromStoreId, t.ToStoreId }), ct);
        var pairs = transfers
            .GroupBy(t => (t.FromStoreId, t.ToStoreId))
            .Select(g =>
            {
                var standing = g.Where(t => t.Status != TransferStatus.Cancelled).ToList();
                var received = g.Where(t => t.Status == TransferStatus.Received).ToList();
                var transit = g.Where(t => t.Status == TransferStatus.InTransit).ToList();
                return new
                {
                    From = Labels.Name(stores, g.Key.FromStoreId),
                    To = Labels.Name(stores, g.Key.ToStoreId),
                    Documents = standing.Count,
                    Cancelled = g.Count(t => t.Status == TransferStatus.Cancelled),
                    SentQuantity = standing.Sum(t => t.Quantity),
                    SentValue = standing.Sum(t => t.Value),
                    ReceivedQuantity = received.Sum(t => t.Received),
                    ReceivedValue = received.Sum(t => t.ReceivedValue),
                    Short = received.Sum(t => t.Quantity - t.Received),
                    TransitQuantity = transit.Sum(t => t.Quantity),
                    TransitValue = transit.Sum(t => t.Value),
                };
            })
            .OrderBy(p => p.From, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.To, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ReportData(pairs.Select(p => new object?[]
        {
            p.From, p.To, p.Documents, p.Cancelled, p.SentQuantity, Figures.Round2(p.SentValue), p.ReceivedQuantity, Figures.Round2(p.ReceivedValue), p.Short, p.TransitQuantity, Figures.Round2(p.TransitValue),
        }).ToList())
        {
            Totals = ["Total", null, pairs.Sum(p => p.Documents), pairs.Sum(p => p.Cancelled), pairs.Sum(p => p.SentQuantity), Figures.Round2(pairs.Sum(p => p.SentValue)), pairs.Sum(p => p.ReceivedQuantity),
                Figures.Round2(pairs.Sum(p => p.ReceivedValue)), pairs.Sum(p => p.Short), pairs.Sum(p => p.TransitQuantity), Figures.Round2(pairs.Sum(p => p.TransitValue))],
            Summary =
            [
                new("transfers", "Transfers", pairs.Sum(p => p.Documents), ReportValueType.Integer),
                new("sent", "Value sent", Figures.Round2(pairs.Sum(p => p.SentValue)), ReportValueType.Money),
                new("transit", "Value in transit", Figures.Round2(pairs.Sum(p => p.TransitValue)), ReportValueType.Money),
            ],
        };
    }
}

/// <summary>RPT-46: each store's requisitions by state, or the indents themselves with their age.</summary>
internal sealed class BranchRequisitionStatusReport : ReportDefinition
{
    private const string ByStore = "store";
    private const string ByIndent = "indent";

    public override ReportDescriptor Descriptor { get; } = new(
        "branch-requisition-status",
        "Branch requisition status report",
        ReportCategory.Indent,
        "Each store's requisitions in the period by state: waiting, partly issued, issued, rejected, cancelled or short-closed, and how long the oldest open one has waited. Or the indents themselves, with their age.",
        "Indents raised in the period by the chosen store (or by every store), by the state they are in now. Waiting = raised and waiting for approval, or approved and not yet issued; partly issued = some of it handed over; short-closed = closed with part still not issued. " +
        "Oldest open (days) = days since the oldest indent still open was raised. The indent view lists each indent with its age while it is open. " +
        "A branch is one of the hospital's stores; HC360 has no transfers between hospitals.",
        Audience.PharmacyOperations,
        [P.Period(), P.Facility(), P.Store(), P.Choice(ReportKeys.GroupBy, "Show by", [new(ByStore, "Store"), new(ByIndent, "Indent")], ByStore)],
        [
            C.Text("store", "Store"),
            C.Int("indents", "Indents"),
            C.Int("waiting", "Waiting"),
            C.Int("partly", "Partly issued"),
            C.Int("issued", "Issued"),
            C.Int("rejected", "Rejected"),
            C.Int("cancelled", "Cancelled"),
            C.Int("closed", "Short-closed"),
            C.Days("oldest", "Oldest open (days)"),
        ],
        new ReportChartHint(ReportChartType.StackedBar, "store", ["waiting", "partly", "issued", "rejected", "cancelled", "closed"]),
        DefaultSort: "store");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var indents = await IndentBooks.LoadAsync(ctx, ct, askingStoreOnly: true);
        var stores = await Names.StoresAsync(ctx, indents.Select(i => i.ToStoreId), ct);
        string Asking(Guid? id) => id is null ? "Direct to a department" : Labels.Name(stores, id);
        var today = ctx.Today;
        if (ctx.Args.Text(ReportKeys.GroupBy) == ByIndent)
        {
            var list = indents
                .Select(i => new object?[] { Asking(i.ToStoreId), i.Number, AnalyticsClock.LocalDate(i.RequestedAt), IndentWords.Status(i.Status), i.Age(today), i.Lines, i.Asked, i.Issued, i.Pending })
                .ToList();
            return new ReportData(list)
            {
                Columns =
                [
                    C.Text("store", "Store"),
                    C.Text("indent", "Indent no."),
                    C.Date("raisedOn", "Raised on"),
                    C.Text("status", "State"),
                    C.Days("age", "Open for (days)"),
                    C.Int("lines", "Lines"),
                    C.Dec("asked", "Quantity asked"),
                    C.Dec("issued", "Quantity issued"),
                    C.Dec("pending", "Quantity pending"),
                ],
                Chart = new ReportChartHint(ReportChartType.Table, "store", []),
                DefaultSort = "raisedOn",
                Totals = ["Total", null, null, null, null, indents.Sum(i => i.Lines), indents.Sum(i => i.Asked), indents.Sum(i => i.Issued), indents.Sum(i => i.Pending)],
                Summary = Headline(indents, today),
            };
        }

        var rows = indents
            .GroupBy(i => i.ToStoreId)
            .Select(g => (Store: Asking(g.Key), Indents: g.ToList()))
            .OrderBy(x => x.Store, StringComparer.OrdinalIgnoreCase)
            .Select(x =>
            {
                int Count(params IndentStatus[] statuses) => x.Indents.Count(i => statuses.Contains(i.Status));
                var oldest = x.Indents.Where(i => IndentWords.IsOpen(i.Status)).Select(i => i.Age(today)).Max();
                return new object?[]
                {
                    x.Store, x.Indents.Count, Count(IndentStatus.Pending, IndentStatus.Approved), Count(IndentStatus.PartiallyIssued), Count(IndentStatus.Issued), Count(IndentStatus.Rejected),
                    Count(IndentStatus.Cancelled), Count(IndentStatus.Closed), oldest,
                };
            })
            .ToList();
        int Total(int column) => rows.Sum(r => (int)r[column]!);

        return new ReportData(rows)
        {
            Totals = ["Total", Total(1), Total(2), Total(3), Total(4), Total(5), Total(6), Total(7), rows.Select(r => (int?)r[8]).Max()],
            Summary = Headline(indents, today),
        };
    }

    private static IReadOnlyList<ReportFigure> Headline(IReadOnlyList<IndentRow> indents, DateOnly today) =>
    [
        new("indents", "Indents", indents.Count, ReportValueType.Integer),
        new("open", "Still open", indents.Count(i => IndentWords.IsOpen(i.Status)), ReportValueType.Integer),
        new("oldest", "Oldest open (days)", indents.Where(i => IndentWords.IsOpen(i.Status)).Select(i => i.Age(today)).Max(), ReportValueType.Days),
    ];
}

/// <summary>RPT-47: what each store dispatched, and whether it arrived.</summary>
internal sealed class BranchDispatchStatusReport : ReportDefinition
{
    public override ReportDescriptor Descriptor { get; } = new(
        "branch-dispatch-status",
        "Branch dispatch status report",
        ReportCategory.Indent,
        "What each store dispatched in the period, the indent issues and the stock transfers, and whether it was received, with how long what is still in transit has been on the way.",
        "Indent issues and stock transfers dispatched in the period from the chosen store (or from every store). An indent issue is stock handed over against an indent: it is delivered when it is issued, so it has no later receipt. A transfer is in transit until the receiving store counts it in, " +
        "then received (with the date); a cancelled transfer returned its stock to the sender. Age is the days since a transfer still in transit was dispatched. Value is at cost. " +
        "A branch is one of the hospital's stores; HC360 has no transfers between hospitals.",
        Audience.PharmacyOperations,
        [P.Period(), P.Facility(), P.Store()],
        [
            C.Text("from", "Dispatched by"),
            C.Text("kind", "Kind"),
            C.Text("document", "Document"),
            C.Text("to", "To store"),
            C.DateTime("dispatchedAt", "Dispatched"),
            C.Int("lines", "Lines"),
            C.Dec("quantity", "Quantity"),
            C.Money("value", "Value at cost"),
            C.Text("status", "Status"),
            C.DateTime("receivedAt", "Received"),
            C.Days("age", "In transit for (days)"),
        ],
        null,
        DefaultSort: "dispatchedAt");

    private sealed record Dispatch(Guid FromStoreId, string Kind, string Document, Guid? ToStoreId, DateTimeOffset At, int Lines, decimal Quantity, decimal Value, string Status, DateTimeOffset? ReceivedAt);

    private sealed record TransferHead(Guid Id, Guid FromStoreId, string Number, Guid ToStoreId, DateTimeOffset DispatchedAt, TransferStatus Status, DateTimeOffset? ReceivedAt, int Lines, decimal Quantity, decimal Value);

    private sealed record IssueHead(Guid FromStoreId, string Number, Guid? ToStoreId, DateTimeOffset IssuedAt, int Lines, decimal Quantity, decimal Value);

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct)
    {
        var (start, end, storeId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId);
        var issues = await ctx.ListAsync(
            ctx.Db.Set<IndentIssue>().NotRemoved().AsNoTracking()
                .Where(i => i.IssuedAt >= start && i.IssuedAt < end && (storeId == null || i.FromStoreId == storeId))
                .Select(i => new IssueHead(i.FromStoreId, i.Number, i.ToStoreId, i.IssuedAt, i.Lines.Count(), i.Lines.Sum(l => l.Quantity), i.TotalValue)),
            ct);
        var transfers = await ctx.ListAsync(
            ctx.Db.Set<StockTransfer>().NotRemoved().AsNoTracking()
                .Where(t => t.DispatchedAt >= start && t.DispatchedAt < end && (storeId == null || t.FromStoreId == storeId))
                .Select(t => new TransferHead(t.Id, t.FromStoreId, t.Number, t.ToStoreId, t.DispatchedAt, t.Status, t.ReceivedAt, t.Lines.Count(), t.Lines.Sum(l => l.Quantity), t.Lines.Sum(l => l.Quantity * l.PurchaseRate))),
            ct);

        var dispatches = issues.Select(i => new Dispatch(i.FromStoreId, "Indent issue", i.Number, i.ToStoreId, i.IssuedAt, i.Lines, i.Quantity, i.Value, "Issued: handed over", null))
            .Concat(transfers.Select(t => new Dispatch(
                t.FromStoreId, "Stock transfer", t.Number, t.ToStoreId, t.DispatchedAt, t.Lines, t.Quantity, t.Value,
                t.Status switch { TransferStatus.InTransit => "In transit", TransferStatus.Received => "Received", _ => "Cancelled: returned to the sender" }, t.ReceivedAt)))
            .ToList();
        var stores = await Names.StoresAsync(ctx, dispatches.SelectMany(d => new[] { (Guid?)d.FromStoreId, d.ToStoreId }), ct);
        var today = ctx.Today;
        int? AgeOf(Dispatch d) => d.Status == "In transit" ? Math.Max(today.DayNumber - AnalyticsClock.LocalDate(d.At).DayNumber, 0) : null;
        var ordered = dispatches
            .OrderBy(d => Labels.Name(stores, d.FromStoreId), StringComparer.OrdinalIgnoreCase).ThenBy(d => d.At).ThenBy(d => d.Document, StringComparer.Ordinal)
            .ToList();
        var inTransit = ordered.Where(d => d.Status == "In transit").ToList();

        return new ReportData(ordered.Select(d => new object?[]
        {
            Labels.Name(stores, d.FromStoreId), d.Kind, d.Document, d.ToStoreId is null ? "Not named" : Labels.Name(stores, d.ToStoreId), d.At, d.Lines, d.Quantity, Figures.Round2(d.Value), d.Status, d.ReceivedAt, AgeOf(d),
        }).ToList())
        {
            Totals = ["Total", null, null, null, null, ordered.Sum(d => d.Lines), ordered.Sum(d => d.Quantity), Figures.Round2(ordered.Sum(d => d.Value)), null, null, null],
            Summary =
            [
                new("dispatches", "Dispatches", ordered.Count, ReportValueType.Integer),
                new("inTransit", "Still in transit", inTransit.Count, ReportValueType.Integer),
                new("transitValue", "Value in transit", Figures.Round2(inTransit.Sum(d => d.Value)), ReportValueType.Money),
                new("oldest", "Longest in transit (days)", inTransit.Select(AgeOf).Max(), ReportValueType.Days),
            ],
        };
    }
}
