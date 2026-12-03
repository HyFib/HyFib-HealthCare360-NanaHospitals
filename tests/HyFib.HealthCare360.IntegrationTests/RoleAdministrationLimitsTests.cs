using System.Net;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What a role editor (admin.roles.manage) may take away (review of 2 December 2026, ID-3). Nobody takes an administrative
/// permission from those who hold it through a role unless they hold it too, by turning the role off or by taking the
/// permission from it, as nobody gives one they do not hold: a role editor could otherwise leave the hospital with nobody
/// who may manage the server or approve grants.
/// </summary>
public sealed class RoleAdministrationLimitsTests(HospitalServer server)
{
    private const string RolesPath = "/api/v1/admin/roles";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_role_editor_takes_away_only_the_administrative_permissions_they_hold_themselves()
    {
        var admin = await server.SignInAsync(Users.Admin);
        var editorRole = await server.CreateRoleAsync(admin, new SaveRoleRequest(
            "IT role editors " + Suffix(), "Edits roles (tests)", [PlatformPermissions.RolesManage, PlatformPermissions.UsersRead], Version: null));
        var editor = await SignInWithRoleAsync("it-role-editor-" + Suffix(), editorRole.Id);

        // A role that lets its holders manage the server, which the editor may not.
        var guarded = await server.CreateRoleAsync(admin, new SaveRoleRequest(
            "IT server managers " + Suffix(), "Manage the server (tests)", [PlatformPermissions.SystemManage], Version: null));
        guarded = await admin.GetAsync<RoleDetail>($"{RolesPath}/{guarded.Id}");
        guarded.Permissions.ShouldBe([PlatformPermissions.SystemManage]);

        using (var off = await editor.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{guarded.Id}/active", new SetRoleActiveRequest(false, guarded.Version, "Not needed")))
        {
            off.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "turning the role off would take admin.system.manage from its holders");
            var body = await off.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("role.more_privileged");
            body.ShouldContain(PlatformPermissions.SystemManage);
        }

        using (var stripped = await editor.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{guarded.Id}",
                   new SaveRoleRequest(guarded.Name, guarded.Description, [], guarded.Version)))
        {
            stripped.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "taking the permission from the role takes it from its holders");
            (await stripped.Content.ReadAsStringAsync(Ct)).ShouldContain("role.more_privileged");
        }

        var unchanged = await admin.GetAsync<RoleDetail>($"{RolesPath}/{guarded.Id}");
        (unchanged.IsActive, unchanged.Permissions.Count).ShouldBe((true, 1), "nothing was taken");

        // A role of clinical permissions is the editor's to turn off, and one who holds the permission may take it away.
        var theatre = await server.CreateRoleAsync(admin, new SaveRoleRequest("IT theatre readers " + Suffix(), "Reads the theatre list (tests)", ["ot.read"], Version: null));
        theatre = await admin.GetAsync<RoleDetail>($"{RolesPath}/{theatre.Id}");
        using (var off = await editor.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{theatre.Id}/active", new SetRoleActiveRequest(false, theatre.Version, "Not needed")))
        {
            off.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using (var stripped = await admin.SendRawAsync(HttpMethod.Put, $"{RolesPath}/{guarded.Id}", new SaveRoleRequest(guarded.Name, guarded.Description, [], unchanged.Version)))
        {
            stripped.StatusCode.ShouldBe(HttpStatusCode.NoContent, "the Super Administrator holds it");
        }
    }

    /// <summary>
    /// A member of staff holding only <paramref name="roleId"/>, signed in. Made in the database: the hospital administrator,
    /// who makes the tests' other accounts, may not give a role with administrative permissions they do not hold.
    /// </summary>
    private async Task<ApiClient> SignInWithRoleAsync(string userName, Guid roleId)
    {
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var user = new User
            {
                UserName = userName,
                NormalizedUserName = User.Normalize(userName),
                DisplayName = "IT role editor",
                Type = UserType.Staff,
                PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHashing>().Hash(server.Password),
                AllFacilities = true,
                DefaultFacilityId = await db.Set<Facility>().OrderBy(f => f.CreatedAt).Select(f => f.Id).FirstAsync(Ct),
            };
            user.Roles.Add(new UserRole { UserId = user.Id, RoleId = roleId });
            db.Add(user);
            await db.SaveChangesAsync(Ct);
        }

        return await server.SignInAsync(userName);
    }

    private static string Suffix() => Guid.NewGuid().ToString("N")[..8];
}
