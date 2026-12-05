using HyFib.HealthCare360.Modules.Tasks.Features.Tasks;
using HyFib.HealthCare360.Modules.Tasks.Services;

namespace HyFib.HealthCare360.Modules.Tasks;

public static class TasksPermissions
{
    /// <summary>See the tasks that are one's own and those in the queues of one's roles.</summary>
    public const string Read = "tasks.read";

    /// <summary>
    /// Work those tasks: take one from a queue, start, block, complete, cancel, reopen and comment. Which task a holder may
    /// act on is decided per task (<see cref="Services.TaskService"/>).
    /// </summary>
    public const string Work = "tasks.work";

    /// <summary>Open a manual task and give it to a person, a role queue or a department.</summary>
    public const string Create = "tasks.create";

    /// <summary>Supervise: see everyone's tasks, assign them to anyone, and read the end-to-end and turnaround views.</summary>
    public const string Manage = "tasks.manage";

    /// <summary>Receives the alert when a task is long overdue (escalation level 2); an alert, not access.</summary>
    public const string Escalations = "tasks.escalations";

    private static readonly string[] Supervisors = [SystemRoles.HospitalAdmin];

    internal static IEnumerable<PermissionDefinition> All { get; } =
    [
        new(Read, "Tasks", "See own tasks and the queues of one's roles", PlatformPermissions.AllStaff),
        new(Work, "Tasks", "Work own tasks and those waiting in one's roles' queues: take, start, block, complete, cancel, reopen and comment",
            PlatformPermissions.AllStaff),
        new(Create, "Tasks", "Create manual tasks for a person, a role queue or a department", PlatformPermissions.AllStaff),
        new(Manage, "Tasks", "Supervise tasks: see everyone's, assign and reassign anyone's, end-to-end and turnaround views; receives overdue alerts", Supervisors),
        new(Escalations, "Tasks", "Receive the alert when a task is long overdue (escalation level 2)", Supervisors),
    ];
}

/// <summary>Task assignment and tracking across the hospital's operations (TSK-01..TSK-09).</summary>
public sealed class TasksModule : IModule
{
    public string Name => "tasks";

    public IEnumerable<PermissionDefinition> Permissions => TasksPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        TasksRealtimeTopics.Register(services);
        services.AddScoped<TaskSettings>();
        services.AddScoped<TaskAutomation>();
        services.AddScoped<TaskService>();
        services.AddScoped<TaskQueries>();
        services.AddScoped<TaskAudience>();
        services.AddScoped<TaskEscalationMonitor>();

        // Returns immediately on API-only nodes (PlatformOptions.RunsJobs).
        services.AddHostedService<TaskEscalationJob>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints) => TaskEndpoints.Map(endpoints);
}
