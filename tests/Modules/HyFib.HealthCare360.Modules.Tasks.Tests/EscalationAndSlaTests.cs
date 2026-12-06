using HyFib.HealthCare360.Modules.Tasks.Domain;

namespace HyFib.HealthCare360.Modules.Tasks.Tests;

public sealed class EscalationAndSlaTests
{
    private static readonly DateTimeOffset Opened = new(2026, 12, 5, 4, 0, 0, TimeSpan.Zero);

    private static WorkItem Item(int slaMinutes)
    {
        var item = new WorkItem { Title = "t", DueAt = Opened.AddMinutes(slaMinutes) };
        item.RecordCreated(null, Opened);
        return item;
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(15, 0)]
    [InlineData(16, 1)]
    [InlineData(44, 1)]
    [InlineData(45, 2)]
    [InlineData(120, 2)]
    public void The_level_follows_how_late_the_task_is(int minutesAfterOpening, int expected) =>
        EscalationRules.LevelFor(Item(15), Opened.AddMinutes(minutesAfterOpening), 30).ShouldBe(expected);

    [Fact]
    public void A_task_without_a_due_time_never_escalates()
    {
        var item = new WorkItem { Title = "t" };
        item.RecordCreated(null, Opened);

        EscalationRules.LevelFor(item, Opened.AddDays(30), 30).ShouldBe(0);
    }

    [Fact]
    public void A_closed_task_does_not_escalate()
    {
        var item = Item(15);
        item.Complete(null, Opened.AddMinutes(20));

        EscalationRules.LevelFor(item, Opened.AddDays(1), 30).ShouldBe(0);
        item.Escalate(1, Opened.AddDays(1)).ShouldBeFalse();
    }

    [Fact]
    public void Escalation_rises_one_level_at_a_time_and_is_idempotent()
    {
        var item = Item(15);
        var late = Opened.AddMinutes(120);

        EscalationRules.NextLevel(item, late, 30).ShouldBe(1);
        item.Escalate(1, late).ShouldBeTrue();
        item.Escalate(1, late).ShouldBeFalse();
        EscalationRules.NextLevel(item, late, 30).ShouldBe(2);
        item.Escalate(2, late).ShouldBeTrue();
        EscalationRules.NextLevel(item, late, 30).ShouldBeNull();
        item.Escalate(1, late).ShouldBeFalse();
        item.EscalationLevel.ShouldBe(2);
        item.History.Count(h => h.Action == WorkItemAction.Escalated).ShouldBe(2);
    }

    [Fact]
    public void A_task_on_time_has_nothing_to_escalate() =>
        EscalationRules.NextLevel(Item(15), Opened.AddMinutes(10), 30).ShouldBeNull();

    [Fact]
    public void The_journey_kinds_carry_the_default_service_levels_and_queues()
    {
        TaskTypes.Find(TaskTypes.OpdVitals)!.DefaultSlaMinutes.ShouldBe(15);
        TaskTypes.Find(TaskTypes.OpdConsultation)!.DefaultSlaMinutes.ShouldBe(30);
        TaskTypes.Find(TaskTypes.PharmacyDispense)!.DefaultSlaMinutes.ShouldBe(15);
        TaskTypes.Find(TaskTypes.BillingSettle)!.DefaultSlaMinutes.ShouldBe(10);
        TaskTypes.Find(TaskTypes.OpdVitals)!.DefaultRole.ShouldBe("Nurse");
        TaskTypes.Find(TaskTypes.PharmacyDispense)!.DefaultRole.ShouldBe("Pharmacist");
        TaskTypes.Find(TaskTypes.BillingSettle)!.DefaultRole.ShouldBe("Cashier");
        TaskTypes.All.Select(t => t.Code).ShouldBeUnique();
    }

    [Fact]
    public void Percentiles_interpolate_between_the_ranked_values()
    {
        double[] sorted = [10, 20, 30, 40, 50];

        TatMath.Percentile(sorted, 0.5).ShouldBe(30);
        TatMath.Percentile(sorted, 0.9).ShouldBe(46);
        TatMath.Percentile(sorted, 0).ShouldBe(10);
        TatMath.Percentile(sorted, 1).ShouldBe(50);
        TatMath.Percentile([], 0.9).ShouldBe(0);
        TatMath.Percentile([7], 0.9).ShouldBe(7);
    }

    [Fact]
    public void The_summary_gives_the_count_average_median_p90_and_late()
    {
        var stats = TatMath.Summarise([5, 15, 10, 20, 50], late: 2);

        stats.ShouldBe(new TatStats(5, 20, 15, 38, 2));
        TatMath.Summarise([], 0).ShouldBe(new TatStats(0, 0, 0, 0, 0));
    }
}
