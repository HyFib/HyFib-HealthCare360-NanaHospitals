using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Tests.BloodBank;

/// <summary>
/// The 72 hours a cross-match stands run from when the patient's sample was drawn, not from the bench test: new antibodies
/// appear after recent transfusion or pregnancy, so a sample drawn on Monday at 09:00 and cross-matched on Wednesday is good
/// until Thursday 09:00, not Saturday. Where a second sample only confirmed the first, the window runs from the earlier of the
/// two draws. A request whose sample grew too old takes a fresh sample, grouped the same, which becomes its sample and starts
/// its own window; the request's own sample grouped again changes nothing, and is refused rather than taken in silence.
/// </summary>
public sealed class CrossMatchWindowTests
{
    private static readonly DateTimeOffset MondayDraw = new(2026, 11, 16, 9, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly DateTimeOffset TuesdayDraw = new(2026, 11, 17, 9, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly DateTimeOffset WednesdayBench = new(2026, 11, 18, 10, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly Guid Santosh = Guid.CreateVersion7();
    private static readonly Guid Priya = Guid.CreateVersion7();

    private static StaffStamp Officer(Guid userId, DateTimeOffset at) => new(userId, userId == Santosh ? "Santosh Gaikwad" : "Priya Nair", at);

    /// <summary>A patient never grouped before: Monday's sample grouped A+ by Santosh, confirmed by Tuesday's, grouped by Priya.</summary>
    private static BloodRequest ConfirmedOnTwoSamples()
    {
        var request = new BloodRequest { UnitsRequested = 1, ComponentType = BloodComponentType.PRBC, Status = BloodRequestStatus.Pending };
        request.RecordGrouping(BloodGroup.APositive, Officer(Santosh, MondayDraw.AddHours(1)), earlierGroup: null, new SampleDraw(MondayDraw, "Sr. Kavya Menon"),
            needsSecondSample: true).IsSuccess.ShouldBeTrue();
        request.Regroup(BloodGroup.APositive, Officer(Priya, TuesdayDraw.AddHours(1)), new SampleDraw(TuesdayDraw, "Sr. Leela Thomas"), separateVerifier: true)
            .IsSuccess.ShouldBeTrue();
        return request;
    }

    [Fact]
    public void A_second_sample_that_only_confirmed_the_first_counts_the_window_from_the_earlier_draw()
    {
        var request = ConfirmedOnTwoSamples();

        (request.SampleDrawnAt, request.FirstSampleDrawnAt).ShouldBe(((DateTimeOffset?)TuesdayDraw, (DateTimeOffset?)MondayDraw));
        request.CrossMatchDrawnAt.ShouldBe(MondayDraw, "the bench may have tested either tube");
        new CrossMatch { Result = CrossmatchResult.Compatible, PerformedAt = WednesdayBench, SampleDrawnAt = request.CrossMatchDrawnAt }
            .ValidUntil().ShouldBe(MondayDraw.AddHours(72));
    }

    [Fact]
    public void A_new_sample_that_replaced_one_set_aside_after_a_discrepancy_starts_its_own_window()
    {
        // Monday's sample grouped B+ against A+ on the patient's earlier requests; Tuesday's new sample agrees with them, and the
        // first sample is set aside.
        var request = new BloodRequest { UnitsRequested = 1, ComponentType = BloodComponentType.PRBC, Status = BloodRequestStatus.Pending };
        request.RecordGrouping(BloodGroup.BPositive, Officer(Santosh, MondayDraw.AddHours(1)), earlierGroup: BloodGroup.APositive,
            new SampleDraw(MondayDraw, "Sr. Kavya Menon"), needsSecondSample: false).IsSuccess.ShouldBeTrue();
        request.Regroup(BloodGroup.APositive, Officer(Priya, TuesdayDraw.AddHours(1)), new SampleDraw(TuesdayDraw, "Sr. Leela Thomas"), separateVerifier: true)
            .IsSuccess.ShouldBeTrue();

        request.FirstSampleGroup.ShouldBe(BloodGroup.BPositive);
        request.CrossMatchDrawnAt.ShouldBe(TuesdayDraw);
    }

    [Fact]
    public void A_request_whose_sample_grew_too_old_takes_a_fresh_sample_which_starts_its_own_window()
    {
        var request = ConfirmedOnTwoSamples();

        // Thursday 10:00: Monday's draw is 73 hours old, so a compatible cross-match is refused, naming the way on.
        var thursday = MondayDraw.AddHours(73);
        var refused = CrossMatch.EnsureSampleFresh(CrossmatchResult.Compatible, request.CrossMatchDrawnAt, thursday);
        refused.Error!.Code.ShouldBe("bloodbank.sample_too_old");
        refused.Error.Message.ShouldContain("group it on this request (Group another sample");

        // A fresh sample drawn at 09:30, grouped the same by Santosh, becomes the request's sample; the one it replaces is kept.
        var fresh = new SampleDraw(thursday.AddMinutes(-30), "Sr. Asha Mathew");
        request.RecordGrouping(BloodGroup.APositive, Officer(Santosh, thursday), earlierGroup: null, fresh, needsSecondSample: false).IsSuccess.ShouldBeTrue();
        (request.SampleDrawnAt, request.SampleDrawnBy, request.SampleReceivedAt, request.SampleReplacedAt)
            .ShouldBe(((DateTimeOffset?)fresh.DrawnAt, "Sr. Asha Mathew", (DateTimeOffset?)thursday, (DateTimeOffset?)thursday));
        (request.PreviousSampleDrawnAt, request.PreviousSampleDrawnBy, request.PreviousSampleReceivedAt)
            .ShouldBe(((DateTimeOffset?)TuesdayDraw, "Sr. Leela Thomas", (DateTimeOffset?)TuesdayDraw.AddHours(1)));
        (request.GroupedByUserId, request.GroupedAt, request.PatientBloodGroup).ShouldBe(((Guid?)Santosh, (DateTimeOffset?)thursday, BloodGroup.APositive));
        (request.GroupingHeld, request.Status).ShouldBe((false, BloodRequestStatus.InProcess));

        // Cross-matches recorded from now count from the fresh draw, not from Monday's.
        request.CrossMatchDrawnAt.ShouldBe(fresh.DrawnAt, "a fresh sample starts its own window");
        CrossMatch.EnsureSampleFresh(CrossmatchResult.Compatible, request.CrossMatchDrawnAt, thursday).IsSuccess.ShouldBeTrue();
        new CrossMatch { Result = CrossmatchResult.Compatible, PerformedAt = thursday, SampleDrawnAt = request.CrossMatchDrawnAt }
            .ValidUntil().ShouldBe(fresh.DrawnAt.AddHours(72));
    }

    [Fact]
    public void A_grouping_that_would_change_nothing_is_refused_not_taken_in_silence()
    {
        var request = ConfirmedOnTwoSamples();
        var later = TuesdayDraw.AddHours(5);

        // The request's own sample again, or an older tube, replaces nothing.
        request.RecordGrouping(BloodGroup.APositive, Officer(Santosh, later), earlierGroup: null, new SampleDraw(TuesdayDraw.AddSeconds(20), "Sr. Leela Thomas"), needsSecondSample: false)
            .Error!.Code.ShouldBe("bloodbank.sample_not_separate");
        request.RecordGrouping(BloodGroup.APositive, Officer(Santosh, later), earlierGroup: null, new SampleDraw(MondayDraw.AddHours(2), "Sr. Kavya Menon"), needsSecondSample: false)
            .Error!.Code.ShouldBe("bloodbank.sample_not_separate");
        (request.SampleDrawnAt, request.PreviousSampleDrawnAt, request.GroupedByUserId).ShouldBe(((DateTimeOffset?)TuesdayDraw, (DateTimeOffset?)null, (Guid?)Priya));

        // A fresh sample that groups otherwise is refused as possible wrong blood in tube, as before.
        request.RecordGrouping(BloodGroup.OPositive, Officer(Santosh, later), earlierGroup: null, new SampleDraw(later.AddMinutes(-10), "Sr. Asha Mathew"), needsSecondSample: false)
            .Error!.Code.ShouldBe("bloodbank.grouping_discrepancy");
        request.SampleDrawnAt.ShouldBe(TuesdayDraw);

        // A grouping held against the patient's earlier requests waits for another officer's new sample: the same group again
        // decides nothing.
        var held = new BloodRequest { UnitsRequested = 1, ComponentType = BloodComponentType.PRBC, Status = BloodRequestStatus.Pending };
        held.RecordGrouping(BloodGroup.BPositive, Officer(Santosh, MondayDraw.AddHours(1)), earlierGroup: BloodGroup.APositive,
            new SampleDraw(MondayDraw, "Sr. Kavya Menon"), needsSecondSample: false).IsSuccess.ShouldBeTrue();
        held.RecordGrouping(BloodGroup.BPositive, Officer(Priya, later), earlierGroup: BloodGroup.APositive, new SampleDraw(TuesdayDraw, "Sr. Leela Thomas"), needsSecondSample: false)
            .Error!.Code.ShouldBe("bloodbank.group_as_new_sample");
        (held.SampleDrawnAt, held.HistoryHeld).ShouldBe(((DateTimeOffset?)MondayDraw, true));
    }

    [Fact]
    public void A_cross_match_stands_until_72_hours_after_the_sample_was_drawn_not_after_the_bench_test()
    {
        var crossMatch = new CrossMatch { Result = CrossmatchResult.Compatible, PerformedAt = WednesdayBench, SampleDrawnAt = MondayDraw };

        var thursdayNine = MondayDraw.AddHours(72);
        crossMatch.ValidUntil().ShouldBe(thursdayNine);
        crossMatch.IsValidCompatibleAt(thursdayNine).ShouldBeTrue();
        crossMatch.IsValidCompatibleAt(thursdayNine.AddMinutes(1)).ShouldBeFalse("72 hours from the bench test would have been Saturday");
        crossMatch.IsValidCompatibleAt(WednesdayBench.AddHours(72)).ShouldBeFalse();
    }

    [Fact]
    public void A_row_from_before_the_draw_was_kept_counts_from_the_earlier_of_the_bench_time_and_the_requests_draw_time()
    {
        var old = new CrossMatch { Result = CrossmatchResult.Compatible, PerformedAt = WednesdayBench };

        // The request's sample was drawn before the bench test: counted from the draw.
        old.ValidUntil(MondayDraw).ShouldBe(MondayDraw.AddHours(72));
        old.IsValidCompatibleAt(MondayDraw.AddHours(73), MondayDraw).ShouldBeFalse();

        // A later sample (the request was regrouped afterwards) does not stretch it: counted from the bench test.
        old.ValidUntil(WednesdayBench.AddHours(5)).ShouldBe(WednesdayBench.AddHours(72));

        // No draw time on the request either: from the bench test, as before.
        old.ValidUntil().ShouldBe(WednesdayBench.AddHours(72));
        old.IsValidCompatibleAt(WednesdayBench.AddHours(72)).ShouldBeTrue();
    }

    [Fact]
    public void The_draw_the_cross_match_recorded_wins_over_the_requests_current_sample()
    {
        var crossMatch = new CrossMatch { Result = CrossmatchResult.Compatible, PerformedAt = WednesdayBench, SampleDrawnAt = MondayDraw };

        crossMatch.ValidFrom(WednesdayBench.AddHours(-1)).ShouldBe(MondayDraw);
    }

    [Fact]
    public void A_compatible_result_on_a_sample_already_older_than_the_window_is_refused()
    {
        var refused = CrossMatch.EnsureSampleFresh(CrossmatchResult.Compatible, MondayDraw, MondayDraw.AddHours(73));
        refused.Error!.Code.ShouldBe("bloodbank.sample_too_old");
        refused.Error.Message.ShouldContain("Draw a fresh sample from the patient and group it on this request");

        CrossMatch.EnsureSampleFresh(CrossmatchResult.Compatible, MondayDraw, MondayDraw.AddHours(72)).IsSuccess.ShouldBeTrue();
        CrossMatch.EnsureSampleFresh(CrossmatchResult.Incompatible, MondayDraw, MondayDraw.AddHours(100)).IsSuccess.ShouldBeTrue("an incompatible result is safe on any sample");
        CrossMatch.EnsureSampleFresh(CrossmatchResult.Compatible, null, MondayDraw.AddHours(100)).IsSuccess.ShouldBeTrue("a draw that was not recorded is not refused");
    }

    [Fact]
    public void The_bedside_check_counts_the_cross_match_from_the_draw()
    {
        var expires = WednesdayBench.AddDays(30);
        var crossMatch = new CrossMatch { Result = CrossmatchResult.Compatible, PerformedAt = WednesdayBench, SampleDrawnAt = MondayDraw };

        BedsideCheck.Usable(MondayDraw.AddHours(71), MondayDraw.AddHours(70), expires, false, crossMatch).IsSuccess.ShouldBeTrue();
        var at73 = MondayDraw.AddHours(73);
        var issued = at73.AddHours(-1);
        var late = BedsideCheck.Usable(at73, issued, expires, false, crossMatch);
        late.Error!.Code.ShouldBe("bloodbank.crossmatch_expired");

        var old = new CrossMatch { Result = CrossmatchResult.Compatible, PerformedAt = WednesdayBench };
        BedsideCheck.Usable(at73, issued, expires, false, old, MondayDraw).Error!.Code.ShouldBe("bloodbank.crossmatch_expired");
        BedsideCheck.Usable(at73, issued, expires, true, old, MondayDraw).IsSuccess.ShouldBeTrue("an emergency release is unchanged");
    }
}
