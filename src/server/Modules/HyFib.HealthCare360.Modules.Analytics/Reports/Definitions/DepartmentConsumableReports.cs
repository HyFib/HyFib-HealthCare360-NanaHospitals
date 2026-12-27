using HyFib.HealthCare360.Modules.Analytics.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.Analytics.Reports.Definitions;

/// <summary>
/// What each department was given from the stores in the period: cleaning materials, stationery, linen, dressings and the
/// rest, by item or as one row a department. It reads the issue slips of the indents, which name the department (or its own
/// sub-store), because the stock ledger does not.
/// </summary>
internal sealed class DepartmentConsumablesReport : ReportDefinition
{
    private const string ByItem = "item";
    private const string ByDepartment = "department";

    private const string Consumables = "consumables";
    private const string Medicines = "medicines";
    private const string Everything = "all";

    private const string NoDepartment = "No department set";

    public override ReportDescriptor Descriptor { get; } = new(
        "department-consumables",
        "Consumables by department",
        ReportCategory.Pharmacy,
        "What the stores issued to each department in the period: every item with its quantity and its value at cost, or one row for each department.",
        "Indent issue slips made in the period, from the chosen store or from every store; what a department sends back is not taken off. The department is the one the indent names, or else the department of the sub-store that received the goods " +
        "(set on the store); a slip with neither is listed as \"" + NoDepartment + "\". Goods issued to a pharmacy or to a central store are left out: they are stock moving between stores, not a department's use. Stock transfers made without an indent, and what is sold, dispensed " +
        "or used on a patient, are not counted either. Consumables = every item but medicines (consumables, surgical items, implants, general items, linen, food and spare parts). Value at cost = quantity × the batch's unit cost on the slip, without GST.",
        Audience.Consumables,
        [
            P.Period(),
            P.Facility(),
            P.Choice(ReportKeys.GroupBy, "Show by", [new(ByItem, "Department and item"), new(ByDepartment, "Department")], ByItem),
            P.Department(),
            P.Choice(ReportKeys.Goods, "Goods", [new(Consumables, "Consumables (no medicines)"), new(Medicines, "Medicines"), new(Everything, "Everything")], Consumables),
            P.Store(),
        ],
        [
            C.Text("department", "Department"),
            C.Text("item", "Item"),
            C.Text("type", "Type"),
            C.Text("unit", "Unit"),
            C.Dec("quantity", "Quantity"),
            C.Money("value", "Value at cost"),
        ],
        null,
        DefaultSort: "department");

    public override async Task<ReportData> RunAsync(ReportContext ctx, CancellationToken ct) =>
        ctx.Args.Text(ReportKeys.GroupBy) == ByDepartment ? await ByDepartmentAsync(ctx, ct) : await ByItemAsync(ctx, ct);

