using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Support;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.Ot;

/// <summary>
/// The swab, needle and instrument counts (maker-checker slice 10): counted at the start, as more are opened and before
/// closure; a final count that does not tally opens a discrepancy, and the WHO Sign-out waits until it is settled.
/// </summary>
public sealed class SurgicalCountTests
{
    private static readonly ChecklistInput CountsCorrect = new(SurgicalSafetyChecklist.CountsItem, ChecklistItemState.Done, null);

    [Fact]
    public void The_final_count_is_checked_against_the_initial_count_and_what_was_added()
    {
        var booking = TestData.InProgress();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10)).IsSuccess.ShouldBeTrue();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Additional, 5)).IsSuccess.ShouldBeTrue();

        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Final, 15)).Value.ShouldBeNull();

        var tally = SurgicalCounts.Tally(booking.Counts).ShouldHaveSingleItem();
        (tally.Expected, tally.Final, tally.Tallies).ShouldBe((15, 15, true));
        booking.CountDiscrepancies.ShouldBeEmpty();
    }

    [Fact]
    public void A_final_count_that_does_not_tally_opens_a_discrepancy_and_holds_the_sign_out()
    {
        var booking = TestData.InProgress();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10)).IsSuccess.ShouldBeTrue();

        var discrepancy = booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Final, 9)).Value.ShouldNotBeNull();

        (discrepancy.Category, discrepancy.Expected, discrepancy.Counted, discrepancy.IsOpen).ShouldBe((CountCategory.Swabs, 10, 9, true));
        var signOut = TestData.AllDone(SurgicalSafetyChecklist.Phases[SafetyPhase.SignOut]);
        booking.ConfirmSafety(SafetyPhase.SignOut, signOut, TestData.Staff(), TestData.Consents).Error!.Code.ShouldBe("surgery.count_discrepancy_open");
        booking.ConfirmSafety(SafetyPhase.SignOut, [new ChecklistInput("procedure_recorded", ChecklistItemState.Done, null)], TestData.Staff(), TestData.Consents)
            .Error!.Code.ShouldBe("surgery.count_discrepancy_open", "nothing of the Sign-out is recorded while a count is open");
        booking.SignOutCompletedAt.ShouldBeNull();
    }

    [Fact]
    public void Counts_confirmed_in_an_earlier_part_of_the_sign_out_stay_confirmed_when_the_rest_is_sent_alone_or_with_them_again()
    {
        var rest = TestData.AllDone(SurgicalSafetyChecklist.Phases[SafetyPhase.SignOut]).Where(i => i.Key != SurgicalSafetyChecklist.CountsItem).ToList();
        foreach (var second in new[] { rest, [.. rest, CountsCorrect] })
        {
            var booking = TestData.InProgress();
            booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10)).IsSuccess.ShouldBeTrue();
            booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Final, 10)).Value.ShouldBeNull();
            booking.ConfirmSafety(SafetyPhase.SignOut, [CountsCorrect], TestData.Staff(), TestData.Consents).IsSuccess.ShouldBeTrue();
            booking.SignOutCompletedAt.ShouldBeNull();

            booking.ConfirmSafety(SafetyPhase.SignOut, second, TestData.Staff(), TestData.Consents).IsSuccess.ShouldBeTrue();
            booking.SignOutCompletedAt.ShouldNotBeNull();
        }
    }

    [Fact]
    public void No_count_is_added_once_an_earlier_part_of_the_sign_out_confirmed_the_counts()
    {
        var rest = TestData.AllDone(SurgicalSafetyChecklist.Phases[SafetyPhase.SignOut]).Where(i => i.Key != SurgicalSafetyChecklist.CountsItem).ToList();
        var booking = TestData.InProgress();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10)).IsSuccess.ShouldBeTrue();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Final, 10)).Value.ShouldBeNull();
        booking.ConfirmSafety(SafetyPhase.SignOut, [CountsCorrect], TestData.Staff(), TestData.Consents).IsSuccess.ShouldBeTrue();

        // A category counted only now would never be checked: the needles' initial count, or another swab, is refused.
        booking.RecordCount(TestData.Count(CountCategory.Needles, CountStage.Initial, 4)).Error!.Code.ShouldBe("surgery.counts_confirmed");
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Additional, 2)).Error!.Code.ShouldBe("surgery.counts_confirmed");
        booking.ConfirmSafety(SafetyPhase.SignOut, rest, TestData.Staff(), TestData.Consents).IsSuccess.ShouldBeTrue();
        booking.Counts.ShouldAllBe(c => c.Category == CountCategory.Swabs);
    }

    [Theory]
    [InlineData(DiscrepancyResolution.Found)]
    [InlineData(DiscrepancyResolution.XrayNoRetainedItem)]
    public void A_settled_discrepancy_lets_the_sign_out_complete(DiscrepancyResolution resolution)
    {
        var booking = TestData.InProgress();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10)).IsSuccess.ShouldBeTrue();
        var open = booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Final, 9)).Value!;

        var settled = booking.ResolveDiscrepancy(open.Id, resolution, "Found in the kick bucket", "No radio-opaque marker seen", null, TestData.Staff());

        settled.Value.IsOpen.ShouldBeFalse();
        settled.Value.ResolvedByName.ShouldBe("Sr. Anita Joseph");
        booking.ConfirmSafety(SafetyPhase.SignOut, TestData.AllDone(SurgicalSafetyChecklist.Phases[SafetyPhase.SignOut]), TestData.Staff(), TestData.Consents).IsSuccess.ShouldBeTrue();
        booking.SignOutCompletedAt.ShouldNotBeNull();
    }

    [Fact]
    public void Each_way_of_settling_needs_what_it_says()
    {
        var booking = TestData.InProgress();
        booking.RecordCount(TestData.Count(CountCategory.Needles, CountStage.Initial, 4)).IsSuccess.ShouldBeTrue();
        var open = booking.RecordCount(TestData.Count(CountCategory.Needles, CountStage.Final, 3)).Value!;

        booking.ResolveDiscrepancy(open.Id, DiscrepancyResolution.Found, " ", null, null, TestData.Staff()).Error!.Fields!.ShouldContainKey("note");
        booking.ResolveDiscrepancy(open.Id, DiscrepancyResolution.XrayNoRetainedItem, "X-ray in theatre", null, null, TestData.Staff()).Error!.Fields!.ShouldContainKey("xrayResult");
        booking.ResolveDiscrepancy(open.Id, DiscrepancyResolution.RetainedItem, "Needle broke in tissue", null, null, TestData.Staff())
            .Error!.Code.ShouldBe("surgery.discrepancy_incident");

        var retained = booking.ResolveDiscrepancy(open.Id, DiscrepancyResolution.RetainedItem, "Needle broke in tissue", "Fragment seen", (Guid.CreateVersion7(), "NHIR2600001"),
            TestData.Staff());
        retained.Value.IncidentNumber.ShouldBe("NHIR2600001");
        booking.ResolveDiscrepancy(open.Id, DiscrepancyResolution.Found, "Again", null, null, TestData.Staff()).Error!.Code.ShouldBe("surgery.discrepancy_settled");
    }

    [Fact]
    public void Counts_are_confirmed_at_the_sign_out_only_once_every_category_is_counted_at_the_end()
    {
        var booking = TestData.InProgress();
        booking.ConfirmSafety(SafetyPhase.SignOut, [CountsCorrect], TestData.Staff(), TestData.Consents).Error!.Code.ShouldBe("surgery.counts_missing", "a tick alone is not a count");

        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10)).IsSuccess.ShouldBeTrue();
        booking.RecordCount(TestData.Count(CountCategory.Instruments, CountStage.Initial, 40)).IsSuccess.ShouldBeTrue();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Final, 10)).IsSuccess.ShouldBeTrue();
        booking.ConfirmSafety(SafetyPhase.SignOut, [CountsCorrect], TestData.Staff(), TestData.Consents).Error!.Code.ShouldBe("surgery.counts_incomplete");

        booking.RecordCount(TestData.Count(CountCategory.Instruments, CountStage.Final, 40)).IsSuccess.ShouldBeTrue();
        booking.ConfirmSafety(SafetyPhase.SignOut, [CountsCorrect], TestData.Staff(), TestData.Consents).IsSuccess.ShouldBeTrue();
    }

    private static ChecklistInput NotApplicable(string? reason) => new(SurgicalSafetyChecklist.CountsItem, ChecklistItemState.NotApplicable, reason);

    private static readonly SurgicalCountsPolicy NoCountsNeeded = new(true, false);
    private static readonly SurgicalCountsPolicy SurgeonSigningOut = new(false, true);

    [Fact]
    public void Counts_are_never_not_applicable_when_something_was_counted()
    {
        var counted = TestData.CountsTallied(TestData.InProgress());

        counted.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("Nothing to count")], TestData.Staff(), TestData.Consents, NoCountsNeeded)
            .Error!.Code.ShouldBe("surgery.counts_recorded");
        counted.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("Nothing to count here at all")], TestData.Staff(), TestData.Consents, SurgeonSigningOut)
            .Error!.Code.ShouldBe("surgery.counts_recorded");
    }

    [Fact]
    public void A_procedure_the_hospital_marked_as_needing_no_counts_may_sign_out_not_applicable()
    {
        var booking = TestData.InProgress();

        booking.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("Skin lesion excision, nothing counted")], TestData.Staff(), TestData.Consents, NoCountsNeeded)
            .IsSuccess.ShouldBeTrue();

        booking.SafetyChecks.Single(e => e.Key == SurgicalSafetyChecklist.CountsItem).State.ShouldBe(ChecklistItemState.NotApplicable);
        booking.CountsWaivedReason.ShouldBeNull("the hospital's own rule is not an override");
        booking.CountsWaivedAt.ShouldBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void For_any_other_procedure_not_applicable_is_refused_with_or_without_a_short_reason(bool surgeon)
    {
        var booking = TestData.InProgress();
        var policy = new SurgicalCountsPolicy(false, surgeon);

        booking.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("No counts")], TestData.Staff(), TestData.Consents, policy)
            .Error!.Code.ShouldBeOneOf("validation", "surgery.counts_waiver_surgeon");
        booking.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("No counts")], TestData.Staff(), TestData.Consents)
            .Error!.Code.ShouldBeOneOf("validation", "surgery.counts_required");
        booking.SafetyChecks.Single(e => e.Key == SurgicalSafetyChecklist.CountsItem).State.ShouldBe(ChecklistItemState.Pending);
        booking.CountsWaivedReason.ShouldBeNull();
    }

    [Fact]
    public void Without_a_policy_counts_are_required_so_not_applicable_is_refused()
    {
        var result = SurgicalCounts.CanConfirm(ChecklistItemState.NotApplicable, [], [], null, "Open abdominal case, nothing counted");

        result.Error!.Code.ShouldBe("surgery.counts_waiver_surgeon");
        SurgicalCounts.CanConfirm(ChecklistItemState.NotApplicable, [], []).Error!.Code.ShouldBe("surgery.counts_required");
    }

    [Fact]
    public void A_surgeons_clinical_reason_signs_out_a_procedure_that_needs_counts_and_the_checklist_keeps_it()
    {
        var booking = TestData.InProgress();

        var result = booking.ConfirmSafety(SafetyPhase.SignOut, TestData.AllDone(SurgicalSafetyChecklist.Phases[SafetyPhase.SignOut])
            .Select(i => i.Key == SurgicalSafetyChecklist.CountsItem ? NotApplicable("  Emergency closure, counts impossible  ") : i).ToList(),
            TestData.Staff(), TestData.Consents, SurgeonSigningOut);

        result.IsSuccess.ShouldBeTrue();
        booking.SignOutCompletedAt.ShouldNotBeNull();
        booking.CountsWaivedReason.ShouldBe("Emergency closure, counts impossible");
        booking.CountsWaivedByName.ShouldBe("Sr. Anita Joseph");
        booking.CountsWaivedAt.ShouldNotBeNull();
        booking.SafetyChecks.Single(e => e.Key == SurgicalSafetyChecklist.CountsItem).Remarks.ShouldBe("Emergency closure, counts impossible");
    }

    [Fact]
    public void Only_the_operating_surgeon_goes_ahead_without_counts()
    {
        var booking = TestData.InProgress();

        booking.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("Emergency closure, counts impossible")], TestData.Staff(), TestData.Consents, SurgicalCountsPolicy.Required)
            .Error!.Code.ShouldBe("surgery.counts_waiver_surgeon");
        booking.CountsWaivedReason.ShouldBeNull();
    }

    [Fact]
    public void Sending_the_whole_phase_again_keeps_the_confirmed_counts_item_and_its_reason()
    {
        var booking = TestData.InProgress();
        booking.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("Emergency closure, counts impossible")], TestData.Staff(), TestData.Consents, SurgeonSigningOut)
            .IsSuccess.ShouldBeTrue();
        var waivedAt = booking.CountsWaivedAt;

        booking.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("another reason that is long")], TestData.Staff(TestData.Now.AddHours(1)), TestData.Consents)
            .IsSuccess.ShouldBeTrue();

        booking.CountsWaivedReason.ShouldBe("Emergency closure, counts impossible");
        booking.CountsWaivedAt.ShouldBe(waivedAt);
    }

    [Fact]
    public void Once_the_counts_item_is_confirmed_not_applicable_no_count_is_added()
    {
        var booking = TestData.InProgress();
        booking.ConfirmSafety(SafetyPhase.SignOut, [NotApplicable("Skin lesion excision, nothing counted")], TestData.Staff(), TestData.Consents, NoCountsNeeded)
            .IsSuccess.ShouldBeTrue();
        booking.CountsMarkedNotApplicable().ShouldBeTrue();

        var refused = booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10));

        refused.Error!.Code.ShouldBe("surgery.counts_not_applicable");
        refused.Error.Message.ShouldContain("not applicable");
        booking.Counts.ShouldBeEmpty();
        TestData.InProgress().CountsMarkedNotApplicable().ShouldBeFalse();
    }

    [Fact]
    public void Each_category_is_counted_at_the_start_and_at_the_end_once()
    {
        var booking = TestData.ReadyForSignIn();

        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Additional, 5)).Error!.Code.ShouldBe("surgery.count_no_initial");
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 10)).IsSuccess.ShouldBeTrue();
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Initial, 12)).Error!.Code.ShouldBe("surgery.count_recorded");
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Final, 10)).Error!.Code.ShouldBe("surgery.count_not_started");
        booking.RecordCount(TestData.Count(CountCategory.Swabs, CountStage.Additional, 0)).Error!.Fields!.ShouldContainKey("number");
    }

    [Fact]
    public void Counts_close_with_the_sign_out()
    {
        var booking = TestData.CountsTallied(TestData.InProgress());
        booking.ConfirmSafety(SafetyPhase.SignOut, TestData.AllDone(SurgicalSafetyChecklist.Phases[SafetyPhase.SignOut]), TestData.Staff(), TestData.Consents).IsSuccess.ShouldBeTrue();

        booking.RecordCount(TestData.Count(CountCategory.Needles, CountStage.Initial, 2)).Error!.Code.ShouldBe("surgery.counts_closed");
        TestData.NewBooking().RecordCount(TestData.Count(CountCategory.Needles, CountStage.Initial, 2)).Error!.Code.ShouldBe("surgery.counts_closed");
    }
}
