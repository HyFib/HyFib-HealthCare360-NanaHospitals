using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Purchase;
using HyFib.HealthCare360.Modules.SupplyChain.Services;

namespace HyFib.HealthCare360.Modules.SupplyChain.Features.VendorAccounts;

public sealed record VendorPaymentAllocationInput(Guid GoodsReceiptId, decimal Amount);

/// <param name="Allocations">The purchase invoices (goods receipts) this payment settles and how much of it goes to each; what is left is an advance.</param>
public sealed record RecordVendorPaymentRequest(
    Guid VendorId, DateOnly PaidOn, VendorPaymentMode Mode, string? Reference, decimal Amount, string? Remarks, IReadOnlyList<VendorPaymentAllocationInput>? Allocations);

public sealed class RecordVendorPaymentRequestValidator : AbstractValidator<RecordVendorPaymentRequest>
{
    public RecordVendorPaymentRequestValidator()
    {
        RuleFor(x => x.VendorId).NotEmpty();
        RuleFor(x => x.PaidOn).NotEmpty();
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Reference).SafeText(60);
        RuleFor(x => x.Amount).GreaterThan(0).LessThanOrEqualTo(1_000_000_000);
        RuleFor(x => x.Remarks).SafeText(500);
        RuleFor(x => x.Allocations).Must(a => a is null || a.Count <= 200).WithMessage("A payment can settle at most 200 invoices.");
        RuleForEach(x => x.Allocations).ChildRules(a =>
        {
            a.RuleFor(l => l.GoodsReceiptId).NotEmpty();
            a.RuleFor(l => l.Amount).GreaterThan(0);
        });
    }
}

/// <param name="Amount">Owed to the supplier (positive) or an advance paid to it (negative).</param>
public sealed record SaveOpeningBalanceRequest(DateOnly AsOf, decimal Amount, string? Note, uint? Version);

public sealed class SaveOpeningBalanceRequestValidator : AbstractValidator<SaveOpeningBalanceRequest>
{
    public SaveOpeningBalanceRequestValidator()
    {
        RuleFor(x => x.AsOf).NotEmpty();
        RuleFor(x => x.Amount).InclusiveBetween(-1_000_000_000m, 1_000_000_000m);
        RuleFor(x => x.Note).SafeText(300);
    }
}

public sealed record VendorPaymentAllocationDto(Guid GoodsReceiptId, string VendorInvoiceNumber, decimal Amount);

public sealed record VendorPaymentDto(
    Guid Id,
    string Number,
    Guid VendorId,
    string VendorName,
    DateOnly PaidOn,
    VendorPaymentMode Mode,
    string? Reference,
    decimal Amount,
    decimal Advance,
    string? Remarks,
    VendorPaymentStatus Status,
    string? CancelReason,
    IReadOnlyList<VendorPaymentAllocationDto> Allocations,
    uint Version);

public sealed record OpenInvoiceDto(
    Guid GoodsReceiptId, string GrnNumber, string VendorInvoiceNumber, DateOnly InvoiceDate, DateOnly ReceivedOn, decimal Amount, decimal Paid, decimal Outstanding);

public sealed record OpeningBalanceDto(Guid Id, Guid VendorId, string VendorName, DateOnly AsOf, decimal Amount, string? Note, uint Version);

/// <summary>
/// /api/v1/purchase/payments and /opening-balances — payments to suppliers set against purchase invoices, and what was owed
/// to each supplier when the books started in HC360 (RPT-06). The supplier ledger report reads them with the purchases and returns.
/// </summary>
internal static class VendorPaymentEndpoints
{
    private static readonly string[] Readers = [SupplyChainPermissions.PaymentsManage, SupplyChainPermissions.PurchaseManage, SupplyChainPermissions.PurchaseApprove];

