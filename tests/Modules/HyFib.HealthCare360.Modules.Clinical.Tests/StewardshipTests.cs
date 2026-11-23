using HyFib.HealthCare360.Modules.Clinical.Domain.Stewardship;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// The AWaRe classification matched on generic and brand names, the hospital's restricted list, and an approval's rules:
/// first doses only while it waits, a decision by someone other than the prescriber, and the review at 72 hours or when
/// the culture comes back, which asks for a reason to continue an antibiotic the isolate resists.
/// </summary>
public sealed class StewardshipTests
{
    private static readonly DateTimeOffset Prescribed = new(2026, 10, 25, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Prescriber = Guid.NewGuid();
    private static readonly Guid Steward = Guid.NewGuid();

    /// <summary>The admission the ward orders of these tests are written in.</summary>
    private static readonly Guid Stay = Guid.NewGuid();

    [Theory]
    [InlineData("Meropenem", "Meropenem", AwareGroup.Watch, true)]
    [InlineData("Ceftazidime + Avibactam", "Ceftazidime–avibactam", AwareGroup.Reserve, true)]
    [InlineData("CEFTAZIDIME", "Ceftazidime", AwareGroup.Watch, false)]
    [InlineData("Piperacillin and Tazobactam", "Piperacillin–tazobactam", AwareGroup.Watch, true)]
    [InlineData("Levofloxacin", "Levofloxacin", AwareGroup.Watch, false)]
    [InlineData("Ofloxacin", "Ofloxacin", AwareGroup.Watch, false)]
    [InlineData("Colistimethate (Colistin)", "Colistin", AwareGroup.Reserve, true)]
    [InlineData("Amoxicillin + Clavulanic acid", "Amoxicillin–clavulanate", AwareGroup.Access, false)]
    public void Generic_names_find_their_aware_group(string name, string antimicrobial, AwareGroup group, bool restricted)
    {
        var found = Aware.Find(name).ShouldNotBeNull();
        (found.Name, found.Group, Aware.IsRestricted(found, [])).ShouldBe((antimicrobial, group, restricted));
    }

    [Fact]
    public void The_hospital_adds_to_the_restricted_list_and_other_medicines_are_no_antibiotic()
    {
        var ceftriaxone = Aware.Find("Ceftriaxone").ShouldNotBeNull();
        Aware.IsRestricted(ceftriaxone, []).ShouldBeFalse();
        Aware.IsRestricted(ceftriaxone, ["ceftriaxone"]).ShouldBeTrue();
        Aware.Find("Paracetamol").ShouldBeNull();
        Aware.Find(null).ShouldBeNull();
    }

    [Fact]
    public void The_antibiogram_is_read_for_the_antibiotic_given()
    {
        var meropenem = Aware.Find("Meropenem")!;
        Aware.Susceptibility(meropenem, [("Ceftriaxone", "Resistant"), ("Meropenem (MIC)", "Sensitive")]).ShouldBe("Sensitive");
        Aware.Susceptibility(meropenem, [("Amikacin", "Sensitive")]).ShouldBeNull();
    }

    [Fact]
    public void First_doses_go_while_it_waits_and_none_once_rejected()
    {
        var approval = Meropenem();
        approval.IssueRefusal(Prescribed.AddHours(6)).ShouldBeNull("The first doses do not wait for the team.");
        approval.IssueRefusal(Prescribed.AddHours(25)).ShouldNotBeNull();
        approval.ApprovalOverdue(Prescribed.AddHours(25)).ShouldBeTrue();

        approval.Decide(false, null, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).Error!.Fields!.Keys.ShouldContain("notes");
        approval.Decide(false, null, "ESBL not suspected; ceftriaxone instead", Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).IsSuccess.ShouldBeTrue();
        approval.IssueRefusal(Prescribed.AddHours(3)).ShouldNotBeNull().ShouldContain("ceftriaxone instead");
    }

    [Fact]
    public void The_prescriber_cannot_approve_their_own_antibiotic()
    {
        var approval = Meropenem();
        approval.Decide(true, 5, null, Prescriber, "Dr. Rao", Prescribed.AddHours(1)).Error!.Code.ShouldBe("ams.own_prescription");
        approval.Decide(true, 60, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(1)).Error!.Fields!.Keys.ShouldContain("days");
        approval.Decide(true, 5, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(1)).IsSuccess.ShouldBeTrue();
        (approval.Status, approval.ApprovedDays).ShouldBe((ApprovalStatus.Approved, 5));
        approval.IssueRefusal(Prescribed.AddDays(2)).ShouldBeNull();
        approval.Decide(false, null, "Again", Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).Error!.Code.ShouldBe("ams.decided");
    }

    [Fact]
    public void The_course_is_reviewed_at_72_hours_or_when_the_culture_returns()
    {
        var approval = Meropenem();
        approval.Decide(true, 7, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(1));
        approval.ReviewDue(Prescribed.AddHours(48)).ShouldBeFalse();
        approval.Review(StewardshipDecision.Continue, null, "Dr. Lakshmi", Prescribed.AddHours(48)).Error!.Code.ShouldBe("ams.review_not_due");
        approval.ReviewDue(Prescribed.AddHours(73)).ShouldBeTrue("The 72-hour time-out.");

        approval.CultureReleased(Guid.NewGuid(), "Klebsiella pneumoniae", "Resistant", Prescribed.AddHours(40));
        approval.ReviewDue(Prescribed.AddHours(41)).ShouldBeTrue("The culture brings the review forward.");
        approval.Review(StewardshipDecision.Continue, null, "Dr. Lakshmi", Prescribed.AddHours(41)).Error!.Fields!.Keys.ShouldContain("notes");
        approval.Review(StewardshipDecision.Escalate, " Colistin per antibiogram ", "Dr. Lakshmi", Prescribed.AddHours(41)).IsSuccess.ShouldBeTrue();
        (approval.ReviewDecision, approval.ReviewNotes).ShouldBe((StewardshipDecision.Escalate, "Colistin per antibiogram"));
        approval.ReviewDue(Prescribed.AddHours(80)).ShouldBeFalse();
    }

    [Fact]
    public void The_justification_is_the_prescribers_before_the_decision()
    {
        var approval = Meropenem();
        approval.Justify(InfectionSite.UrinaryTract, " ", true, true).Error!.Fields!.Keys.ShouldContain("indication");
        approval.Justify(InfectionSite.UrinaryTract, "Urosepsis, prior ESBL", true, true).IsSuccess.ShouldBeTrue();
        approval.Decide(true, 5, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(1));
        approval.Justify(InfectionSite.Bloodstream, "Changed", true, true).Error!.Code.ShouldBe("ams.decided");
    }

    [Fact]
    public void A_ward_order_of_meropenem_raises_the_request_a_prescription_line_raises_marked_as_a_ward_order()
    {
        var orderId = Guid.CreateVersion7();
        var meropenem = Aware.Find("Inj. Meropenem 1 g").ShouldNotBeNull();
        Aware.IsRestricted(meropenem, []).ShouldBeTrue();

        var approval = AntimicrobialApproval.ForWardOrder(
            new WardAntimicrobialOrder(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), orderId, null, "Inj. Meropenem 1 g", "Meropenem", "1 g", "IV", 7,
                Prescriber, "Dr. Rao", Prescribed),
            meropenem);

        (approval.IsWardOrder, approval.WardOrderId, approval.PrescriptionNumber).ShouldBe((true, orderId, AntimicrobialApproval.WardOrderNumber));
        (approval.Status, approval.Antimicrobial, approval.Group, approval.DurationDays).ShouldBe((ApprovalStatus.Pending, "Meropenem", AwareGroup.Watch, 7));
        approval.PrescriptionLineId.ShouldBe(orderId, "the request is found by the order, as a prescription's is by its line");
        approval.ApprovalDueBy.ShouldBe(Prescribed.AddHours(24), "the 24 hours for the first doses run from the order");

        // The same justification, decision and reviews as a prescription line's.
        approval.Justify(InfectionSite.Respiratory, "Hospital-acquired pneumonia, ESBL risk", true, true).IsSuccess.ShouldBeTrue();
        approval.Decide(true, 5, null, Prescriber, "Dr. Rao", Prescribed.AddHours(1)).Error!.Code.ShouldBe("ams.own_prescription");
        approval.Decide(true, 5, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(1)).IsSuccess.ShouldBeTrue();
        approval.ReviewDue(Prescribed.AddHours(73)).ShouldBeTrue();
    }

