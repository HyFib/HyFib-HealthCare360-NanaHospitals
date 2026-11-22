using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Platform.Auditing;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>
/// Release and recall follow the biological indicator (BI) as AAMI ST79 and NABH expect: a sterilizer takes loads only once
/// an empty BI test cycle has passed in it; an implant load is one by its contents and waits for its own BI; a load without a
/// BI of its own needs a current BI test of its sterilizer, whose BI is not unread past the longest incubation; a failed BI
/// recalls every load since the sterilizer's last passing BI and puts it out of use until empty BI test cycles run after the
/// failure was recorded pass, as many as were asked for then; and each hold is overridden only on a clinical reason, audited
/// at Critical.
/// </summary>
public sealed class SterilizerMonitoringTests
{
    private const string Reason = "Neck of femur fracture on the table, no other DHS set in the hospital";

    /// <summary>08:00 in India on Monday 16 November 2026.</summary>
    private static readonly DateTimeOffset Monday = IndiaClock.AtLocal(new DateOnly(2026, 11, 16), new TimeOnly(8, 0));

    private static readonly DateOnly Today = new(2026, 11, 16);

    private static readonly InstrumentSet Major = new() { Code = "MAJOR-TRAY", Name = "Major surgical tray", Method = SterilizationMethod.Steam, ShelfLifeDays = 7 };

    private static readonly InstrumentSet Implants = new()
    {
        Code = "ORTHO-IMPLANT",
        Name = "Orthopaedic implant set",
        Method = SterilizationMethod.Steam,
        ShelfLifeDays = 30,
        IsImplantSet = true,
    };

    private static readonly SterilizerRules Daily = SterilizerRules.Default;

    /// <summary>The sterilizer's qualification: an empty BI test cycle run on Saturday, whose BI passed.</summary>
    private static readonly SterilizerCycle Qualification = QualificationCycle();

    /// <summary>A sterilizer in use: qualified, and no failed BI since.</summary>
    private static IReadOnlyCollection<SterilizerCycle> InUse => [Qualification];

    // ------------------------------------------------------------------ rule 1: an implant load is one by its contents

