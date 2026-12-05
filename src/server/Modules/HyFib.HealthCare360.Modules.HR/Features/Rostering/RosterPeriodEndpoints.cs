using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>/api/v1/hr/roster/periods — roster periods: draft, publish, lock, and each period's history (ROS-01).</summary>
internal static class RosterPeriodEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var periods = app.MapGroup("/api/v1/hr/roster/periods").WithTags("HR");

        periods.MapGet("/", async (DateOnly? from, DateOnly? to, Guid? departmentId, RosterPeriodService service, CancellationToken ct) =>
                TypedResults.Ok(await service.ListAsync(from, to, departmentId, ct)))
            .RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage);
        periods.MapPost("/", async (CreateRosterPeriodRequest r, RosterPeriodService service, CancellationToken ct) =>
                (await service.CreateAsync(r, ct)).ToCreated(id => $"/api/v1/hr/roster/periods/{id}"))
            .RequirePermission(HRPermissions.RosterManage).WithValidation<CreateRosterPeriodRequest>();
        periods.MapGet("/{id:guid}", async (Guid id, RosterPeriodService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToOk())
            .RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage);
        periods.MapGet("/{id:guid}/review", async (Guid id, RosterPeriodService service, CancellationToken ct) => (await service.ReviewAsync(id, ct)).ToOk())
            .RequirePermission(HRPermissions.RosterManage);
        periods.MapPost("/{id:guid}/publish", async (Guid id, PublishRosterPeriodRequest r, RosterPeriodService service, CancellationToken ct) =>
                (await service.PublishAsync(id, r, ct)).ToOk())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<PublishRosterPeriodRequest>();
        periods.MapPost("/{id:guid}/lock", async (Guid id, LockRosterPeriodRequest r, RosterPeriodService service, CancellationToken ct) =>
                (await service.LockAsync(id, r, ct)).ToOk())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<LockRosterPeriodRequest>();
        periods.MapGet("/{id:guid}/revisions", async (Guid id, RosterPeriodService service, CancellationToken ct) => (await service.RevisionsAsync(id, ct)).ToOk())
            .RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage);
    }
}
