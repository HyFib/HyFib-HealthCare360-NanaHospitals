using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// A planned discharge waits while an early-warning escalation is unanswered (<see cref="EarlyWarningDischargeHold"/>) or
/// tests drawn have no result (the laboratory's hold), new clinical holds a doctor may go over with the clinical reason;
/// the theatre, a transfusion, the discharge summary and a restraint stay absolute (<see cref="DischargeHolds.Decide"/>).
/// DischargeService asks every hold source and audits a discharge over a hold at Critical; DischargeHoldOverrideTests
/// (integration tests) runs it over the API.
/// </summary>
public sealed class DischargeHoldTests
{
    private const string Reason = "Reviewed on the round; NEWS2 back to 2. OPD review with Dr. Rao in 2 days.";

    private static DateTimeOffset At(int hour, int minute = 0) => IndiaClock.AtLocal(new DateOnly(2026, 11, 22), new TimeOnly(hour, minute));

    private static readonly DischargeHold Theatre = new("discharge.in_theatre", "Surgery NHOT26000012 (Lap appendicectomy) is in progress.");
    private static readonly DischargeHold Summary = new("discharge.summary_unsigned", "The discharge summary is a draft.") { PlannedDischargeOnly = true };
    private static readonly DischargeHold Results = new("discharge.results_pending", "Tests drawn with no result released: CRP.")
    {
        PlannedDischargeOnly = true,
        Overridable = true,
    };

    // ------------------------------------------------------------------ the escalation's hold

    [Fact]
    public void An_unanswered_escalation_holds_a_planned_discharge_and_says_which_and_since_when()
    {
        var holds = EarlyWarningDischargeHold.For([Escalation("NEWS2 7", EscalationLevel.Emergency, raisedAt: At(10, 42))]);

        var hold = holds.ShouldHaveSingleItem();
        (hold.Code, hold.PlannedDischargeOnly, hold.Overridable).ShouldBe((EarlyWarningDischargeHold.Code, true, true));
        hold.Message.ShouldContain("NEWS2 7");
        hold.Message.ShouldContain("emergency");
        hold.Message.ShouldContain("22 Nov 2026, 10:42 am", Case.Sensitive, "when it was raised, in India time");
        hold.Message.ShouldContain("no response");
    }

    [Fact]
    public void An_answered_escalation_holds_nothing()
    {
        var answered = Escalation("NEWS2 5", EscalationLevel.Urgent, raisedAt: At(9));
        answered.Respond(Guid.NewGuid(), "Dr. Rao", isDoctor: true, EscalationOutcome.TreatmentChanged, "Fluids; hourly observations", At(9, 20)).IsSuccess.ShouldBeTrue();

        EarlyWarningDischargeHold.For([answered]).ShouldBeEmpty();
        EarlyWarningDischargeHold.For([]).ShouldBeEmpty();
    }

    [Fact]
    public void The_hold_is_on_the_escalation_whatever_score_raised_it()
    {
        // An urgent escalation raised by another early-warning score (a child's) and an emergency one of NEWS2, both open.
        var holds = EarlyWarningDischargeHold.For(
        [
            Escalation("PEWS 6", EscalationLevel.Urgent, raisedAt: At(8, 5)),
            Escalation("NEWS2 3 (respiration scored 3)", EscalationLevel.Emergency, raisedAt: At(11, 30)),
        ]);

        var hold = holds.ShouldHaveSingleItem("one hold names every open escalation of the stay");
        hold.Message.ShouldContain("PEWS 6");
        hold.Message.ShouldContain("NEWS2 3 (respiration scored 3)");
        hold.Message.IndexOf("PEWS 6", StringComparison.Ordinal).ShouldBeLessThan(hold.Message.IndexOf("NEWS2 3", StringComparison.Ordinal), "oldest first");
    }

    [Fact]
    public void An_escalation_whose_vital_signs_were_entered_in_error_is_closed_and_holds_nothing()
    {
        var escalation = Escalation("NEWS2 7", EscalationLevel.Emergency, raisedAt: At(10, 42));

        escalation.CloseAsEnteredInError("  wrong patient  ").ShouldBeTrue();

        escalation.Status.ShouldBe(EscalationStatus.EnteredInError);
        escalation.Response.ShouldNotBeNull().ShouldContain("wrong patient");
        escalation.RespondedAt.ShouldBeNull("nobody answered it: no response is due");
        escalation.IsReminderDue(At(23)).ShouldBeFalse("a closed escalation is not reminded of");
        EarlyWarningDischargeHold.For([escalation]).ShouldBeEmpty();
    }

