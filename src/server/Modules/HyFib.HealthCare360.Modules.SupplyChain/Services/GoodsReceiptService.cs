using System.Globalization;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>The goods receipt a second person is asked to post into stock.</summary>
public sealed record GoodsReceiptPostingPayload(Guid GoodsReceiptId);

/// <summary>
/// One line of a receipt priced above the purchase order's: the order's line (rate, discount, quantity and free quantity,
/// and the net unit cost they come to) against the line invoiced, and what the difference comes to over the units received.
/// </summary>
public sealed record RateVarianceLine(
    Guid OrderLineId, string ItemName,
    decimal OrderRate, decimal OrderDiscountPercent, decimal OrderQuantity, decimal OrderFreeQuantity, decimal OrderNetCost,
    decimal Rate, decimal DiscountPercent, decimal Quantity, decimal FreeQuantity, decimal NetCost, decimal ExcessAmount, string Why);

/// <summary>
/// One line of the receipt as asked: what an approval of its rates is bound to. Besides the line's quantities and rates, the
/// quantities already received or entered against the order line (the judgement depends on them) and the net unit cost and
/// amount above the order that were judged, so an approval never covers a worse figure than the one the approver saw.
/// </summary>
public sealed record ReceiptLineBinding(
    Guid OrderLineId, decimal Quantity, decimal FreeQuantity, decimal Rate, decimal DiscountPercent,
    decimal ReceivedQuantity, decimal ReceivedFreeQuantity, decimal NetCost, decimal ExcessAmount);

/// <summary>A receipt line as judged against its order line: the item, the order line it names and what it brings.</summary>
internal sealed record LineFigures(Guid ItemId, string ItemName, Guid? OrderLineId, decimal Quantity, decimal FreeQuantity, decimal Rate, decimal DiscountPercent);

/// <summary>
/// The rates a second person is asked to accept for one vendor invoice received against a purchase order: the lines above
/// the order's, and every line of the receipt with its quantities and rates, which the receipt entered must match.
/// </summary>
public sealed record GoodsReceiptRateVariancePayload(
    Guid VendorId, Guid PurchaseOrderId, string InvoiceNumber, IReadOnlyList<RateVarianceLine> Lines, IReadOnlyList<ReceiptLineBinding> Receipt);

/// <summary>A line of a receivable purchase order of the vendor for an item a receipt with no order brings: what is still pending on it, at what net unit cost.</summary>
public sealed record OpenOrderLine(Guid OrderId, string OrderNumber, Guid ItemId, string ItemName, decimal PendingQuantity, decimal NetCost);

/// <summary>A receipt's lines checked against the order: the lines above its net unit cost, and the receipt's lines as entered.</summary>
internal sealed record OrderCheck(IReadOnlyList<RateVarianceLine> Variances, IReadOnlyList<ReceiptLineBinding> Receipt);