    [Fact]
    public void Scenario_A_an_implant_set_left_unticked_is_held_until_its_own_biological_indicator_passes()
    {
        // The orthopaedic implant set goes in; the operator leaves "contains implants" unticked.
        var load = SterilizationLoad.Open(Spec("NHCS26000101", Implants, packs: 1, markedImplantLoad: false, biologicalIndicator: true), InUse).Value;
        load.ContainsImplants.ShouldBeTrue("an implant set in the load makes it an implant load, whatever the operator ticks");
        Run(load, Monday);

        // Released on its chemical indicator alone, while the BI incubates: refused.
        load.Release(InUse, Daily, null, "CSSD in-charge", Today, Monday.AddHours(1)).Error.ShouldNotBeNull().Code.ShouldBe("cssd.implant_quarantine");
        load.Packs.ShouldAllBe(p => p.Status == PackStatus.InProcess);

        load.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-1", Monday.AddHours(24), Daily).IsSuccess.ShouldBeTrue();
        load.Release(InUse, Daily, null, "CSSD in-charge", Today, Monday.AddHours(24)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_implant_flag_the_contents_set_is_never_cleared_and_the_operator_may_set_one_on_plain_sets()
    {
        var load = SterilizationLoad.Open(Spec("NHCS26000102", Implants, packs: 1, markedImplantLoad: false, biologicalIndicator: true), InUse).Value;
        load.ContainsImplants.ShouldBeTrue();

        // Its contents read again, an implant set among them or not, never unmark it.
        load.FollowContents([Major]);
        load.ContainsImplants.ShouldBeTrue();

        // Plain sets: an implant load when the operator ticks it, or when one of its sets becomes an implant set.
        SterilizationLoad.Open(Spec("NHCS26000103", Major, markedImplantLoad: true, biologicalIndicator: true), InUse).Value.ContainsImplants.ShouldBeTrue();
        var plain = SterilizationLoad.Open(Spec("NHCS26000104", Major, biologicalIndicator: true), InUse).Value;
        plain.ContainsImplants.ShouldBeFalse();
        plain.FollowContents([Major, Implants]);
        plain.ContainsImplants.ShouldBeTrue();
    }

    [Fact]
    public void An_implant_load_must_carry_a_biological_indicator()
    {
        SterilizationLoad.Open(Spec("NHCS26000105", Implants, packs: 1), InUse).Error.ShouldNotBeNull().Code.ShouldBe("cssd.implant_needs_bi");
        SterilizationLoad.Open(Spec("NHCS26000106", Major, markedImplantLoad: true), InUse).Error.ShouldNotBeNull().Code.ShouldBe("cssd.implant_needs_bi");
    }

    // ------------------------------------------------------------------ rule 2: early release of an implant load

    [Fact]
    public void An_implant_load_goes_out_before_its_bi_result_only_on_a_clinical_reason_and_a_passed_class_5_integrator_audited_critical()
    {
        var withoutIntegrator = CompletedImplantLoad("NHCS26000107", integrator: null);
        withoutIntegrator.ReleaseEarly([], Daily, Reason, null, "CSSD in-charge", Today, Monday.AddHours(1))
            .Error.ShouldNotBeNull().Code.ShouldBe("cssd.integrator_not_passed");

        var load = CompletedImplantLoad("NHCS26000108", integrator: IndicatorResult.Pass);
        load.ReleaseEarly([], Daily, "Urgent", null, "CSSD in-charge", Today, Monday.AddHours(1)).Error.ShouldNotBeNull().Code.ShouldBe("cssd.early_release_reason");
        load.ReleaseEarly([], Daily, "         ", null, "CSSD in-charge", Today, Monday.AddHours(1)).Error.ShouldNotBeNull().Code.ShouldBe("cssd.early_release_reason");
        load.Status.ShouldBe(LoadStatus.Completed);

        var released = load.ReleaseEarly([], Daily, Reason, Guid.NewGuid(), "CSSD in-charge", Today, Monday.AddHours(1));

        released.IsSuccess.ShouldBeTrue();
        released.Value.Code.ShouldBe("cssd.implant_quarantine");
        load.Status.ShouldBe(LoadStatus.Released);
        (load.EarlyRelease, load.EarlyReleaseReason).ShouldBe((EarlyReleaseKind.BeforeBiologicalIndicator, Reason));
        load.Packs.ShouldAllBe(p => p.ReleasedEarly && p.Status == PackStatus.Available);
        var entry = CssdAudit.EarlyRelease(load, released.Value);
        (entry.Action, entry.Severity).ShouldBe(("cssd.release_early", AuditSeverity.Critical));
        entry.Summary.ShouldNotBeNull().ShouldContain(Reason);
    }

    [Fact]
    public void An_implant_load_without_a_biological_indicator_never_goes_out_early_whatever_its_integrator_shows()
    {
        // A plain spine tray goes in without a BI, its integrator passes; before release its set is made an implant set.
        var tray = new InstrumentSet { Code = "SPINE-TRAY", Name = "Spine instrument tray", Method = SterilizationMethod.Steam, ShelfLifeDays = 30 };
        var load = SterilizationLoad.Open(Spec("NHCS26000119", tray, packs: 1), InUse).Value;
        Run(load, Monday, integrator: IndicatorResult.Pass);
        tray.IsImplantSet = true;
        load.FollowContents([tray]);

        // No BI could ever fail for it, so the safeguard of early release (a BI that may yet fail) is not there: no early release.
        var hold = load.HoldFor(InUse, Daily, Monday.AddHours(1)).ShouldNotBeNull();
        (hold.Code, hold.CanReleaseEarly, hold.EarlyReleaseNeedsIntegrator).ShouldBe(("cssd.implant_quarantine", false, false));
        hold.Message.ShouldContain("abort it and run it again");
        load.ReleaseEarly(InUse, Daily, Reason, null, "CSSD in-charge", Today, Monday.AddHours(1)).Error.ShouldNotBeNull().Code.ShouldBe("cssd.implant_quarantine");
        (load.Status, load.EarlyRelease).ShouldBe((LoadStatus.Completed, null));
    }

    [Fact]
    public void A_failed_class_5_integrator_fails_the_cycle()
    {
        var load = SterilizationLoad.Open(Spec("NHCS26000109", Implants, packs: 1, biologicalIndicator: true), InUse).Value;
        load.Start(Monday);

        load.Complete(134m, 210m, 4, IndicatorResult.Pass, Monday.AddMinutes(45), IndicatorResult.Fail).IsSuccess.ShouldBeTrue();

        load.Status.ShouldBe(LoadStatus.Failed);
        load.FailureReason.ShouldBe("Class 5 integrator failed.");
        load.Packs.ShouldAllBe(p => p.Status == PackStatus.Reprocess);
    }

    [Fact]
    public void A_load_nothing_holds_is_not_released_early()
    {
        var load = Completed("NHCS26000110", Monday, biologicalIndicator: true);

        load.ReleaseEarly([], Daily, Reason, null, "CSSD in-charge", Today, Monday.AddHours(1)).Error.ShouldNotBeNull().Code.ShouldBe("cssd.not_held");
        load.EarlyRelease.ShouldBeNull();
    }

    // ------------------------------------------------------------------ rule 3: minimum BI frequency

    [Fact]
    public void A_load_without_a_bi_of_its_own_is_held_while_its_sterilizers_bi_test_is_overdue()
    {
        var mondayTest = WithBi(Completed("NHCS26000111", Monday, biologicalIndicator: true), IndicatorResult.Pass);
        var wednesday = Completed("NHCS26000112", Monday.AddDays(2));
        var releasedAt = Monday.AddDays(2).AddHours(1);

        wednesday.Release([Cycle(mondayTest)], Daily, null, "CSSD in-charge", Today, releasedAt).Error.ShouldNotBeNull().Code.ShouldBe("cssd.bi_overdue");
        wednesday.HoldFor([Cycle(mondayTest)], Daily, releasedAt).ShouldNotBeNull().CanReleaseEarly.ShouldBeTrue();

        // A weekly interval takes in Monday's test.
        wednesday.HoldFor([Cycle(mondayTest)], new SterilizerRules(BiIntervalDays: 7), releasedAt).ShouldBeNull();

        // A BI test cycle later on Wednesday does not cover it; one earlier that day does.
        var later = Completed("NHCS26000113", Monday.AddDays(2).AddHours(3), biologicalIndicator: true);
        wednesday.HoldFor([Cycle(mondayTest), Cycle(later)], Daily, releasedAt).ShouldNotBeNull().Code.ShouldBe("cssd.bi_overdue");
        var earlier = Completed("NHCS26000114", Monday.AddDays(2).AddHours(-1), biologicalIndicator: true);
        wednesday.Release([Cycle(mondayTest), Cycle(earlier)], Daily, null, "CSSD in-charge", Today, releasedAt).IsSuccess.ShouldBeTrue();

        // A load carrying a BI itself goes out on its chemical indicator and follows its own BI.
        Completed("NHCS26000115", Monday.AddDays(2), biologicalIndicator: true)
            .Release([], Daily, null, "CSSD in-charge", Today, releasedAt).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void The_bi_interval_counts_days_of_the_hospitals_calendar()
    {
        // 23:30 on Monday and 00:30 on Tuesday in India: both on Monday in UTC (18:00 and 19:00).
        var lateMonday = Completed("NHCS26000116", IndiaClock.AtLocal(new DateOnly(2026, 11, 16), new TimeOnly(23, 30)), biologicalIndicator: true);
        var earlyTuesday = Completed("NHCS26000117", IndiaClock.AtLocal(new DateOnly(2026, 11, 17), new TimeOnly(0, 30)));
        var now = earlyTuesday.CompletedAt!.Value.AddMinutes(5);

        earlyTuesday.HoldFor([Cycle(lateMonday)], Daily, now).ShouldNotBeNull().Code.ShouldBe("cssd.bi_overdue");
        earlyTuesday.HoldFor([Cycle(lateMonday)], new SterilizerRules(BiIntervalDays: 2), now).ShouldBeNull();
    }

    [Fact]
    public void A_bi_test_unread_past_the_longest_incubation_no_longer_counts_and_is_flagged_once()
    {
        // Monday's BI test cycle completes at 08:45 and its BI is not read; a load without a BI runs at 10:00.
        var test = Completed("NHCS26000118", Monday, biologicalIndicator: true);
        var load = Completed("NHCS26000125", Monday.AddHours(2));
        IReadOnlyCollection<SterilizerCycle> history = [Qualification, Cycle(test)];

        // Within the 48 hours a BI may take, the test covers the load; past them it does not, unless the facility allows longer.
        load.HoldFor(history, Daily, Monday.AddHours(3)).ShouldBeNull();
        var pastIncubation = test.CompletedAt!.Value.AddHours(48).AddMinutes(1);
        load.HoldFor(history, Daily, pastIncubation).ShouldNotBeNull().Code.ShouldBe("cssd.bi_overdue");
        load.HoldFor(history, new SterilizerRules(BiMaxIncubationHours: 72), pastIncubation).ShouldBeNull();
        SterilizerMonitoring.CurrentBiTest(history, Guid.Empty, Monday.AddHours(4), Daily, pastIncubation).ShouldBeNull();

        // CSSD is told of it once; a BI read, or one in a load that carries none, is never overdue.
        test.BiologicalIndicatorOverdue(Daily, Monday.AddHours(3)).ShouldBeFalse();
        test.BiologicalIndicatorOverdue(Daily, pastIncubation).ShouldBeTrue();
        test.MarkBiOverdueAlerted(pastIncubation);
        test.BiologicalIndicatorOverdue(Daily, pastIncubation.AddHours(1)).ShouldBeFalse();
        load.BiologicalIndicatorOverdue(Daily, pastIncubation).ShouldBeFalse();
        WithBi(Completed("NHCS26000126", Monday, biologicalIndicator: true), IndicatorResult.Pass).BiologicalIndicatorOverdue(Daily, pastIncubation).ShouldBeFalse();
    }

    [Fact]
    public void A_load_held_for_an_overdue_bi_test_is_released_early_on_a_clinical_reason_audited_critical()
    {
        var load = Completed("NHCS26000127", Monday);

        var released = load.ReleaseEarly([], Daily, Reason, null, "CSSD in-charge", Today, Monday.AddHours(1));

        released.Value.Code.ShouldBe("cssd.bi_overdue");
        load.EarlyRelease.ShouldBe(EarlyReleaseKind.BiologicalIndicatorOverdue);
        load.Packs.ShouldAllBe(p => p.ReleasedEarly);
        CssdAudit.EarlyRelease(load, released.Value).Severity.ShouldBe(AuditSeverity.Critical);
    }

    // ------------------------------------------------------------------ rule 4: look-back and out of use

    [Fact]
    public void Scenario_B_a_failed_bi_recalls_every_load_since_the_sterilizers_last_passing_bi_and_none_before()
    {
        // Sunday's load carried its own BI, which passed; Monday's BI test passed; Tuesday's and Wednesday's loads carried no
        // BI; Thursday's BI test failed, read on Friday; a load ran on Thursday afternoon, after it, and is not yet released.
        var sunday = WithBi(Completed("NHCS26000120", Monday.AddDays(-1), biologicalIndicator: true), IndicatorResult.Pass);
        var monday = WithBi(Completed("NHCS26000121", Monday, biologicalIndicator: true), IndicatorResult.Pass);
        var thursday = WithBi(Completed("NHCS26000124", Monday.AddDays(3), biologicalIndicator: true), IndicatorResult.Fail);
        IReadOnlyCollection<SterilizerCycle> history = [Qualification, Cycle(sunday), Cycle(monday), Cycle(thursday)];

        var window = SterilizerMonitoring.LookBack(history, Cycle(thursday));

        window.LastPass.ShouldNotBeNull().CycleNumber.ShouldBe("NHCS26000121");
        window.Before.ShouldBeNull("the sterilizer has not passed a BI test cycle since");

        var (shelf0, shelfM, shelf2, ward2, used3, shelf4, inProcess5) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (tuesday, wednesday, afternoon) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        LoadSnapshot[] loads =
        [
            new(sunday.Id, LoadStatus.Released, sunday.StartedAt, Monday, [new(shelf0, PackStatus.Available)]),
            new(monday.Id, LoadStatus.Released, monday.StartedAt, Monday.AddHours(1), [new(shelfM, PackStatus.Available)]),
            new(tuesday, LoadStatus.Released, Monday.AddDays(1), Monday.AddDays(1).AddHours(1), [new(shelf2, PackStatus.Available), new(ward2, PackStatus.Issued)]),
            new(wednesday, LoadStatus.Released, Monday.AddDays(2), Monday.AddDays(2).AddHours(1), [new(used3, PackStatus.Returned)]),
            new(thursday.Id, LoadStatus.Failed, thursday.StartedAt, Monday.AddDays(3).AddHours(1), [new(shelf4, PackStatus.Available)]),
            new(afternoon, LoadStatus.Completed, Monday.AddDays(3).AddHours(6), null, [new(inProcess5, PackStatus.InProcess)]),
            new(Guid.NewGuid(), LoadStatus.Loaded, null, null, [new(Guid.NewGuid(), PackStatus.InProcess)]),
        ];
        var (patient, sundayPatient) = (Guid.NewGuid(), Guid.NewGuid());
        var (issueWard, issueUsed, issueSunday) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        IssueSnapshot[] issues =
        [
            new(issueWard, ward2, SetIssueStatus.Issued, null, false),
            new(issueUsed, used3, SetIssueStatus.Returned, patient, false),
            new(issueSunday, shelf0, SetIssueStatus.Used, sundayPatient, false),
        ];

        var plan = CssdRecall.PlanLookBack(thursday.Id, window, loads, issues);

        plan.LoadsRecalled.ShouldBe([tuesday, wednesday, thursday.Id], ignoreOrder: true);
        plan.LoadsToFail.ShouldBe([tuesday, wednesday, afternoon], ignoreOrder: true);
        plan.PacksToRecall.ShouldBe([shelf2, ward2, shelf4], ignoreOrder: true);
        plan.IssuesToFlag.ShouldBe([issueWard, issueUsed], ignoreOrder: true);
        plan.PatientsExposed.ShouldBe([patient]);
    }

    [Fact]
    public void The_look_back_ends_where_the_sterilizer_came_back_into_use()
    {
        // Monday 10:00's BI fails, read on Tuesday at 10:00; the BI test cycle run after that, at 11:00, passes.
        var monday = WithBi(Completed("NHCS26000130", Monday, biologicalIndicator: true), IndicatorResult.Pass);
        var failed = WithBi(Completed("NHCS26000131", Monday.AddHours(2), biologicalIndicator: true), IndicatorResult.Fail);
        var test = WithBi(Completed("NHCS26000132", Monday.AddDays(1).AddHours(3), packs: 0, biologicalIndicator: true), IndicatorResult.Pass);

        var window = SterilizerMonitoring.LookBack([Qualification, Cycle(monday), Cycle(failed), Cycle(test)], Cycle(failed));

        window.Before.ShouldBe(test.StartedAt);
        window.Covers(Monday.AddHours(1)).ShouldBeTrue();
        window.Covers(Monday.AddDays(1).AddHours(5)).ShouldBeFalse();
        window.Covers(Monday.AddMinutes(-30)).ShouldBeFalse();
    }

    [Fact]
    public void A_failed_bi_puts_the_sterilizer_out_of_use_for_new_loads_until_a_bi_test_cycle_passes()
    {
        var monday = WithBi(Completed("NHCS26000140", Monday, biologicalIndicator: true), IndicatorResult.Pass);
        var failed = WithBi(Completed("NHCS26000141", Monday.AddDays(3), biologicalIndicator: true), IndicatorResult.Fail);
        List<SterilizerCycle> history = [Qualification, Cycle(monday), Cycle(failed)];

        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull().Failure.ShouldNotBeNull().CycleNumber.ShouldBe("NHCS26000141");
        SterilizationLoad.Open(Spec("NHCS26000142", Major), history).Error.ShouldNotBeNull().Code.ShouldBe("cssd.sterilizer_out_of_use");
        SterilizerMonitoring.CheckInUse("Autoclave 1", history, hasPacks: true).Error.ShouldNotBeNull().Code.ShouldBe("cssd.sterilizer_out_of_use");

        // What may go in is an empty BI test cycle, run after the failure was recorded (Friday 08:00); it runs, and its BI passes.
        var test = SterilizationLoad.Open(Spec("NHCS26000143", packs: 0, biologicalIndicator: true), history).Value;
        Run(test, Monday.AddDays(4).AddHours(1));
        test.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-9", Monday.AddDays(4).AddHours(4), Daily);
        history.Add(Cycle(test));

        SterilizerMonitoring.OutOfUse(history).ShouldBeNull();
        SterilizerMonitoring.RequalifiedAt(history, Cycle(failed)).ShouldBe(test.StartedAt);
        SterilizationLoad.Open(Spec("NHCS26000144", Major), history).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void The_passes_a_failed_bi_asks_for_are_those_in_force_when_it_was_recorded()
    {
        // The facility asks for three passes in a row (ST79, no cause found) when the BI fails: they are kept on the load.
        var failed = WithBi(Completed("NHCS26000145", Monday, biologicalIndicator: true), IndicatorResult.Fail, rules: new SterilizerRules(RequalificationPasses: 3));
        failed.RequalificationPasses.ShouldBe(3);
        List<SterilizerCycle> history = [Qualification, Cycle(failed)];
        history.Add(Cycle(WithBi(Completed("NHCS26000146", Monday.AddDays(1).AddHours(2), packs: 0, biologicalIndicator: true), IndicatorResult.Pass)));
        history.Add(Cycle(WithBi(Completed("NHCS26000147", Monday.AddDays(1).AddHours(3), packs: 0, biologicalIndicator: true), IndicatorResult.Pass)));

        // Two have passed: out of use, whatever the facility's setting says now (no rules are asked for).
        var outOfUse = SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull();
        (outOfUse.Passes, outOfUse.PassesNeeded).ShouldBe((2, 3));
        SterilizerMonitoring.Describe("Autoclave 1", outOfUse).ShouldContain("3 pass in a row (2 so far)");

        // A failure recorded with the default needs one; one recorded before the count was kept takes the default too.
        var once = WithBi(Completed("NHCS26000148", Monday, biologicalIndicator: true), IndicatorResult.Fail);
        once.RequalificationPasses.ShouldBe(1);
        SterilizerRules.PassesFor(null).ShouldBe(1);
        SterilizerRules.PassesFor(30).ShouldBe(SterilizerRules.MaxRequalificationPasses);
    }

    [Fact]
    public void A_requalification_once_recorded_stays_whatever_the_test_cycles_show_later()
    {
        var failed = WithBi(Completed("NHCS26000149", Monday, biologicalIndicator: true), IndicatorResult.Fail, rules: new SterilizerRules(RequalificationPasses: 2));
        var first = WithBi(Completed("NHCS26000150", Monday.AddDays(1).AddHours(2), packs: 0, biologicalIndicator: true), IndicatorResult.Pass);
        var second = WithBi(Completed("NHCS26000151", Monday.AddDays(1).AddHours(3), packs: 0, biologicalIndicator: true), IndicatorResult.Pass);
        IReadOnlyCollection<SterilizerCycle> history = [Qualification, Cycle(failed), Cycle(first), Cycle(second)];

        // The second pass requalifies it: that is what is recorded on the failed load.
        SterilizerMonitoring.Requalified(history).ShouldHaveSingleItem().ShouldBe((Cycle(failed), second.StartedAt!.Value));
        failed.RecordRequalification(second.StartedAt!.Value);
        failed.RecordRequalification(Monday.AddDays(9));
        failed.RequalifiedAt.ShouldBe(second.StartedAt);

        // Read again without the test cycles (or with one of them no longer counted), it stays requalified, and its window stays.
        IReadOnlyCollection<SterilizerCycle> later = [Qualification, Cycle(failed)];
        SterilizerMonitoring.Requalified(later).ShouldBeEmpty();
        SterilizerMonitoring.OutOfUse(later).ShouldBeNull();
        SterilizerMonitoring.LookBack(later, Cycle(failed)).Before.ShouldBe(second.StartedAt);
    }

    [Fact]
    public void Passes_count_in_a_row_leaving_out_test_cycles_aborted_and_waiting_for_one_still_incubating()
    {
        var three = new SterilizerRules(RequalificationPasses: 3);

        // The BI of Monday 08:00's cycle fails, read at 09:00: the test cycles from 12:00 on count.
        var failed = WithBi(Completed("NHCS26000152", Monday, biologicalIndicator: true), IndicatorResult.Fail, readAfterHours: 1, rules: three);
        List<SterilizerCycle> history = [Qualification, Cycle(failed)];
        history.Add(Cycle(WithBi(Completed("NHCS26000153", Monday.AddHours(4), packs: 0, biologicalIndicator: true), IndicatorResult.Pass)));

        // A test cycle that fails its parameters starts the count again.
        var underTime = SterilizationLoad.Open(Spec("NHCS26000154", packs: 0, biologicalIndicator: true), []).Value;
        underTime.Start(Monday.AddHours(5));
        underTime.Complete(121m, null, 10, IndicatorResult.Pass, Monday.AddHours(6));
        history.Add(Cycle(underTime));

        // One aborted: left out.
        var aborted = SterilizationLoad.Open(Spec("NHCS26000155", packs: 0, biologicalIndicator: true), []).Value;
        aborted.Start(Monday.AddHours(7));
        aborted.Abort("Power failure at 12 minutes", Monday.AddHours(7).AddMinutes(12));
        history.Add(Cycle(aborted));

        // One still incubating holds the count: the three passes after it wait for its result.
        var incubating = Completed("NHCS26000156", Monday.AddHours(8), packs: 0, biologicalIndicator: true);
        history.Add(Cycle(incubating));
        history.Add(Cycle(WithBi(Completed("NHCS26000157", Monday.AddHours(9), packs: 0, biologicalIndicator: true), IndicatorResult.Pass)));
        var second = WithBi(Completed("NHCS26000158", Monday.AddHours(10), packs: 0, biologicalIndicator: true), IndicatorResult.Pass);
        history.Add(Cycle(second));
        history.Add(Cycle(WithBi(Completed("NHCS26000159", Monday.AddHours(11), packs: 0, biologicalIndicator: true), IndicatorResult.Pass)));
        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull().Passes.ShouldBe(0);

        // Read as passed, it is the first of three in a row: the sterilizer came back into use with the third.
        WithBi(incubating, IndicatorResult.Pass, readAfterHours: 5);
        history[history.FindIndex(c => c.LoadId == incubating.Id)] = Cycle(incubating);
        SterilizerMonitoring.OutOfUse(history).ShouldBeNull();
        SterilizerMonitoring.RequalifiedAt(history, Cycle(failed)).ShouldBe(second.StartedAt);
    }

    [Fact]
    public void A_test_cycle_still_running_or_incubating_between_two_passes_holds_the_count_until_its_result_is_in()
    {
        // Two passes in a row asked for. Test 1 passes; test 2's BI is still incubating when test 3 passes.
        var two = new SterilizerRules(RequalificationPasses: 2);
        var failed = WithBi(Completed("NHCS26000160", Monday, biologicalIndicator: true), IndicatorResult.Fail, readAfterHours: 1, rules: two);
        var first = WithBi(Completed("NHCS26000161", Monday.AddHours(2), packs: 0, biologicalIndicator: true), IndicatorResult.Pass, readAfterHours: 3);
        var unread = Completed("NHCS26000162", Monday.AddHours(3), packs: 0, biologicalIndicator: true);
        var third = WithBi(Completed("NHCS26000163", Monday.AddHours(4), packs: 0, biologicalIndicator: true), IndicatorResult.Pass, readAfterHours: 3);

        // Tests 1 and 3 are not two passes in a row: test 2 may yet fail. Nor are they while a test cycle is still running between them.
        SterilizerMonitoring.OutOfUse([Qualification, Cycle(failed), Cycle(first), Cycle(unread), Cycle(third)]).ShouldNotBeNull().Passes.ShouldBe(1);
        var running = SterilizationLoad.Open(Spec("NHCS26000164", packs: 0, biologicalIndicator: true), []).Value;
        running.Start(Monday.AddHours(3).AddMinutes(30)).IsSuccess.ShouldBeTrue();
        SterilizerMonitoring.OutOfUse([Qualification, Cycle(failed), Cycle(first), Cycle(running), Cycle(third)]).ShouldNotBeNull().Passes.ShouldBe(1);

        // Read as failed, test 2 starts the count again (and is a failure of its own): the sterilizer stays out of use.
        var failedToo = Completed("NHCS26000165", Monday.AddHours(3), packs: 0, biologicalIndicator: true);
        WithBi(failedToo, IndicatorResult.Fail, readAfterHours: 4, rules: two);
        SterilizerMonitoring.OutOfUse([Qualification, Cycle(failed), Cycle(first), Cycle(failedToo), Cycle(third)]).ShouldNotBeNull();

        // Read as passed, test 2 makes two in a row with test 1: the sterilizer came back into use with it.
        WithBi(unread, IndicatorResult.Pass, readAfterHours: 4);
        List<SterilizerCycle> read = [Qualification, Cycle(failed), Cycle(first), Cycle(unread), Cycle(third)];
        SterilizerMonitoring.OutOfUse(read).ShouldBeNull();
        SterilizerMonitoring.RequalifiedAt(read, Cycle(failed)).ShouldBe(unread.StartedAt);
    }

    [Fact]
    public void A_production_load_whose_own_bi_passed_after_the_failed_one_does_not_bring_the_sterilizer_back_into_use()
    {
        // L1's BI test cycle runs at 08:00; L2, a production load with a rapid-readout BI, at 10:00, and its BI passes at 11:00.
        // L1's BI is read on Tuesday at 08:00: it failed.
        var l1 = Completed("NHCS26000160", Monday, biologicalIndicator: true);
        var l2 = WithBi(Completed("NHCS26000161", Monday.AddHours(2), biologicalIndicator: true), IndicatorResult.Pass, readAfterHours: 1);
        WithBi(l1, IndicatorResult.Fail);
        List<SterilizerCycle> history = [Qualification, Cycle(l1), Cycle(l2)];

        // The sterilizer is out of use at once: a production load never requalifies it, whatever its own BI showed, and it is in doubt.
        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull().Failure.ShouldNotBeNull().LoadId.ShouldBe(l1.Id);
        SterilizerMonitoring.CheckInUse("Autoclave 1", history, hasPacks: true).Error.ShouldNotBeNull().Code.ShouldBe("cssd.sterilizer_out_of_use");
        SterilizerMonitoring.LookBack(history, Cycle(l1)).Covers(l2.StartedAt).ShouldBeTrue();

        // Nor would a production load run after the failure was recorded (which the sterilizer does not take), its BI passed.
        history.Add(Cycle(WithBi(Completed("NHCS26000182", Monday.AddDays(1).AddHours(2), biologicalIndicator: true), IndicatorResult.Pass, readAfterHours: 1)));
        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull().Passes.ShouldBe(0);

        // Nor does an empty BI test cycle that ran before the failure was recorded: only one run after it.
        history.Add(Cycle(WithBi(Completed("NHCS26000162", Monday.AddHours(6), packs: 0, biologicalIndicator: true), IndicatorResult.Pass, readAfterHours: 3)));
        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull().Passes.ShouldBe(0);
        var after = WithBi(Completed("NHCS26000163", Monday.AddDays(1).AddHours(1), packs: 0, biologicalIndicator: true), IndicatorResult.Pass, readAfterHours: 3);
        history.Add(Cycle(after));
        SterilizerMonitoring.OutOfUse(history).ShouldBeNull();
        SterilizerMonitoring.RequalifiedAt(history, Cycle(l1)).ShouldBe(after.StartedAt);
    }

    [Fact]
    public void A_test_cycle_the_look_back_failed_takes_no_bi_result_and_never_brings_the_sterilizer_back()
    {
        // L1's BI test cycle runs at 08:00; L3, an empty BI test cycle, at 12:00, its BI still incubating when L1's is read failed.
        var l1 = WithBi(Completed("NHCS26000164", Monday, biologicalIndicator: true), IndicatorResult.Fail);
        var l3 = Completed("NHCS26000165", Monday.AddHours(4), packs: 0, biologicalIndicator: true);
        var window = SterilizerMonitoring.LookBack([Qualification, Cycle(l1), Cycle(l3)], Cycle(l1));
        window.Covers(l3.StartedAt).ShouldBeTrue();
        l3.RecallInLookBack(l1.Id, l1.CycleNumber, Monday.AddDays(1));
        (l3.Status, l3.RecalledByLoadId).ShouldBe((LoadStatus.Failed, l1.Id));

        // Its BI is then read as passed: refused, and the sterilizer stays out of use.
        l3.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-L3", Monday.AddDays(1).AddHours(1), Daily).Error.ShouldNotBeNull().Code.ShouldBe("cssd.bi_load_in_lookback");
        l3.BiologicalIndicator.ShouldBe(IndicatorResult.Pending);
        List<SterilizerCycle> history = [Qualification, Cycle(l1), Cycle(l3)];
        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull();

        // Even a pass on record for a test cycle the look-back failed (say, one run after the failure) never counts.
        history.Add(Cycle(l3) with { LoadId = Guid.NewGuid(), StartedAt = Monday.AddDays(1).AddHours(2), BiologicalIndicator = IndicatorResult.Pass });
        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull().Passes.ShouldBe(0);
        SterilizerMonitoring.Qualified([Cycle(l3) with { BiologicalIndicator = IndicatorResult.Pass }]).ShouldBeFalse();
    }

    [Fact]
    public void A_load_run_after_the_last_pass_before_a_failed_bi_is_never_released()
    {
        var monday = WithBi(Completed("NHCS26000166", Monday, biologicalIndicator: true), IndicatorResult.Pass);
        var load = Completed("NHCS26000167", Monday.AddHours(3));
        var failed = WithBi(Completed("NHCS26000168", Monday.AddHours(5), biologicalIndicator: true), IndicatorResult.Fail);
        IReadOnlyCollection<SterilizerCycle> history = [Qualification, Cycle(monday), Cycle(failed)];

        load.HoldFor(history, Daily, Monday.AddDays(1)).ShouldNotBeNull().Code.ShouldBe("cssd.load_in_lookback");
        load.ReleaseEarly(history, Daily, Reason, null, "CSSD in-charge", Today, Monday.AddDays(1)).Error.ShouldNotBeNull().Code.ShouldBe("cssd.load_in_lookback");

        // A load run before Monday's pass is not in its doubt.
        var before = Completed("NHCS26000169", Monday.AddMinutes(-30), biologicalIndicator: true);
        before.HoldFor(history, Daily, Monday.AddDays(1)).ShouldBeNull();
    }

    // ------------------------------------------------------------------ qualification: a sterilizer new to HC360, or a new spelling

    [Fact]
    public void A_sterilizer_with_no_passed_empty_bi_test_cycle_on_record_takes_only_one_until_it_passes()
    {
        // Nothing on record (a new sterilizer, a new spelling, or any sterilizer just after the upgrade): only an empty BI test cycle.
        var none = SterilizerMonitoring.OutOfUse([]).ShouldNotBeNull();
        (none.Failure, none.Passes, none.PassesNeeded).ShouldBe((null, 0, 1));
        SterilizerMonitoring.Describe("Autoclave 01", none).ShouldContain("no passed biological indicator test cycle on record");
        SterilizationLoad.Open(Spec("NHCS26000170", Major, biologicalIndicator: true), []).Error.ShouldNotBeNull().Code.ShouldBe("cssd.sterilizer_not_qualified");
        SterilizerMonitoring.CheckInUse("Autoclave 01", [], hasPacks: false).IsSuccess.ShouldBeTrue();

        // A production load's own BI passing does not qualify it, nor a test cycle whose BI is still incubating, nor one that
        // failed its parameters (which takes no BI result at all).
        var production = WithBi(Completed("NHCS26000171", Monday, biologicalIndicator: true), IndicatorResult.Pass);
        var incubating = SterilizationLoad.Open(Spec("NHCS26000172", packs: 0, biologicalIndicator: true), []).Value;
        Run(incubating, Monday.AddHours(1));
        var underTime = SterilizationLoad.Open(Spec("NHCS26000173", packs: 0, biologicalIndicator: true), []).Value;
        underTime.Start(Monday.AddHours(2));
        underTime.Complete(121m, null, 10, IndicatorResult.Pass, Monday.AddHours(3));
        underTime.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-U", Monday.AddHours(6), Daily).Error!.Code.ShouldBe(SterilizationLoad.BiResultOnFailedLoad);
        List<SterilizerCycle> history = [Cycle(production), Cycle(incubating), Cycle(underTime)];
        SterilizerMonitoring.Qualified(history).ShouldBeFalse();
        SterilizationLoad.Open(Spec("NHCS26000174", Major), history).Error.ShouldNotBeNull().Code.ShouldBe("cssd.sterilizer_not_qualified");

        // Its BI passes: the sterilizer takes loads.
        incubating.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-Q", Monday.AddHours(4), Daily).IsSuccess.ShouldBeTrue();
        history[1] = Cycle(incubating);
        SterilizerMonitoring.OutOfUse(history).ShouldBeNull();
        SterilizationLoad.Open(Spec("NHCS26000175", Major), history).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_bi_test_cycle_may_be_empty_but_holds_nothing_to_release_and_an_ordinary_load_may_not_be_empty()
    {
        SterilizationLoad.Open(Spec("NHCS26000176", packs: 0), []).Error.ShouldNotBeNull().Code.ShouldBe("cssd.load_empty");

        var test = SterilizationLoad.Open(Spec("NHCS26000177", packs: 0, biologicalIndicator: true), []).Value;
        test.IsTestCycle.ShouldBeTrue();
        test.Start(Monday).IsSuccess.ShouldBeTrue();
        test.Complete(134m, 210m, 4, IndicatorResult.Pass, Monday.AddMinutes(40));

        test.Release([], Daily, null, "CSSD in-charge", Today, Monday.AddHours(1)).Error.ShouldNotBeNull().Code.ShouldBe("cssd.test_cycle");
    }

    [Fact]
    public void Loads_are_of_one_sterilizer_however_its_name_is_typed_and_another_spelling_is_another_sterilizer()
    {
        new[] { "Autoclave 1", "autoclave-1", " AUTOCLAVE 1 ", "Autoclave_1" }.Select(SterilizerKeys.Of).Distinct().ShouldBe(["AUTOCLAVE1"]);
        new[] { "Autoclave 01", "Autoclave I" }.Select(SterilizerKeys.Of).ShouldNotContain("AUTOCLAVE1");
    }

    // ------------------------------------------------------------------ what a failed BI calls for

    [Fact]
    public void A_released_load_whose_cycle_record_no_longer_shows_a_valid_cycle_still_recalls_its_own_packs_without_a_look_back()
    {
        // A load carrying its own BI is released on its chemical indicator; its stored readings then fail the check (a row from
        // before exposure was recorded, or a parameter table tightened since).
        var load = Completed("NHCS26000178", Monday, biologicalIndicator: true);
        load.Release([], Daily, null, "CSSD in-charge", Today, Monday.AddHours(1)).IsSuccess.ShouldBeTrue();
        load.ExposureMinutes = null;

        load.RecordBiologicalIndicator(IndicatorResult.Fail, "BI-L", Monday.AddHours(24), Daily).IsSuccess.ShouldBeTrue();

        (load.RequiresRecall, load.CycleValid).ShouldBe((true, false));
        load.BiFailureAction.ShouldBe(BiFailureAction.RecallOwnPacks);
        var plan = CssdRecall.Plan(load.BiologicalIndicator, wasReleased: true, [.. load.Packs.Select(p => new PackSnapshot(p.Id, p.Status))], []);
        plan.PacksToRecall.Count.ShouldBe(2);
        CssdRecall.OwnRecallAlert(load.CycleNumber, load.SterilizerName, plan).Body.ShouldContain("2 packs pulled back");

        // Its BI does not test the sterilizer: no look-back, and it stays in use.
        SterilizerMonitoring.OutOfUse([Qualification, Cycle(load)]).ShouldBeNull();

        // A valid cycle's failed BI looks back (itself included); an unreleased invalid one only fails its load.
        WithBi(Completed("NHCS26000179", Monday, biologicalIndicator: true), IndicatorResult.Fail).BiFailureAction.ShouldBe(BiFailureAction.LookBack);
        var unreleased = Completed("NHCS26000180", Monday, biologicalIndicator: true);
        unreleased.ExposureMinutes = null;
        WithBi(unreleased, IndicatorResult.Fail).BiFailureAction.ShouldBe(BiFailureAction.None);
        Completed("NHCS26000181", Monday, biologicalIndicator: true).BiFailureAction.ShouldBe(BiFailureAction.None);
    }

    [Fact]
    public void The_recall_alert_says_a_load_went_out_early_and_names_the_patients_its_packs_were_used_on()
    {
        var (title, body) = CssdRecall.Alert(new RecallAlertFacts(
            "NHCS26000124", "Autoclave 1", "NHCS26000121", Monday, ["NHCS26000122", "NHCS26000123", "NHCS26000124"], 1, 3, 2, 2,
            [new EarlyReleasedLoad("NHCS26000122", EarlyReleaseKind.BeforeBiologicalIndicator, ["Asha Devi (NH-UH-2600123)"])],
            OutOfUse: true, PassesNeeded: 1));

        title.ShouldBe("CSSD recall: load NHCS26000124 and 2 more on Autoclave 1");
        body.ShouldContain("Look-back to its last passing BI (load NHCS26000121, 16-11-2026 08:00)");
        body.ShouldContain("3 released loads recalled (NHCS26000122, NHCS26000123, NHCS26000124), 1 unreleased load failed");
        body.ShouldContain("Load NHCS26000122 was released early (before its BI result): its packs were used on Asha Devi (NH-UH-2600123).");
        body.ShouldContain("Autoclave 1 is out of use");
        body.Length.ShouldBeLessThanOrEqualTo(CssdRecall.MaxAlertBody);
    }

    // ------------------------------------------------------------------ round 3: aborted loads, pre-upgrade loads, the implant flag

    [Fact]
    public void A_load_aborted_after_it_completed_is_no_longer_the_sterilizers_bi_test_for_the_day()
    {
        var carrier = Completed("NHCS26000201", Monday, biologicalIndicator: true);
        var plain = Completed("NHCS26000202", Monday.AddHours(3));
        var history = new List<SterilizerCycle> { Cycle(carrier) };
        SterilizerMonitoring.CurrentBiTest(history, plain.Id, plain.StartedAt!.Value, Daily, Monday.AddHours(4)).ShouldNotBeNull();
        plain.HoldFor(history, Daily, Monday.AddHours(4)).ShouldBeNull();

        // Wet packs: the load that carried the day's process challenge device is aborted. Its BI cannot be recorded in the app.
        carrier.Abort("Wet packs found at unloading", Monday.AddHours(2)).IsSuccess.ShouldBeTrue();
        history = [Cycle(carrier)];

        SterilizerMonitoring.CurrentBiTest(history, plain.Id, plain.StartedAt!.Value, Daily, Monday.AddHours(4)).ShouldBeNull();
        plain.HoldFor(history, Daily, Monday.AddHours(4)).ShouldNotBeNull().Code.ShouldBe("cssd.bi_overdue");
    }

    [Fact]
    public void A_load_aborted_or_failed_takes_no_bi_result_so_it_starts_no_look_back()
    {
        // Aborted after it completed (another user had the BI dialog open): its BI is not recorded, failed or passed.
        var aborted = SterilizationLoad.Open(Spec("NHCS26000210", packs: 0, biologicalIndicator: true), InUse).Value;
        Run(aborted, Monday);
        aborted.Abort("Door seal found torn at unloading", Monday.AddHours(1)).IsSuccess.ShouldBeTrue();
        aborted.RecordBiologicalIndicator(IndicatorResult.Fail, "BI-A", Monday.AddHours(2), Daily).Error!.Code.ShouldBe(SterilizationLoad.BiResultOnFailedLoad);
        aborted.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-A", Monday.AddHours(2), Daily).Error!.Code.ShouldBe(SterilizationLoad.BiResultOnFailedLoad);
        (aborted.BiologicalIndicator, aborted.RequalificationPasses).ShouldBe((IndicatorResult.Pending, (int?)null));

        // Failed at completion on its chemical indicator: the same.
        var failedCi = SterilizationLoad.Open(Spec("NHCS26000211", packs: 0, biologicalIndicator: true), InUse).Value;
        failedCi.Start(Monday).IsSuccess.ShouldBeTrue();
        failedCi.Complete(134m, 210m, 4, IndicatorResult.Fail, Monday.AddMinutes(45)).IsSuccess.ShouldBeTrue();
        failedCi.RecordBiologicalIndicator(IndicatorResult.Fail, "BI-C", Monday.AddHours(2), Daily).Error!.Code.ShouldBe(SterilizationLoad.BiResultOnFailedLoad);

        // A load whose own BI failed still says its BI is recorded.
        var failedBi = WithBi(Completed("NHCS26000212", Monday, packs: 0, biologicalIndicator: true), IndicatorResult.Fail);
        failedBi.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-D", Monday.AddHours(30), Daily).Error!.Code.ShouldBe("cssd.bi_recorded");
    }

    [Fact]
    public void An_empty_test_cycle_aborted_after_it_completed_counts_neither_toward_requalification_nor_as_a_pass()
    {
        var failed = WithBi(Completed("NHCS26000203", Monday, biologicalIndicator: true), IndicatorResult.Fail);
        var test = SterilizationLoad.Open(Spec("NHCS26000204", packs: 0, biologicalIndicator: true), [Qualification, Cycle(failed)]).Value;
        Run(test, Monday.AddDays(1).AddHours(1));
        test.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-9", Monday.AddDays(1).AddHours(4), Daily).IsSuccess.ShouldBeTrue();

        // Counted while it stands: the sterilizer is back in use.
        SterilizerMonitoring.OutOfUse([Qualification, Cycle(failed), Cycle(test)]).ShouldBeNull();

        // Aborted afterwards, it does not count: the sterilizer stays out of use.
        test.Abort("Door fault found at unloading", Monday.AddDays(1).AddHours(5)).IsSuccess.ShouldBeTrue();
        var history = new List<SterilizerCycle> { Qualification, Cycle(failed), Cycle(test) };
        SterilizerMonitoring.OutOfUse(history).ShouldNotBeNull().Failure.ShouldNotBeNull().CycleNumber.ShouldBe("NHCS26000203");
        SterilizerMonitoring.RequalifiedAt(history, Cycle(failed)).ShouldBeNull();
    }

    [Fact]
    public void A_load_made_before_the_upgrade_is_told_a_biological_indicator_may_be_incubating_not_that_it_has_none()
    {
        var plain = Completed("NHCS26000205", Monday);
        plain.CarriesBiologicalIndicator = null;
        var plainHold = plain.HoldFor([], Daily, Monday.AddHours(2)).ShouldNotBeNull();
        plainHold.Code.ShouldBe("cssd.bi_overdue");
        plainHold.Message.ShouldContain("not recorded whether this load carries a BI");
        plainHold.Message.ShouldContain("record its BI result");
        plainHold.Message.ShouldNotContain("carries no BI of its own");

        var implant = CompletedImplantLoad("NHCS26000206", integrator: null);
        implant.CarriesBiologicalIndicator = null;
        var implantHold = implant.HoldFor([], Daily, Monday.AddHours(2)).ShouldNotBeNull();
        implantHold.Code.ShouldBe("cssd.implant_quarantine");
        implantHold.Message.ShouldContain("record its BI result");
        implantHold.Message.ShouldNotContain("abort it and run it again with a BI and a Class 5 integrator.");

        // A load known to carry no BI keeps its wording.
        var known = Completed("NHCS26000207", Monday);
        known.HoldFor([], Daily, Monday.AddHours(2)).ShouldNotBeNull().Message.ShouldContain("carries no BI of its own");
    }

    [Fact]
    public void An_omitted_implant_flag_keeps_the_sets_flag_and_unmarking_an_implant_set_needs_a_reason()
    {
        var set = new InstrumentSet { Code = "DHS", Name = "DHS set", IsImplantSet = true };

        // Left out (an old tab, a script), the flag is kept.
        set.ChangeImplantFlag(null, null).Value.ShouldBeFalse();
        set.IsImplantSet.ShouldBeTrue();

        // Unmarking asks for a clinical reason of at least 10 characters, and does nothing without it.
        set.ChangeImplantFlag(false, null).Error.ShouldNotBeNull().Code.ShouldBe("cssd.implant_unmark_reason");
        set.ChangeImplantFlag(false, "  too short ").Error.ShouldNotBeNull().Code.ShouldBe("cssd.implant_unmark_reason");
        set.IsImplantSet.ShouldBeTrue();

        // Keeping it marked needs none.
        set.ChangeImplantFlag(true, null).Value.ShouldBeFalse();

        var unmarked = set.ChangeImplantFlag(false, "Set re-made without the plates");
        unmarked.Value.ShouldBeTrue();
        set.IsImplantSet.ShouldBeFalse();
        var entry = CssdAudit.ImplantSetUnmarked(set, "Set re-made without the plates");
        (entry.Action, entry.Severity).ShouldBe(("cssd.implant_set_unmarked", AuditSeverity.Critical));
        entry.Summary.ShouldNotBeNull().ShouldContain("Set re-made without the plates");

        // Marking a plain set needs no reason, and unmarking a plain one changes nothing.
        set.ChangeImplantFlag(true, null).Value.ShouldBeFalse();
        set.IsImplantSet.ShouldBeTrue();
        new InstrumentSet().ChangeImplantFlag(false, null).Value.ShouldBeFalse();
    }

    // ------------------------------------------------------------------ helpers

    private static NewSterilizationLoad Spec(
        string cycle, InstrumentSet? set = null, int packs = 2, bool markedImplantLoad = false, bool biologicalIndicator = false) =>
        new(Guid.Empty, cycle, "Autoclave 1", SterilizationMethod.Steam, "134 °C instruments", markedImplantLoad, biologicalIndicator, Monday,
            "Ganesh Shinde", null, null, packs == 0 ? [] : [new NewLoadPacks(set ?? Major, packs)]);

    /// <summary>Starts the cycle and completes it within the validated parameters with a passed chemical indicator.</summary>
    private static void Run(SterilizationLoad load, DateTimeOffset startedAt, IndicatorResult? integrator = null)
    {
        load.Start(startedAt).IsSuccess.ShouldBeTrue();
        load.Complete(134m, 210m, 4, IndicatorResult.Pass, startedAt.AddMinutes(45), integrator).IsSuccess.ShouldBeTrue();
    }

    /// <summary>A completed load of the sterilizer in use (or an empty BI test cycle, with no packs).</summary>
    private static SterilizationLoad Completed(string cycle, DateTimeOffset startedAt, int packs = 2, bool biologicalIndicator = false)
    {
        var load = SterilizationLoad.Open(Spec(cycle, Major, packs, biologicalIndicator: biologicalIndicator), InUse).Value;
        Run(load, startedAt);
        return load;
    }

    private static SterilizationLoad CompletedImplantLoad(string cycle, IndicatorResult? integrator)
    {
        var load = SterilizationLoad.Open(Spec(cycle, Implants, packs: 2, biologicalIndicator: true), InUse).Value;
        Run(load, Monday, integrator);
        return load;
    }

    /// <summary>The load's BI read as <paramref name="result"/>, <paramref name="readAfterHours"/> after its cycle started, under <paramref name="rules"/>.</summary>
    private static SterilizationLoad WithBi(SterilizationLoad load, IndicatorResult result, double readAfterHours = 24, SterilizerRules? rules = null)
    {
        load.RecordBiologicalIndicator(result, "BI-7", load.StartedAt!.Value.AddHours(readAfterHours), rules ?? Daily).IsSuccess.ShouldBeTrue();
        return load;
    }

    private static SterilizerCycle Cycle(SterilizationLoad load) => SterilizerCycle.Of(load);

    private static SterilizerCycle QualificationCycle()
    {
        var test = SterilizationLoad.Open(Spec("NHCS26000100", packs: 0, biologicalIndicator: true), []).Value;
        Run(test, Monday.AddDays(-2));
        test.RecordBiologicalIndicator(IndicatorResult.Pass, "BI-Q", Monday.AddDays(-2).AddHours(3), Daily).IsSuccess.ShouldBeTrue();
        return Cycle(test);
    }
}
