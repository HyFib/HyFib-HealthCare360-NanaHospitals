using System.Net;
using HyFib.HealthCare360.Platform.Identity;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The name of a deleted role may be given to a new one (review of 2 December 2026, ID-9). A deleted role is kept, deleted,
/// for its history, and its name stayed taken for good: the names are unique among the roles in use only.
/// </summary>
public sealed class DeletedRoleNameTests(HospitalServer server)
{
    private const string RolesPath = "/api/v1/admin/roles";

    [Fact]
    public async Task The_name_of_a_deleted_role_may_be_given_to_a_new_one()
    {
        var admin = await server.SignInAsync(Users.Admin);
        var name = "IT reused name " + Guid.NewGuid().ToString("N")[..8];
        var first = await server.CreateRoleAsync(admin, new SaveRoleRequest(name, "The first (tests)", ["ot.read"], Version: null));
        using (var deleted = await admin.SendRawAsync(HttpMethod.Delete, $"{RolesPath}/{first.Id}"))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var second = await server.CreateRoleAsync(admin, new SaveRoleRequest(name, "The second (tests)", ["ot.read"], Version: null));
        second.Id.ShouldNotBe(first.Id);
        (await admin.GetAsync<List<RoleListItem>>(RolesPath)).Where(r => r.Name == name).Select(r => r.Id).ShouldBe([second.Id]);

        // Two roles in use still never share a name.
        using var twin = await admin.SendRawAsync(HttpMethod.Post, RolesPath, new SaveRoleRequest(name, "A third (tests)", ["ot.read"], Version: null));
        twin.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }
}
