using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Tasks;
using HyFib.HealthCare360.Modules.Tasks.Domain;
using HyFib.HealthCare360.Modules.Tasks.Features.Tasks;
using HyFib.HealthCare360.Platform.Identity;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a task opens the record of the patient it is for, as opening the task does (TSK-04, EHR-07). On a restricted
/// (VIP) patient's task each of the eight actions (assign, claim, start, block, complete, cancel, reopen, comment) is
/// refused to a user who may not open the record, and the task is left as it was. The restricted-read permission or a
/// break-the-glass grant allows the action. Main's tasks (PR #451) came without the check; FIXES-2026-12-06.md has why it is
/// now made. The steps the system closes by itself (TaskAutomation) are no user's action and are not checked.
/// </summary>
public sealed class TaskActionsOnRestrictedRecordTests(HospitalServer server)
{
    public static TheoryData<string> Actions => ["assign", "claim", "start", "block", "complete", "cancel", "reopen", "comments"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_changes_nothing_and_is_allowed_after_break_the_glass(string action)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var nurseId = await IdAsync(nurse);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        await ClinicalRecordTestData.MakeRestrictedAsync(server, patient.Id);
        var id = await TaskForAsync(admin, patient.Id, action, nurseId);

        // The nurse holds the task or its queue, and may work it, but not open a restricted record (patients.restricted.read);
        // assigning is a supervisor's, so one is made who supervises tasks without that permission either.
        var actor = action == "assign" ? await SupervisorWhoMayNotOpenRestrictedRecordsAsync() : nurse;
        var actorId = await IdAsync(actor);
        var before = await StateAsync(admin, id);

        var refused = await ClinicalRecordTestData.RefusalAsync(actor, HttpMethod.Post, $"/api/v1/tasks/{id}/{action}", Body(action, nurseId));
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"), $"{action} on a restricted patient's task");
        (await StateAsync(admin, id)).ShouldBe(before, $"a refused {action} leaves the task as it was");

        await actor.PostAsync<BreakGlassGrant>($"/api/v1/patients/{patient.Id}/break-glass", new BreakGlassRequest("Shifted to the ICU; the task cannot wait"));
        await actor.PostAsync($"/api/v1/tasks/{id}/{action}", Body(action, nurseId));
        ShouldBeDone(action, before, await StateAsync(admin, id), action == "claim" ? actorId : nurseId);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_allowed_to_a_supervisor_who_may_open_restricted_records(string action)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var nurse = await server.SignInAsync(Users.Nurse);
        var nurseId = await IdAsync(nurse);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        await ClinicalRecordTestData.MakeRestrictedAsync(server, patient.Id);
        var id = await TaskForAsync(admin, patient.Id, action, nurseId);
        var before = await StateAsync(admin, id);

        // The hospital administrator supervises tasks (tasks.manage) and holds patients.restricted.read.
        await admin.PostAsync($"/api/v1/tasks/{id}/{action}", Body(action, nurseId));
        ShouldBeDone(action, before, await StateAsync(admin, id), action == "claim" ? await IdAsync(admin) : nurseId);
    }

    /// <summary>What the test reads of a task to tell whether an action changed it.</summary>
    private sealed record TaskState(
        WorkItemStatus Status,
        Guid? AssigneeUserId,
        string? AssigneeRole,
        DateTimeOffset? DueAt,
        string? BlockedReason,
        string? CancelReason,
        uint Version,
        int History,
        int Comments);

    private static async Task<TaskState> StateAsync(ApiClient admin, Guid id)
    {
        var task = await admin.GetAsync<TaskDetail>($"/api/v1/tasks/{id}");
        return new TaskState(task.Task.Status, task.Task.AssigneeUserId, task.Task.AssigneeRole, task.Task.DueAt, task.BlockedReason,
            task.CancelReason, task.Version, task.History.Count, task.Comments.Count);
    }

    private static async Task<Guid> IdAsync(ApiClient user) => (await user.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();

    /// <summary>
    /// A task of the patient, made by the administrator (who may open the record) and ready for the action: in the nurses'
    /// queue to be assigned or claimed, the nurse's for the rest, and completed already to be reopened.
    /// </summary>
    private static async Task<Guid> TaskForAsync(ApiClient admin, Guid patientId, string action, Guid nurseId)
    {
        var queued = action is "assign" or "claim";
        var id = await admin.PostAsync<Guid>("/api/v1/tasks", new CreateTaskRequest(
            "Escort the patient to radiology", null, WorkItemPriority.Normal, queued ? null : nurseId, queued ? "Nurse" : null, null, patientId, null));
        if (action == "reopen")
        {
            await admin.PostAsync($"/api/v1/tasks/{id}/complete", new CompleteTaskRequest("Escorted"));
        }

        return id;
    }

    private static object? Body(string action, Guid nurseId) => action switch
    {
        "assign" => new AssignTaskRequest(nurseId, null, null),
        "block" => new BlockTaskRequest("Waiting for the porter"),
        "complete" => new CompleteTaskRequest("Escorted"),
        "cancel" => new CancelTaskRequest("The scan was moved to tomorrow"),
        "reopen" => new ReopenTaskRequest("The scan was repeated", null),
        "comments" => new CommentTaskRequest("Porter informed"),
        _ => null,
    };

    private static void ShouldBeDone(string action, TaskState before, TaskState after, Guid assignee)
    {
        // A comment is a row of its own: the task's row, and its version, stay as they were.
        if (action != "comments")
        {
            after.Version.ShouldNotBe(before.Version, $"{action} changes the task");
        }

        switch (action)
        {
            case "assign" or "claim":
                after.AssigneeUserId.ShouldBe(assignee);
                break;
            case "start":
                after.Status.ShouldBe(WorkItemStatus.InProgress);
                break;
            case "block":
                after.Status.ShouldBe(WorkItemStatus.Blocked);
                break;
            case "complete":
                after.Status.ShouldBe(WorkItemStatus.Done);
                break;
            case "cancel":
                after.Status.ShouldBe(WorkItemStatus.Cancelled);
                break;
            case "reopen":
                after.Status.ShouldBe(WorkItemStatus.Open);
                break;
            case "comments":
                after.Comments.ShouldBe(before.Comments + 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>A new account with a role that supervises tasks and may break the glass, but may not open a restricted record.</summary>
    private async Task<ApiClient> SupervisorWhoMayNotOpenRestrictedRecordsAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var role = await server.CreateRoleAsync(await server.SignInAsync(Users.Admin), new SaveRoleRequest(
            "IT task supervisor " + suffix, "Supervises the ward's tasks (tests)",
            [TasksPermissions.Read, TasksPermissions.Work, TasksPermissions.Manage, PatientsPermissions.BreakGlass], Version: null));
        await server.CreateStaffAccountAsync("it-tasksup-" + suffix, role.Name);
        return await server.SignInAsync("it-tasksup-" + suffix);
    }
}