    [Fact]
    public void An_escalation_already_answered_stays_answered_when_its_vital_signs_are_voided()
    {
        var answered = Escalation("NEWS2 5", EscalationLevel.Urgent, raisedAt: At(9));
        answered.Respond(Guid.NewGuid(), "Dr. Rao", isDoctor: true, EscalationOutcome.TreatmentChanged, "Fluids", At(9, 20)).IsSuccess.ShouldBeTrue();

        answered.CloseAsEnteredInError("wrong patient").ShouldBeFalse();

        answered.Status.ShouldBe(EscalationStatus.Responded);
        answered.Response.ShouldBe("Fluids");
    }

    // ------------------------------------------------------------------ the decision

    [Fact]
    public void Nothing_holding_the_stay_lets_any_discharge_go_over_nothing()
    {
        var decided = DischargeHolds.Decide(DischargeType.Normal, [], overrideReason: null, byDoctor: false, acknowledgedHolds: null);

        decided.IsSuccess.ShouldBeTrue();
        decided.Value.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Seen, ok.")]
    public void A_clinical_hold_refuses_a_planned_discharge_without_a_reason_of_ten_characters(string? reason)
    {
        var refused = DischargeHolds.Decide(DischargeType.Normal, [Escalations(), Results], reason, byDoctor: true, Seen(Escalations(), Results));

        refused.IsFailure.ShouldBeTrue();
        refused.Error!.Code.ShouldBe(EarlyWarningDischargeHold.Code, "the first hold's code");
        refused.Error.Type.ShouldBe(ErrorType.BusinessRule);
        refused.Error.Message.ShouldContain("NEWS2 7");
        refused.Error.Message.ShouldContain("Tests drawn with no result released: CRP.");
        refused.Error.Message.ShouldContain("clinical reason");
        HoldsIn(refused.Error).ShouldBe([Escalations(), Results], "the screen shows each hold, and that a doctor may go over them");
    }

    [Fact]
    public void A_doctor_with_the_clinical_reason_discharges_over_the_clinical_holds()
    {
        var decided = DischargeHolds.Decide(DischargeType.Normal, [Escalations(), Results], $"  {Reason}  ", byDoctor: true, Seen(Escalations(), Results));

        decided.IsSuccess.ShouldBeTrue();
        decided.Value.ShouldBe([Escalations(), Results], "the holds gone over, for the audit trail");
    }

    [Fact]
    public void A_referral_is_planned_and_held_as_a_discharge_home_is() =>
        DischargeHolds.Decide(DischargeType.Referred, [Results], null, byDoctor: true, Seen(Results)).Error!.Code.ShouldBe(Results.Code);

    [Fact]
    public void Someone_who_is_not_a_doctor_does_not_discharge_over_a_clinical_hold()
    {
        var refused = DischargeHolds.Decide(DischargeType.Normal, [Results], Reason, byDoctor: false, Seen(Results));

        refused.Error!.Code.ShouldBe(DischargeHolds.DoctorOnlyCode);
        refused.Error.Message.ShouldContain("doctor");
        HoldsIn(refused.Error).ShouldBe([Results]);
    }

    [Fact]
    public void An_absolute_hold_refuses_the_discharge_whatever_reason_a_doctor_gives()
    {
        var refused = DischargeHolds.Decide(DischargeType.Normal, [Results, Summary, Theatre], Reason, byDoctor: true, Seen(Results, Summary, Theatre));

        refused.Error!.Code.ShouldBe(Summary.Code, "the first hold no reason goes over");
        refused.Error.Message.ShouldContain(Theatre.Message);
        refused.Error.Message.ShouldContain(Results.Message);
        HoldsIn(refused.Error).ShouldBe([Results, Summary, Theatre]);
    }

    [Theory]
    [InlineData(DischargeType.Expired)]
    [InlineData(DischargeType.Lama)]
    [InlineData(DischargeType.Dama)]
    [InlineData(DischargeType.Absconded)]
    public void A_death_or_a_stay_ending_unplanned_is_not_held_by_the_clinical_holds(DischargeType type)
    {
        var decided = DischargeHolds.Decide(type, [Escalations(), Results, Summary], overrideReason: null, byDoctor: false, acknowledgedHolds: null);

        decided.IsSuccess.ShouldBeTrue();
        decided.Value.ShouldBeEmpty("nothing was gone over: the holds hold only a planned discharge");
    }

    [Fact]
    public void A_hold_on_every_ending_still_holds_a_death() =>
        DischargeHolds.Decide(DischargeType.Expired, [Results, Theatre], Reason, byDoctor: true, Seen(Results, Theatre)).Error!.Code.ShouldBe(Theatre.Code);

    [Fact]
    public void A_reason_given_for_one_hold_does_not_go_over_a_hold_the_doctor_did_not_see()
    {
        // The doctor saw only the results hold; an escalation opened afterwards.
        var refused = DischargeHolds.Decide(DischargeType.Normal, [Escalations(), Results], Reason, byDoctor: true, Seen(Results));

        refused.IsFailure.ShouldBeTrue();
        refused.Error!.Code.ShouldBe(EarlyWarningDischargeHold.Code, "the hold that was not seen");
        refused.Error.Type.ShouldBe(ErrorType.BusinessRule);
        refused.Error.Message.ShouldContain("NEWS2 7");
        HoldsIn(refused.Error).ShouldBe([Escalations(), Results], "the screen shows every hold, the new one included");
    }

    [Fact]
    public void A_reason_with_no_holds_acknowledged_goes_over_nothing()
    {
        DischargeHolds.Decide(DischargeType.Normal, [Results], Reason, byDoctor: true, acknowledgedHolds: null).Error!.Code.ShouldBe(Results.Code);
        DischargeHolds.Decide(DischargeType.Normal, [Results], Reason, byDoctor: true, acknowledgedHolds: []).Error!.Code.ShouldBe(Results.Code);
    }

    [Fact]
    public void Holds_acknowledged_that_no_longer_apply_do_no_harm()
    {
        var decided = DischargeHolds.Decide(DischargeType.Normal, [Results], Reason, byDoctor: true, Seen(Escalations(), Results));

        decided.IsSuccess.ShouldBeTrue();
        decided.Value.ShouldBe([Results]);
    }

    [Fact]
    public void A_hold_of_the_same_kind_naming_an_escalation_that_opened_since_is_not_gone_over_on_the_reason_for_the_first()
    {
        var seen = Escalations();
        var now = EarlyWarningDischargeHold.For([
            Escalation("NEWS2 7", EscalationLevel.Emergency, raisedAt: At(10, 42), id: FirstEscalation),
            Escalation("NEWS2 9", EscalationLevel.Emergency, raisedAt: At(11, 5)),
        ]).Single();
        (now.Code, now.Key == seen.Key).ShouldBe((seen.Code, false), "the same kind of hold, naming one escalation more");

        var refused = DischargeHolds.Decide(DischargeType.Normal, [now], Reason, byDoctor: true, Seen(seen));
        refused.Error!.Code.ShouldBe(EarlyWarningDischargeHold.Code);
        refused.Error.Message.ShouldContain("not on the screen when the reason was given");
        DischargeHolds.Decide(DischargeType.Normal, [now], Reason, byDoctor: true, Seen(now)).IsSuccess.ShouldBeTrue();

        // The occurrence does not depend on the order the escalations are named in.
        DischargeHold.OccurrenceOf("x", ["b", "a"]).ShouldBe(DischargeHold.OccurrenceOf("x", ["a", "b"]));
    }

    /// <summary>What the doctor's screen sends back for the holds it showed: their keys.</summary>
    private static string[] Seen(params DischargeHold[] holds) => holds.Select(h => h.Key).ToArray();

    /// <summary>The hold of the stay's one open escalation (the same escalation each time).</summary>
    private static DischargeHold Escalations() =>
        EarlyWarningDischargeHold.For([Escalation("NEWS2 7", EscalationLevel.Emergency, raisedAt: At(10, 42), id: FirstEscalation)]).Single();

    private static readonly Guid FirstEscalation = Guid.Parse("0192a000-0000-7000-8000-00000000e703");

    private static IReadOnlyList<DischargeHold> HoldsIn(Error error) =>
        error.Data.ShouldBeOfType<DischargeHoldsRefused>().Holds;

    private static EarlyWarningEscalation Escalation(string summary, EscalationLevel level, DateTimeOffset raisedAt, Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(),
        AdmissionId = Guid.Parse("0192a000-0000-7000-8000-00000000e701"),
        PatientId = Guid.Parse("0192a000-0000-7000-8000-00000000e702"),
        VitalSignsId = Guid.CreateVersion7(),
        VitalsRecordedAt = raisedAt.AddMinutes(-2),
        VitalsRecordedBy = Guid.Parse("0192a000-0000-7000-8000-00000000e7a1"),
        Score = 7,
        Summary = summary,
        Level = level,
        Status = EscalationStatus.Open,
        RaisedAt = raisedAt,
    };
}
