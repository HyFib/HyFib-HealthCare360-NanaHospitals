using HyFib.HealthCare360.Modules.Quality.Domain;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Quality.Tests;

public sealed class CapaTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid QualityManager = Guid.NewGuid();
    private static readonly Guid Completer = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 9, 25, 6, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 9, 25);
    private static readonly DateOnly Due = Today.AddDays(Capa.DefaultEffectivenessDelayDays);

    private static Capa NewCapa() => new()
    {
        CapaNumber = "NHCAPA260001",
        Type = CapaType.Corrective,
        Action = "Install night lights in ward corridors",
        OwnerUserId = Owner,
        DueDate = Today.AddDays(14),
        Status = CapaStatus.Open,
    };

    private static Capa Completed()
    {
        var capa = NewCapa();
        capa.Complete("Lights installed in all corridors", Now, Today, Completer).IsSuccess.ShouldBeTrue();
        return capa;
    }

    [Fact]
    public void Starting_moves_an_open_action_in_progress()
    {
        var capa = NewCapa();

        capa.Start(Now).IsSuccess.ShouldBeTrue();
        capa.Status.ShouldBe(CapaStatus.InProgress);
        capa.StartedAt.ShouldBe(Now);
        capa.Start(Now).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Completion_needs_a_note_and_schedules_the_effectiveness_check()
    {
        var capa = NewCapa();
        capa.Complete(" ", Now, Today, Completer).IsFailure.ShouldBeTrue();

        capa.Complete("Done", Now, Today, Completer).IsSuccess.ShouldBeTrue();

        capa.Status.ShouldBe(CapaStatus.Completed);
        capa.StartedAt.ShouldBe(Now);
        capa.EffectivenessCheckDue.ShouldBe(Today.AddDays(Capa.DefaultEffectivenessDelayDays));
    }

    [Fact]
    public void The_owner_cannot_verify_their_own_action()
    {
        var result = Completed().Verify(true, "Falls reduced", Owner, Now, Due);

        result.Error!.Code.ShouldBe("capa.self_verification");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
    }

    [Fact]
    public void An_effective_action_is_verified()
    {
        var capa = Completed();

        capa.Verify(true, "No night-time falls in 30 days", QualityManager, Now, Due).IsSuccess.ShouldBeTrue();

        capa.Status.ShouldBe(CapaStatus.Verified);
        capa.IsEffective.ShouldBe(true);
        capa.VerifiedByUserId.ShouldBe(QualityManager);
    }

    [Fact]
    public void An_ineffective_action_goes_back_for_rework()
    {
        var capa = Completed();

        capa.Verify(false, "Two more falls in the same corridor", QualityManager, Now, Today).IsSuccess.ShouldBeTrue();

        capa.Status.ShouldBe(CapaStatus.InProgress);
        capa.ReworkCount.ShouldBe(1);
        capa.CompletedAt.ShouldBeNull();
        capa.EffectivenessCheckDue.ShouldBeNull();
    }

    [Fact]
    public void Verification_needs_evidence_and_a_completed_action()
    {
        NewCapa().Verify(true, "ok", QualityManager, Now, Due).Error!.Code.ShouldBe("capa.not_completed");
        Completed().Verify(true, " ", QualityManager, Now, Due).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Only_open_actions_can_be_cancelled()
    {
        NewCapa().Cancel("Superseded").IsSuccess.ShouldBeTrue();
        Completed().Cancel("Too late").IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Open_actions_past_their_due_date_are_overdue()
    {
        var capa = NewCapa();

        capa.IsOverdue(Today).ShouldBeFalse();
        capa.IsOverdue(Today.AddDays(15)).ShouldBeTrue();
        Completed().IsOverdue(Today.AddDays(60)).ShouldBeFalse();
    }

    [Fact]
    public void Effectiveness_cannot_be_confirmed_on_the_day_the_action_is_completed()
    {
        var capa = Completed();

        var result = capa.Verify(true, "Looks fine", QualityManager, Now, Today);

        result.Error!.Code.ShouldBe("capa.effectiveness_too_early");
        result.Error.Message.ShouldContain("25 Oct 2026");
        capa.Status.ShouldBe(CapaStatus.Completed);
        capa.IsEffective.ShouldBeNull();
        capa.Verify(true, "Looks fine", QualityManager, Now, Due.AddDays(-1)).Error!.Code.ShouldBe("capa.effectiveness_too_early");
    }

    [Fact]
    public void Effectiveness_is_confirmed_on_the_due_date_and_after()
    {
        var onDue = Completed();
        onDue.Verify(true, "No falls in 30 days", QualityManager, Now, Due).IsSuccess.ShouldBeTrue();
        onDue.Status.ShouldBe(CapaStatus.Verified);

        var later = Completed();
        later.Verify(true, "No falls in 45 days", QualityManager, Now, Due.AddDays(15)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Not_effective_is_recorded_on_the_day_it_fails()
    {
        var capa = Completed();

        capa.Verify(false, "A fall the same night", QualityManager, Now, Today).IsSuccess.ShouldBeTrue();

        capa.Status.ShouldBe(CapaStatus.InProgress);
        capa.ReworkCount.ShouldBe(1);
    }

    [Fact]
    public void The_check_date_follows_the_hospitals_least_wait_and_never_falls_before_it()
    {
        var capa = NewCapa();
        capa.ScheduleEffectivenessCheck(Today.AddDays(3), null, 14).IsSuccess.ShouldBeTrue();

        capa.Complete("Done", Now, Today, Completer, 14).IsSuccess.ShouldBeTrue();

        capa.EffectivenessCheckDue.ShouldBe(Today.AddDays(14));
        capa.ScheduleEffectivenessCheck(Today.AddDays(20), Today, 14).IsSuccess.ShouldBeTrue();
        capa.EffectivenessCheckDue.ShouldBe(Today.AddDays(20));
    }

    [Fact]
    public void A_completed_actions_check_date_cannot_be_moved_before_completion_plus_the_least_wait()
    {
        var capa = Completed();

        var early = capa.ScheduleEffectivenessCheck(Today.AddDays(1), Today, Capa.DefaultEffectivenessDelayDays);

        early.Error!.Code.ShouldBe("validation");
        capa.EffectivenessCheckDue.ShouldBe(Due);
        capa.ScheduleEffectivenessCheck(Due, Today, Capa.DefaultEffectivenessDelayDays).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_action_with_no_check_date_cannot_be_confirmed_effective_until_one_is_set()
    {
        var capa = Completed();
        capa.EffectivenessCheckDue = null;

        var result = capa.Verify(true, "Looks fine", QualityManager, Now, Today.AddDays(400));

        result.Error!.Code.ShouldBe("capa.effectiveness_too_early");
        capa.Status.ShouldBe(CapaStatus.Completed);
        capa.Verify(false, "A fall the same night", QualityManager, Now, Today).IsSuccess.ShouldBeTrue("not effective is recorded any day");
    }

    [Fact]
    public void Whoever_completed_the_action_cannot_verify_it_either()
    {
        var capa = Completed();
        capa.CompletedByUserId.ShouldBe(Completer);

        var result = capa.Verify(true, "Falls reduced", Completer, Now, Due);

        result.Error!.Code.ShouldBe("capa.self_verification");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        capa.Status.ShouldBe(CapaStatus.Completed);
        capa.Verify(true, "Falls reduced", QualityManager, Now, Due).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_action_sent_back_for_rework_is_completed_and_checked_afresh()
    {
        var capa = Completed();
        capa.Verify(false, "A fall the same night", QualityManager, Now, Today).IsSuccess.ShouldBeTrue();
        capa.CompletedByUserId.ShouldBeNull();

        capa.Complete("Reworked", Now.AddDays(2), Today.AddDays(2), QualityManager).IsSuccess.ShouldBeTrue();

        capa.CompletedByUserId.ShouldBe(QualityManager);
        capa.Verify(true, "ok", QualityManager, Now, Today.AddDays(2 + Capa.DefaultEffectivenessDelayDays)).Error!.Code.ShouldBe("capa.self_verification");
    }

    [Fact]
    public void An_action_whose_completer_is_not_on_record_is_not_verified_by_anyone()
    {
        // Completed before HC360 kept who completed it: the quality manager may be the one who did.
        var capa = Completed();
        capa.CompletedByUserId = null;
        var result = capa.Verify(true, "Corridor kept clear", QualityManager, Now, Due);
        (result.IsFailure, result.Error!.Code).ShouldBe((true, "capa.completer_unknown"));
        capa.Status.ShouldBe(CapaStatus.Completed);
    }
}
