using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;

/// <param name="Quantity">Invoiced quantity in purchase units.</param>
/// <param name="FreeQuantity">Free (scheme) quantity in purchase units.</param>
/// <param name="Rate">Rate per purchase unit excluding GST.</param>
/// <param name="Mrp">MRP printed on one purchase unit.</param>
/// <param name="AcceptShortExpiry">Confirms receipt of goods expiring within 90 days.</param>
/// <param name="UnitsPerPack">
/// Base units in one purchase unit of this supply, when the bill's strip or pack differs from the item master's (strips of
/// 15 where the item says 10); left out, the item's. A line received against a purchase order keeps the item's.
/// </param>
public sealed record GoodsReceiptLineInput(
    Guid ItemId,
    Guid? PurchaseOrderLineId,
    string? BatchNumber,
    DateOnly? ManufactureDate,
    DateOnly? ExpiryDate,
    decimal Quantity,
    decimal FreeQuantity,
    decimal Rate,
    decimal Mrp,
    decimal DiscountPercent,
    decimal? GstRate,
    bool AcceptShortExpiry,
    decimal? UnitsPerPack = null);

/// <param name="SendForApproval">
/// Ask, as the GRN is saved, for someone other than whoever entered it to check it against the supplier's invoice and post
/// it into stock (<see cref="SupplyChainPermissions.GrnApprove"/>); otherwise it stays a draft until asked for.
/// </param>
/// <param name="VendorInvoiceAmount">The invoice's total as the supplier printed it, for the checker to compare.</param>
/// <param name="RateVarianceReason">
/// Asking for a second person to accept rates above the purchase order's (<c>POST rate-variance-approval</c>): why the
/// supplier invoiced them, at least 10 characters.
/// </param>
/// <param name="TransportAmount">The transportation the supplier charged on the invoice, before any GST on it; none when left out.</param>
/// <param name="TransportGstRate">The rate of GST the supplier charged on the transportation; 0 when it charged none.</param>
public sealed record CreateGoodsReceiptRequest(
    Guid VendorId,
    Guid StoreId,
    Guid? PurchaseOrderId,
    string VendorInvoiceNumber,
    DateOnly? VendorInvoiceDate,
    DateOnly? ReceivedOn,
    string? Remarks,
    IReadOnlyList<GoodsReceiptLineInput> Lines,
    bool SendForApproval,
    decimal? VendorInvoiceAmount = null,
    string? RateVarianceReason = null,
    decimal TransportAmount = 0m,
    decimal TransportGstRate = 0m);

/// <param name="ApprovalId">The request for a second person to post it, when one was asked for.</param>
public sealed record GoodsReceiptCreated(Guid Id, string Number, GoodsReceiptStatus Status, decimal NetAmount, Guid? ApprovalId = null);

public sealed record GoodsReceiptListItem(
    Guid Id,
    string Number,
    Guid VendorId,
    string VendorName,
    Guid StoreId,
    string StoreName,
    string VendorInvoiceNumber,
    DateOnly? VendorInvoiceDate,
    DateOnly ReceivedOn,
    GoodsReceiptStatus Status,
    decimal NetAmount,
    Guid? PurchaseOrderId);

public sealed record GoodsReceiptLineDto(
    Guid Id,
    Guid ItemId,
    string ItemName,
    Guid? PurchaseOrderLineId,
    string BatchNumber,
    DateOnly? ManufactureDate,
    DateOnly? ExpiryDate,
    decimal Quantity,
    decimal FreeQuantity,
    decimal Rate,
    decimal Mrp,
    decimal DiscountPercent,
    decimal GstRate,
    decimal TaxableAmount,
    decimal CgstAmount,
    decimal SgstAmount,
    decimal IgstAmount,
    decimal LineTotal,
    decimal BaseQuantity,
    decimal UnitCost,
    decimal UnitMrp,
    Guid? StockBatchId,
    string? ItemCode = null,
    string? BaseUnit = null,
    decimal UnitsPerPack = 1,
    string? PurchaseUnit = null);