    [Fact]
    public void A_dose_is_charted_in_the_first_24_hours_and_not_after_without_approval_nor_once_rejected()
    {
        var pending = WardMeropenem();
        pending.ChartingRefusal(Prescribed.AddHours(6)).ShouldBeNull("the first doses do not wait for the team");
        pending.ChartingRefusal(Prescribed.AddHours(24)).ShouldBeNull();
        pending.ChartingRefusal(Prescribed.AddHours(25)).ShouldNotBeNull().ShouldContain("more than 24 hours");

        pending.Decide(true, 5, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(30)).IsSuccess.ShouldBeTrue();
        pending.ChartingRefusal(Prescribed.AddHours(31)).ShouldBeNull("approved");

        var rejected = WardMeropenem();
        rejected.Decide(false, null, "ESBL not suspected; ceftriaxone instead", Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).IsSuccess.ShouldBeTrue();
        rejected.ChartingRefusal(Prescribed.AddHours(1)).ShouldBeNull("a dose given before the rejection is recorded as given");
        rejected.ChartingRefusal(Prescribed.AddHours(3)).ShouldNotBeNull().ShouldContain("ceftriaxone instead");
    }

    [Fact]
    public void A_dose_dated_after_the_24_hours_but_before_the_rejection_is_refused_like_a_pending_one()
    {
        var rejected = WardMeropenem();
        rejected.Decide(false, null, "ESBL not suspected; ceftriaxone instead", Steward, "Dr. Lakshmi", Prescribed.AddHours(30)).IsSuccess.ShouldBeTrue();

        rejected.ChartingRefusal(Prescribed.AddHours(10)).ShouldBeNull("given in the first 24 hours, before the rejection");
        rejected.ChartingRefusal(Prescribed.AddHours(24)).ShouldBeNull();
        rejected.ChartingRefusal(Prescribed.AddHours(26)).ShouldNotBeNull("past the 24 hours the pending request would have refused it too, rejection or not");
        rejected.ChartingRefusal(Prescribed.AddHours(31)).ShouldNotBeNull();
    }

