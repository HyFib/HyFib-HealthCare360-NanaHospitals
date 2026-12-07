using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;

namespace HyFib.HealthCare360.Modules.HR.Features.Overtime;

/// <summary>
/// Overtime applied for in the application and approved twice: /api/v1/hr/me/overtime for the employee, /api/v1/hr/overtime for
/// HR and the two approvers. Operations' approval and HR's are separate permissions, each with its own queue; that the second
/// approver is another person than the first, the one who asked, and the employee is kept by the request itself, by user id.
/// </summary>
internal static class OvertimeEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/v1/hr/me/overtime").WithTags("HR self-service").RequirePermission(HRPermissions.Self);
        me.MapGet("/", async ([AsParameters] PageQuery query, OvertimeService service, CancellationToken ct) =>
            (await service.MineAsync(query.ToRequest(), ct)).ToOk());
        me.MapPost("/", async (RaiseOvertimeRequest r, OvertimeService service, CancellationToken ct) =>
                (await service.RaiseOwnAsync(r, ct)).ToCreated(id => $"/api/v1/hr/me/overtime/{id}"))
            .WithValidation<RaiseOvertimeRequest>();
        me.MapPost("/{id:guid}/cancel", async (Guid id, OvertimeService service, CancellationToken ct) =>
            (await service.CancelAsync(id, ct)).ToNoContent());

        var group = app.MapGroup("/api/v1/hr/overtime").WithTags("HR");
        group.MapGet("/", async ([AsParameters] PageQuery query, OvertimeStatus? status, DateOnly? from, DateOnly? to, Guid? employeeId, Guid? departmentId,
                OvertimeService service, CancellationToken ct) =>
                TypedResults.Ok(await service.AllAsync(query.ToRequest(), status, from, to, employeeId, departmentId, ct)))
            .RequirePermission(HRPermissions.AttendanceManage);
        group.MapPost("/", async (RaiseOvertimeOnBehalfRequest r, OvertimeService service, CancellationToken ct) =>
                (await service.RaiseOnBehalfAsync(r.EmployeeId, r, ct)).ToCreated(id => $"/api/v1/hr/overtime/{id}"))
            .RequirePermission(HRPermissions.AttendanceManage).WithValidation<RaiseOvertimeOnBehalfRequest>();
        group.MapGet("/reconciliation", async (int year, int month, OvertimeService service, CancellationToken ct) =>
                (await service.ReconcileAsync(year, month, ct)).ToOk())
            .RequirePermission(HRPermissions.AttendanceManage);

        // First approval: an Operations Department manager's.
        group.MapGet("/operations", async ([AsParameters] PageQuery query, OvertimeService service, CancellationToken ct) =>
                TypedResults.Ok(await service.OperationsQueueAsync(query.ToRequest(), ct)))
            .RequirePermission(HRPermissions.OvertimeOperations);
        group.MapPost("/{id:guid}/operations/approve", async (Guid id, OvertimeApproveRequest r, OvertimeService service, CancellationToken ct) =>
                (await service.DecideForOperationsAsync(id, approve: true, r.Note, ct)).ToNoContent())
            .RequirePermission(HRPermissions.OvertimeOperations).WithValidation<OvertimeApproveRequest>();
        group.MapPost("/{id:guid}/operations/reject", async (Guid id, OvertimeRejectRequest r, OvertimeService service, CancellationToken ct) =>
                (await service.DecideForOperationsAsync(id, approve: false, r.Reason, ct)).ToNoContent())
            .RequirePermission(HRPermissions.OvertimeOperations).WithValidation<OvertimeRejectRequest>();

        // Second and final approval: HR's.
        group.MapGet("/hr", async ([AsParameters] PageQuery query, OvertimeService service, CancellationToken ct) =>
                TypedResults.Ok(await service.HrQueueAsync(query.ToRequest(), ct)))
            .RequirePermission(HRPermissions.OvertimeApprove);
        group.MapPost("/{id:guid}/hr/approve", async (Guid id, OvertimeApproveRequest r, OvertimeService service, CancellationToken ct) =>
                (await service.DecideForHrAsync(id, approve: true, r.Note, ct)).ToNoContent())
            .RequirePermission(HRPermissions.OvertimeApprove).WithValidation<OvertimeApproveRequest>();
        group.MapPost("/{id:guid}/hr/reject", async (Guid id, OvertimeRejectRequest r, OvertimeService service, CancellationToken ct) =>
                (await service.DecideForHrAsync(id, approve: false, r.Reason, ct)).ToNoContent())
            .RequirePermission(HRPermissions.OvertimeApprove).WithValidation<OvertimeRejectRequest>();
    }
}