/// <summary>
/// Goods receipt (INV-03): validates the vendor invoice (duplicate invoice, drug licence, expiry, rate ≤ MRP),
/// converts purchase units to base units and posts batches through <see cref="StockService"/>, updating the
/// purchase order's received quantities in the same transaction. A receipt goes into stock only when someone other than
/// whoever entered it, and other than whoever asked, approves it (maker-checker, <see cref="SupplyChainPermissions.GrnApprove"/>).
/// </summary>
public sealed class GoodsReceiptService(
    HospitalDbContext db, INumberSeries numbers, StockService stock, ICurrentUser currentUser, IApprovals approvals, ISettingsService settings,
    IAuditLogger audit, TimeProvider time)
{
    public const string ReferenceModule = "supplychain.grn";

    /// <summary>The approval that posts a goods receipt into stock.</summary>
    public const string ApprovalKind = "purchase.grn";

    /// <summary>The approval of a rate above the purchase order's, for one vendor invoice.</summary>
    public const string RateVarianceKind = "purchase.grn_rate_variance";

    internal const string RateVarianceSubject = "GoodsReceiptInvoice";

    private const int MinimumReasonLength = 10;

    public async Task<Result<GoodsReceiptCreated>> CreateAsync(CreateGoodsReceiptRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        var today = HospitalClock.Today(time);
        var receivedOn = request.ReceivedOn ?? today;
        if (receivedOn > today)
        {
            return Error.Field("receivedOn", "The receipt date cannot be in the future.");
        }

        var vendor = await db.Set<Vendor>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == request.VendorId, ct);
        if (vendor is null || !vendor.IsActive)
        {
            return Error.Field("vendorId", "Choose an active vendor.");
        }

        if (!await db.Set<Store>().AnyAsync(s => s.Id == request.StoreId && s.IsActive, ct))
        {
            return Error.Field("storeId", "Choose an active store of this facility.");
        }

        var invoice = request.VendorInvoiceNumber.Trim().ToUpperInvariant();
        if (await db.Set<GoodsReceiptNote>().AnyAsync(g => g.VendorId == vendor.Id && g.VendorInvoiceNumber == invoice && g.Status != GoodsReceiptStatus.Cancelled, ct))
        {
            return Error.Conflict("grn.duplicate_invoice", $"Invoice {invoice} from {vendor.Name} has already been received.");
        }

        var itemIds = request.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Set<Item>().AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        if (itemIds.Any(id => !items.TryGetValue(id, out var item) || !item.IsActive))
        {
            return Error.Field("lines", "One of the items is unknown or inactive.");
        }

        // Drugs may only be bought from a supplier holding a valid wholesale drug licence (Form 20B/21B).
        if (items.Values.Any(i => i.Type == ItemType.Drug)
            && (string.IsNullOrWhiteSpace(vendor.DrugLicenseNumber) || vendor.DrugLicenseValidUntil < receivedOn))
        {
            return Error.Rule("grn.vendor_licence", $"{vendor.Name} has no valid drug licence on record; medicines cannot be received from this vendor.");
        }

        PurchaseOrder? order = null;
        if (request.PurchaseOrderId is { } orderId)
        {
            var loaded = await LoadOrderAsync(orderId, vendor, request.StoreId, ct);
            if (loaded.IsFailure)
            {
                return loaded.Error!;
            }

            order = loaded.Value;
        }

        // On a receipt against a purchase order a line for an ordered item names that order's line, and costs no more per
        // unit than it (beyond the facility's tolerance) unless a second person has accepted these quantities and rates for
        // this invoice, and no receipt has used that acceptance yet. An item the order does not have is entered with it.
        IReadOnlyList<RateVarianceLine> variances = [];
        ApprovalRequest? accepted = null;
        if (order is not null)
        {
            var checkedLines = await CheckOrderLinesAsync(order, request.Lines, items, facilityId, ct);
            if (checkedLines.IsFailure)
            {
                return checkedLines.Error!;
            }

            variances = checkedLines.Value.Variances;
            if (variances.Count > 0)
            {
                accepted = await FindVarianceApprovalAsync(order, vendor.Id, invoice, checkedLines.Value, ct);
                if (accepted is null)
                {
                    return RateAboveOrder(order, variances);
                }
            }
        }

        var facilityGstin = await db.Set<Facility>().Where(f => f.Id == facilityId).Select(f => f.Gstin).FirstOrDefaultAsync(ct);
        var grn = new GoodsReceiptNote
        {
            FacilityId = facilityId,
            VendorId = vendor.Id,
            StoreId = request.StoreId,
            PurchaseOrderId = order?.Id,
            RateVarianceApprovalId = accepted?.Id,
            VendorInvoiceNumber = invoice,
            VendorInvoiceDate = request.VendorInvoiceDate,
            VendorInvoiceAmount = request.VendorInvoiceAmount,
            TransportAmount = request.TransportAmount,
            TransportGstRate = request.TransportAmount > 0 ? request.TransportGstRate : 0m,
            ReceivedOn = receivedOn,
            IsInterState = Vendor.IsInterState(vendor.Gstin, facilityGstin),
            Remarks = request.Remarks?.Trim(),
        };

        foreach (var input in request.Lines)
        {
            var item = items[input.ItemId];
            if (order is null && input.PurchaseOrderLineId is not null)
            {
                return Error.Rule("grn.order_line_mismatch", $"{item.Name} does not match a line of the purchase order.");
            }

            // The order counts and prices the item in the item master's packs, so what is received against it does too.
            var unitsPerPack = input.UnitsPerPack ?? item.PurchaseUnitFactor;
            if (input.PurchaseOrderLineId is not null && unitsPerPack != item.PurchaseUnitFactor)
            {
                return Error.Rule("grn.pack_differs_from_order",
                    $"{item.Name} is ordered in packs of {StockErrors.Format(item.PurchaseUnitFactor)}, so it is received in them. For packs of {StockErrors.Format(unitsPerPack)}, "
                    + "enter the bill without the order, or correct the pack size in the item master first.");
            }

            grn.Lines.Add(new GoodsReceiptLine
            {
                GoodsReceiptNoteId = grn.Id,
                ItemId = item.Id,
                ItemName = item.Name,
                PurchaseOrderLineId = input.PurchaseOrderLineId,
                BatchNumber = StockService.NormalizeBatch(input.BatchNumber),
                ManufactureDate = input.ManufactureDate,
                ExpiryDate = input.ExpiryDate,
                Quantity = input.Quantity,
                FreeQuantity = input.FreeQuantity,
                Rate = input.Rate,
                Mrp = input.Mrp,
                DiscountPercent = input.DiscountPercent,
                GstRate = input.GstRate ?? item.GstRate,
                UnitsPerPurchaseUnit = unitsPerPack,
                RequiresBatch = item.TracksExpiry,
                // An implant's MRP is what its bill may charge at most (NPPA), so its batch must carry one, as a medicine's does.
                RequiresMrp = item.Type is ItemType.Drug or ItemType.Implant,
                AcceptShortExpiry = input.AcceptShortExpiry,
                CeilingPrice = PriceCeiling.AppliesTo(item.Type, item.CeilingPrice) ? item.CeilingPrice : null,
            });
        }

        grn.Recalculate();
        var valid = grn.Validate();
        if (valid.IsFailure)
        {
            return valid.Error!;
        }

        // Warning, not Critical: a second person (who holds the permission to approve purchases) accepted it.
        if (accepted is not null)
        {
            audit.Add(new AuditEntry(AuditCategories.Data, "grn.rate_variance_accepted",
                Fit($"GRN of invoice {invoice} from {vendor.Name} entered above purchase order {order!.Number}'s cost, accepted by {accepted.DecidedByName} "
                    + $"(approval {accepted.Id}, asked for by {accepted.RequestedByName}: {accepted.Reason}): "
                    + string.Join("; ", variances.Select(v => $"{v.ItemName} {Cost(v.OrderNetCost)} ordered, {Cost(v.NetCost)} invoiced a unit")), 1000))
            {
                EntityType = nameof(GoodsReceiptNote),
                EntityId = grn.Id.ToString(),
                Severity = AuditSeverity.Warning,
                Details = new
                {
                    purchaseOrder = order.Number,
                    invoice,
                    approvalId = accepted.Id,
                    approvedBy = accepted.DecidedByName,
                    askedBy = accepted.RequestedByName,
                    reason = accepted.Reason,
                    lines = variances,
                },
            });
        }

        // The receipt, and the request for a second person to post it, are kept together or not at all.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        grn.Number = await numbers.NextAsync(SupplyChainNumberSeries.GoodsReceipt, facilityId, ct);
        db.Add(grn);
        await db.SaveChangesAsync(ct);
        Guid? approvalId = null;
        if (request.SendForApproval)
        {
            var asked = await AskCoreAsync(grn, ct);
            if (asked.IsFailure)
            {
                return asked.Error!;
            }

            approvalId = asked.Value.Id;
        }

        await transaction.CommitAsync(ct);
        return new GoodsReceiptCreated(grn.Id, grn.Number, grn.Status, grn.NetAmount, approvalId);
    }

    /// <summary>
    /// Asks a second person to accept the rates of a receipt priced above its purchase order's (beyond the facility's tolerance):
    /// the receipt is entered once they have (<see cref="CreateAsync"/> checks the approval, for this vendor, invoice and rates).
    /// </summary>
    public async Task<Result<ApprovalRequestDto>> AskRateVarianceApprovalAsync(CreateGoodsReceiptRequest request, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return Error.Rule("facility.required", "Select a facility first.");
        }

        if (request.PurchaseOrderId is not { } orderId)
        {
            return Error.Rule("grn.no_order", "Rates are compared with a purchase order's, and this receipt has none.");
        }

        var vendor = await db.Set<Vendor>().AsNoTracking().FirstOrDefaultAsync(v => v.Id == request.VendorId, ct);
        if (vendor is null || !vendor.IsActive)
        {
            return Error.Field("vendorId", "Choose an active vendor.");
        }

        var loaded = await LoadOrderAsync(orderId, vendor, request.StoreId, ct);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var itemIds = request.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Set<Item>().AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        if (itemIds.Any(id => !items.TryGetValue(id, out var item) || !item.IsActive))
        {
            return Error.Field("lines", "One of the items is unknown or inactive.");
        }

        var order = loaded.Value;
        var invoice = request.VendorInvoiceNumber.Trim().ToUpperInvariant();
        if (await db.Set<GoodsReceiptNote>().AnyAsync(g => g.VendorId == vendor.Id && g.VendorInvoiceNumber == invoice && g.Status != GoodsReceiptStatus.Cancelled, ct))
        {
            return Error.Conflict("grn.duplicate_invoice", $"Invoice {invoice} from {vendor.Name} has already been received.");
        }

        var checkedLines = await CheckOrderLinesAsync(order, request.Lines, items, facilityId, ct);
        if (checkedLines.IsFailure)
        {
            return checkedLines.Error!;
        }

        var variances = checkedLines.Value.Variances;
        if (variances.Count == 0)
        {
            return Error.Rule("grn.no_rate_variance", $"No line costs more than purchase order {order.Number}'s beyond the tolerance, so there is nothing to approve.");
        }

        var reason = request.RateVarianceReason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < MinimumReasonLength)
        {
            return Error.Field("rateVarianceReason", $"Say why the supplier invoiced above the order, at least {MinimumReasonLength} characters.");
        }

        var tolerance = await settings.RateTolerancePercentAsync(facilityId, ct);
        var excess = variances.Sum(v => v.ExcessAmount);
        List<ApprovalDetail> details =
        [
            new("Supplier", vendor.Name),
            new("Supplier's invoice", invoice),
            new("Purchase order", order.Number),
            new("Tolerance above the order's cost", $"{tolerance.ToString("0.##", CultureInfo.InvariantCulture)} %"),
            .. variances.Select(v => new ApprovalDetail(v.ItemName,
                $"ordered {Quantity(v.OrderQuantity, v.OrderFreeQuantity)} at {DocumentFormat.Money(v.OrderRate)} less {Percent(v.OrderDiscountPercent)}, "
                + $"{DocumentFormat.Money(v.OrderNetCost)} a unit; invoiced {Quantity(v.Quantity, v.FreeQuantity)} at {DocumentFormat.Money(v.Rate)} less {Percent(v.DiscountPercent)}, "
                + $"{DocumentFormat.Money(v.NetCost)} a unit; {v.Why}; {DocumentFormat.Money(v.ExcessAmount)} above the order")),
            new("Above the order in all", DocumentFormat.Money(excess)),
        ];
        return await approvals.RequestAsync(
            RateVarianceKind,
            new ApprovalSubject(RateVarianceSubject, VarianceSubjectId(vendor.Id, invoice), null, facilityId, null),
            new GoodsReceiptRateVariancePayload(vendor.Id, order.Id, invoice, variances, checkedLines.Value.Receipt),
            Fit($"Invoice {invoice} from {vendor.Name} priced above purchase order {order.Number}: {variances.Count} line(s), {DocumentFormat.Money(excess)} above the order", 300),
            details,
            reason,
            ct);
    }

    /// <summary>
    /// Makes an approved rate variance known: it changes nothing itself, the receipt is entered against it. The checker may not
    /// be one of the order's makers (<see cref="PurchaseOrder.MakerPart"/>): whoever raised it, changed its draft (its rates
    /// among them) or submitted it agreed its rates, and a higher one is not theirs to accept.
    /// </summary>
    internal async Task<Result<string>> ApplyRateVarianceAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<GoodsReceiptRateVariancePayload>(approval.Payload);
        var order = await db.Set<PurchaseOrder>().AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == asked.PurchaseOrderId, ct);
        if (order is null)
        {
            return Error.NotFound(nameof(PurchaseOrder), asked.PurchaseOrderId);
        }

        if (order.MakerPart(currentUser.UserId) is { } part)
        {
            return Error.Forbidden("grn.rate_variance_raiser",
                $"You {part} purchase order {order.Number}: someone else who approves purchases accepts a cost above the one it was approved at.");
        }

        if (!order.IsReceivable)
        {
            return Error.Rule("approval.stale", "The purchase order can no longer receive goods, so the rates were not accepted.");
        }

        if (asked.Lines.Any(l => order.Lines.FirstOrDefault(o => o.Id == l.OrderLineId) is not { } o
            || o.Rate != l.OrderRate || o.DiscountPercent != l.OrderDiscountPercent || o.Quantity != l.OrderQuantity || o.FreeQuantity != l.OrderFreeQuantity))
        {
            return Error.Rule("approval.stale", $"Purchase order {order.Number}'s rates changed after this was asked for. Ask again.");
        }

        return $"Rates accepted for invoice {asked.InvoiceNumber} against {order.Number}";
    }

    /// <summary>
    /// The vendor's receivable orders into the store with lines still pending for any of the items, with each line's net unit
    /// cost. A receipt with no order is not compared with them; whoever enters it, and the second person who posts it, are told
    /// that they exist.
    /// </summary>
    public async Task<IReadOnlyList<OpenOrderLine>> OpenOrdersAsync(Guid vendorId, Guid storeId, IReadOnlyCollection<Guid> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var orders = await db.Set<PurchaseOrder>().AsNoTracking().Include(o => o.Lines)
            .Where(o => o.VendorId == vendorId && o.StoreId == storeId
                && (o.Status == PurchaseOrderStatus.Approved || o.Status == PurchaseOrderStatus.Sent || o.Status == PurchaseOrderStatus.PartiallyReceived))
            .OrderBy(o => o.Number).ToListAsync(ct);
        return orders.SelectMany(o => o.Lines.Where(l => itemIds.Contains(l.ItemId) && l.PendingQuantity > 0m)
                .Select(l => new OpenOrderLine(o.Id, o.Number, l.ItemId, l.ItemName, l.PendingQuantity,
                    OrderRate.NetUnitCost(l.Rate, l.DiscountPercent, l.Quantity, l.FreeQuantity))))
            .ToList();
    }

    private async Task<Result<PurchaseOrder>> LoadOrderAsync(Guid orderId, Vendor vendor, Guid storeId, CancellationToken ct)
    {
        var order = await db.Set<PurchaseOrder>().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
        {
            return Error.NotFound(nameof(PurchaseOrder), orderId);
        }

        if (order.VendorId != vendor.Id || order.StoreId != storeId)
        {
            return Error.Rule("grn.order_mismatch", $"Purchase order {order.Number} is for a different vendor or store.");
        }

        if (!order.IsReceivable)
        {
            return Error.Rule("po.not_receivable", $"Purchase order {order.Number} is {order.Status} and cannot receive goods.");
        }

        return order;
    }

    /// <summary>
    /// A line for an item of the order names the order's line for it (refused otherwise); one for an item that is not on the
    /// order names none, and has nothing to be compared with. The lines whose net unit cost (rate less
    /// discount, over the quantity and free quantity) is above the order line's beyond the facility's tolerance, or that leave
    /// the free goods short of or beyond the order, are returned, with the receipt's lines as entered. The quantities already
    /// received on an order line include the other receipts entered and not yet posted.
    /// </summary>
    private async Task<Result<OrderCheck>> CheckOrderLinesAsync(
        PurchaseOrder order, IReadOnlyList<GoodsReceiptLineInput> lines, IReadOnlyDictionary<Guid, Item> items, Guid facilityId, CancellationToken ct)
    {
        var figures = lines.Select(l => new LineFigures(l.ItemId, items[l.ItemId].Name, l.PurchaseOrderLineId, l.Quantity, l.FreeQuantity, l.Rate, l.DiscountPercent)).ToList();
        var entered = await EnteredAgainstAsync(order.Id, null, ct);
        return JudgeLines(order, figures, entered, await settings.RateTolerancePercentAsync(facilityId, ct));
    }

    /// <summary>The quantity and free quantity of each order line on the draft receipts (not cancelled, not posted) of the order, except one.</summary>
    private async Task<Dictionary<Guid, (decimal Quantity, decimal Free)>> EnteredAgainstAsync(Guid orderId, Guid? exceptReceipt, CancellationToken ct)
    {
        var rows = await db.Set<GoodsReceiptNote>().AsNoTracking()
            .Where(g => g.PurchaseOrderId == orderId && g.Status == GoodsReceiptStatus.Draft && g.Id != exceptReceipt)
            .SelectMany(g => g.Lines)
            .Where(l => l.PurchaseOrderLineId != null)
            .Select(l => new { Line = l.PurchaseOrderLineId!.Value, l.Quantity, l.FreeQuantity })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Line).ToDictionary(g => g.Key, g => (g.Sum(r => r.Quantity), g.Sum(r => r.FreeQuantity)));
    }

    private static Result<OrderCheck> JudgeLines(
        PurchaseOrder order, IReadOnlyList<LineFigures> lines, IReadOnlyDictionary<Guid, (decimal Quantity, decimal Free)> entered, decimal tolerance)
    {
        var variances = new List<RateVarianceLine>();
        var receipt = new List<ReceiptLineBinding>();
        var earlier = new Dictionary<Guid, (decimal Quantity, decimal Free)>();
        foreach (var input in lines)
        {
            // The supplier's invoice is entered once, with every item on it: one the order does not have goes in beside the
            // order's lines, and whoever posts the receipt is told which they are.
            if (input.OrderLineId is null && order.Lines.All(l => l.ItemId != input.ItemId))
            {
                continue;
            }

            var orderLine = input.OrderLineId is { } orderLineId ? order.Lines.FirstOrDefault(l => l.Id == orderLineId && l.ItemId == input.ItemId) : null;
            if (orderLine is null)
            {
                return Error.Rule("grn.order_line_mismatch", input.OrderLineId is null
                    ? $"{input.ItemName} is on purchase order {order.Number}: enter it against the order's line, so its quantity and rate are checked."
                    : $"{input.ItemName} does not match the line of purchase order {order.Number} it names.");
            }

            // Everything received against the line: posted, entered on other drafts, and on earlier lines of this receipt.
            var other = entered.GetValueOrDefault(orderLine.Id);
            var before = earlier.GetValueOrDefault(orderLine.Id);
            var receivedQuantity = orderLine.ReceivedQuantity + other.Quantity + before.Quantity;
            var receivedFree = orderLine.ReceivedFreeQuantity + other.Free + before.Free;
            earlier[orderLine.Id] = (before.Quantity + input.Quantity, before.Free + input.FreeQuantity);

            var judged = OrderRate.Judge(
                orderLine.Rate, orderLine.DiscountPercent, orderLine.Quantity, orderLine.FreeQuantity, receivedQuantity, receivedFree,
                input.Rate, input.DiscountPercent, input.Quantity, input.FreeQuantity, tolerance);
            receipt.Add(new ReceiptLineBinding(orderLine.Id, input.Quantity, input.FreeQuantity, input.Rate, input.DiscountPercent,
                receivedQuantity, receivedFree, judged.NetCost, judged.Excess));
            if (judged.Needed)
            {
                variances.Add(new RateVarianceLine(
                    orderLine.Id, input.ItemName, orderLine.Rate, orderLine.DiscountPercent, orderLine.Quantity, orderLine.FreeQuantity, judged.OrderNetCost,
                    input.Rate, input.DiscountPercent, input.Quantity, input.FreeQuantity, judged.NetCost, judged.Excess, judged.Why));
            }
        }

        return new OrderCheck(variances, receipt);
    }

    /// <summary>
    /// The receipt judged again as it is posted, against the order as it is then: refused when a line is priced above the order
    /// or leaves the free goods short of or beyond it, unless the approval it was entered with still covers exactly this.
    /// </summary>
    private async Task<Result> CheckAtPostingAsync(GoodsReceiptNote grn, PurchaseOrder order, CancellationToken ct)
    {
        var figures = grn.Lines.Where(l => l.PurchaseOrderLineId is not null)
            .Select(l => new LineFigures(l.ItemId, l.ItemName, l.PurchaseOrderLineId, l.Quantity, l.FreeQuantity, l.Rate, l.DiscountPercent)).ToList();
        var judged = JudgeLines(order, figures, new Dictionary<Guid, (decimal Quantity, decimal Free)>(), await settings.RateTolerancePercentAsync(grn.FacilityId, ct));
        if (judged.IsFailure)
        {
            return judged.Error!;
        }

        if (judged.Value.Variances.Count == 0)
        {
            return Result.Success();
        }

        if (grn.RateVarianceApprovalId is not { } approvalId)
        {
            return RateAboveOrder(order, judged.Value.Variances);
        }

        var approval = await db.Set<ApprovalRequest>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == approvalId, ct);
        return approval is not null && Covers(ApprovalPayload.Read<GoodsReceiptRateVariancePayload>(approval.Payload), order, grn.VendorId, judged.Value)
            ? Result.Success()
            : Error.Rule("approval.stale",
                $"Purchase order {order.Number} has received goods since the rates of GRN {grn.Number} were accepted, so what was accepted no longer covers it. Ask again.");
    }

    private static Error RateAboveOrder(PurchaseOrder order, IReadOnlyList<RateVarianceLine> variances) => new(OrderRate.ErrorCode,
        $"Purchase order {order.Number}: "
        + string.Join("; ", variances.Select(v => $"{v.ItemName}: {v.Why} ({Cost(v.NetCost)} a unit invoiced, {Cost(v.OrderNetCost)} ordered)"))
        + ". Ask a second person who approves purchases to accept these quantities and rates, with the reason, then enter the receipt.")
    {
        Data = new { purchaseOrder = order.Number, lines = variances },
    };

    /// <summary>
    /// The approval, of those a second person gave for this vendor's invoice, that covers exactly this receipt's quantities and
    /// rates against this order's lines as they are now, and that no receipt (a cancelled draft included) has used.
    /// </summary>
    private async Task<ApprovalRequest?> FindVarianceApprovalAsync(PurchaseOrder order, Guid vendorId, string invoice, OrderCheck check, CancellationToken ct)
    {
        var subjectId = VarianceSubjectId(vendorId, invoice);
        var approved = await db.Set<ApprovalRequest>().AsNoTracking()
            .Where(r => r.Kind == RateVarianceKind && r.SubjectType == RateVarianceSubject && r.SubjectId == subjectId && r.Status == ApprovalStatus.Approved)
            .OrderByDescending(r => r.DecidedAt).ToListAsync(ct);
        if (approved.Count == 0)
        {
            return null;
        }

        var ids = approved.Select(r => r.Id).ToList();
        var used = await db.Set<GoodsReceiptNote>().AsNoTracking().IgnoreQueryFilters()
            .Where(g => g.RateVarianceApprovalId != null && ids.Contains(g.RateVarianceApprovalId.Value))
            .Select(g => g.RateVarianceApprovalId!.Value).ToListAsync(ct);
        return approved.Where(r => !used.Contains(r.Id))
            .FirstOrDefault(r => Covers(ApprovalPayload.Read<GoodsReceiptRateVariancePayload>(r.Payload), order, vendorId, check));
    }

    private static bool Covers(GoodsReceiptRateVariancePayload approved, PurchaseOrder order, Guid vendorId, OrderCheck check) =>
        approved.PurchaseOrderId == order.Id && approved.VendorId == vendorId
        && InOrder(approved.Receipt).SequenceEqual(InOrder(check.Receipt))
        && check.Variances.All(v => approved.Lines.Any(a => a.OrderLineId == v.OrderLineId && a.OrderRate == v.OrderRate
            && a.OrderDiscountPercent == v.OrderDiscountPercent && a.OrderQuantity == v.OrderQuantity && a.OrderFreeQuantity == v.OrderFreeQuantity));

    private static IEnumerable<ReceiptLineBinding> InOrder(IEnumerable<ReceiptLineBinding> lines) =>
        lines.OrderBy(l => l.OrderLineId).ThenBy(l => l.Quantity).ThenBy(l => l.FreeQuantity).ThenBy(l => l.Rate).ThenBy(l => l.DiscountPercent)
            .ThenBy(l => l.ReceivedQuantity).ThenBy(l => l.ReceivedFreeQuantity);

    private static string Quantity(decimal quantity, decimal free) =>
        free > 0 ? $"{StockErrors.Format(quantity)} + {StockErrors.Format(free)} free" : StockErrors.Format(quantity);

    private static string Cost(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Percent(decimal value) => $"{value.ToString("0.##", CultureInfo.InvariantCulture)} %";

    /// <summary>The same id for the same vendor and invoice number, so a second invoice of the order does not wait behind the first.</summary>
    private static Guid VarianceSubjectId(Guid vendorId, string invoice) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{vendorId:N}|{invoice}"))[..16]);

    /// <summary>Asks for someone other than whoever entered the draft to check it against the supplier's invoice and post it.</summary>
    public async Task<Result<ApprovalRequestDto>> AskApprovalAsync(Guid id, CancellationToken ct)
    {
        var grn = await db.Set<GoodsReceiptNote>().AsNoTracking().Include(g => g.Lines).FirstOrDefaultAsync(g => g.Id == id, ct);
        if (grn is null)
        {
            return Error.NotFound(nameof(GoodsReceiptNote), id);
        }

        if (grn.Status != GoodsReceiptStatus.Draft)
        {
            return Error.Rule("grn.not_draft", $"GRN {grn.Number} is already {grn.Status}.");
        }

        var valid = grn.Validate();
        return valid.IsFailure ? valid.Error! : await AskCoreAsync(grn, ct);
    }

    /// <summary>When a request to post each receipt into stock has been waiting since, for those with one waiting.</summary>
    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ApprovalWaitingSinceAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        approvals.WaitingSinceAsync(ApprovalKind, nameof(GoodsReceiptNote), ids, ct);

    /// <summary>
    /// Posts an approved receipt into stock, in the approval's transaction (the approval saves): the receipt as it was when
    /// it was sent for approval, or not at all. The checker is the one who posts, and may not be whoever entered it.
    /// </summary>
    internal async Task<Result<string>> PostApprovedAsync(ApprovalRequest approval, CancellationToken ct)
    {
        var asked = ApprovalPayload.Read<GoodsReceiptPostingPayload>(approval.Payload);
        var grn = await db.Set<GoodsReceiptNote>().Include(g => g.Lines).FirstOrDefaultAsync(g => g.Id == asked.GoodsReceiptId, ct);
        if (grn is null)
        {
            return Error.NotFound(nameof(GoodsReceiptNote), asked.GoodsReceiptId);
        }

        if (grn.Version != approval.SubjectVersion)
        {
            return Error.Rule("approval.stale",
                $"GRN {grn.Number} changed after it was sent for approval (it is {grn.Status} now), so nothing went into stock.");
        }

        PurchaseOrder? order = null;
        if (grn.PurchaseOrderId is { } orderId)
        {
            order = await db.Set<PurchaseOrder>().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == orderId, ct);
        }

        var posted = await PostCoreAsync(grn, order, ct);
        return posted.IsFailure ? posted.Error! : $"GRN {grn.Number} posted into stock";
    }

    public async Task<Result> CancelAsync(Guid id, string reason, CancellationToken ct)
    {
        var grn = await db.Set<GoodsReceiptNote>().FirstOrDefaultAsync(g => g.Id == id, ct);
        if (grn is null)
        {
            return Error.NotFound(nameof(GoodsReceiptNote), id);
        }

        var result = grn.Cancel(reason.Trim(), time.GetUtcNow());
        if (result.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return result;
    }

    /// <summary>
    /// Asks a second person to post the receipt as saved, with what they check it against: the supplier's invoice as
    /// printed against the total worked out from the lines, the order it was received against, and short-dated goods accepted.
    /// </summary>
    private async Task<Result<ApprovalRequestDto>> AskCoreAsync(GoodsReceiptNote grn, CancellationToken ct)
    {
        var vendor = await db.Set<Vendor>().AsNoTracking().Where(v => v.Id == grn.VendorId).Select(v => v.Name).FirstOrDefaultAsync(ct) ?? string.Empty;
        var store = await db.Set<Store>().AsNoTracking().Where(s => s.Id == grn.StoreId).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? string.Empty;
        var order = grn.PurchaseOrderId is { } orderId
            ? await db.Set<PurchaseOrder>().AsNoTracking().Where(o => o.Id == orderId).Select(o => o.Number).FirstOrDefaultAsync(ct)
            : null;
        var shortDated = grn.Lines.Where(l => l.AcceptShortExpiry).Select(l => l.ItemName).ToList();
        List<ApprovalDetail> details =
        [
            new("GRN", grn.Number),
            new("Supplier", vendor),
            new("Supplier's invoice", grn.VendorInvoiceDate is { } invoiceDate
                ? $"{grn.VendorInvoiceNumber} of {DocumentFormat.Date(invoiceDate)}"
                : grn.VendorInvoiceNumber),
            new("Received", $"{DocumentFormat.Date(grn.ReceivedOn)}, into {store}"),
            new("Against purchase order", order ?? "None"),
            new("Lines", grn.Lines.Count.ToString(CultureInfo.InvariantCulture)),
            new("Total worked out from the lines", DocumentFormat.Money(grn.NetAmount)),
            new("Invoice total as printed", grn.VendorInvoiceAmount is { } printed ? DocumentFormat.Money(printed) : "Not entered"),
        ];
        if (grn.TransportAmount != 0)
        {
            var gst = grn.TransportTax().Gst;
            details.Insert(details.Count - 2, new("Transportation, in the total", gst == 0
                ? $"{DocumentFormat.Money(grn.TransportAmount)}, without GST"
                : $"{DocumentFormat.Money(grn.TransportAmount)}, and {DocumentFormat.Money(gst)} GST at {Percent(grn.TransportGstRate)}"));
        }

        if (grn.VendorInvoiceAmount is { } invoiceTotal)
        {
            details.Add(new("Difference", invoiceTotal == grn.NetAmount ? "None" : DocumentFormat.Money(grn.NetAmount - invoiceTotal)));
        }

        if (shortDated.Count > 0)
        {
            details.Add(new("Accepted though expiring within 90 days", string.Join(", ", shortDated)));
        }

        if (grn.RateVarianceApprovalId is { } varianceId
            && await db.Set<ApprovalRequest>().AsNoTracking().Where(r => r.Id == varianceId).Select(r => r.DecidedByName).FirstOrDefaultAsync(ct) is { } acceptedBy)
        {
            details.Add(new("Priced above the purchase order", $"Accepted by {acceptedBy}"));
        }

        // What no order's rate was compared with: every line of a direct purchase, and the items the order does not have.
        var unordered = grn.Lines.Where(l => l.PurchaseOrderLineId is null).ToList();
        if (order is not null && unordered.Count > 0)
        {
            details.Add(new("On the invoice but not on the purchase order (rates not compared)",
                Fit(string.Join("; ", unordered.Select(l => $"{l.ItemName}: {Quantity(l.Quantity, l.FreeQuantity)} at {DocumentFormat.Money(l.Rate)} less {Percent(l.DiscountPercent)}")), 900)));
        }

        // A pack that is not the item master's changes how much goes into stock and at what price a tablet: the checker is told.
        var packItems = grn.Lines.Select(l => l.ItemId).Distinct().ToList();
        var packs = await db.Set<Item>().AsNoTracking().Where(i => packItems.Contains(i.Id))
            .Select(i => new { i.Id, i.PurchaseUnit, i.PurchaseUnitFactor }).ToDictionaryAsync(i => i.Id, ct);
        var otherPacks = grn.Lines.Where(l => packs.TryGetValue(l.ItemId, out var pack) && pack.PurchaseUnitFactor != l.UnitsPerPurchaseUnit).ToList();
        if (otherPacks.Count > 0)
        {
            details.Add(new("Pack size different from the item master",
                Fit(string.Join("; ", otherPacks.Select(l =>
                    $"{l.ItemName} batch {l.BatchNumber}: {packs[l.ItemId].PurchaseUnit} of {StockErrors.Format(l.UnitsPerPurchaseUnit)}, item master {StockErrors.Format(packs[l.ItemId].PurchaseUnitFactor)}")), 900)));
        }

        var open = await OpenOrdersAsync(grn.VendorId, grn.StoreId, unordered.Select(l => l.ItemId).Distinct().ToList(), ct);
        if (open.Count > 0)
        {
            details.Add(new("Receivable orders of this supplier for the same items (not compared with this receipt)",
                Fit(string.Join("; ", open.Select(o => $"{o.OrderNumber}: {o.ItemName} at {Cost(o.NetCost)} a unit")), 900)));
        }

        return await approvals.RequestAsync(
            ApprovalKind,
            new ApprovalSubject(nameof(GoodsReceiptNote), grn.Id, grn.Version, grn.FacilityId, null),
            new GoodsReceiptPostingPayload(grn.Id),
            Fit($"GRN {grn.Number}: {vendor}, invoice {grn.VendorInvoiceNumber}, {DocumentFormat.Money(grn.NetAmount)}", 300),
            details,
            "Goods go into stock only when someone other than whoever entered them has checked them against the supplier's invoice.",
            ct);
    }

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private async Task<Result> PostCoreAsync(GoodsReceiptNote grn, PurchaseOrder? order, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var posted = grn.MarkPosted(currentUser.UserId, now);
        if (posted.IsFailure)
        {
            return posted;
        }

        // The ceiling as it is now: one lowered since the receipt was entered refuses a pack priced above it.
        var lineItems = grn.Lines.Select(l => l.ItemId).Distinct().ToList();
        var ceilings = await db.Set<Item>().AsNoTracking().Where(i => lineItems.Contains(i.Id))
            .Select(i => new { i.Id, i.Type, i.CeilingPrice, i.PurchaseUnitFactor })
            .ToDictionaryAsync(i => i.Id, i => (Price: PriceCeiling.AppliesTo(i.Type, i.CeilingPrice) ? i.CeilingPrice : null, i.PurchaseUnitFactor), ct);
        foreach (var line in grn.Lines)
        {
            var priced = line.CheckCeiling(ceilings.GetValueOrDefault(line.ItemId).Price);
            if (priced.IsFailure)
            {
                return priced;
            }
        }

        var reference = new StockReference(ReferenceModule, grn.Id, grn.Number, $"Invoice {grn.VendorInvoiceNumber}");

        // The order's lines as they are now: free goods short of or beyond the order, or a cost above it, are refused unless accepted.
        if (order is not null)
        {
            var judged = await CheckAtPostingAsync(grn, order, ct);
            if (judged.IsFailure)
            {
                return judged;
            }
        }

        // Every line's (store, item) lock in one ordered pass, as a cold-chain quarantine takes them: two never deadlock.
        await stock.LockAsync(grn.Lines.Select(l => (grn.StoreId, l.ItemId)), ct);
        foreach (var line in grn.Lines)
        {
            if (order is not null && line.PurchaseOrderLineId is { } orderLineId)
            {
                var received = order.RecordReceipt(orderLineId, line.Quantity, line.FreeQuantity, now);
                if (received.IsFailure)
                {
                    return received;
                }
            }

            // The pack passed its ceiling above. Its MRP a unit, rounded, can still read as above it when compared in the item
            // master's packs, which would stop the sale (strips of 15 of an item kept in strips of 10): it is then the ceiling.
            var (ceiling, itemPack) = ceilings.GetValueOrDefault(line.ItemId);
            var unitMrp = ceiling is { } most && PriceCeiling.UnitExceeds(line.UnitMrp, most, itemPack) ? most : line.UnitMrp;
            var movement = await stock.ReceiveAsync(
                new StockReceipt(grn.StoreId, line.ItemId, line.BatchNumber, line.ExpiryDate, line.ManufactureDate, line.BaseQuantity, unitMrp,
                    line.UnitCost, line.GstRate, grn.VendorId, grn.Id, grn.ReceivedOn),
                StockMovementType.Grn, reference, null, ct);
            if (movement.IsFailure)
            {
                return movement.Error!;
            }

            line.StockBatchId = movement.Value.BatchId;
        }

        return Result.Success();
    }
}

/// <summary>A goods receipt posted into stock: the store enters it, someone else checks it against the invoice and posts it.</summary>
internal sealed class GoodsReceiptApproval(GoodsReceiptService receipts) : IApprovalAction
{
    public string Kind => GoodsReceiptService.ApprovalKind;

    public string Title => "Goods receipt into stock";

    public string ApprovePermission => SupplyChainPermissions.GrnApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => receipts.PostApprovedAsync(request, ct);
}

/// <summary>
/// A cost invoiced above the purchase order's accepted: the store asks, someone who approves purchases decides, never whoever
/// asked or whoever raised the order.
/// </summary>
internal sealed class GoodsReceiptRateVarianceApproval(GoodsReceiptService receipts) : IApprovalAction
{
    public string Kind => GoodsReceiptService.RateVarianceKind;

    public string Title => "Goods receipt priced above the purchase order";

    // A cost above the order is an amendment of what whoever approves purchases approved.
    public string ApprovePermission => SupplyChainPermissions.PurchaseApprove;

    public Task<Result<string>> ApplyAsync(ApprovalRequest request, CancellationToken ct) => receipts.ApplyRateVarianceAsync(request, ct);
}
