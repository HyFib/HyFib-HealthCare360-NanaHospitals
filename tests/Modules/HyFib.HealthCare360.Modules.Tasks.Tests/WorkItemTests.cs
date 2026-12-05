using HyFib.HealthCare360.Modules.Tasks.Domain;

namespace HyFib.HealthCare360.Modules.Tasks.Tests;

public sealed class WorkItemTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 4, 0, 0, TimeSpan.Zero);
    private static readonly Guid Nurse = Guid.NewGuid();

    private static WorkItem NewItem(string role = "Nurse")
    {
        var item = new WorkItem { Title = "Record vitals", TypeCode = TaskTypes.OpdVitals, AssigneeRole = role, DueAt = Now.AddMinutes(15) };
        item.RecordCreated(null, Now);
        return item;
    }

    [Fact]
    public void A_new_task_is_open_with_a_creation_line_in_its_history()
    {
        var item = NewItem();

        item.Status.ShouldBe(WorkItemStatus.Open);
        item.OpenedAt.ShouldBe(Now);
        item.History.Count.ShouldBe(1);
        item.History[0].Action.ShouldBe(WorkItemAction.Created);
    }

    [Fact]
    public void Starting_takes_an_unowned_task_for_the_starter()
    {
        var item = NewItem();

        item.Start(Nurse, Now.AddMinutes(2)).IsSuccess.ShouldBeTrue();

        item.Status.ShouldBe(WorkItemStatus.InProgress);
        item.AssigneeUserId.ShouldBe(Nurse);
        item.StartedAt.ShouldBe(Now.AddMinutes(2));
        item.Start(Nurse, Now.AddMinutes(3)).Error!.Code.ShouldBe("task.already_started");
    }

    [Fact]
    public void Blocking_needs_a_reason_and_a_blocked_task_resumes_by_starting()
    {
        var item = NewItem();
        item.Start(Nurse, Now);

        item.Block(" ", Nurse, Now).IsFailure.ShouldBeTrue();
        item.Block("Waiting for the doctor", Nurse, Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();
        item.Status.ShouldBe(WorkItemStatus.Blocked);
        item.BlockedReason.ShouldBe("Waiting for the doctor");

        item.Complete(Nurse, Now.AddMinutes(2)).Error!.Code.ShouldBe("task.blocked");
        item.Start(Nurse, Now.AddMinutes(3)).IsSuccess.ShouldBeTrue();
        item.Status.ShouldBe(WorkItemStatus.InProgress);
        item.BlockedReason.ShouldBeNull();
        item.History.Select(h => h.Action).ShouldBe([WorkItemAction.Created, WorkItemAction.Started, WorkItemAction.Blocked, WorkItemAction.Resumed]);
    }

    [Fact]
    public void Completing_records_the_time_and_closes_the_task()
    {
        var item = NewItem();

        item.Complete(Nurse, Now.AddMinutes(9), "Done").IsSuccess.ShouldBeTrue();

        item.Status.ShouldBe(WorkItemStatus.Done);
        item.CompletedAt.ShouldBe(Now.AddMinutes(9));
        item.TurnaroundMinutes.ShouldBe(9);
        item.IsOpen.ShouldBeFalse();
        item.Complete(Nurse, Now.AddMinutes(10)).Error!.Code.ShouldBe("task.closed");
        item.Block("x", Nurse, Now).Error!.Code.ShouldBe("task.closed");
        item.Cancel("x", Nurse, Now).Error!.Code.ShouldBe("task.closed");
    }

    [Fact]
    public void Cancelling_needs_a_reason()
    {
        var item = NewItem();

        item.Cancel("", Nurse, Now).IsFailure.ShouldBeTrue();
        item.Cancel("Patient left", Nurse, Now).IsSuccess.ShouldBeTrue();

        item.Status.ShouldBe(WorkItemStatus.Cancelled);
        item.CancelReason.ShouldBe("Patient left");
        item.TurnaroundMinutes.ShouldBeNull();
    }

    [Fact]
    public void Reopening_restarts_the_wait_and_clears_the_escalation()
    {
        var item = NewItem();
        item.Escalate(1, Now.AddMinutes(20));
        item.Complete(Nurse, Now.AddMinutes(25));

        item.Reopen("", null, Nurse, Now.AddMinutes(30)).IsFailure.ShouldBeTrue();
        item.Reopen("Vitals were wrong", Now.AddMinutes(45), Nurse, Now.AddMinutes(30)).IsSuccess.ShouldBeTrue();

        item.Status.ShouldBe(WorkItemStatus.Open);
        item.CompletedAt.ShouldBeNull();
        item.OpenedAt.ShouldBe(Now.AddMinutes(30));
        item.DueAt.ShouldBe(Now.AddMinutes(45));
        item.EscalationLevel.ShouldBe(0);
        item.Reopen("again", null, Nurse, Now).Error!.Code.ShouldBe("task.not_closed");
    }

    [Fact]
    public void Assigning_needs_a_person_or_a_role_and_an_open_task()
    {
        var item = NewItem();

        item.Assign(null, null, null, Nurse, Now).IsFailure.ShouldBeTrue();
        item.Assign(Nurse, null, null, Nurse, Now).IsSuccess.ShouldBeTrue();
        item.AssigneeUserId.ShouldBe(Nurse);
        item.AssigneeRole.ShouldBe("Nurse");

        item.Complete(Nurse, Now);
        item.Assign(Guid.NewGuid(), null, null, Nurse, Now).Error!.Code.ShouldBe("task.closed");
    }

    [Fact]
    public void Every_change_adds_a_history_line_saying_who_and_when()
    {
        var item = NewItem();
        item.Start(Nurse, Now.AddMinutes(1));
        item.Complete(Nurse, Now.AddMinutes(2));

        item.History.Count.ShouldBe(3);
        item.History[1].ByUserId.ShouldBe(Nurse);
        item.History[1].At.ShouldBe(Now.AddMinutes(1));
        item.History[2].Status.ShouldBe(WorkItemStatus.Done);
    }

    [Fact]
    public void Wait_runs_until_the_work_began_or_the_task_closed()
    {
        var started = NewItem();
        started.Start(Nurse, Now.AddMinutes(4));
        started.Complete(Nurse, Now.AddMinutes(10));
        var closedByEvent = NewItem();
        closedByEvent.Complete(null, Now.AddMinutes(7));

        started.WaitMinutes.ShouldBe(4);
        started.TurnaroundMinutes.ShouldBe(10);
        closedByEvent.WaitMinutes.ShouldBe(7);
        NewItem().WaitMinutes.ShouldBeNull();
    }

    [Fact]
    public void A_task_is_overdue_only_while_open_and_past_its_due_time()
    {
        var item = NewItem();

        item.IsOverdue(Now.AddMinutes(14)).ShouldBeFalse();
        item.IsOverdue(Now.AddMinutes(16)).ShouldBeTrue();
        item.Complete(null, Now.AddMinutes(16));
        item.IsOverdue(Now.AddMinutes(60)).ShouldBeFalse();
    }
}
