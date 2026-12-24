using System.Net;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Who gives access, over the real API and database. A hospital administrator or a Super Administrator gives it alone: what
/// widens someone's access (roles or facilities added to a user, a new user's included, permissions added to a role, a role
/// turned back on) is given at once, audited, and takes out of the queue what already waited for the same user or role. It
/// still waits for a second administrator who may approve grants when they give it to themselves, and when the one giving it
/// manages users or roles without the permission to approve grants (<see cref="HospitalServer.Users.AccessClerk"/>). What
/// narrows access is done at once. Nobody approves their own request, nor access given to themselves, and an
/// administrative permission is approved only by someone who holds it. A change to an account with nobody else to approve it
/// is a Super Administrator's break-glass, made at once, audited as critical and shown on a live server's System health. What
/// is approved works at once for someone already signed in, and gives nothing to someone who left while it waited. The
/// rule's rows the seeded hospital (which always has two approvers) cannot reach are unit-tested (GrantDecisionTests).
/// </summary>
public sealed class GrantApprovalTests(HospitalServer server)
{
    private const string UsersPath = "/api/v1/admin/users";
    private const string RolesPath = "/api/v1/admin/roles";
    private const string TheatresPath = "/api/v1/ot/theatres"; // ot.read
    private const string BloodUnitsPath = "/api/v1/blood-bank/units"; // bloodbank.read, which nurses hold

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_administrator_who_may_approve_grants_gives_users_and_roles_access_at_once_with_nobody_else_asked()
    {
        foreach (var userName in new[] { HospitalServer.Users.HospitalAdmin, HospitalServer.Users.Admin })
        {
            var admin = await server.SignInAsync(userName);
            var (frontOffice, nurse) = (await RoleIdAsync(admin, SystemRoles.FrontOffice), await RoleIdAsync(admin, SystemRoles.Nurse));
            var facility = await FacilityAsync(admin);

            // A new user has their role and facility at once, and the audit trail says who gave them alone, and why.
            var created = await admin.PostAsync<TemporaryPasswordResponse>(UsersPath, NewUser(frontOffice, facility));
            created.ApprovalId.ShouldBeNull();
            var user = await admin.GetAsync<UserDetail>($"{UsersPath}/{created.UserId}");
            (user.RoleIds.Single(), user.FacilityIds.Single(), user.PendingGrant).ShouldBe((frontOffice, facility, null));
            (await AuditCountAsync(GrantApprovals.AloneAction, user.Id, AuditSeverity.Warning)).ShouldBe(1, "not a break-glass");
            (await AuditDetailsAsync(GrantApprovals.AloneAction, user.Id)).ShouldNotBeNull().ShouldContain("Joins the hospital.");

            // So does a user given another role, and one brought back.
            await SavedAtOnceAsync(admin, $"{UsersPath}/{user.Id}", Update(user, [frontOffice, nurse]));
            user = await admin.GetAsync<UserDetail>($"{UsersPath}/{user.Id}");
            user.RoleIds.ShouldBe([frontOffice, nurse], ignoreOrder: true);
            await SavedAtOnceAsync(admin, $"{UsersPath}/{user.Id}", Update(user, user.RoleIds) with { IsActive = false });
            user = await admin.GetAsync<UserDetail>($"{UsersPath}/{user.Id}");
            await SavedAtOnceAsync(admin, $"{UsersPath}/{user.Id}", Update(user, user.RoleIds) with { IsActive = true });
            (await admin.GetAsync<UserDetail>($"{UsersPath}/{user.Id}")).IsActive.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task What_waited_before_is_given_when_an_administrator_saves_the_user_even_the_one_who_asked()
    {
        // Asked for by the hospital administrator before administrators gave access alone, as at Nana Hospitals: it waited for
        // someone else, and they could not approve it themselves.
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (frontOffice, doctor) = (await RoleIdAsync(clerk, SystemRoles.FrontOffice), await RoleIdAsync(clerk, SystemRoles.Doctor));
        var created = await server.CreateUserAsync(clerk, NewUser(frontOffice, await FacilityAsync(clerk)));
        var path = $"{UsersPath}/{created.UserId}";
        var user = await clerk.GetAsync<UserDetail>(path);
        using (var asking = await clerk.SendRawAsync(HttpMethod.Put, path, Update(user, [frontOffice, doctor])))
        {
            asking.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        var waiting = await hospitalAdmin.GetAsync<UserDetail>(path);
        var approval = waiting.PendingGrant.ShouldNotBeNull().ApprovalId;
        await AskedByAsync(approval, HospitalServer.Users.HospitalAdmin);
        var request = await hospitalAdmin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approval}");
        using (var own = await hospitalAdmin.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{approval}/approve", new ApproveRequest(null, request.Version)))
        {
            own.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "nobody approves their own request, now as before");
        }

        // Saved without the role that waits (its box unticked), nothing is given and it waits still.
        await SavedAtOnceAsync(hospitalAdmin, path, Update(waiting, [frontOffice]));
        waiting = await hospitalAdmin.GetAsync<UserDetail>(path);
        (waiting.RoleIds.Single(), waiting.PendingGrant?.ApprovalId).ShouldBe((frontOffice, (Guid?)approval));

        // Saved as the form shows it, what waits ticked, it is given at once, and the request leaves the queue saying so.
        await SavedAtOnceAsync(hospitalAdmin, path, Update(waiting, [frontOffice, doctor]));
        var given = await hospitalAdmin.GetAsync<UserDetail>(path);
        given.RoleIds.ShouldBe([frontOffice, doctor], ignoreOrder: true);
        given.PendingGrant.ShouldBeNull();
        var closed = await hospitalAdmin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approval}");
        (closed.Status, closed.CanDecide, closed.CanWithdraw).ShouldBe((ApprovalStatus.Withdrawn, false, false));
        closed.Outcome.ShouldNotBeNull().ShouldContain("while it waited");
        (await AuditCountAsync(GrantApprovals.OvertakenAction, approval)).ShouldBe(1);
    }

    [Fact]
    public async Task What_waited_for_a_role_is_given_when_an_administrator_saves_it_or_turns_it_on()
    {
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var role = await server.CreateRoleAsync(clerk, new SaveRoleRequest("IT waiting desk " + Suffix(), "Reads masters", [PlatformPermissions.MastersRead], Version: null));
        var path = $"{RolesPath}/{role.Id}";
        using (var asking = await clerk.SendRawAsync(HttpMethod.Put, path,
                   new SaveRoleRequest(role.Name, role.Description, [PlatformPermissions.MastersRead, "ot.read"], role.Version)))
        {
            asking.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        var waiting = await admin.GetAsync<RoleDetail>(path);
        var permissions = waiting.PendingGrant.ShouldNotBeNull().ApprovalId;
        await SavedAtOnceAsync(admin, path, new SaveRoleRequest(role.Name, role.Description, [PlatformPermissions.MastersRead, "ot.read"], waiting.Version));
        var given = await admin.GetAsync<RoleDetail>(path);
        given.Permissions.ShouldBe([PlatformPermissions.MastersRead, "ot.read"]);
        given.PendingGrant.ShouldBeNull();
        (await clerk.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{permissions}")).Status.ShouldBe(ApprovalStatus.Withdrawn);

        // Turned off, and asked to be turned back on by someone who may not approve grants: an administrator just turns it on.
        await SavedAtOnceAsync(admin, $"{path}/active", new SetRoleActiveRequest(false, given.Version, "Paused."));
        var off = await clerk.GetAsync<RoleDetail>(path);
        using (var on = await clerk.SendRawAsync(HttpMethod.Put, $"{path}/active", new SetRoleActiveRequest(true, off.Version, "Resumed.")))
        {
            on.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        var activation = (await admin.GetAsync<RoleDetail>(path)).PendingActivation.ShouldNotBeNull().ApprovalId;
        await SavedAtOnceAsync(admin, $"{path}/active", new SetRoleActiveRequest(true, off.Version, "Resumed."));
        var back = await admin.GetAsync<RoleDetail>(path);
        (back.IsActive, back.PendingActivation).ShouldBe((true, null));
        (await clerk.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{activation}")).Status.ShouldBe(ApprovalStatus.Withdrawn);
    }

    [Fact]
    public async Task A_new_users_roles_given_by_someone_who_may_not_approve_grants_wait_for_an_administrator()
    {
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var frontOffice = await RoleIdAsync(clerk, SystemRoles.FrontOffice);
        var facility = await FacilityAsync(clerk);

        // The request names only the approvers who signed in last (GrantApprovals.ApproversNamed of them), and the run's
        // other tests sign in more administrators than that, each once: the Super Administrator is made the latest.
        await SignedInNowAsync(HospitalServer.Users.Admin);
        var created = await clerk.PostAsync<TemporaryPasswordResponse>(UsersPath, NewUser(frontOffice, facility));
        var approval = created.ApprovalId.ShouldNotBeNull("a new user's roles are access given");

        var waiting = await clerk.GetAsync<UserDetail>($"{UsersPath}/{created.UserId}");
        waiting.RoleIds.ShouldBeEmpty();
        waiting.FacilityIds.ShouldBeEmpty();
        var pending = waiting.PendingGrant.ShouldNotBeNull();
        (pending.ApprovalId, pending.RoleIds.Single(), pending.FacilityIds.Single(), pending.Activate).ShouldBe((approval, frontOffice, facility, false));

        // Neither the one who asked nor someone who may not approve grants can approve it.
        var request = await clerk.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approval}");
        (request.Kind, request.CanDecide).ShouldBe((GrantApprovals.UserGrantKind, false));

        // The request names who may approve it, the Super Administrator among them, and never the one who asked.
        var who = request.Details.Single(d => d.Label == GrantApprovals.WhoMayApproveLabel).Value;
        who.ShouldContain($"({HospitalServer.Users.Admin})");
        who.ShouldNotContain($"({HospitalServer.Users.AccessClerk})");
        using (var own = await clerk.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{approval}/approve", new ApproveRequest(null, request.Version)))
        {
            own.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        using (var notPermitted = await doctor.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{approval}/approve", new ApproveRequest(null, request.Version)))
        {
            notPermitted.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // The Super Administrator approves it: the roles and facilities are given, and nothing waits any more.
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var approved = await admin.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{approval}/approve", new ApproveRequest("Joins the front office.", request.Version));
        approved.Status.ShouldBe(ApprovalStatus.Approved);
        var given = await clerk.GetAsync<UserDetail>($"{UsersPath}/{created.UserId}");
        given.RoleIds.ShouldBe([frontOffice]);
        given.FacilityIds.ShouldBe([facility]);
        given.PendingGrant.ShouldBeNull();
        (await AuditCountAsync("user.access_granted", created.UserId)).ShouldBe(1);
    }

    [Fact]
    public async Task Taking_a_role_away_is_done_at_once_while_adding_one_waits_and_is_asked_for_once()
    {
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var (frontOffice, nurse, billing) = (
            await RoleIdAsync(clerk, SystemRoles.FrontOffice), await RoleIdAsync(clerk, SystemRoles.Nurse), await RoleIdAsync(clerk, SystemRoles.Billing));
        var created = await server.CreateUserAsync(clerk, NewUser(frontOffice, await FacilityAsync(clerk)));
        var user = await clerk.GetAsync<UserDetail>($"{UsersPath}/{created.UserId}");

        // To the wards: the front office role goes at once, the nurse role waits.
        using (var moved = await clerk.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{user.Id}", Update(user, [nurse])))
        {
            moved.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        var moving = await clerk.GetAsync<UserDetail>($"{UsersPath}/{user.Id}");
        moving.RoleIds.ShouldBeEmpty("the front office role is taken away at once");
        var pending = moving.PendingGrant.ShouldNotBeNull();
        pending.RoleIds.ShouldBe([nurse]);

        // Saved again as the form shows it, nothing is asked for twice; another role while one grant waits is refused.
        using (var again = await clerk.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{user.Id}", Update(moving, [nurse])))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var still = await clerk.GetAsync<UserDetail>($"{UsersPath}/{user.Id}");
        using (var more = await clerk.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{user.Id}", Update(still, [nurse, billing])))
        {
            more.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await more.Content.ReadAsStringAsync(Ct)).ShouldContain("approval.already_requested");
        }

        await server.ApproveGrantAsync(pending.ApprovalId);
        var nurseNow = await clerk.GetAsync<UserDetail>($"{UsersPath}/{user.Id}");
        nurseNow.RoleIds.ShouldBe([nurse]);
        nurseNow.PendingGrant.ShouldBeNull();
    }

    [Fact]
    public async Task Nobody_approves_access_given_to_themselves()
    {
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var accountant = await RoleIdAsync(hospitalAdmin, SystemRoles.Accountant);
        var me = await hospitalAdmin.GetAsync<UserDetail>($"{UsersPath}/{(await FindUserAsync(hospitalAdmin, HospitalServer.Users.HospitalAdmin)).Id}");

        // The hospital administrator gives themselves a role: it waits for someone else, here the Super Administrator.
        using (var mine = await hospitalAdmin.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{me.Id}", Update(me, [.. me.RoleIds, accountant])))
        {
            mine.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(mine, HttpMethod.Put, $"{UsersPath}/{me.Id}");
            await hospitalAdmin.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/withdraw", new WithdrawApprovalRequest(asked.Version));
        }

        // The same, asked for by the Super Administrator before administrators gave access alone: the hospital administrator,
        // who may approve grants, may not approve this one. It stays waiting for someone else.
        var current = await hospitalAdmin.GetAsync<UserDetail>($"{UsersPath}/{me.Id}");
        using var given = await hospitalAdmin.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{me.Id}", Update(current, [.. current.RoleIds, accountant]));
        given.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var asking = await ApiClient.ReadAsync<ApprovalRequestDto>(given, HttpMethod.Put, $"{UsersPath}/{me.Id}");
        await AskedByAsync(asking.Id, HospitalServer.Users.Admin);
        var request = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asking.Id}");
        try
        {
            using var own = await hospitalAdmin.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{request.Id}/approve", new ApproveRequest(null, request.Version));
            own.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await own.Content.ReadAsStringAsync(Ct)).ShouldContain("access.self_grant");
            (await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{request.Id}")).Status.ShouldBe(ApprovalStatus.Pending);
            (await admin.GetAsync<UserDetail>($"{UsersPath}/{me.Id}")).RoleIds.ShouldNotContain(accountant);
        }
        finally
        {
            var left = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{request.Id}");
            await admin.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{request.Id}/withdraw", new WithdrawApprovalRequest(left.Version));
        }
    }

    [Fact]
    public async Task Nobody_approves_permissions_added_to_a_role_they_hold()
    {
        // The hospital administrator holds a role of the hospital's own besides their own. The Super Administrator, who does not
        // hold it, may approve what is added to it, so the grant has someone to wait for (with nobody but the role's holders to
        // approve it, it is refused at once: GrantDecisionTests).
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var desk = await server.CreateRoleAsync(admin, new SaveRoleRequest(
            "IT held desk " + Suffix(), "Reads masters", [PlatformPermissions.MastersRead], Version: null));
        var me = (await FindUserAsync(hospitalAdmin, HospitalServer.Users.HospitalAdmin)).Id;
        var mine = await hospitalAdmin.GetAsync<UserDetail>($"{UsersPath}/{me}");
        await server.UpdateAndApproveAsync(hospitalAdmin, $"{UsersPath}/{me}", Update(mine, [.. mine.RoleIds, desk.Id]));
        try
        {
            // Someone who may not approve grants adds a permission to it. The hospital administrator may approve grants, but
            // approving this one would give it to themselves: refused, it waits for someone else, and the role is unchanged.
            // It names who may approve it: not the hospital administrator, who holds the role.
            var shown = await admin.GetAsync<RoleDetail>($"{RolesPath}/{desk.Id}");
            using var added = await clerk.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{desk.Id}",
                new SaveRoleRequest(desk.Name, desk.Description, [PlatformPermissions.MastersRead, "ot.read"], shown.Version));
            added.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(added, HttpMethod.Put, $"{RolesPath}/{desk.Id}");
            asked.Details.Single(d => d.Label == GrantApprovals.WhoMayApproveLabel).Value.ShouldNotContain($"({HospitalServer.Users.HospitalAdmin})");
            using (var own = await hospitalAdmin.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            {
                own.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
                (await own.Content.ReadAsStringAsync(Ct)).ShouldContain(GrantApprovals.SelfGrantCode);
            }

            (await admin.GetAsync<RoleDetail>($"{RolesPath}/{desk.Id}")).Permissions.ShouldBe([PlatformPermissions.MastersRead]);
            var left = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
            left.Status.ShouldBe(ApprovalStatus.Pending);
            await clerk.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/withdraw", new WithdrawApprovalRequest(left.Version));
        }
        finally
        {
            // The hospital administrator's roles as they were: taking one away is done at once.
            var now = await hospitalAdmin.GetAsync<UserDetail>($"{UsersPath}/{me}");
            using var restored = await hospitalAdmin.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{me}", Update(now, [.. now.RoleIds.Where(r => r != desk.Id)]));
            restored.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task An_approver_gives_only_what_they_could_give_themselves()
    {
        // Someone who may approve grants and holds nothing else administrative; and someone who manages users and roles, and
        // reads the audit trail, but approves no grants, so what they give waits.
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var approvers = await server.CreateRoleAsync(admin, new SaveRoleRequest(
            "IT grant approvers " + Suffix(), "Approves grants", [PlatformPermissions.GrantsApprove], Version: null));
        var approverName = "it-grant-approver-" + Suffix();
        await server.CreateStaffAccountAsync(approverName, approvers.Name);
        var (approver, _) = await server.SignInNewSessionAsync(approverName);
        try
        {
            // Nothing administrative: they approve it, and it is given.
            var nurse = await RoleIdAsync(clerk, SystemRoles.Nurse);
            var created = await clerk.PostAsync<TemporaryPasswordResponse>(UsersPath, NewUser(nurse, await FacilityAsync(clerk)));
            var request = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{created.ApprovalId}");
            (await approver.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{request.Id}/approve", new ApproveRequest(null, request.Version)))
                .Status.ShouldBe(ApprovalStatus.Approved);

            // Reading the audit trail, added to a role or given with one: they do not hold it, so they may not give it.
            var desk = await server.CreateRoleAsync(admin, new SaveRoleRequest(
                "IT audit desk " + Suffix(), "Reads masters", [PlatformPermissions.MastersRead], Version: null));
            using (var added = await clerk.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{desk.Id}", new SaveRoleRequest(
                       desk.Name, desk.Description, [PlatformPermissions.MastersRead, PlatformPermissions.AuditRead], desk.Version)))
            {
                await RefusedAsync(approver, clerk, await ApiClient.ReadAsync<ApprovalRequestDto>(added, HttpMethod.Put, $"{RolesPath}/{desk.Id}"));
            }

            var auditors = await server.CreateRoleAsync(admin, new SaveRoleRequest(
                "IT auditors " + Suffix(), "Read the audit trail", [PlatformPermissions.AuditRead], Version: null));
            var user = await clerk.GetAsync<UserDetail>($"{UsersPath}/{created.UserId}");
            using (var given = await clerk.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{user.Id}", Update(user, [nurse, auditors.Id])))
            {
                await RefusedAsync(approver, clerk, await ApiClient.ReadAsync<ApprovalRequestDto>(given, HttpMethod.Put, $"{UsersPath}/{user.Id}"));
            }

            // Nor do they give anything to someone they may not manage: a quality manager reads the audit trail, which they do not.
            var accountant = await RoleIdAsync(admin, SystemRoles.Accountant);
            var qualityName = "it-grant-quality-" + Suffix();
            await server.CreateStaffAccountAsync(qualityName, SystemRoles.QualityManager);
            var target = await clerk.GetAsync<UserDetail>($"{UsersPath}/{(await FindUserAsync(clerk, qualityName)).Id}");
            using (var toQuality = await clerk.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{target.Id}", Update(target, [.. target.RoleIds, accountant])))
            {
                await RefusedAsync(approver, clerk, await ApiClient.ReadAsync<ApprovalRequestDto>(toQuality, HttpMethod.Put, $"{UsersPath}/{target.Id}"));
            }

            (await admin.GetAsync<UserDetail>($"{UsersPath}/{user.Id}")).RoleIds.ShouldBe([nurse]);
            (await admin.GetAsync<UserDetail>($"{UsersPath}/{target.Id}")).RoleIds.ShouldNotContain(accountant);
            (await admin.GetAsync<RoleDetail>($"{RolesPath}/{desk.Id}")).Permissions.ShouldBe([PlatformPermissions.MastersRead]);
        }
        finally
        {
            // Leaving is done at once.
            var them = await hospitalAdmin.GetAsync<UserDetail>($"{UsersPath}/{(await FindUserAsync(hospitalAdmin, approverName)).Id}");
            using var left = await hospitalAdmin.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{them.Id}", Update(them, them.RoleIds) with { IsActive = false });
            left.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task Permissions_taken_from_a_role_go_at_once_and_those_added_by_someone_who_may_not_approve_grants_wait()
    {
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var role = await server.CreateRoleAsync(clerk, new SaveRoleRequest(
            "IT records desk " + Suffix(), "Reads masters and files", [PlatformPermissions.MastersRead, PlatformPermissions.FilesRead], Version: null));
        role.Permissions.ShouldBe([PlatformPermissions.FilesRead, PlatformPermissions.MastersRead]);

        // Reading the audit trail is administrative: the hospital administrator holds it, so may approve it.
        using (var changed = await clerk.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{role.Id}", new SaveRoleRequest(
                   role.Name, role.Description, [PlatformPermissions.MastersRead, PlatformPermissions.AuditRead], role.Version)))
        {
            changed.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        var waiting = await clerk.GetAsync<RoleDetail>($"{RolesPath}/{role.Id}");
        waiting.Permissions.ShouldBe([PlatformPermissions.MastersRead], "the files permission is taken away at once");
        waiting.PendingGrant.ShouldNotBeNull().Permissions.ShouldBe([PlatformPermissions.AuditRead]);
        await server.ApproveGrantAsync(waiting.PendingGrant.ApprovalId);
        (await clerk.GetAsync<RoleDetail>($"{RolesPath}/{role.Id}")).Permissions.ShouldBe([PlatformPermissions.AuditRead, PlatformPermissions.MastersRead]);
        (await AuditCountAsync("role.permissions_granted", role.Id)).ShouldBe(2, "its first permissions and the one added, each approved");
    }

    [Fact]
    public async Task Someone_who_leaves_while_their_access_waits_is_given_nothing_when_it_is_approved()
    {
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var frontOffice = await RoleIdAsync(clerk, SystemRoles.FrontOffice);
        var created = await clerk.PostAsync<TemporaryPasswordResponse>(UsersPath, NewUser(frontOffice, await FacilityAsync(clerk)));
        var approval = created.ApprovalId.ShouldNotBeNull();

        // They leave before anyone decides it: deactivating is done at once, and what waits is not asked for again.
        var user = await clerk.GetAsync<UserDetail>($"{UsersPath}/{created.UserId}");
        using (var left = await clerk.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{user.Id}", Update(user, [frontOffice]) with { IsActive = false }))
        {
            left.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var request = await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approval}");
        using (var approved = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{approval}/approve", new ApproveRequest(null, request.Version)))
        {
            approved.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await approved.Content.ReadAsStringAsync(Ct)).ShouldContain("access.user_inactive");
        }

        (await admin.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approval}")).Status.ShouldBe(ApprovalStatus.Failed);
        var after = await admin.GetAsync<UserDetail>($"{UsersPath}/{user.Id}");
        (after.IsActive, after.RoleIds.Count, after.FacilityIds.Count).ShouldBe((false, 0, 0));
    }

    [Fact]
    public async Task Access_given_works_at_once_for_someone_already_signed_in()
    {
        // Someone at a desk of the hospital's own, signed in all the while: the server holds their permissions for a while.
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var clerk = await server.SignInAsync(HospitalServer.Users.AccessClerk);
        var desk = await server.CreateRoleAsync(admin, new SaveRoleRequest("IT theatre desk " + Suffix(), "Reads masters", [PlatformPermissions.MastersRead], Version: null));
        var userName = "it-grant-live-" + Suffix();
        await server.CreateStaffAccountAsync(userName, desk.Name);
        var (member, _) = await server.SignInNewSessionAsync(userName);

        // A permission added to their role works the moment it is approved, not a few minutes later.
        await ShowsAsync(member, TheatresPath, HttpStatusCode.Forbidden);
        using (var asked = await clerk.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{desk.Id}", new SaveRoleRequest(
                   desk.Name, desk.Description, [PlatformPermissions.MastersRead, "ot.read"], desk.Version)))
        {
            asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            await ShowsAsync(member, TheatresPath, HttpStatusCode.Forbidden, "not while it waits");
            await server.ApproveGrantAsync((await ApiClient.ReadAsync<ApprovalRequestDto>(asked, HttpMethod.Put, $"{RolesPath}/{desk.Id}")).Id);
        }

        await ShowsAsync(member, TheatresPath, HttpStatusCode.OK, "the permissions the server held for the role's holders are forgotten once it is given");

        // So does a role given to them.
        await ShowsAsync(member, BloodUnitsPath, HttpStatusCode.Forbidden);
        var user = await clerk.GetAsync<UserDetail>($"{UsersPath}/{(await FindUserAsync(clerk, userName)).Id}");
        using (var asked = await clerk.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{user.Id}",
                   Update(user, [.. user.RoleIds, await RoleIdAsync(clerk, SystemRoles.Nurse)])))
        {
            asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            await ShowsAsync(member, BloodUnitsPath, HttpStatusCode.Forbidden, "not while it waits");
            await server.ApproveGrantAsync((await ApiClient.ReadAsync<ApprovalRequestDto>(asked, HttpMethod.Put, $"{UsersPath}/{user.Id}")).Id);
        }

        await ShowsAsync(member, BloodUnitsPath, HttpStatusCode.OK, "the permissions the server held for them are forgotten once it is given");
    }

    [Fact]
    public async Task That_the_hospital_has_had_two_approvers_is_kept_in_the_audit_trail_through_a_restart()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        await server.CreateRoleAsync(admin, new SaveRoleRequest("IT latch desk " + Suffix(), "Reads masters", [PlatformPermissions.MastersRead], Version: null));
        (await LatchCountAsync()).ShouldBe(1, "two people may approve grants here");

        // A restart forgets what the server held in memory; the audit trail does not.
        server.Services.GetRequiredService<GrantLatch>().IsSet = false;
        await server.CreateRoleAsync(admin, new SaveRoleRequest("IT latch desk " + Suffix(), "Reads masters", [PlatformPermissions.MastersRead], Version: null));
        (await LatchCountAsync()).ShouldBe(1, "written once, the first time; read back after a restart");
    }

    [Fact]
    public async Task A_change_to_an_account_nobody_else_may_approve_is_a_Super_Administrators_break_glass_shown_on_System_health()
    {
        // Backups are the Super Administrator's alone: they give them alone, as they give any access, which is no break-glass.
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var role = await admin.PostAsync<RoleDetail>(RolesPath, new SaveRoleRequest(
            "IT backup runners " + Suffix(), "Runs the backups", [PlatformPermissions.BackupsManage], Version: null));
        role.Permissions.ShouldBe([PlatformPermissions.BackupsManage], "given at once");
        role.PendingGrant.ShouldBeNull();
        (await AuditAsync(GrantApprovals.AloneAction, role.Id)).ShouldBe(AuditSeverity.Warning);

        // An account that runs the backups: another's contact details wait for a second administrator, and nobody else holds
        // what this account does to approve the change.
        var runner = await admin.PostAsync<TemporaryPasswordResponse>(UsersPath, NewUser(role.Id, await FacilityAsync(admin)));
        var account = await admin.GetAsync<UserDetail>($"{UsersPath}/{runner.UserId}");
        using (var changed = await admin.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{account.Id}",
                   Update(account, account.RoleIds) with { Email = $"it-backups-{Suffix()}@example.test" }))
        {
            changed.StatusCode.ShouldBe(HttpStatusCode.NoContent, "made at once, as a break-glass");
        }

        (await AuditCountAsync(GrantApprovals.AloneAction, account.Id, AuditSeverity.Critical)).ShouldBe(1);

        // It gives others access, never oneself: nobody else may approve the role for the Super Administrator.
        var me = await admin.GetAsync<UserDetail>($"{UsersPath}/{(await FindUserAsync(admin, HospitalServer.Users.Admin)).Id}");
        using (var mine = await admin.SendRawAsync(HttpMethod.Put, $"{UsersPath}/{me.Id}", Update(me, [.. me.RoleIds, role.Id])))
        {
            mine.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await mine.Content.ReadAsStringAsync(Ct)).ShouldContain(GrantApprovals.SelfGrantCode);
        }

        // A training server shows nothing; a live one, a critical warning, so IT on-call is told.
        (await admin.GetAsync<SystemHealthReport>("/api/v1/admin/system/health")).Warnings.ShouldNotContain(w => w.Code == "access.granted_alone");
        using (server.AsLiveServer())
        {
            var warning = (await admin.GetAsync<SystemHealthReport>("/api/v1/admin/system/health")).Warnings.Single(w => w.Code == "access.granted_alone");
            warning.Severity.ShouldBe("critical");
        }
    }

    private static CreateUserRequest NewUser(Guid roleId, Guid facilityId) =>
        new("it-grant-" + Suffix(), "Grant Test", Email: null, Phone: null, [roleId], [facilityId], facilityId, PractitionerId: null, TemporaryPassword: null,
            Reason: "Joins the hospital.");

    private static UpdateUserRequest Update(UserDetail user, IReadOnlyList<Guid> roleIds) =>
        new(user.DisplayName, user.Email, user.Phone, roleIds, user.FacilityIds, user.DefaultFacilityId, user.PractitionerId, user.IsActive, user.Version);

    private static async Task<Guid> RoleIdAsync(ApiClient admin, string role) =>
        (await admin.GetAsync<List<RoleListItem>>(RolesPath)).Single(r => r.Name == role).Id;

    private static async Task<Guid> FacilityAsync(ApiClient admin) =>
        (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("No facility.");

    private static async Task<UserListItem> FindUserAsync(ApiClient admin, string userName) =>
        (await admin.GetAsync<PagedResult<UserListItem>>($"{UsersPath}?search={userName}")).Items.Single(u => u.UserName == userName);

    /// <summary>The account's last sign-in is now, by the server's clock, as if it had just signed in.</summary>
    private async Task SignedInNowAsync(string userName)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var updated = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<User>().IgnoreQueryFilters()
            .Where(u => u.UserName == userName)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.LastLoginAt, now), Ct);
        updated.ShouldBe(1);
    }

    private async Task<int> AuditCountAsync(string action, Guid entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var id = entityId.ToString();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().CountAsync(e => e.Action == action && e.EntityId == id, Ct);
    }

    private async Task<int> AuditCountAsync(string action, Guid entityId, AuditSeverity severity)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var id = entityId.ToString();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>()
            .CountAsync(e => e.Action == action && e.EntityId == id && e.Severity == severity, Ct);
    }

    private async Task<string?> AuditDetailsAsync(string action, Guid entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var id = entityId.ToString();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>()
            .Where(e => e.Action == action && e.EntityId == id).Select(e => e.Details).SingleAsync(Ct);
    }

    /// <summary>The request, as if this account had asked for it: one from before administrators gave access alone.</summary>
    private async Task AskedByAsync(Guid approvalId, string userName)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var maker = await db.Set<User>().Where(u => u.UserName == userName).Select(u => u.Id).SingleAsync(Ct);
        var updated = await db.Set<ApprovalRequest>().IgnoreQueryFilters()
            .Where(r => r.Id == approvalId)
            .ExecuteUpdateAsync(r => r.SetProperty(x => x.RequestedBy, maker), Ct);
        updated.ShouldBe(1);
    }

    /// <summary>The save is made at once (204), not asked for (202).</summary>
    private static async Task SavedAtOnceAsync(ApiClient admin, string path, object body)
    {
        using var saved = await admin.SendRawAsync(HttpMethod.Put, path, body);
        saved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await saved.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>
    /// <paramref name="approver"/> may not approve <paramref name="asked"/>: refused, it still waits, and the one who asked
    /// withdraws it.
    /// </summary>
    private static async Task RefusedAsync(ApiClient approver, ApiClient asker, ApprovalRequestDto asked)
    {
        using (var approved = await approver.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
        {
            approved.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await approved.Content.ReadAsStringAsync(Ct));
        }

        var still = await asker.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        still.Status.ShouldBe(ApprovalStatus.Pending);
        await asker.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}/withdraw", new WithdrawApprovalRequest(still.Version));
    }

    private static async Task ShowsAsync(ApiClient client, string path, HttpStatusCode expected, string? because = null)
    {
        using var response = await client.SendRawAsync(HttpMethod.Get, path);
        response.StatusCode.ShouldBe(expected, because);
    }

    private async Task<int> LatchCountAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().CountAsync(e => e.Action == GrantApprovals.LatchAction, Ct);
    }

    private async Task<AuditSeverity> AuditAsync(string action, Guid entityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var id = entityId.ToString();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>()
            .Where(e => e.Action == action && e.EntityId == id).Select(e => e.Severity).SingleAsync(Ct);
    }

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];
}
