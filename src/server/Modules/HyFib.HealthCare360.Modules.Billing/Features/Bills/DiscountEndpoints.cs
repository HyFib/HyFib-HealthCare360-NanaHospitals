using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Billing.Features.Bills;

/// <summary>/api/v1/billing/discount-approvals and /discount-limits — discounts above a user's limit (MB-05, OPB-04).</summary>
internal static class DiscountEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var approvals = app.MapGroup("/api/v1/billing/discount-approvals").WithTags("Billing - Discounts");
        approvals.MapGet("/", List).RequirePermission(BillingPermissions.DiscountsApprove);
        approvals.MapPost("/{id:guid}/approve", Approve).RequirePermission(BillingPermissions.DiscountsApprove).WithValidation<DecideDiscountRequest>();
        approvals.MapPost("/{id:guid}/reject", Reject).RequirePermission(BillingPermissions.DiscountsApprove).WithValidation<DecideDiscountRequest>();

        var limits = app.MapGroup("/api/v1/billing/discount-limits").WithTags("Billing - Discounts");
        limits.MapGet("/", ListLimits).RequirePermission(BillingPermissions.DiscountsApprove);
        limits.MapGet("/pending", PendingLimits).RequirePermission(BillingPermissions.DiscountsApprove);

        // Lowering a limit is made at once (204); raising it waits for another approver (202, billing.discount_limit).
        limits.MapPut("/", SaveLimit).RequirePermission(BillingPermissions.DiscountsApprove).WithValidation<SaveDiscountLimitRequest>().FirstSaveCreates();
        limits.MapDelete("/{id:guid}", DeleteLimit).RequirePermission(BillingPermissions.DiscountsApprove);
        limits.MapGet("/me", MyAuthority).RequireAnyPermission(BillingPermissions.OpCreate, BillingPermissions.IpManage);

        // Mapped here until BillingModule maps it beside PaymentEndpoints (BillingModule is another package's file).
        Payments.RefundPayoutEndpoints.Map(app);
    }

    private static async Task<IResult> List(
        [AsParameters] PageQuery query, DiscountApprovalStatus? status, HospitalDbContext db, PatientAccessGuard guard, TimeProvider time, CancellationToken ct)
    {
        var page = query.ToRequest();
        var wanted = status ?? DiscountApprovalStatus.Pending;
        var result = await (
                from a in db.Set<DiscountApproval>().AsNoTracking().Where(a => a.Status == wanted).OrderByDescending(a => a.RequestedAt)
                join b in db.Set<Bill>() on a.BillId equals b.Id
                select new { Approval = a, b.BillNumber })
            .ToPagedResultAsync(page, ct);
        var patients = await PatientQueries.SummariesAsync(db, result.Items.Select(r => r.Approval.PatientId), BillingTime.Today(time), fullContacts: false, ct);

        // A restricted (VIP) patient the user may not open shows as initials, as in the bills list (R-3); the UHID stays.
        var hidden = await guard.HiddenNamesAsync(result.Items.Select(r => r.Approval.PatientId), ct);
        return TypedResults.Ok(result.Map(r =>
        {
            var patient = patients.GetValueOrDefault(r.Approval.PatientId);
            var name = patient?.FullName is { } fullName && hidden.Contains(r.Approval.PatientId) ? PatientNames.Restricted(fullName) : patient?.FullName;
            return BillQueries.ToDto(r.Approval, r.BillNumber, patient?.Uhid, name);
        }));
    }

    private static Task<IResult> Approve(
        Guid id, DecideDiscountRequest request, DiscountService discounts, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        DecideAsync(id, "Approved", () => discounts.ApproveAsync(id, request.Remarks, ct), db, guard, audit, ct);

    private static Task<IResult> Reject(
        Guid id, DecideDiscountRequest request, DiscountService discounts, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct) =>
        DecideAsync(id, "Rejected", () => discounts.RejectAsync(id, request.Remarks, ct), db, guard, audit, ct);

    /// <summary>
    /// Decides discount request <paramref name="id"/> for a user who may open its patient's record (the restricted record
    /// guard, as the bill's own actions), and records "<paramref name="what"/> a discount on bill …" in the PHI access audit
    /// once decided.
    /// </summary>
    private static async Task<IResult> DecideAsync(
        Guid id, string what, Func<Task<Result>> decide, HospitalDbContext db, PatientAccessGuard guard, IAuditLogger audit, CancellationToken ct)
    {
        var asked = await db.Set<DiscountApproval>().AsNoTracking().Where(a => a.Id == id).Select(a => new { a.PatientId, a.BillId }).FirstOrDefaultAsync(ct);
        if (asked is null)
        {
            return Error.NotFound(nameof(DiscountApproval), id).ToProblem();
        }

        var access = await guard.EnsureCanOpenAsync(asked.PatientId, ct);
        if (access.IsFailure)
        {
            return access.Error!.ToProblem();
        }

        var decided = await decide();
        if (decided.IsSuccess)
        {
            var number = await db.Set<Bill>().AsNoTracking().Where(b => b.Id == asked.BillId).Select(b => b.BillNumber).FirstOrDefaultAsync(ct);
            await audit.PatientRecordAccessedAsync(asked.PatientId, $"{what} a discount on bill {number ?? "(draft)"}", ct);
        }

        return decided.ToNoContent();
    }

    private static async Task<IResult> ListLimits(DiscountService discounts, CancellationToken ct) => TypedResults.Ok(await discounts.ListLimitsAsync(ct));

    private static async Task<IResult> PendingLimits(DiscountService discounts, CancellationToken ct) => TypedResults.Ok(await discounts.PendingLimitsAsync(ct));

    private static async Task<IResult> SaveLimit(SaveDiscountLimitRequest request, DiscountService discounts, CancellationToken ct) =>
        (await discounts.SaveLimitAsync(request, ct)).ToHttpResult(Saved);

    private static async Task<IResult> DeleteLimit(Guid id, DiscountService discounts, CancellationToken ct) =>
        (await discounts.DeleteLimitAsync(id, ct)).ToHttpResult(Saved);

    private static IResult Saved(DiscountLimitOutcome outcome) =>
        outcome.Asked is { } asked ? TypedResults.Accepted($"/api/v1/approvals/{asked.Id}", asked) : TypedResults.NoContent();

    /// <summary>The signed-in user's own discount authority (lets the bill screen warn before a request needs approval).</summary>
    private static async Task<IResult> MyAuthority(DiscountService discounts, CancellationToken ct) => TypedResults.Ok(await discounts.AuthorityAsync(ct));
}