    public static void Map(IEndpointRouteBuilder app)
    {
        var payments = app.MapGroup("/api/v1/purchase/payments").WithTags("Purchase");
        payments.MapGet("/", List).RequireAnyPermission(Readers);
        payments.MapPost("/", async (RecordVendorPaymentRequest r, VendorPaymentService service, CancellationToken ct) =>
                (await service.RecordAsync(r, ct)).ToCreated(p => $"/api/v1/purchase/payments/{p.Id}"))
            .RequirePermission(SupplyChainPermissions.PaymentsManage).WithValidation<RecordVendorPaymentRequest>();
        payments.MapPost("/{id:guid}/cancel", async (Guid id, InventoryReasonRequest r, VendorPaymentService service, CancellationToken ct) =>
                (await service.CancelAsync(id, r.Reason, ct)).ToNoContent())
            .RequirePermission(SupplyChainPermissions.PaymentsManage).WithValidation<InventoryReasonRequest>();

        var vendors = app.MapGroup("/api/v1/purchase/vendors/{vendorId:guid}").WithTags("Purchase");
        vendors.MapGet("/open-invoices", async (Guid vendorId, VendorPaymentService service, CancellationToken ct) =>
                TypedResults.Ok(await service.OpenInvoicesAsync(vendorId, null, ct)))
            .RequireAnyPermission(Readers);

        var balances = app.MapGroup("/api/v1/purchase/opening-balances").WithTags("Purchase");
        balances.MapGet("/", ListBalances).RequireAnyPermission(Readers);
        balances.MapPut("/{vendorId:guid}", async (Guid vendorId, SaveOpeningBalanceRequest r, VendorPaymentService service, CancellationToken ct) =>
                (await service.SetOpeningBalanceAsync(vendorId, r, ct)).ToOk())
            .RequirePermission(SupplyChainPermissions.PaymentsManage).WithValidation<SaveOpeningBalanceRequest>().FirstSaveCreates();
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query, Guid? vendorId, DateOnly? from, DateOnly? to, VendorPaymentStatus? status, HospitalDbContext db, CancellationToken ct)
    {
        var page = query.ToRequest();
        var payments = db.Set<VendorPayment>().AsNoTracking().Include(p => p.Allocations).AsQueryable();
        if (vendorId is not null)
        {
            payments = payments.Where(p => p.VendorId == vendorId);
        }

        if (from is not null)
        {
            payments = payments.Where(p => p.PaidOn >= from);
        }

        if (to is not null)
        {
            payments = payments.Where(p => p.PaidOn <= to);
        }

        if (status is not null)
        {
            payments = payments.Where(p => p.Status == status);
        }

        var result = await payments.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.Number).ToPagedResultAsync(page, ct);
        var vendorIds = result.Items.Select(p => p.VendorId).Distinct().ToList();
        var names = await db.Set<Vendor>().AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct);
        var grnIds = result.Items.SelectMany(p => p.Allocations.Select(a => a.GoodsReceiptId)).Distinct().ToList();
        var invoices = await db.Set<GoodsReceiptNote>().AsNoTracking().Where(g => grnIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.VendorInvoiceNumber, ct);
        return TypedResults.Ok(result.Map(p => new VendorPaymentDto(
            p.Id, p.Number, p.VendorId, names.GetValueOrDefault(p.VendorId) ?? string.Empty, p.PaidOn, p.Mode, p.Reference, p.Amount, p.Unallocated, p.Remarks, p.Status,
            p.CancelReason, p.Allocations.Select(a => new VendorPaymentAllocationDto(a.GoodsReceiptId, invoices.GetValueOrDefault(a.GoodsReceiptId) ?? string.Empty, a.Amount)).ToList(),
            p.Version)));
    }

    private static async Task<IResult> ListBalances(Guid? vendorId, HospitalDbContext db, CancellationToken ct)
    {
        var balances = db.Set<VendorOpeningBalance>().AsNoTracking();
        if (vendorId is not null)
        {
            balances = balances.Where(b => b.VendorId == vendorId);
        }

        var rows = await (
                from b in balances
                join v in db.Set<Vendor>().AsNoTracking() on b.VendorId equals v.Id
                orderby v.Name
                select new OpeningBalanceDto(b.Id, b.VendorId, v.Name, b.AsOf, b.Amount, b.Note, b.Version))
            .Take(1_000).ToListAsync(ct);
        return TypedResults.Ok(rows);
    }
}
