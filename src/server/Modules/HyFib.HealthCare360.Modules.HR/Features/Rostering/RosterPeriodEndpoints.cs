using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Rostering;

/// <summary>
/// /api/v1/hr/roster/periods — roster periods: draft, publish, lock, and each period's history (ROS-01); /rules, the rules a
/// roster is judged by (ROS-03); /coverage, the minimum staff per department and shift and the roster's coverage (ROS-04).
/// </summary>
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
        periods.MapPost("/{id:guid}/rotation", async (Guid id, ApplyRotationRequest r, RotationService service, CancellationToken ct) =>
                (await service.ApplyAsync(id, r, ct)).ToOk())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<ApplyRotationRequest>();

        // Rotation patterns (ROS-05).
        var rotations = app.MapGroup("/api/v1/hr/roster/rotations").WithTags("HR");
        rotations.MapGet("/", async (bool? includeInactive, RotationService service, CancellationToken ct) =>
                TypedResults.Ok(await service.ListAsync(includeInactive == true, ct)))
            .RequirePermission(HRPermissions.RosterManage);
        rotations.MapPost("/", async (SaveRotationPatternRequest r, RotationService service, CancellationToken ct) =>
                (await service.CreateAsync(r, ct)).ToCreated(id => $"/api/v1/hr/roster/rotations/{id}"))
            .RequirePermission(HRPermissions.RosterManage).WithValidation<SaveRotationPatternRequest>();
        rotations.MapPut("/{id:guid}", async (Guid id, SaveRotationPatternRequest r, RotationService service, CancellationToken ct) =>
                (await service.UpdateAsync(id, r, ct)).ToNoContent())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<SaveRotationPatternRequest>().RequireVersion();
        rotations.MapDelete("/{id:guid}", async (Guid id, RotationService service, CancellationToken ct) => (await service.DeleteAsync(id, ct)).ToNoContent())
            .RequirePermission(HRPermissions.RosterManage);

        // The current facility's rules (ROS-03): for everyone ("default") and per staff category.
        var rules = app.MapGroup("/api/v1/hr/roster/rules").WithTags("HR");
        rules.MapGet("/", async (RosterRuleBook book, CancellationToken ct) => TypedResults.Ok(await book.ListAsync(ct)))
            .RequirePermission(HRPermissions.RosterManage);
        rules.MapPut("/{scope}", async (string scope, SaveRosterRulesRequest r, RosterRuleBook book, ICurrentUser user, CancellationToken ct) =>
                (await book.SaveAsync(scope, r, user.FacilityId, ct)).ToOk())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<SaveRosterRulesRequest>().FirstSaveCreates();
        rules.MapDelete("/{scope}", async (string scope, RosterRuleBook book, CancellationToken ct) => (await book.ClearAsync(scope, ct)).ToNoContent())
            .RequirePermission(HRPermissions.RosterManage);

        // Coverage minimums per department, shift and staff category, and the roster's coverage against them (ROS-04).
        var coverage = app.MapGroup("/api/v1/hr/roster/coverage").WithTags("HR");
        coverage.MapGet("/", async (DateOnly from, DateOnly to, Guid? departmentId, bool? shortOnly, RosterCoverageService service, CancellationToken ct) =>
                (await service.CoverageAsync(from, to, departmentId, shortOnly == true, ct)).ToOk())
            .RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage);
        coverage.MapGet("/minimums", async (Guid? departmentId, RosterCoverageService service, CancellationToken ct) =>
                TypedResults.Ok(await service.ListAsync(departmentId, ct)))
            .RequireAnyPermission(HRPermissions.RosterManage, HRPermissions.AttendanceManage);
        coverage.MapPost("/minimums", async (CreateCoverageMinimumRequest r, RosterCoverageService service, CancellationToken ct) =>
                (await service.CreateAsync(r, ct)).ToCreated(id => $"/api/v1/hr/roster/coverage/minimums/{id}"))
            .RequirePermission(HRPermissions.RosterManage).WithValidation<CreateCoverageMinimumRequest>();
        coverage.MapPut("/minimums/{id:guid}", async (Guid id, UpdateCoverageMinimumRequest r, RosterCoverageService service, CancellationToken ct) =>
                (await service.UpdateAsync(id, r, ct)).ToNoContent())
            .RequirePermission(HRPermissions.RosterManage).WithValidation<UpdateCoverageMinimumRequest>();
        coverage.MapDelete("/minimums/{id:guid}", async (Guid id, RosterCoverageService service, CancellationToken ct) =>
                (await service.DeleteAsync(id, ct)).ToNoContent())
            .RequirePermission(HRPermissions.RosterManage);
    }
}