/// <param name="TransportGstAmount">The GST on the transportation, which is in the CGST and SGST (or IGST) of the receipt.</param>
public sealed record GoodsReceiptDetail(
    Guid Id,
    string Number,
    Guid VendorId,
    string VendorName,
    string? VendorGstin,
    Guid StoreId,
    string StoreName,
    Guid? PurchaseOrderId,
    string VendorInvoiceNumber,
    DateOnly? VendorInvoiceDate,
    DateOnly ReceivedOn,
    bool IsInterState,
    GoodsReceiptStatus Status,
    string? Remarks,
    DateTimeOffset? PostedAt,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal TaxableAmount,
    decimal CgstAmount,
    decimal SgstAmount,
    decimal IgstAmount,
    decimal RoundOff,
    decimal NetAmount,
    IReadOnlyList<GoodsReceiptLineDto> Lines,
    uint Version,
    decimal? VendorInvoiceAmount = null,
    DateTimeOffset? ApprovalWaitingSince = null,
    decimal TransportAmount = 0m,
    decimal TransportGstRate = 0m,
    decimal TransportGstAmount = 0m);

public sealed class CreateGoodsReceiptRequestValidator : AbstractValidator<CreateGoodsReceiptRequest>
{
    public CreateGoodsReceiptRequestValidator()
    {
        RuleFor(x => x.VendorId).NotEmpty();
        RuleFor(x => x.StoreId).NotEmpty();
        RuleFor(x => x.VendorInvoiceNumber).NotEmpty().MaximumLength(40).WithMessage("Enter the vendor's invoice number.");
        RuleFor(x => x.Remarks).SafeText(1000);
        RuleFor(x => x.RateVarianceReason).SafeText(500);
        RuleFor(x => x.VendorInvoiceAmount).GreaterThanOrEqualTo(0).WithMessage("Enter the invoice total as printed, or leave it empty.")
            .PrecisionScale(18, 2, true).WithMessage("Use at most 2 decimal places.");
        RuleFor(x => x.TransportAmount).GreaterThanOrEqualTo(0).WithMessage("Enter the transportation as printed, or leave it empty.")
            .PrecisionScale(18, 2, true).WithMessage("Use at most 2 decimal places.");
        RuleFor(x => x.TransportGstRate).Must(GstCalculator.IsStandardRate).WithMessage("Use a notified GST rate.");
        RuleFor(x => x.Lines).NotEmpty().WithMessage("Add at least one received item.")
            .Must(l => l.Count <= 300).WithMessage("A GRN can have at most 300 lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ItemId).NotEmpty();
            line.RuleFor(l => l.BatchNumber).MaximumLength(40);
            line.RuleFor(l => l.Quantity).GreaterThanOrEqualTo(0);
            line.RuleFor(l => l.FreeQuantity).GreaterThanOrEqualTo(0);
            line.RuleFor(l => l).Must(l => l.Quantity + l.FreeQuantity > 0).WithName("quantity").WithMessage("Enter the received quantity.");
            line.RuleFor(l => l.Rate).GreaterThanOrEqualTo(0);
            line.RuleFor(l => l.Mrp).GreaterThanOrEqualTo(0);
            line.RuleFor(l => l.UnitsPerPack).GreaterThan(0).WithMessage("Enter how many units one strip or pack has.")
                .LessThanOrEqualTo(100_000).WithMessage("Check how many units one strip or pack has.")
                .PrecisionScale(18, 3, true).WithMessage("Use at most 3 decimal places.");
            line.RuleFor(l => l.DiscountPercent).InclusiveBetween(0, 100);
            line.RuleFor(l => l.GstRate).Must(r => r is null || GstCalculator.IsStandardRate(r.Value)).WithMessage("Use a notified GST rate.");
        });
    }
}