    [Fact]
    public void A_new_request_within_7_days_of_a_rejection_in_the_same_stay_has_no_first_dose_window()
    {
        var rejected = WardMeropenem();
        rejected.Decide(false, null, "Use ceftriaxone", Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).IsSuccess.ShouldBeTrue();
        var again = Prescribed.AddDays(2);

        var carry = AntimicrobialApproval.CarriedFirstDoses([rejected], Stay, null, again).ShouldNotBeNull();
        (carry.DueBy, carry.AfterRejection).ShouldBe((again, true));
        var reordered = AntimicrobialApproval.ForWardOrder(Order(again), Aware.Find("Meropenem")!, carry);

        (reordered.NoFirstDoses, reordered.FollowsRejection).ShouldBe((true, true));
        reordered.ApprovalOverdue(again).ShouldBeTrue("nothing goes before the team approves it");
        reordered.ChartingRefusal(again).ShouldNotBeNull().ShouldContain("rejected by antimicrobial stewardship for this patient during this stay");
        reordered.IssueRefusal(again.AddMinutes(1)).ShouldNotBeNull();

        reordered.Decide(true, 5, null, Steward, "Dr. Lakshmi", again.AddHours(1)).IsSuccess.ShouldBeTrue();
        reordered.ChartingRefusal(again.AddHours(2)).ShouldBeNull("approved");
    }

