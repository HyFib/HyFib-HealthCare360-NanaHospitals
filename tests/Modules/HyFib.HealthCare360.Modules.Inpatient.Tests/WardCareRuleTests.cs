using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>The rules of early-warning escalation (NEWS2, PEWS, MEWS) and of transfers between wards, without a database.</summary>
public sealed class WardCareRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 8, 6, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(4, false, null)]
    [InlineData(3, true, EscalationLevel.Urgent)]
    [InlineData(5, false, EscalationLevel.Urgent)]
    [InlineData(6, true, EscalationLevel.Urgent)]
    [InlineData(7, false, EscalationLevel.Emergency)]
    [InlineData(12, true, EscalationLevel.Emergency)]
    public void An_escalation_is_raised_at_5_or_a_single_3_and_is_an_emergency_at_7(int score, bool single3, EscalationLevel? level) =>
        EarlyWarningEscalation.LevelFor(score, single3).ShouldBe(level);

    [Theory]
    [InlineData(EarlyWarningCall.None, null)]
    [InlineData(EarlyWarningCall.Urgent, EscalationLevel.Urgent)]
    [InlineData(EarlyWarningCall.Emergency, EscalationLevel.Emergency)]
    public void Any_chart_escalates_on_what_its_score_calls_for(EarlyWarningCall call, EscalationLevel? level) =>
        EarlyWarningEscalation.LevelFor(call).ShouldBe(level);

    [Fact]
    public void The_ward_is_told_in_the_charts_words_and_news2_keeps_its_own()
    {
        EarlyWarningEscalation.TitleFor(EarlyWarningChart.News2, EscalationLevel.Urgent).ShouldBe("NEWS2 urgent review");
        EarlyWarningEscalation.TitleFor(EarlyWarningChart.News2, EscalationLevel.Emergency).ShouldBe("NEWS2 emergency: respond now");
        EarlyWarningEscalation.ActionFor(EarlyWarningChart.News2, EscalationLevel.Urgent).ShouldBe("Urgent review by the ward's doctor.");
        EarlyWarningEscalation.ActionFor(EarlyWarningChart.News2, EscalationLevel.Emergency)
            .ShouldBe("Emergency response: review at once and call the rapid response team.");
        EarlyWarningEscalation.AuditKey(EarlyWarningChart.News2).ShouldBe("news2");

        EarlyWarningEscalation.TitleFor(EarlyWarningChart.Pews, EscalationLevel.Urgent).ShouldBe("PEWS urgent review");
        EarlyWarningEscalation.TitleFor(EarlyWarningChart.Mews, EscalationLevel.Emergency).ShouldBe("MEWS emergency: respond now");
        EarlyWarningEscalation.ActionFor(EarlyWarningChart.Pews, EscalationLevel.Emergency).ShouldContain("emergency call");
        EarlyWarningEscalation.ActionFor(EarlyWarningChart.Mews, EscalationLevel.Urgent).ShouldContain("obstetric doctor");
        (EarlyWarningEscalation.AuditKey(EarlyWarningChart.Pews), EarlyWarningEscalation.AuditKey(EarlyWarningChart.Mews)).ShouldBe(("pews", "mews"));
    }

    [Fact]
    public void The_news2_fields_of_the_lists_carry_news2_alone()
    {
        var news2 = new EarlyWarningLatest(EarlyWarningChart.News2, "NEWS2", 6, "medium", EarlyWarningCall.Urgent, true, Now, "NEWS2 6");
        EarlyWarningLatest.News2ResponseOf(news2).ShouldBe(News2Response.Urgent);
        EarlyWarningLatest.News2ResponseOf(news2 with { Call = EarlyWarningCall.None }).ShouldBe(News2Response.Routine);
        EarlyWarningLatest.News2ResponseOf(news2 with { Chart = EarlyWarningChart.Pews }).ShouldBeNull();
        EarlyWarningLatest.News2ResponseOf(null).ShouldBeNull();
    }

    [Fact]
    public void A_withheld_chart_shows_the_score_without_the_summary_that_names_vital_signs()
    {
        var pews = new EarlyWarningLatest(EarlyWarningChart.Pews, "PEWS", 4, "high", EarlyWarningCall.Urgent, true, Now, "PEWS 4 (high: SpO₂ scored 4)");
        var withheld = pews.Withheld();
        withheld.Summary.ShouldBeNull();
        withheld.ShouldBe(pews with { Summary = null }, "chart, name, score, level and call stay");
        (withheld.Chart, withheld.Name, withheld.Score, withheld.Level, withheld.Call).ShouldBe((EarlyWarningChart.Pews, "PEWS", 4, "high", EarlyWarningCall.Urgent));
    }

    // ---------------------------------------------------------------------- a stay's score on the board, the round, the print

    /// <summary>A three-year-old's stay; sets at 10:00, 11:00 and 12:00 India time (04:30, 05:30, 06:30 UTC).</summary>
    private static readonly DateOnly ChildBorn = new(2023, 6, 1);

    private static VitalSigns At(int hourIndia, Action<VitalSigns> taken, bool pews = true)
    {
        var set = new VitalSigns
        {
            PatientId = Guid.NewGuid(),
            RecordedAt = new DateTimeOffset(2026, 11, 8, hourIndia, 0, 0, TimeSpan.FromHours(5.5)),
            PewsEnabled = pews,
        };
        taken(set);
        return set;
    }

    private static VitalSigns Pews9(int hourIndia, bool pews = true) => At(hourIndia, v =>
    {
        // 1–4 years: respiration 45 (2), moderate distress (2), SpO₂ 93 (1), oxygen (2), heart rate 155 (2), alert.
        (v.RespiratoryRate, v.RespiratoryDistress, v.SpO2, v.OnSupplementalOxygen, v.Pulse, v.Consciousness) =
            (45, RespiratoryDistress.Moderate, 93, true, 155, Consciousness.Alert);
    }, pews);

    private static VitalSigns FeverCheck(int hourIndia) => At(hourIndia, v => (v.Temperature, v.SystolicBp, v.DiastolicBp) = (39.2m, 88, 50));

    [Fact]
    public void The_newest_set_with_a_score_is_shown_and_there_is_nothing_to_explain()
    {
        var shown = StayEarlyWarning.Of([Pews9(11)], ChildBorn);
        (shown.Latest!.Name, shown.Latest.Score, shown.Latest.Summary, shown.Note).ShouldBe(("PEWS", 9, "PEWS 9 (high)", null));
        StayEarlyWarning.Of([], ChildBorn).ShouldBe(StayEarlyWarning.None, "no observations this stay");
    }

    [Fact]
    public void A_childs_fever_check_after_a_pews_9_keeps_the_pews_9_with_its_time_and_says_why_the_check_has_no_score()
    {
        var earlier = Pews9(10);
        var shown = StayEarlyWarning.Of([FeverCheck(12), earlier], ChildBorn);
        var latest = shown.Latest.ShouldNotBeNull("the score does not vanish");
        (latest.Score, latest.Call, latest.RecordedAt).ShouldBe((9, EarlyWarningCall.Urgent, earlier.RecordedAt));
        shown.Note.ShouldBe("The observations at 12:00 have none of the PEWS parameters");
    }

    [Fact]
    public void With_no_scored_set_this_stay_the_reason_is_the_charts_and_never_no_observations()
    {
        var shown = StayEarlyWarning.Of([FeverCheck(11)], ChildBorn);
        (shown.Latest, shown.Note).ShouldBe((null, "The observations at 11:00 have none of the PEWS parameters"));
    }

    [Fact]
    public void While_pews_is_not_switched_on_a_childs_stay_shows_no_score_and_says_so()
    {
        var shown = StayEarlyWarning.Of([Pews9(12, pews: false), Pews9(10, pews: false)], ChildBorn);
        (shown.Latest, shown.Note).ShouldBe((null, "PEWS is not switched on at this hospital (the chart awaits clinical sign-off)"));
    }

    [Fact]
    public void For_a_withheld_chart_the_stay_keeps_the_score_without_its_summary_and_no_note_on_what_was_measured()
    {
        var afterFever = StayEarlyWarning.Of([FeverCheck(12), Pews9(10)], ChildBorn).Withheld();
        (afterFever.Latest!.Score, afterFever.Latest.Level, afterFever.Latest.Call, afterFever.Latest.Summary).ShouldBe((9, "high", EarlyWarningCall.Urgent, null));
        afterFever.Note.ShouldBeNull("the note says what the latest observations held");

        StayEarlyWarning.Of([Pews9(10, pews: false)], ChildBorn).Withheld().Note
            .ShouldBe(EarlyWarning.PewsNotSwitchedOn, "the hospital's setting says nothing of the patient");
        StayEarlyWarning.None.Withheld().ShouldBe(StayEarlyWarning.None);
    }

    [Fact]
    public void Whoever_took_the_observations_does_not_record_the_response_and_it_is_recorded_once()
    {
        var nurse = Guid.NewGuid();
        var escalation = new EarlyWarningEscalation { VitalsRecordedBy = nurse, VitalsRecordedAt = Now, Summary = "NEWS2 7", Level = EscalationLevel.Emergency };
        escalation.Respond(nurse, "Nurse", false, EscalationOutcome.RapidResponseCalled, "Called", Now).Error!.Code.ShouldBe("escalation.self");

        escalation.Respond(Guid.NewGuid(), "Doctor", true, EscalationOutcome.RapidResponseCalled, " Called RRT ", Now.AddMinutes(12)).IsSuccess.ShouldBeTrue();
        (escalation.Status, escalation.MinutesToRespond, escalation.Response, escalation.RespondedByDoctor)
            .ShouldBe((EscalationStatus.Responded, 12, "Called RRT", true));
        escalation.Respond(Guid.NewGuid(), "Other", true, EscalationOutcome.TreatmentChanged, "Again", Now).Error!.Code.ShouldBe("escalation.responded");
    }

    [Theory]
    [InlineData(EscalationLevel.Urgent, 29, false)]
    [InlineData(EscalationLevel.Urgent, 30, true)]
    [InlineData(EscalationLevel.Emergency, 29, false)]
    [InlineData(EscalationLevel.Emergency, 30, true)]
    public void An_unanswered_escalation_urgent_or_emergency_is_due_a_reminder_after_30_minutes(EscalationLevel level, int minutes, bool due) =>
        new EarlyWarningEscalation { Level = level, RaisedAt = Now, VitalsRecordedAt = Now.AddHours(-6) }
            .IsReminderDue(Now.AddMinutes(minutes)).ShouldBe(due, "counted from when it was raised, not from vital signs entered late");

    [Fact]
    public void A_reminder_is_sent_once_and_never_after_a_response()
    {
        var reminded = new EarlyWarningEscalation { Level = EscalationLevel.Urgent, RaisedAt = Now, ReminderSentAt = Now.AddMinutes(30) };
        reminded.IsReminderDue(Now.AddHours(2)).ShouldBeFalse();

        var answered = new EarlyWarningEscalation { Level = EscalationLevel.Urgent, RaisedAt = Now, VitalsRecordedAt = Now };
        answered.Respond(Guid.NewGuid(), "Doctor", true, EscalationOutcome.TreatmentChanged, "Seen", Now.AddMinutes(10)).IsSuccess.ShouldBeTrue();
        answered.IsReminderDue(Now.AddHours(2)).ShouldBeFalse();
    }

    [Fact]
    public void The_receiving_ward_decides_never_whoever_asked()
    {
        var sender = Guid.NewGuid();
        var request = new TransferRequest { RequestedBy = sender, Status = TransferRequestStatus.Pending };
        request.CheckDecider(sender).Error!.Code.ShouldBe("transfer.self_accept");
        request.CheckDecider(Guid.NewGuid()).IsSuccess.ShouldBeTrue();

        request.Decline(Guid.NewGuid(), "In charge", "No bed", Now).IsSuccess.ShouldBeTrue();
        request.CheckDecider(Guid.NewGuid()).Error!.Code.ShouldBe("transfer.decided");
        request.Cancel(sender, "Nurse", "Again", Now).Error!.Code.ShouldBe("transfer.not_pending");
    }

    [Fact]
    public void An_urgent_move_is_accepted_within_the_hour_or_flagged_and_cannot_be_declined()
    {
        var request = new TransferRequest { IsUrgent = true, Status = TransferRequestStatus.MovedAwaitingAcceptance, TransferredAt = Now };
        request.AcceptanceDueAt.ShouldBe(Now.AddHours(1));
        request.IsAcceptanceOverdue(Now.AddMinutes(59)).ShouldBeFalse();
        request.IsAcceptanceOverdue(Now.AddMinutes(61)).ShouldBeTrue();
        request.Decline(Guid.NewGuid(), "In charge", "No", Now).Error!.Code.ShouldBe("transfer.not_pending");

        request.Accept(Guid.NewGuid(), "In charge", null, Now.AddMinutes(75), null);
        (request.Status, request.WasAcceptedLate, request.TransferredAt).ShouldBe((TransferRequestStatus.Completed, true, Now));
        request.IsAcceptanceOverdue(Now.AddHours(3)).ShouldBeFalse();
    }

    [Fact]
    public void A_care_plan_problem_keeps_its_interventions_and_is_resolved_once()
    {
        var problem = new CarePlanProblem { Interventions = [new CarePlanIntervention("Reposition", "Every 2 hours")] };
        problem.Interventions.ShouldHaveSingleItem().Frequency.ShouldBe("Every 2 hours");
        problem.Resolve("Nurse", " Healed ", Now).IsSuccess.ShouldBeTrue();
        problem.ResolutionNote.ShouldBe("Healed");
        problem.Resolve("Nurse", "Again", Now).Error!.Code.ShouldBe("care_plan.resolved");
        CarePlanProblems.All.Select(p => p.Code).ShouldBeUnique();
        CarePlanProblems.All.ShouldAllBe(p => p.Interventions.Count > 0);
    }
}
