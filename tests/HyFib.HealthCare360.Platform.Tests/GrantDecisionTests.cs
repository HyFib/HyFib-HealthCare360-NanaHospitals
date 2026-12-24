using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>
/// Who gives access, and who approves what waits: the rules, row by row. An administrator who may approve a grant gives it
/// alone, except to themselves (<see cref="GrantApprovals.DecideAccess"/>). What such an administrator does not give, and a
/// change to an account (<see cref="GrantApprovals.Decide"/>), waits for anyone else who may approve it; with nobody else,
/// access given to oneself is refused, a hospital that has never had two people who may approve grants (setting up) gives
/// it at once, and once it has had two only a Super Administrator gives it alone (break-glass). The integration tests drive
/// the same rules over the API, where the seeded hospital always has two approvers; the rows they cannot reach are here.
/// </summary>
public sealed class GrantDecisionTests
{
    private static readonly Guid Maker = Guid.Parse("0f000000-0000-0000-0000-00000000000a");
    private static readonly Guid Other = Guid.Parse("0f000000-0000-0000-0000-00000000000b");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void An_administrator_who_may_approve_a_grant_gives_it_alone(bool latched, bool makerHoldsAll)
    {
        GrantApprovals.DecideAccess([Maker], Maker, self: false, latched, makerHoldsAll).Value.ShouldBe(GrantDecision.GiveByAdministrator);
        GrantApprovals.DecideAccess([Maker, Other], Maker, self: false, latched, makerHoldsAll).Value
            .ShouldBe(GrantDecision.GiveByAdministrator, "another who may approve it is not asked");
        GrantApprovals.DecideAccess([Maker, Other], Maker, self: false, latched, makerHoldsAll, cannotApprove: [Other]).Value
            .ShouldBe(GrantDecision.GiveByAdministrator, "nor is one whose own access it is");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void An_administrator_does_not_give_themselves_access_alone(bool latched, bool makerHoldsAll)
    {
        GrantApprovals.DecideAccess([Maker, Other], Maker, self: true, latched, makerHoldsAll).Value.ShouldBe(GrantDecision.Ask);
        GrantApprovals.DecideAccess([Maker], Maker, self: true, latched, makerHoldsAll).Error!.Code.ShouldBe(GrantApprovals.SelfGrantCode);
    }

    [Fact]
    public void Someone_who_may_not_approve_a_grant_does_not_give_it_alone()
    {
        GrantApprovals.DecideAccess([Other], Maker, self: false, latched: true, makerHoldsAll: false).Value.ShouldBe(GrantDecision.Ask);
        GrantApprovals.DecideAccess([], Maker, self: false, latched: true, makerHoldsAll: false).Error!.Code.ShouldBe(GrantApprovals.NoSecondApproverCode);
        GrantApprovals.DecideAccess([Other], Maker, self: false, latched: true, makerHoldsAll: false, cannotApprove: [Other]).Error!.Code
            .ShouldBe(GrantApprovals.ConflictedApproverCode);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void Anyone_else_who_may_approve_it_is_asked(bool self, bool latched, bool makerHoldsAll)
    {
        GrantApprovals.Decide([Other], Maker, self, latched, makerHoldsAll).Value.ShouldBe(GrantDecision.Ask);
        GrantApprovals.Decide([Maker, Other], Maker, self, latched, makerHoldsAll).Value.ShouldBe(GrantDecision.Ask, "the maker is one of them, and another");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Nobody_gives_themselves_access_that_nobody_else_may_approve(bool latched, bool makerHoldsAll)
    {
        foreach (Guid[] mayApprove in new[] { new[] { Maker }, Array.Empty<Guid>() })
        {
            var refused = GrantApprovals.Decide(mayApprove, Maker, self: true, latched, makerHoldsAll);
            (refused.Error!.Code, refused.Error.Type).ShouldBe((GrantApprovals.SelfGrantCode, ErrorType.BusinessRule),
                "not while setting up, and not a Super Administrator either");
        }
    }

    [Fact]
    public void A_hospital_that_never_had_two_people_to_approve_grants_gives_them_at_once()
    {
        GrantApprovals.Decide([Maker], Maker, self: false, latched: false, makerHoldsAll: false).Value.ShouldBe(GrantDecision.GiveBeforeSecondApprover);
        GrantApprovals.Decide([], Maker, self: false, latched: false, makerHoldsAll: true).Value.ShouldBe(GrantDecision.GiveBeforeSecondApprover);
    }

    [Fact]
    public void Once_it_has_had_two_only_a_Super_Administrator_gives_access_alone()
    {
        GrantApprovals.Decide([Maker], Maker, self: false, latched: true, makerHoldsAll: true).Value.ShouldBe(GrantDecision.GiveBreakGlass);

        var refused = GrantApprovals.Decide([Maker], Maker, self: false, latched: true, makerHoldsAll: false);
        (refused.Error!.Code, refused.Error.Type).ShouldBe((GrantApprovals.NoSecondApproverCode, ErrorType.BusinessRule));
        GrantApprovals.Decide([], Maker, self: false, latched: true, makerHoldsAll: false).Error!.Code.ShouldBe(GrantApprovals.NoSecondApproverCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_grant_only_those_it_gives_access_to_could_approve_is_refused_at_once_never_given_alone(bool latched, bool makerHoldsAll)
    {
        // The other approver is the account it changes, or holds the role it changes: approving it would be refused, so it
        // would wait for nobody. It is refused at once, and not given alone either, not even as a break-glass.
        var refused = GrantApprovals.Decide([Maker, Other], Maker, self: false, latched, makerHoldsAll, cannotApprove: [Other]);
        (refused.Error!.Code, refused.Error.Type).ShouldBe((GrantApprovals.ConflictedApproverCode, ErrorType.BusinessRule));
        refused.Error.Message.ShouldContain(PlatformPermissions.GrantsApprove);
        GrantApprovals.Decide([Other], Maker, self: false, latched, makerHoldsAll, cannotApprove: [Other]).Error!.Code
            .ShouldBe(GrantApprovals.ConflictedApproverCode, "the maker need not be an approver");

        // Given to oneself, it is still access given to oneself.
        GrantApprovals.Decide([Maker, Other], Maker, self: true, latched, makerHoldsAll, cannotApprove: [Other]).Error!.Code
            .ShouldBe(GrantApprovals.SelfGrantCode);
    }

    [Fact]
    public void A_grant_still_waits_for_anyone_else_who_may_approve_it()
    {
        var third = Guid.Parse("0f000000-0000-0000-0000-00000000000c");
        GrantApprovals.Decide([Maker, Other, third], Maker, self: false, latched: true, makerHoldsAll: false, cannotApprove: [Other]).Value
            .ShouldBe(GrantDecision.Ask, "a third approver may decide it");
        GrantApprovals.Decide([Maker, Other], Maker, self: false, latched: true, makerHoldsAll: false, cannotApprove: [Maker]).Value
            .ShouldBe(GrantDecision.Ask, "only those it gives access to are passed over");
        GrantApprovals.Decide([Maker, Other], Maker, self: false, latched: true, makerHoldsAll: false, cannotApprove: []).Value.ShouldBe(GrantDecision.Ask);
    }

    [Fact]
    public void A_request_names_who_may_approve_it_and_when_they_last_signed_in()
    {
        var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var text = GrantApprovals.WhoMayApprove(
            [("Super Administrator", "admin", null), ("Kavya R", "kavya", now.AddDays(-2)), ("Arun S", "arun", now.AddDays(-40))], now);
        text.ShouldBe("Kavya R (kavya), last signed in 18 Dec 2026; Arun S (arun), last signed in 10 Nov 2026; Super Administrator (admin), never signed in",
            "the most recently signed in first");
        text.ShouldNotContain("None of them");

        GrantApprovals.WhoMayApprove([("Super Administrator", "admin", null), ("Arun S", "arun", now.AddDays(-31))], now)
            .ShouldContain("None of them has signed in during the last 30 days");
        GrantApprovals.WhoMayApprove([], now).ShouldContain(PlatformPermissions.GrantsApprove);

        var many = Enumerable.Range(1, GrantApprovals.ApproversNamed + 3).Select(i => ($"Admin {i}", $"admin{i}", (DateTimeOffset?)now.AddHours(-i))).ToList();
        GrantApprovals.WhoMayApprove(many, now).ShouldEndWith("; and 3 more");
    }

    [Fact]
    public void Approvers_hold_the_permission_to_approve_grants_and_every_administrative_permission_given()
    {
        var superAdmin = Guid.Parse("0f000000-0000-0000-0000-000000000001");
        var hospitalAdmin = Guid.Parse("0f000000-0000-0000-0000-000000000002");
        var auditor = Guid.Parse("0f000000-0000-0000-0000-000000000003");
        (Guid, string)[] holdings =
        [
            (superAdmin, PermissionRegistry.Wildcard),
            (hospitalAdmin, PlatformPermissions.GrantsApprove),
            (hospitalAdmin, PlatformPermissions.AuditRead),
            (hospitalAdmin, PlatformPermissions.UsersManage),
            (auditor, PlatformPermissions.AuditRead),
        ];

        GrantApprovals.Approvers(holdings, []).ShouldBe([superAdmin, hospitalAdmin], ignoreOrder: true,
            "nothing administrative given: whoever may approve grants");
        GrantApprovals.Approvers(holdings, [PlatformPermissions.AuditRead]).ShouldBe([superAdmin, hospitalAdmin], ignoreOrder: true,
            "the auditor holds it but may not approve grants");
        GrantApprovals.Approvers(holdings, [PlatformPermissions.AuditRead, PlatformPermissions.BackupsManage]).ShouldBe([superAdmin],
            "only all-access holds every one of them");
        GrantApprovals.Approvers([], [PlatformPermissions.AuditRead]).ShouldBeEmpty();
    }

    [Fact]
    public void System_health_tells_of_a_break_glass_and_of_one_approver_left_once_there_were_two()
    {
        GrantApprovals.Warnings(breakGlass: 0, latched: false, approvers: 1).ShouldBeEmpty("a hospital setting up has one");
        GrantApprovals.Warnings(breakGlass: 0, latched: true, approvers: 2).ShouldBeEmpty();

        var alone = GrantApprovals.Warnings(breakGlass: 0, latched: true, approvers: 1).ShouldHaveSingleItem();
        (alone.Code, alone.Severity).ShouldBe((GrantApprovals.OneApproverCode, "warning"));
        alone.Message.ShouldContain(PlatformPermissions.GrantsApprove);
        GrantApprovals.Warnings(breakGlass: 0, latched: true, approvers: 0).ShouldHaveSingleItem().Code.ShouldBe(GrantApprovals.OneApproverCode);

        // A single break-glass grant is enough to tell.
        var breakGlass = GrantApprovals.Warnings(breakGlass: 1, latched: false, approvers: 0).ShouldHaveSingleItem();
        (breakGlass.Code, breakGlass.Severity).ShouldBe((GrantApprovals.AloneAction, "critical"), "critical, so IT on-call is told");
        breakGlass.Message.ShouldContain("1 time(s)");
        GrantApprovals.Warnings(breakGlass: 2, latched: false, approvers: 0).ShouldHaveSingleItem().Message.ShouldContain("2 time(s)");
    }

    [Fact]
    public void System_health_tells_when_fewer_than_two_approvers_signed_in_lately()
    {
        GrantApprovals.Warnings(breakGlass: 0, latched: true, approvers: 3, signedInLately: 2).ShouldBeEmpty();
        GrantApprovals.Warnings(breakGlass: 0, latched: false, approvers: 3, signedInLately: 0).ShouldBeEmpty("a hospital setting up gives grants at once");

        var away = GrantApprovals.Warnings(breakGlass: 0, latched: true, approvers: 2, signedInLately: 1).ShouldHaveSingleItem();
        (away.Code, away.Severity).ShouldBe((GrantApprovals.ApproversAwayCode, "warning"));
        away.Message.ShouldContain("only 1 of them signed in during the last 30 days");

        GrantApprovals.Warnings(breakGlass: 0, latched: true, approvers: 1, signedInLately: 0).ShouldHaveSingleItem().Code
            .ShouldBe(GrantApprovals.OneApproverCode, "one approver left says so, and nothing more");
    }
}