    [Fact]
    public void A_rejection_older_than_7_days_or_of_another_stay_does_not_carry_over_and_a_pending_request_carries_its_window()
    {
        var rejected = WardMeropenem();
        rejected.Decide(false, null, "Use ceftriaxone", Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).IsSuccess.ShouldBeTrue();
        AntimicrobialApproval.CarriedFirstDoses([rejected], Stay, null, Prescribed.AddDays(8)).ShouldBeNull("a fresh 24 hours");
        AntimicrobialApproval.CarriedFirstDoses([rejected], Guid.NewGuid(), null, Prescribed.AddDays(1)).ShouldBeNull("another admission");
        AntimicrobialApproval.CarriedFirstDoses([], Stay, null, Prescribed).ShouldBeNull();

        // A second order alongside a pending one does not start the 24 hours again: they run from the earliest open request.
        var first = WardMeropenem();
        var later = Prescribed.AddHours(20);
        var carry = AntimicrobialApproval.CarriedFirstDoses([first], Stay, null, later).ShouldNotBeNull();
        (carry.DueBy, carry.AfterRejection).ShouldBe((Prescribed.AddHours(24), false));
        var second = AntimicrobialApproval.ForWardOrder(Order(later), Aware.Find("Meropenem")!, carry);
        second.ApprovalDueBy.ShouldBe(Prescribed.AddHours(24));
        second.ChartingRefusal(Prescribed.AddHours(23)).ShouldBeNull();
        second.ChartingRefusal(Prescribed.AddHours(25)).ShouldNotBeNull().ShouldContain("more than 24 hours");
        second.NoFirstDoses.ShouldBeFalse();
    }

    [Fact]
    public void A_stale_withdrawn_or_other_stays_pending_request_leaves_a_new_request_its_24_hours()
    {
        var now = Prescribed.AddDays(90);

        // Left pending 90 days ago in a long stay, never decided: its window closed long ago and carries nothing over.
        var stale = WardMeropenem();
        AntimicrobialApproval.CarriedFirstDoses([stale], Stay, null, now).ShouldBeNull("older than 7 days");

        // Pending an hour ago, but in the patient's earlier admission, or withdrawn when its order stopped.
        var otherStay = WardMeropenem(admissionId: Guid.NewGuid(), at: now.AddHours(-1));
        AntimicrobialApproval.CarriedFirstDoses([otherStay], Stay, null, now).ShouldBeNull("another admission");
        var stopped = WardMeropenem(at: now.AddHours(-2));
        stopped.Withdraw("Order stopped: changed to ceftriaxone", now.AddHours(-1)).ShouldBeTrue();
        AntimicrobialApproval.CarriedFirstDoses([stopped], Stay, null, now).ShouldBeNull("withdrawn: it has ended");

        var fresh = AntimicrobialApproval.ForWardOrder(Order(now), Aware.Find("Meropenem")!, AntimicrobialApproval.CarriedFirstDoses([stale, otherStay, stopped], Stay, null, now));
        (fresh.ApprovalDueBy, fresh.NoFirstDoses, fresh.ApprovalOverdue(now)).ShouldBe((now.AddHours(24), false, false));
        fresh.ChartingRefusal(now.AddHours(1)).ShouldBeNull("the empirical first doses go");
        fresh.IssueRefusal(now.AddHours(1)).ShouldBeNull();
    }

    [Fact]
    public void A_lapsed_window_carried_over_says_the_earlier_request_waited_too_long_not_that_it_was_rejected()
    {
        // The first order's request has waited 30 hours, still live; a second order now has no first doses of its own.
        var waiting = WardMeropenem();
        var now = Prescribed.AddHours(30);
        var carry = AntimicrobialApproval.CarriedFirstDoses([waiting], Stay, null, now).ShouldNotBeNull();
        (carry.DueBy, carry.AfterRejection).ShouldBe((Prescribed.AddHours(24), false));

        var second = AntimicrobialApproval.ForWardOrder(Order(now), Aware.Find("Meropenem")!, carry);
        second.NoFirstDoses.ShouldBeTrue();
        var refusal = second.ChartingRefusal(now).ShouldNotBeNull();
        refusal.ShouldContain("earlier request");
        refusal.ShouldContain("more than 24 hours");
        refusal.ShouldNotContain("rejected");
        second.IssueRefusal(now).ShouldBe(refusal);
    }

