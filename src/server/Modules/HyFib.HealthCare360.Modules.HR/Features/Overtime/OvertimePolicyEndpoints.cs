using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Overtime;

/// <summary>
/// /api/v1/hr/payroll/overtime-policies — the terms overtime is paid and applied for on (the multiple of the hourly wage, the
/// working hours of a month, the payment block, how late it can be applied for), each version from an effective date. The terms
/// in force are the defaults until a version is added; versions are added, never edited, so what was paid stays explainable.
/// Read with the payroll preparation permission and added with the payroll approval permission, as statutory rates are.
/// </summary>
internal static class OvertimePolicyEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/hr/payroll/overtime-policies").WithTags("HR");
        group.MapGet("/", async (OvertimeService service, CancellationToken ct) => TypedResults.Ok(await service.PoliciesAsync(ct)))
            .RequirePermission(HRPermissions.PayrollProcess);
        group.MapPost("/", async (AddOvertimePolicyRequest r, OvertimeService service, CancellationToken ct) =>
                (await service.AddPolicyAsync(r, ct)).ToCreated(policy => $"/api/v1/hr/payroll/overtime-policies/{policy.Id}"))
            .RequirePermission(HRPermissions.PayrollApprove).WithValidation<AddOvertimePolicyRequest>();
    }
}