    private static async Task<ReportData> ByItemAsync(ReportContext ctx, CancellationToken ct)
    {
        var groups = await ctx.ListAsync(
            Lines(ctx)
                .GroupBy(l => new { l.DepartmentId, l.ItemId, l.ItemName, l.Type, l.Unit })
                .OrderBy(g => g.Key.DepartmentId).ThenBy(g => g.Key.ItemName).ThenBy(g => g.Key.ItemId)
                .Select(g => new ItemRow(g.Key.DepartmentId, g.Key.ItemId, g.Key.ItemName, g.Key.Type, g.Key.Unit, g.Sum(l => l.Quantity), g.Sum(l => l.Value))),
            ct);
        var departments = await Names.DepartmentsAsync(ctx, groups.Select(g => g.DepartmentId), ct);
        var rows = groups
            .Select(g => (Department: Labels.Name(departments, g.DepartmentId, NoDepartment), Row: g))
            .OrderBy(x => x.Department, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Row.ItemName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ReportData(rows.Select(x => new object?[] { x.Department, x.Row.ItemName, TypeLabel(x.Row.Type), x.Row.Unit, x.Row.Quantity, Figures.Round2(x.Row.Value) }).ToList())
        {
            // The items are counted in units of their own (boxes, litres, pieces), so their quantities are not added up.
            Totals = ["Total", null, null, null, null, Figures.Round2(groups.Sum(g => g.Value))],
            Summary = Headline(groups.Select(g => g.DepartmentId).OfType<Guid>().Distinct().Count(), groups.Select(g => g.ItemId).Distinct().Count(), groups.Sum(g => g.Value)),
            Notes = NotesOn(groups.Any(g => g.DepartmentId is null)),
        };
    }

    private static async Task<ReportData> ByDepartmentAsync(ReportContext ctx, CancellationToken ct)
    {
        var groups = await ctx.ListAsync(
            Lines(ctx)
                .GroupBy(l => l.DepartmentId)
                .OrderBy(g => g.Key)
                .Select(g => new DepartmentRow(
                    g.Key, g.Select(l => l.ItemId).Distinct().Count(), g.Select(l => l.IssueId).Distinct().Count(), g.Max(l => l.IssuedAt), g.Sum(l => l.Value))),
            ct);
        var departments = await Names.DepartmentsAsync(ctx, groups.Select(g => g.DepartmentId), ct);
        var total = groups.Sum(g => g.Value);
        var rows = groups
            .Select(g => new object?[]
            {
                Labels.Name(departments, g.DepartmentId, NoDepartment), g.Items, g.Issues, AnalyticsClock.LocalDate(g.LastIssuedAt), Figures.Round2(g.Value), Figures.Share(g.Value, total),
            })
            .ToList();

        return new ReportData(rows)
        {
            Columns =
            [
                C.Text("department", "Department"),
                C.Int("items", "Items"),
                C.Int("issues", "Issue slips"),
                C.Date("lastIssued", "Last issued"),
                C.Money("value", "Value at cost"),
                C.Pct("share", "Share of value %"),
            ],
            Chart = new ReportChartHint(ReportChartType.Bar, "department", ["value"]),
            DefaultSort = "value",
            DefaultSortDescending = true,

            // An item two departments use would count twice, so the items are not added up.
            Totals = ["Total", null, groups.Sum(g => g.Issues), null, Figures.Round2(total), null],
            Summary = Headline(groups.Count(g => g.DepartmentId is not null), null, total),
            Notes = NotesOn(groups.Any(g => g.DepartmentId is null)),
        };
    }

    private static List<ReportFigure> Headline(int departments, int? items, decimal value)
    {
        List<ReportFigure> figures = [new("departments", "Departments", departments, ReportValueType.Integer)];
        if (items is { } count)
        {
            figures.Add(new("items", "Items", count, ReportValueType.Integer));
        }

        figures.Add(new("value", "Value at cost", Figures.Round2(value), ReportValueType.Money));
        return figures;
    }

    /// <summary>Says how goods without a department get one, when the report lists any.</summary>
    private static string[] NotesOn(bool anyWithoutDepartment) =>
        anyWithoutDepartment
            ? ["\"" + NoDepartment + "\" is what went to a sub-store that has no department. Set the department on the store (Inventory, Stores) and its past issues move under it."]
            : [];

    /// <summary>
    /// The lines issued to departments in the period. Not yet run: each view sums it in the database, so the row cap applies
    /// to the rows it shows and never cuts the lines a row adds up. A store or an item since removed still names its issues,
    /// so each is read with its removed rows, and only a removed slip is left out.
    /// </summary>
    private static IQueryable<IssuedLine> Lines(ReportContext ctx)
    {
        var (start, end, storeId, departmentId) = (ctx.Args.Start, ctx.Args.End, ctx.Args.StoreId, ctx.Args.DepartmentId);
        var goods = ctx.Args.Text(ReportKeys.Goods);
        var items = ctx.Db.Set<Item>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking();
        items = goods switch
        {
            Everything => items,
            Medicines => items.Where(i => i.Type == ItemType.Drug),
            _ => items.Where(i => i.Type != ItemType.Drug),
        };
        var lines =
            from l in ctx.Db.Set<IndentIssueLine>().AsNoTracking()
            join i in ctx.Db.Set<IndentIssue>().NotRemoved().AsNoTracking() on l.IndentIssueId equals i.Id
            join item in items on l.ItemId equals item.Id
            join s in ctx.Db.Set<Store>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking() on i.ToStoreId equals (Guid?)s.Id into receivers
            from receiver in receivers.DefaultIfEmpty()
            where i.IssuedAt >= start && i.IssuedAt < end && (storeId == null || i.FromStoreId == storeId)
                  && (receiver == null || (receiver.Type != StoreType.Pharmacy && receiver.Type != StoreType.Central))
            select new IssuedLine
            {
                DepartmentId = i.DepartmentId ?? receiver!.DepartmentId,
                IssueId = i.Id,
                IssuedAt = i.IssuedAt,
                ItemId = item.Id,
                ItemName = item.Name,
                Type = item.Type,
                Unit = item.BaseUnit,
                Quantity = l.Quantity,
                Value = l.Value,
            };
        return departmentId is null ? lines : lines.Where(l => l.DepartmentId == departmentId);
    }

    /// <summary>The item types in the words the inventory screens use.</summary>
    private static string TypeLabel(ItemType type) => type switch
    {
        ItemType.Drug => "Medicine",
        ItemType.Food => "Food and nutrition",
        ItemType.Spare => "Spare part",
        _ => Labels.Humanize(type.ToString()),
    };

    private sealed class IssuedLine
    {
        public Guid? DepartmentId { get; init; }
        public Guid IssueId { get; init; }
        public DateTimeOffset IssuedAt { get; init; }
        public Guid ItemId { get; init; }
        public string ItemName { get; init; } = string.Empty;
        public ItemType Type { get; init; }
        public string Unit { get; init; } = string.Empty;
        public decimal Quantity { get; init; }
        public decimal Value { get; init; }
    }

    private sealed record ItemRow(Guid? DepartmentId, Guid ItemId, string ItemName, ItemType Type, string Unit, decimal Quantity, decimal Value);

    private sealed record DepartmentRow(Guid? DepartmentId, int Items, int Issues, DateTimeOffset LastIssuedAt, decimal Value);
}