    [Fact]
    public void An_out_patient_request_carries_over_within_the_same_visit_only()
    {
        var visit = Guid.NewGuid();
        var rejected = Meropenem();
        rejected.VisitId = visit;
        rejected.Decide(false, null, "Use nitrofurantoin", Steward, "Dr. Lakshmi", Prescribed.AddHours(1)).IsSuccess.ShouldBeTrue();

        AntimicrobialApproval.CarriedFirstDoses([rejected], null, visit, Prescribed.AddHours(3)).ShouldNotBeNull().AfterRejection.ShouldBeTrue();
        AntimicrobialApproval.CarriedFirstDoses([rejected], null, Guid.NewGuid(), Prescribed.AddHours(3)).ShouldBeNull("another visit");
        AntimicrobialApproval.CarriedFirstDoses([rejected], null, null, Prescribed.AddHours(3)).ShouldBeNull("no stay to share");
        AntimicrobialApproval.CarriedFirstDoses([rejected], Stay, visit, Prescribed.AddHours(3)).ShouldBeNull("an admission is another stay than an out-patient visit");
    }

    [Fact]
    public void A_request_still_pending_when_its_line_ends_is_withdrawn_out_of_the_queue_and_covers_nothing()
    {
        var approval = WardMeropenem();
        approval.Justify(InfectionSite.Respiratory, "Hospital-acquired pneumonia", true, true).IsSuccess.ShouldBeTrue();
        var at = Prescribed.AddHours(30);

        approval.Withdraw("  Order stopped: changed to ceftriaxone  ", at).ShouldBeTrue();
        (approval.Status, approval.WithdrawnAt, approval.WithdrawnReason).ShouldBe((ApprovalStatus.Withdrawn, (DateTimeOffset?)at, "Order stopped: changed to ceftriaxone"));
        approval.ApprovalOverdue(at.AddHours(1)).ShouldBeFalse("it waits for no one now");
        approval.ReviewDue(Prescribed.AddHours(80)).ShouldBeFalse();
        approval.CultureReleased(Guid.NewGuid(), "Escherichia coli", "Sensitive", at.AddHours(2));
        approval.CultureReleasedAt.ShouldBeNull("no course to review");
        approval.ChartingRefusal(at.AddHours(1)).ShouldNotBeNull().ShouldContain("withdrawn (Order stopped: changed to ceftriaxone)");
        approval.IssueRefusal(at.AddHours(1)).ShouldNotBeNull().ShouldContain("withdrawn");

        approval.Justify(InfectionSite.Respiratory, "Again", true, true).Error!.Code.ShouldBe("ams.withdrawn");
        approval.Decide(true, 5, null, Steward, "Dr. Lakshmi", at.AddHours(1)).Error!.Code.ShouldBe("ams.withdrawn");
        approval.Review(StewardshipDecision.Stop, "Stop", "Dr. Lakshmi", Prescribed.AddHours(80)).Error!.Code.ShouldBe("ams.withdrawn");
        approval.Withdraw("Patient discharged", at.AddHours(5)).ShouldBeFalse("withdrawn once");
        approval.WithdrawnAt.ShouldBe(at);

        // The team's decision stands: a decided request is not withdrawn, and a long reason is cut to the column.
        var decided = WardMeropenem();
        decided.Decide(false, null, "Use ceftriaxone", Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).IsSuccess.ShouldBeTrue();
        decided.Withdraw("Order stopped", at).ShouldBeFalse();
        decided.Status.ShouldBe(ApprovalStatus.Rejected);
        var long_ = WardMeropenem();
        long_.Withdraw(new string('x', 400), at).ShouldBeTrue();
        long_.WithdrawnReason!.Length.ShouldBe(AntimicrobialApproval.MaxWithdrawnReason);
    }

