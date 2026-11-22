using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.BloodBank;

/// <summary>
/// A reaction to one unit puts the other components of the same donation on hold: they cannot be reserved, cross-matched or
/// issued while held, a reservation is lost, and only a blood bank officer lifts the hold, with a reason; the status machine is
/// untouched (quarantine still means screening is not complete). A transfusion that is running when the reaction is reported
/// is stopped.
/// </summary>
public sealed class BloodUnitHoldTests
{
    private static readonly Guid Reaction = Guid.CreateVersion7();
    private static readonly Guid Request = Guid.CreateVersion7();

    private static readonly TtiPanel Clear = new()
    {
        Hiv = TtiResult.NonReactive,
        HbsAg = TtiResult.NonReactive,
        Hcv = TtiResult.NonReactive,
        Syphilis = TtiResult.NonReactive,
        Malaria = TtiResult.NonReactive,
    };

    private static BloodComponent Unit(bool released = true)
    {
        var unit = BloodComponent.Prepare(new Donation { BagNumber = "NHBB26000007", VolumeMl = 450, CollectedAt = TestData.Now }, BloodComponentType.FFP, null, null, TestData.Now);
        if (released)
        {
            unit.ApplyLabResults(BloodGroup.OPositive, Clear, TestData.Now);
            unit.Release(TestData.Now);
        }

        return unit;
    }

    [Fact]
    public void A_held_unit_is_not_reserved_or_issued_and_keeps_its_status()
    {
        var unit = Unit();
        unit.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out _).ShouldBeTrue();

