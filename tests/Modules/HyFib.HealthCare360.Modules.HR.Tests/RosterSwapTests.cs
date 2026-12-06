using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using ApprovalStatus = HyFib.HealthCare360.Platform.Approvals.ApprovalStatus;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// A swap or change request (ROS-06) stands where its own state and its approval put it, and lapses when its day passes
/// undecided; what staff send is checked before anything is read.
/// </summary>
public sealed class RosterSwapTests
{
    private static readonly DateOnly Today = new(2026, 12, 5);

    [Fact]
    public void A_swap_waits_for_the_colleague_until_its_day_passes()
    {
        RosterSwapService.StatusOf(RosterSwapStatus.AwaitingColleague, Today, null, false, Today).ShouldBe(RosterSwapStatus.AwaitingColleague);
        RosterSwapService.StatusOf(RosterSwapStatus.AwaitingColleague, Today.AddDays(-1), null, false, Today).ShouldBe(RosterSwapStatus.Lapsed);
    }

    [Theory]
    [InlineData(ApprovalStatus.Pending, RosterSwapStatus.AwaitingApproval)]
    [InlineData(ApprovalStatus.Approved, RosterSwapStatus.Approved)]
    [InlineData(ApprovalStatus.Rejected, RosterSwapStatus.Rejected)]
    [InlineData(ApprovalStatus.Withdrawn, RosterSwapStatus.Cancelled)]
    [InlineData(ApprovalStatus.Failed, RosterSwapStatus.Lapsed)]
    public void Once_with_HR_a_request_follows_its_approval(ApprovalStatus approval, RosterSwapStatus expected)
    {
        RosterSwapService.StatusOf(RosterSwapStatus.AwaitingApproval, Today.AddDays(2), approval, false, Today).ShouldBe(expected);
    }

    [Fact]
    public void A_request_HR_did_not_decide_in_time_lapses()
    {
        RosterSwapService.StatusOf(RosterSwapStatus.AwaitingApproval, Today.AddDays(2), ApprovalStatus.Pending, approvalExpired: true, Today).ShouldBe(RosterSwapStatus.Lapsed);
        RosterSwapService.StatusOf(RosterSwapStatus.AwaitingApproval, Today.AddDays(-1), ApprovalStatus.Pending, false, Today).ShouldBe(RosterSwapStatus.Lapsed);
    }

    [Theory]
    [InlineData(RosterSwapStatus.Declined)]
    [InlineData(RosterSwapStatus.Approved)]
    [InlineData(RosterSwapStatus.Cancelled)]
    public void An_answered_request_stays_answered(RosterSwapStatus stored)
    {
        RosterSwapService.StatusOf(stored, Today.AddDays(-3), ApprovalStatus.Pending, true, Today).ShouldBe(stored);
    }

    [Fact]
    public void A_swap_names_the_colleagues_duty_and_no_shift()
    {
        var validator = new CreateRosterSwapRequestValidator();
        const string Reason = "Family function that evening";

        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Swap, Guid.NewGuid(), Guid.NewGuid(), null, false, Reason)).IsValid.ShouldBeTrue();
        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Swap, Guid.NewGuid(), null, null, false, Reason)).IsValid.ShouldBeFalse();
        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Swap, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), false, Reason)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_change_names_a_shift_or_a_week_off_and_no_colleague()
    {
        var validator = new CreateRosterSwapRequestValidator();
        const string Reason = "Exam on the morning of that day";

        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Change, Guid.NewGuid(), null, Guid.NewGuid(), false, Reason)).IsValid.ShouldBeTrue();
        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Change, Guid.NewGuid(), null, null, true, Reason)).IsValid.ShouldBeTrue();
        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Change, Guid.NewGuid(), null, null, false, Reason)).IsValid.ShouldBeFalse();
        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Change, Guid.NewGuid(), null, Guid.NewGuid(), true, Reason)).IsValid.ShouldBeFalse();
        validator.Validate(new CreateRosterSwapRequest(RosterSwapKind.Change, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), false, Reason)).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData("Too short", false)]
    [InlineData("Family function that evening", true)]
    [InlineData("Family\u0007 function that evening", false)]
    public void A_request_gives_its_reason(string reason, bool valid)
    {
        new CreateRosterSwapRequestValidator().Validate(new CreateRosterSwapRequest(RosterSwapKind.Change, Guid.NewGuid(), null, null, true, reason)).IsValid.ShouldBe(valid);
    }

    [Fact]
    public void An_answer_names_the_version_it_answers()
    {
        var validator = new RespondRosterSwapRequestValidator();

        validator.Validate(new RespondRosterSwapRequest(3, "Happy to help")).IsValid.ShouldBeTrue();
        validator.Validate(new RespondRosterSwapRequest(0)).IsValid.ShouldBeFalse();
    }
}