    [Fact]
    public void An_approved_course_covers_doses_and_issues_only_while_in_force_and_says_why_once_it_does_not()
    {
        var approved = WardMeropenem();
        var decided = Prescribed.AddHours(30);
        approved.Decide(true, 5, null, Steward, "Dr. Lakshmi", decided).IsSuccess.ShouldBeTrue();

        approved.IssueRefusal(Prescribed.AddDays(3)).ShouldBeNull();
        approved.ChartingRefusal(Prescribed.AddDays(3)).ShouldBeNull();
        approved.IssueRefusal(decided.AddDays(6)).ShouldNotBeNull().ShouldContain("for 5 days, and they are over");
        approved.ChartingRefusal(decided.AddDays(6)).ShouldBe(approved.IssueRefusal(decided.AddDays(6)), "charting and issue judge an approval alike");
        approved.ChartingRefusal(decided.AddDays(4)).ShouldBeNull("a dose given while the approval ran is recorded");

        // Stopped at its review: no more goes, but a dose given before the review stopped it was given under it.
        var stopped = WardMeropenem();
        stopped.Decide(true, 7, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).IsSuccess.ShouldBeTrue();
        var review = Prescribed.AddHours(73);
        stopped.Review(StewardshipDecision.Stop, "Culture negative at 72 hours", "Dr. Lakshmi", review).IsSuccess.ShouldBeTrue();
        stopped.IssueRefusal(review.AddHours(1)).ShouldNotBeNull().ShouldContain("stopped at its stewardship review: Culture negative at 72 hours");
        stopped.ChartingRefusal(review.AddHours(1)).ShouldNotBeNull();
        stopped.ChartingRefusal(review.AddHours(-1)).ShouldBeNull();
        stopped.InForce(review.AddHours(-1)).ShouldBeTrue();
    }

    [Fact]
    public void A_patients_requests_cover_an_antibiotic_when_one_is_approved_and_in_force_or_one_waits_inside_its_24_hours()
    {
        string? Refusal(DateTimeOffset at, params AntimicrobialApproval[] requests) =>
            AntimicrobialStewardship.PatientRefusal(requests, AwareGroup.Watch, "Inj. Meropenem 1 g", at);

        Refusal(Prescribed).ShouldNotBeNull().ShouldContain("no stewardship approval", Case.Insensitive, "no request at all: a pharmacy line or a dose with no order");
        Refusal(Prescribed.AddHours(6), WardMeropenem()).ShouldBeNull("a pending one still inside its first 24 hours");
        Refusal(Prescribed.AddHours(25), WardMeropenem()).ShouldNotBeNull().ShouldContain("more than 24 hours");

        var approved = WardMeropenem();
        approved.Decide(true, 5, null, Steward, "Dr. Lakshmi", Prescribed.AddHours(30)).IsSuccess.ShouldBeTrue();
        Refusal(Prescribed.AddDays(3), approved).ShouldBeNull("approved");
        Refusal(Prescribed.AddDays(40), approved).ShouldNotBeNull().ShouldContain("they are over", Case.Sensitive, "the days approved are over, and it says so");

        var rejected = WardMeropenem();
        rejected.Decide(false, null, "Use ceftriaxone", Steward, "Dr. Lakshmi", Prescribed.AddHours(2)).IsSuccess.ShouldBeTrue();
        Refusal(Prescribed.AddHours(3), rejected).ShouldNotBeNull().ShouldContain("Use ceftriaxone");
        Refusal(Prescribed.AddHours(3), rejected, approved).ShouldBeNull("another request of the patient for it is approved");

        // A withdrawn request covers nothing, and the reason is the latest live request's.
        var withdrawn = WardMeropenem(at: Prescribed.AddHours(1));
        withdrawn.Withdraw("Order stopped", Prescribed.AddHours(2)).ShouldBeTrue();
        Refusal(Prescribed.AddHours(3), withdrawn).ShouldNotBeNull().ShouldContain("no stewardship approval");
        Refusal(Prescribed.AddHours(3), rejected, withdrawn).ShouldNotBeNull().ShouldContain("Use ceftriaxone");
        var reordered = WardMeropenem(at: Prescribed.AddDays(2));
        Refusal(Prescribed.AddDays(3).AddHours(1), rejected, reordered).ShouldNotBeNull().ShouldContain("more than 24 hours", Case.Sensitive, "the latest request is the one that waits");
    }