        (unit.IsHeld, unit.Status).ShouldBe((true, BloodUnitStatus.Available));
        unit.Reserve(Request, TestData.Now).Error!.Code.ShouldBe("bloodbank.unit_on_hold");
        unit.Issue(Request, TestData.Now).Error!.Code.ShouldBe("bloodbank.unit_on_hold");
        unit.EnsureUsable().Error!.Code.ShouldBe("bloodbank.unit_on_hold");
    }

    [Fact]
    public void A_reserved_unit_loses_its_reservation_and_says_which_request_it_was_for()
    {
        var unit = Unit();
        unit.Reserve(Request, TestData.Now).IsSuccess.ShouldBeTrue();

        unit.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out var releasedFrom).ShouldBeTrue();

        releasedFrom.ShouldBe(Request);
        (unit.Status, unit.ReservedForRequestId, unit.IsHeld).ShouldBe((BloodUnitStatus.Available, (Guid?)null, true));
    }

    [Fact]
    public void A_unit_in_quarantine_stays_in_quarantine_and_an_issued_unit_stays_issued()
    {
        var quarantined = Unit(released: false);
        quarantined.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out _).ShouldBeTrue();
        quarantined.Status.ShouldBe(BloodUnitStatus.Quarantine);

        var issued = Unit();
        issued.Issue(Request, TestData.Now).IsSuccess.ShouldBeTrue();
        issued.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out var releasedFrom).ShouldBeTrue();
        (issued.Status, issued.IsHeld, releasedFrom).ShouldBe((BloodUnitStatus.Issued, true, (Guid?)null));
    }

    [Fact]
    public void A_discarded_or_already_held_unit_is_not_held_again()
    {
        var discarded = Unit();
        discarded.Discard("Broken bag", TestData.Now).IsSuccess.ShouldBeTrue();
        discarded.PlaceHold(Reaction, "Reaction", TestData.Now, out _).ShouldBeFalse();

        var held = Unit();
        held.PlaceHold(Reaction, "Reaction", TestData.Now, out _).ShouldBeTrue();
        held.PlaceHold(Guid.CreateVersion7(), "Another reaction", TestData.Now, out _).ShouldBeFalse();
        held.HoldReactionId.ShouldBe(Reaction);
    }

    [Fact]
    public void The_hold_is_lifted_only_with_a_reason_of_at_least_ten_characters()
    {
        var unit = Unit();
        unit.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out _);

        unit.LiftHold("too short", TestData.Now).IsFailure.ShouldBeTrue();
        unit.IsHeld.ShouldBeTrue();
        unit.LiftHold("   ", TestData.Now).IsFailure.ShouldBeTrue();

        unit.LiftHold("Culture of the sibling bag sterile, febrile reaction only", TestData.Now).IsSuccess.ShouldBeTrue();
        (unit.IsHeld, unit.HoldLiftedAt).ShouldBe((false, (DateTimeOffset?)TestData.Now));
        unit.Reserve(Request, TestData.Now).IsSuccess.ShouldBeTrue();
        unit.LiftHold("Nothing to lift now", TestData.Now).Error!.Code.ShouldBe("bloodbank.unit_not_on_hold");
    }

    [Fact]
    public void A_held_unit_in_stock_can_still_be_discarded()
    {
        var unit = Unit();
        unit.PlaceHold(Reaction, "Reaction", TestData.Now, out _);

        unit.Discard("Held after a reaction, implicated", TestData.Now).IsSuccess.ShouldBeTrue();
        unit.Status.ShouldBe(BloodUnitStatus.Discarded);
        (unit.IsHeld, unit.IsOnHold).ShouldBe((true, false), "a discarded unit is no longer shown as on hold");
    }

    [Fact]
    public void A_lifted_hold_keeps_the_reaction_it_was_for()
    {
        var unit = Unit();
        unit.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out _);

        unit.LiftHold("Urticaria only, a recipient allergy; donor plasma not implicated", TestData.Now).IsSuccess.ShouldBeTrue();

        (unit.IsHeld, unit.HoldReactionId, unit.LiftedReactionId).ShouldBe((false, (Guid?)null, (Guid?)Reaction));
    }

    [Theory]
    [InlineData(ReactionImputability.Possible)]
    [InlineData(ReactionImputability.Probable)]
    [InlineData(ReactionImputability.Definite)]
    public void A_hold_is_not_lifted_once_its_reaction_was_closed_as_implicating_the_donation(ReactionImputability closedAs)
    {
        var unit = Unit();
        unit.Issue(Request, TestData.Now).IsSuccess.ShouldBeTrue();
        unit.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out _);

        unit.LiftHold("The ward says the bag looks fine to them", TestData.Now, closedAs).Error!.Code.ShouldBe("bloodbank.reaction_implicates_unit");
        unit.HoldReactionId.ShouldBe(Reaction);
        unit.LiftHold("Closed as unlikely after the culture came back", TestData.Now, ReactionImputability.Unlikely).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_unit_that_must_not_be_restocked_is_discarded_when_it_comes_back_whatever_the_cold_chain()
    {
        var unit = Unit();
        unit.Issue(Request, TestData.Now).IsSuccess.ShouldBeTrue();

        unit.DiscardReturned("Not restocked: a transfusion reaction was reported to it", TestData.Now.AddMinutes(10)).IsSuccess.ShouldBeTrue();

        (unit.Status, unit.DiscardReason, unit.DiscardedAt).ShouldBe(
            (BloodUnitStatus.Discarded, "Not restocked: a transfusion reaction was reported to it", (DateTimeOffset?)TestData.Now.AddMinutes(10)));
        Unit().DiscardReturned("Not issued", TestData.Now).Error!.Code.ShouldBe("bloodbank.unit_not_issued");
    }

    [Fact]
    public void A_reaction_closed_as_implicating_discards_its_units_in_stock_held_or_lifted_and_keeps_those_on_the_ward_held()
    {
        var held = Unit();
        held.PlaceHold(Reaction, "Reaction", TestData.Now, out _);
        var lifted = Unit();
        lifted.PlaceHold(Reaction, "Reaction", TestData.Now, out _);
        lifted.LiftHold("Released before the investigation closed", TestData.Now);
        var onTheWard = Unit();
        onTheWard.Issue(Request, TestData.Now);
        onTheWard.PlaceHold(Reaction, "Reaction", TestData.Now, out _);
        var liftedThenIssued = Unit();
        liftedThenIssued.PlaceHold(Reaction, "Reaction", TestData.Now, out _);
        liftedThenIssued.LiftHold("Released before the investigation closed", TestData.Now);
        liftedThenIssued.Issue(Request, TestData.Now).IsSuccess.ShouldBeTrue();

        ReactionHolds.Settle(held, Reaction, implicates: true, anotherReactionOpen: false).ShouldBe(HoldSettlement.Discard);
        ReactionHolds.Settle(lifted, Reaction, implicates: true, anotherReactionOpen: false).ShouldBe(HoldSettlement.Discard);
        ReactionHolds.Settle(onTheWard, Reaction, implicates: true, anotherReactionOpen: false).ShouldBe(HoldSettlement.Unchanged);
        ReactionHolds.Settle(liftedThenIssued, Reaction, implicates: true, anotherReactionOpen: false).ShouldBe(HoldSettlement.HoldAgain);
    }

    [Fact]
    public void A_unit_lifted_for_two_reactions_or_on_the_ward_held_for_another_is_settled_when_the_first_implicates_the_donation()
    {
        var second = Guid.CreateVersion7();

        // Lifted from the first reaction, held for the second, lifted again: its lifted link now names the second only. The
        // service reads an implicated donation's units by donation, and the unit in stock is discarded all the same.
        var liftedTwice = Unit();
        liftedTwice.PlaceHold(Reaction, "First reaction", TestData.Now, out _).ShouldBeTrue();
        liftedTwice.LiftHold("Released before the first investigation closed", TestData.Now).IsSuccess.ShouldBeTrue();
        liftedTwice.PlaceHold(second, "Second reaction", TestData.Now, out _).ShouldBeTrue();
        liftedTwice.LiftHold("Released before the second investigation closed", TestData.Now).IsSuccess.ShouldBeTrue();
        liftedTwice.LiftedReactionId.ShouldBe(second);
        ReactionHolds.Settle(liftedTwice, Reaction, implicates: true, anotherReactionOpen: true).ShouldBe(HoldSettlement.Discard);

        // On the ward and held for the second reaction, still open: the hold moves to the first, which implicates the donation,
        // so closing the second as not related can no longer lift it.
        var onTheWard = Unit();
        onTheWard.Issue(Request, TestData.Now).IsSuccess.ShouldBeTrue();
        onTheWard.PlaceHold(second, "Second reaction", TestData.Now, out _).ShouldBeTrue();
        ReactionHolds.Settle(onTheWard, Reaction, implicates: true, anotherReactionOpen: true).ShouldBe(HoldSettlement.HoldForImplicatingReaction);
        onTheWard.MoveHold(Reaction);
        ReactionHolds.Settle(onTheWard, second, implicates: false, anotherReactionOpen: false).ShouldBe(HoldSettlement.Unchanged);
        onTheWard.LiftHold("Second reaction closed as excluded", TestData.Now, closedAs: ReactionImputability.Probable).Error!.Code
            .ShouldBe("bloodbank.reaction_implicates_unit");
    }

    [Fact]
    public void Two_reactions_to_one_donation_keep_its_units_held_until_both_are_closed_as_not_related()
    {
        var second = Guid.CreateVersion7();
        var unit = Unit();
        unit.PlaceHold(Reaction, "Reaction to a sibling unit", TestData.Now, out _).ShouldBeTrue();

        // The second reaction to the donation finds the unit held already: it stays held for the first.
        unit.PlaceHold(second, "Another reaction to a sibling unit", TestData.Now, out _).ShouldBeFalse();

        // The first closes as not related while the second is open: the unit stays held, for the second.
        ReactionHolds.Settle(unit, Reaction, implicates: false, anotherReactionOpen: true).ShouldBe(HoldSettlement.MoveToOpenReaction);
        unit.MoveHold(second);
        (unit.IsHeld, unit.HoldReactionId).ShouldBe((true, (Guid?)second));
        unit.Reserve(Request, TestData.Now).Error!.Code.ShouldBe("bloodbank.unit_on_hold");

        // The second closes as not related too, with no other open: the hold is lifted. The first no longer holds it.
        ReactionHolds.Settle(unit, Reaction, implicates: false, anotherReactionOpen: false).ShouldBe(HoldSettlement.Unchanged);
        ReactionHolds.Settle(unit, second, implicates: false, anotherReactionOpen: false).ShouldBe(HoldSettlement.Lift);
        unit.LiftHold("Second reaction closed as excluded", TestData.Now).IsSuccess.ShouldBeTrue();
        unit.Reserve(Request, TestData.Now).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_lifted_unit_is_left_alone_by_a_reaction_closed_as_not_related()
    {
        var unit = Unit();
        unit.PlaceHold(Reaction, "Reaction", TestData.Now, out _);
        unit.LiftHold("Released before the investigation closed", TestData.Now);

        ReactionHolds.Settle(unit, Reaction, implicates: false, anotherReactionOpen: true).ShouldBe(HoldSettlement.Unchanged);
    }

    [Theory]
    [InlineData(ReactionImputability.NotAssessed, false)]
    [InlineData(ReactionImputability.Excluded, false)]
    [InlineData(ReactionImputability.Unlikely, false)]
    [InlineData(ReactionImputability.Possible, true)]
    [InlineData(ReactionImputability.Probable, true)]
    [InlineData(ReactionImputability.Definite, true)]
    public void Only_a_reaction_the_transfusion_may_have_caused_implicates_the_donation(ReactionImputability imputability, bool implicates) =>
        TransfusionReaction.Implicates(imputability).ShouldBe(implicates);

    [Fact]
    public void A_reaction_stops_a_running_transfusion_with_the_volume_given_and_leaves_an_ended_one_alone()
    {
        var started = TestData.Now;
        var running = new Transfusion { Status = TransfusionStatus.InProgress, StartedAt = started };

        running.StopForReaction(started.AddMinutes(20), 60, "Transfusion reaction reported (Moderate): Fever", null, "Sr. Asha").ShouldBeTrue();
        (running.Status, running.VolumeMl, running.EndedAt, running.StopReason).ShouldBe(
            (TransfusionStatus.Stopped, 60, (DateTimeOffset?)started.AddMinutes(20), "Transfusion reaction reported (Moderate): Fever"));
        running.Observe(new TransfusionObservation { Kind = TransfusionObservationKind.Later, RecordedAt = started.AddMinutes(30) }).Error!.Code
            .ShouldBe("bloodbank.transfusion_ended");

        var completed = new Transfusion { Status = TransfusionStatus.Completed, StartedAt = started, VolumeMl = 280, EndedAt = started.AddHours(2) };
        completed.StopForReaction(started.AddHours(3), 10, "Late reaction", null, "Sr. Asha").ShouldBeFalse();
        (completed.Status, completed.VolumeMl).ShouldBe((TransfusionStatus.Completed, 280));
    }

    [Fact]
    public void A_unit_put_on_hold_while_it_runs_stops_its_transfusion_with_the_hold_and_no_volume_and_leaves_an_ended_one_alone()
    {
        var started = TestData.Now;
        var running = new Transfusion { Status = TransfusionStatus.InProgress, StartedAt = started };
        const string Hold = "Unit on hold: unit NHBB26000412-FF of the same donation caused a transfusion reaction (Severe).";

        running.StopForHold(started.AddMinutes(40), Hold, null, "Sr. Asha").ShouldBeTrue();
        (running.Status, running.VolumeMl, running.EndedAt, running.EndedByName, running.StopReason).ShouldBe(
            (TransfusionStatus.Stopped, (int?)null, (DateTimeOffset?)started.AddMinutes(40), "Sr. Asha", Hold));
        running.Observe(new TransfusionObservation { Kind = TransfusionObservationKind.Later, RecordedAt = started.AddMinutes(50) }).Error!.Code
            .ShouldBe("bloodbank.transfusion_ended");
        running.End(started.AddMinutes(60), stopped: false, null, 250, 280, new TransfusionObservation(), null, "Sr. Asha").Error!.Code
            .ShouldBe("bloodbank.transfusion_ended", "it is not completed as if nothing had happened");

        var completed = new Transfusion { Status = TransfusionStatus.Completed, StartedAt = started, VolumeMl = 280, EndedAt = started.AddHours(2) };
        completed.StopForHold(started.AddHours(3), Hold, null, "Sr. Asha").ShouldBeFalse();
        (completed.Status, completed.VolumeMl, completed.StopReason).ShouldBe((TransfusionStatus.Completed, 280, (string?)null));
    }

    [Fact]
    public void A_unit_on_hold_is_not_started_at_the_bedside()
    {
        BedsideCheck.Usable(TestData.Now, TestData.Now.AddMinutes(-10), TestData.Now.AddDays(5), emergencyRelease: true, null, onHold: true)
            .Error!.Code.ShouldBe("bloodbank.unit_on_hold");
    }
}
