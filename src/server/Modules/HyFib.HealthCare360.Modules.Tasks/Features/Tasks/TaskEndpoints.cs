using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Modules.Tasks.Services;

namespace HyFib.HealthCare360.Modules.Tasks.Features.Tasks;

/// <summary>
/// /api/v1/tasks: the task lists, the lifecycle actions, the end-to-end view of a visit and the turnaround summary
/// (TSK-04, TSK-06). Everyone with <c>tasks.read</c> sees their own tasks and their roles' queues and, with <c>tasks.work</c>,
/// works them; only <c>tasks.manage</c> sees everyone's, assigns anyone's and reads the supervisors' views. The service
/// checks the same on every action.
/// </summary>
internal static class TaskEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/tasks").WithTags("Tasks");

        group.MapGet("/mine", (
                [AsParameters] PageQuery query, WorkItemStatus? status, string? type, Guid? departmentId, bool? overdue, bool? includeClosed,
                TaskQueries queries, CancellationToken ct) =>
                Page(queries, new TaskFilter(TaskScope.Mine, status, type, departmentId, null, overdue, includeClosed == true), query, ct))
            .RequirePermission(TasksPermissions.Read);

        group.MapGet("/queues", (
                [AsParameters] PageQuery query, WorkItemStatus? status, string? type, Guid? departmentId, bool? overdue,
                TaskQueries queries, CancellationToken ct) =>
                Page(queries, new TaskFilter(TaskScope.Queues, status, type, departmentId, null, overdue), query, ct))
            .RequirePermission(TasksPermissions.Read);

        group.MapGet("/", (
                [AsParameters] PageQuery query, WorkItemStatus? status, string? type, Guid? departmentId, Guid? patientId, bool? overdue,
                bool? includeClosed, Guid? assigneeUserId, string? role, TaskQueries queries, CancellationToken ct) =>
                Page(queries, new TaskFilter(TaskScope.All, status, type, departmentId, patientId, overdue, includeClosed == true, assigneeUserId, role), query, ct))
            .RequirePermission(TasksPermissions.Manage);

        group.MapGet("/summary", async (TaskQueries queries, CancellationToken ct) => TypedResults.Ok(await queries.SummaryAsync(ct)))
            .RequirePermission(TasksPermissions.Read);

        group.MapGet("/types", async (TaskQueries queries, CancellationToken ct) => TypedResults.Ok(await queries.TypesAsync(ct)))
            .RequirePermission(TasksPermissions.Read);

        group.MapGet("/tat", async (DateOnly from, DateOnly to, string? type, TaskQueries queries, CancellationToken ct) =>
                (await queries.TatAsync(from, to, type, ct)).ToOk())
            .RequirePermission(TasksPermissions.Manage);

        group.MapGet("/source/{module}/{reference}", async (string module, string reference, TaskQueries queries, CancellationToken ct) =>
                (await queries.JourneyAsync(module, reference, ct)).ToOk())
            .RequirePermission(TasksPermissions.Manage);

        group.MapGet("/{id:guid}", async (Guid id, TaskQueries queries, CancellationToken ct) => (await queries.GetAsync(id, ct)).ToOk())
            .RequirePermission(TasksPermissions.Read);

        group.MapPost("/", async (CreateTaskRequest r, TaskService tasks, CancellationToken ct) =>
                (await tasks.CreateAsync(r, ct)).ToCreated(id => $"/api/v1/tasks/{id}"))
            .WithValidation<CreateTaskRequest>()
            .RequirePermission(TasksPermissions.Create);

        group.MapPost("/{id:guid}/assign", async (Guid id, AssignTaskRequest r, TaskService tasks, CancellationToken ct) =>
                (await tasks.AssignAsync(id, r, ct)).ToNoContent())
            .WithValidation<AssignTaskRequest>()
            .RequirePermission(TasksPermissions.Manage);

        group.MapPost("/{id:guid}/claim", async (Guid id, TaskService tasks, CancellationToken ct) => (await tasks.ClaimAsync(id, ct)).ToNoContent())
            .RequirePermission(TasksPermissions.Work);

        group.MapPost("/{id:guid}/start", async (Guid id, TaskService tasks, CancellationToken ct) => (await tasks.StartAsync(id, ct)).ToNoContent())
            .RequirePermission(TasksPermissions.Work);

        group.MapPost("/{id:guid}/block", async (Guid id, BlockTaskRequest r, TaskService tasks, CancellationToken ct) =>
                (await tasks.BlockAsync(id, r.Reason, ct)).ToNoContent())
            .WithValidation<BlockTaskRequest>()
            .RequirePermission(TasksPermissions.Work);

        group.MapPost("/{id:guid}/complete", async (Guid id, CompleteTaskRequest r, TaskService tasks, CancellationToken ct) =>
                (await tasks.CompleteAsync(id, r.Note, ct)).ToNoContent())
            .WithValidation<CompleteTaskRequest>()
            .RequirePermission(TasksPermissions.Work);

        group.MapPost("/{id:guid}/cancel", async (Guid id, CancelTaskRequest r, TaskService tasks, CancellationToken ct) =>
                (await tasks.CancelAsync(id, r.Reason, ct)).ToNoContent())
            .WithValidation<CancelTaskRequest>()
            .RequirePermission(TasksPermissions.Work);

        group.MapPost("/{id:guid}/reopen", async (Guid id, ReopenTaskRequest r, TaskService tasks, CancellationToken ct) =>
                (await tasks.ReopenAsync(id, r, ct)).ToNoContent())
            .WithValidation<ReopenTaskRequest>()
            .RequirePermission(TasksPermissions.Work);

        group.MapPost("/{id:guid}/comments", async (Guid id, CommentTaskRequest r, TaskService tasks, CancellationToken ct) =>
                (await tasks.CommentAsync(id, r.Text, ct)).ToCreated(commentId => $"/api/v1/tasks/{id}"))
            .WithValidation<CommentTaskRequest>()
            .RequirePermission(TasksPermissions.Work);
    }

    private static async Task<IResult> Page(TaskQueries queries, TaskFilter filter, PageQuery query, CancellationToken ct) =>
        TypedResults.Ok(await queries.ListAsync(filter, query.ToRequest(), ct));
}