    [Fact]
    public void A_request_is_late_from_its_own_time_not_from_a_window_carried_over_from_another()
    {
        var own = Prescribed.AddHours(20);

        // Its window carried over from a request 20 hours older ends 4 hours after it; the team decides 10 hours after it.
        var carried = AntimicrobialApproval.ForWardOrder(Order(own), Aware.Find("Meropenem")!, new FirstDoseCarry(Prescribed.AddHours(24), false));
        carried.Decide(true, 5, null, Steward, "Dr. Lakshmi", own.AddHours(10)).IsSuccess.ShouldBeTrue();
        carried.DecidedLate(own.AddDays(2)).ShouldBeFalse("decided within 24 hours of its own request, though after the carried deadline");

        var waiting = WardMeropenem();
        waiting.DecidedLate(Prescribed.AddHours(23)).ShouldBeFalse();
        waiting.DecidedLate(Prescribed.AddHours(25)).ShouldBeTrue("still waiting past its 24 hours");

        var stoppedEarly = WardMeropenem();
        stoppedEarly.Withdraw("Order stopped", Prescribed.AddHours(5)).ShouldBeTrue();
        stoppedEarly.DecidedLate(Prescribed.AddDays(3)).ShouldBeFalse("withdrawn before its 24 hours were over");
        var stoppedLate = WardMeropenem();
        stoppedLate.Withdraw("Order stopped", Prescribed.AddHours(30)).ShouldBeTrue();
        stoppedLate.DecidedLate(Prescribed.AddDays(3)).ShouldBeTrue("undecided when its 24 hours were over");
    }

    [Fact]
    public void An_issue_is_matched_on_the_drug_masters_generic_name_else_the_items_name_and_only_a_restricted_antibiotic_counts()
    {
        var byGeneric = new WardIssueItem(Guid.NewGuid(), "Merocef 1 g (brand)", "Meropenem");
        var byName = new WardIssueItem(Guid.NewGuid(), "Inj. Piperacillin + Tazobactam 4.5 g", null);
        var access = new WardIssueItem(Guid.NewGuid(), "Cap. Amoxicillin 500 mg", "Amoxicillin");
        var other = new WardIssueItem(Guid.NewGuid(), "Tab. Paracetamol 650 mg", "Paracetamol");

        var restricted = AntimicrobialStewardship.RestrictedItems([byGeneric, byName, access, other], []);

        restricted.Select(r => (r.Item.ItemId, r.Antimicrobial.Name)).ShouldBe([(byGeneric.ItemId, "Meropenem"), (byName.ItemId, "Piperacillin–tazobactam")]);
        AntimicrobialStewardship.RestrictedItems([access], ["amoxicillin"]).Single().Antimicrobial.Name.ShouldBe("Amoxicillin", "the hospital's own additions count");
    }

    private static WardAntimicrobialOrder Order(DateTimeOffset at, Guid? admissionId = null) => new(
        Guid.NewGuid(), Guid.NewGuid(), admissionId ?? Stay, Guid.CreateVersion7(), null, "Inj. Meropenem 1 g", "Meropenem", "1 g", "IV", 7, Prescriber, "Dr. Rao", at);

    /// <summary>A ward order's request for meropenem, in <see cref="Stay"/> unless another admission is named, raised at <see cref="Prescribed"/> unless another time is.</summary>
    private static AntimicrobialApproval WardMeropenem(Guid? admissionId = null, DateTimeOffset? at = null) =>
        AntimicrobialApproval.ForWardOrder(Order(at ?? Prescribed, admissionId), Aware.Find("Meropenem")!);

    private static AntimicrobialApproval Meropenem() => new()
    {
        DrugName = "Meropenem 1 g Injection",
        Antimicrobial = "Meropenem",
        Group = AwareGroup.Watch,
        PrescribedByUserId = Prescriber,
        PrescribedByName = "Dr. Rao",
        PrescribedAt = Prescribed,
    };
}
