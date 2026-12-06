using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// Overtime applied for and approved twice: the state machine, and every separation-of-duties refusal. Each is checked by user id,
/// so a person with both approval permissions (the hospital administrator) is still one person.
/// </summary>
public sealed class OvertimeRequestTests
{
    private static readonly Guid Facility = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();
    private static readonly Guid EmployeeUser = Guid.NewGuid();
    private static readonly Guid Requester = Guid.NewGuid();
    private static readonly Guid OperationsManager = Guid.NewGuid();
    private static readonly Guid HrOfficer = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 24);
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 6, 0, 0, TimeSpan.Zero);

    private static Result<OvertimeRequest> Raise(
        DateOnly? workDate = null,
        TimeOnly? start = null,
        TimeOnly? end = null,
        OvertimeLocation location = OvertimeLocation.OnPremises,
        string? place = null,
        string reason = "Emergency theatre case ran long",
        Guid? by = null,
        OvertimeTerms? terms = null) =>
        OvertimeRequest.Raise(Facility, EmployeeId, workDate ?? Today.AddDays(-1), start ?? new TimeOnly(18, 0), end ?? new TimeOnly(21, 0),
            OvertimeCategory.Emergency, location, place, reason, by ?? Requester, "Requester", onBehalf: (by ?? Requester) != EmployeeUser, terms ?? OvertimeTerms.Default, Today, Now);

    private static OvertimeRequest Pending() => Raise().Value;

    private static OvertimeRequest AtHr()
    {
        var request = Pending();
        request.ApproveByOperations(OperationsManager, "Ops", null, EmployeeUser, Now).IsSuccess.ShouldBeTrue();
        return request;
    }

    // ---- Raising -------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_request_starts_waiting_for_operations_with_its_minutes_worked_out()
    {
        var request = Raise().Value;

        request.Status.ShouldBe(OvertimeStatus.PendingOperations);
        request.Minutes.ShouldBe(180);
        request.RequestedByUserId.ShouldBe(Requester);
        request.FacilityId.ShouldBe(Facility);
        request.StartsAt.ShouldBe(new DateTime(2026, 11, 23, 18, 0, 0));
        request.EndsAt.ShouldBe(new DateTime(2026, 11, 23, 21, 0, 0));
    }

    [Fact]
    public void Overtime_that_ends_at_or_before_its_start_ends_the_next_day()
    {
        var request = Raise(start: new TimeOnly(22, 0), end: new TimeOnly(2, 0)).Value;

        request.Minutes.ShouldBe(240);
        request.EndsAt.ShouldBe(new DateTime(2026, 11, 24, 2, 0, 0));
        OvertimeRequest.MinutesBetween(new TimeOnly(23, 30), new TimeOnly(0, 30)).ShouldBe(60);
        OvertimeRequest.MinutesBetween(new TimeOnly(8, 0), new TimeOnly(8, 0)).ShouldBe(1440);
    }

    [Fact]
    public void Overtime_shorter_than_the_threshold_or_longer_than_sixteen_hours_is_refused()
    {
        Raise(start: new TimeOnly(18, 0), end: new TimeOnly(18, 20)).Error!.Code.ShouldBe("overtime.too_short");
        Raise(start: new TimeOnly(18, 0), end: new TimeOnly(18, 30)).IsSuccess.ShouldBeTrue();
        Raise(start: new TimeOnly(6, 0), end: new TimeOnly(22, 0)).IsSuccess.ShouldBeTrue();
        Raise(start: new TimeOnly(6, 0), end: new TimeOnly(22, 30)).Error!.Code.ShouldBe("overtime.too_long");
        Raise(start: new TimeOnly(6, 0), end: new TimeOnly(6, 0)).Error!.Code.ShouldBe("overtime.too_long");
    }

    [Fact]
    public void A_payment_block_longer_than_the_threshold_is_the_shortest_request()
    {
        var hourly = OvertimeTerms.Default with { BlockMinutes = 60 };

        Raise(end: new TimeOnly(18, 45), terms: hourly).Error!.Code.ShouldBe("overtime.too_short");
        Raise(end: new TimeOnly(19, 0), terms: hourly).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Overtime_is_applied_for_within_the_policys_days_of_the_day_worked()
    {
        Raise(workDate: Today.AddDays(-7)).IsSuccess.ShouldBeTrue();
        var late = Raise(workDate: Today.AddDays(-8));
        late.Error!.Code.ShouldBe("overtime.too_late");
        late.Error.Type.ShouldBe(ErrorType.BusinessRule);

        Raise(workDate: Today.AddDays(-20), terms: OvertimeTerms.Default with { ApplyWithinDays = 31 }).IsSuccess.ShouldBeTrue();
        Raise(workDate: Today.AddDays(-1), terms: OvertimeTerms.Default with { ApplyWithinDays = 0 }).Error!.Code.ShouldBe("overtime.too_late");
        Raise(workDate: Today, terms: OvertimeTerms.Default with { ApplyWithinDays = 0 }).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Overtime_is_applied_for_at_most_thirty_one_days_ahead()
    {
        Raise(workDate: Today.AddDays(31)).IsSuccess.ShouldBeTrue();
        Raise(workDate: Today.AddDays(32)).Error!.Code.ShouldBe("overtime.too_early");
    }

    [Fact]
    public void Overtime_away_from_the_hospital_says_where()
    {
        Raise(location: OvertimeLocation.OffPremises).Error!.Code.ShouldBe("overtime.place_required");
        Raise(location: OvertimeLocation.OffPremises, place: "  ").Error!.Code.ShouldBe("overtime.place_required");

        var camp = Raise(location: OvertimeLocation.OffPremises, place: " Village school camp ").Value;
        camp.Place.ShouldBe("Village school camp");

        Raise(place: "ignored when on the premises").Value.Place.ShouldBeNull();
    }

    [Fact]
    public void A_reason_of_at_least_ten_characters_is_needed()
    {
        Raise(reason: "too short").Error!.Fields!.ShouldContainKey("reason");
        Raise(reason: "          ").IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void A_request_on_behalf_remembers_it()
    {
        Raise(by: EmployeeUser).Value.RaisedOnBehalf.ShouldBeFalse();
        Raise().Value.RaisedOnBehalf.ShouldBeTrue();
    }

    // ---- The two approvals ---------------------------------------------------------------------------------------------

    [Fact]
    public void Operations_then_HR_approve_and_the_request_is_approved()
    {
        var request = Pending();

        request.ApproveByOperations(OperationsManager, "Ops", "  Needed  ", EmployeeUser, Now).IsSuccess.ShouldBeTrue();
        request.Status.ShouldBe(OvertimeStatus.PendingHr);
        request.OperationsApproverUserId.ShouldBe(OperationsManager);
        request.OperationsApproverName.ShouldBe("Ops");
        request.OperationsDecidedAt.ShouldBe(Now);
        request.OperationsNote.ShouldBe("Needed");

        request.ApproveByHr(HrOfficer, "Hr", null, EmployeeUser, Now.AddHours(1)).IsSuccess.ShouldBeTrue();
        request.Status.ShouldBe(OvertimeStatus.Approved);
        request.HrApproverUserId.ShouldBe(HrOfficer);
        request.HrDecidedAt.ShouldBe(Now.AddHours(1));
        request.HrNote.ShouldBeNull();
    }

    [Fact]
    public void HR_cannot_approve_before_operations_has()
    {
        var result = Pending().ApproveByHr(HrOfficer, "Hr", null, EmployeeUser, Now);

        result.Error!.Code.ShouldBe("overtime.not_pending");
        result.Error.Type.ShouldBe(ErrorType.BusinessRule);
    }

    [Fact]
    public void Operations_cannot_approve_again_once_it_is_at_HR()
    {
        AtHr().ApproveByOperations(Guid.NewGuid(), "Ops 2", null, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.not_pending");
    }

    [Fact]
    public void The_one_who_asked_for_the_overtime_approves_neither_stage()
    {
        var first = Pending().ApproveByOperations(Requester, "Requester", null, EmployeeUser, Now);
        first.Error!.Code.ShouldBe("overtime.self");
        first.Error.Type.ShouldBe(ErrorType.Forbidden);
        first.Error.Message.ShouldBe("You asked for this overtime, so someone else approves it.");

        var rejected = Pending().RejectByOperations(Requester, "Requester", "Not needed at all", EmployeeUser, Now);
        rejected.Error!.Code.ShouldBe("overtime.self");

        AtHr().ApproveByHr(Requester, "Requester", null, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.self");
        AtHr().RejectByHr(Requester, "Requester", "Not needed at all", EmployeeUser, Now).Error!.Code.ShouldBe("overtime.self");
    }

    [Fact]
    public void The_employee_approves_neither_stage_of_their_own_overtime()
    {
        var first = Pending().ApproveByOperations(EmployeeUser, "Employee", null, EmployeeUser, Now);
        first.Error!.Code.ShouldBe("overtime.own");
        first.Error.Type.ShouldBe(ErrorType.Forbidden);
        first.Error.Message.ShouldBe("Your own overtime is approved by others.");

        Pending().RejectByOperations(EmployeeUser, "Employee", "Not needed at all", EmployeeUser, Now).Error!.Code.ShouldBe("overtime.own");
        AtHr().ApproveByHr(EmployeeUser, "Employee", null, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.own");
        AtHr().RejectByHr(EmployeeUser, "Employee", "Not needed at all", EmployeeUser, Now).Error!.Code.ShouldBe("overtime.own");
    }

    [Fact]
    public void The_employee_who_asked_for_their_own_overtime_is_refused_as_the_requester()
    {
        var own = Raise(by: EmployeeUser).Value;

        own.ApproveByOperations(EmployeeUser, "Employee", null, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.self");
    }

    [Fact]
    public void An_employee_without_a_login_is_decided_by_anyone_but_the_requester()
    {
        Pending().ApproveByOperations(OperationsManager, "Ops", null, null, Now).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void The_operations_approver_does_not_approve_again_for_HR_even_holding_both_permissions()
    {
        var request = Pending();
        request.ApproveByOperations(OperationsManager, "Admin", null, EmployeeUser, Now).IsSuccess.ShouldBeTrue();

        var approve = request.ApproveByHr(OperationsManager, "Admin", null, EmployeeUser, Now);
        approve.Error!.Code.ShouldBe("overtime.same_approver");
        approve.Error.Type.ShouldBe(ErrorType.Forbidden);
        approve.Error.Message.ShouldBe("You approved this overtime for Operations, so a different person approves it for HR.");

        request.RejectByHr(OperationsManager, "Admin", "Changed my mind", EmployeeUser, Now).Error!.Code.ShouldBe("overtime.same_approver");
        request.Status.ShouldBe(OvertimeStatus.PendingHr);

        request.ApproveByHr(HrOfficer, "Hr", null, EmployeeUser, Now).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_refused_decision_changes_nothing()
    {
        var request = Pending();

        request.ApproveByOperations(Requester, "Requester", "note", EmployeeUser, Now).IsFailure.ShouldBeTrue();

        request.Status.ShouldBe(OvertimeStatus.PendingOperations);
        request.OperationsApproverUserId.ShouldBeNull();
        request.OperationsDecidedAt.ShouldBeNull();
        request.OperationsNote.ShouldBeNull();
    }

    // ---- Rejecting -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Operations_rejects_with_a_reason_and_the_stage_is_kept()
    {
        var request = Pending();

        request.RejectByOperations(OperationsManager, "Ops", "  The case was in hours  ", EmployeeUser, Now).IsSuccess.ShouldBeTrue();

        request.Status.ShouldBe(OvertimeStatus.Rejected);
        request.RejectedAtStage.ShouldBe(OvertimeStage.Operations);
        request.RejectionReason.ShouldBe("The case was in hours");
        request.OperationsApproverUserId.ShouldBe(OperationsManager);
        request.HrApproverUserId.ShouldBeNull();
    }

    [Fact]
    public void HR_rejects_with_a_reason_and_the_stage_is_kept()
    {
        var request = AtHr();

        request.RejectByHr(HrOfficer, "Hr", "Not covered by the policy", EmployeeUser, Now).IsSuccess.ShouldBeTrue();

        request.Status.ShouldBe(OvertimeStatus.Rejected);
        request.RejectedAtStage.ShouldBe(OvertimeStage.Hr);
        request.RejectionReason.ShouldBe("Not covered by the policy");
        request.HrApproverUserId.ShouldBe(HrOfficer);
    }

    [Fact]
    public void A_rejection_needs_a_reason_and_leaves_the_request_waiting_without_one()
    {
        var request = Pending();

        request.RejectByOperations(OperationsManager, "Ops", " ", EmployeeUser, Now).IsFailure.ShouldBeTrue();
        request.RejectByOperations(OperationsManager, "Ops", null, EmployeeUser, Now).IsFailure.ShouldBeTrue();

        request.Status.ShouldBe(OvertimeStatus.PendingOperations);
        AtHr().RejectByHr(HrOfficer, "Hr", "", EmployeeUser, Now).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void A_decided_request_is_not_decided_again()
    {
        var rejected = Pending();
        rejected.RejectByOperations(OperationsManager, "Ops", "Not needed at all", EmployeeUser, Now);
        rejected.ApproveByOperations(HrOfficer, "Hr", null, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.not_pending");

        var approved = AtHr();
        approved.ApproveByHr(HrOfficer, "Hr", null, EmployeeUser, Now);
        approved.RejectByHr(Guid.NewGuid(), "Other", "Too late for that", EmployeeUser, Now).Error!.Code.ShouldBe("overtime.not_pending");
    }

    // ---- Withdrawing ---------------------------------------------------------------------------------------------------

    [Fact]
    public void The_one_who_asked_withdraws_a_waiting_request_at_either_stage()
    {
        var first = Pending();
        first.Cancel(Requester, EmployeeUser, Now.AddMinutes(5)).IsSuccess.ShouldBeTrue();
        first.Status.ShouldBe(OvertimeStatus.Cancelled);
        first.CancelledAt.ShouldBe(Now.AddMinutes(5));
        first.CancelledByUserId.ShouldBe(Requester);

        var second = AtHr();
        second.Cancel(Requester, EmployeeUser, Now).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void The_employee_withdraws_a_request_asked_for_on_their_behalf()
    {
        var request = Pending();

        request.Cancel(EmployeeUser, EmployeeUser, Now).IsSuccess.ShouldBeTrue();

        request.CancelledByUserId.ShouldBe(EmployeeUser);
    }

    [Fact]
    public void Nobody_else_withdraws_a_request()
    {
        var result = Pending().Cancel(OperationsManager, EmployeeUser, Now);

        result.Error!.Code.ShouldBe("overtime.cancel_forbidden");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
    }

    [Fact]
    public void A_decided_request_is_not_withdrawn()
    {
        var approved = AtHr();
        approved.ApproveByHr(HrOfficer, "Hr", null, EmployeeUser, Now);
        approved.Cancel(Requester, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.not_pending");

        var cancelled = Pending();
        cancelled.Cancel(Requester, EmployeeUser, Now);
        cancelled.Cancel(Requester, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.not_pending");
        cancelled.ApproveByOperations(OperationsManager, "Ops", null, EmployeeUser, Now).Error!.Code.ShouldBe("overtime.not_pending");
    }

    // ---- Overlap -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Overlap_compares_the_actual_times_across_midnight()
    {
        var night = Raise(workDate: new DateOnly(2026, 11, 20), start: new TimeOnly(22, 0), end: new TimeOnly(2, 0)).Value;

        night.Overlaps(new DateTime(2026, 11, 21, 1, 0, 0), 60).ShouldBeTrue();
        night.Overlaps(new DateTime(2026, 11, 21, 2, 0, 0), 60).ShouldBeFalse();
        night.Overlaps(new DateTime(2026, 11, 20, 20, 0, 0), 120).ShouldBeFalse();
        night.Overlaps(new DateTime(2026, 11, 20, 20, 0, 0), 121).ShouldBeTrue();
        night.Overlaps(new DateTime(2026, 11, 20, 23, 0, 0), 30).ShouldBeTrue();
    }

    // ---- Reconciliation arithmetic -------------------------------------------------------------------------------------

    [Theory]
    [InlineData(100, 30, 90)]
    [InlineData(29, 30, 0)]
    [InlineData(60, 30, 60)]
    [InlineData(61, 15, 60)]
    [InlineData(-5, 30, 0)]
    public void Payable_overtime_is_floored_to_the_block(int minutes, int block, int expected)
    {
        OvertimeReconciliation.FloorToBlock(minutes, block).ShouldBe(expected);
    }

    [Fact]
    public void Payable_is_the_smaller_of_approved_and_evidenced_in_whole_blocks()
    {
        var short1 = OvertimeReconciliation.Reconcile(computed: true, evidencedMinutes: 100, approvedMinutes: 180, pendingMinutes: 0, blockMinutes: 30);
        short1.PayableMinutes.ShouldBe(90);
        short1.Exceptions.ShouldBe([OvertimeExceptionKind.ShortOfApproved]);

        var matched = OvertimeReconciliation.Reconcile(true, 120, 120, 0, 30);
        matched.PayableMinutes.ShouldBe(120);
        matched.Exceptions.ShouldBeEmpty();

        var approvedLess = OvertimeReconciliation.Reconcile(true, 180, 60, 0, 30);
        approvedLess.PayableMinutes.ShouldBe(60);
        approvedLess.Exceptions.ShouldBeEmpty();
    }

    [Fact]
    public void Evidence_with_no_request_is_unapproved_only_from_one_block()
    {
        OvertimeReconciliation.Reconcile(true, 45, 0, 0, 30).Exceptions.ShouldBe([OvertimeExceptionKind.Unapproved]);
        OvertimeReconciliation.Reconcile(true, 20, 0, 0, 30).Exceptions.ShouldBeEmpty();
        OvertimeReconciliation.Reconcile(true, 45, 0, 60, 30).Exceptions.ShouldBe([OvertimeExceptionKind.Pending]);
    }

    [Fact]
    public void Approved_overtime_the_reader_does_not_show_is_flagged_only_when_the_day_was_worked_out()
    {
        var none = OvertimeReconciliation.Reconcile(computed: true, evidencedMinutes: 0, approvedMinutes: 60, pendingMinutes: 0, blockMinutes: 30);
        none.Exceptions.ShouldBe([OvertimeExceptionKind.NoEvidence]);
        none.PayableMinutes.ShouldBe(0);

        OvertimeReconciliation.Reconcile(computed: false, 0, 60, 0, 30).Exceptions.ShouldBeEmpty();
    }

    [Fact]
    public void An_ot_in_never_closed_is_an_exception_to_correct_before_payroll()
    {
        // Approved 2 h, the reader shows an OT-In with no OT-Out: nothing proved until the return time is corrected.
        var unclosed = OvertimeReconciliation.Reconcile(computed: true, evidencedMinutes: 0, approvedMinutes: 120, pendingMinutes: 0, blockMinutes: 30, unclosed: true);

        unclosed.Exceptions.ShouldBe([OvertimeExceptionKind.Unclosed, OvertimeExceptionKind.NoEvidence]);
        unclosed.PayableMinutes.ShouldBe(0);
        OvertimeReconciliation.Reconcile(true, 0, 0, 0, 30, unclosed: true).Exceptions.ShouldBe([OvertimeExceptionKind.Unclosed]);
    }
}
