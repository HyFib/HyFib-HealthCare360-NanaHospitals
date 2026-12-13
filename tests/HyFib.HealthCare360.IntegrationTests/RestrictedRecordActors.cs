using System.Net;
using System.Text;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The users a test of the restricted-record rule (EHR-07) sends to a restricted (VIP) patient's record, and what it checks.
/// One holds a department's permissions and may break the glass, but may not open a restricted record: refused (403
/// <c>patient.restricted</c>) with nothing of the patient's changed, and let through once they break the glass. Another
/// holds the same permissions and may open restricted records (<c>patients.restricted.read</c>), and is let through. Each
/// is a new account with a role of its own, so a department role's default grants do not decide the test. Each is used as
/// it was made, signed in from the test's own address (<see cref="HospitalServer.CreateStaffAccountAsync"/>): the two take
/// four of the ten sign-in attempts an address has a minute, and a test's witnesses and other sign-ins share the rest. A
/// sign-in past the tenth waits for the next minute, but a witness's confirmation past it is refused.
/// </summary>
internal static class RestrictedRecordActors
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A new account whose role holds <paramref name="permissions"/> and may break the glass, but may not open a restricted record.</summary>
    public static Task<ApiClient> WhoMayNotOpenAsync(HospitalServer server, string work, params string[] permissions) =>
        AccountAsync(server, work, [.. permissions, PatientsPermissions.BreakGlass]);

    /// <summary>A new account whose role holds <paramref name="permissions"/> and may open restricted records.</summary>
    public static Task<ApiClient> WhoMayOpenAsync(HospitalServer server, string work, params string[] permissions) =>
        AccountAsync(server, work, [.. permissions, PatientsPermissions.ReadRestricted]);

    /// <summary>Breaks the glass on the patient's record, as a clinician does in an emergency, with a written reason.</summary>
    public static Task<BreakGlassGrant> BreakGlassAsync(ApiClient user, Guid patientId) =>
        user.PostAsync<BreakGlassGrant>($"/api/v1/patients/{patientId}/break-glass", new BreakGlassRequest("The patient cannot wait for the restricted team (test)"));

    /// <summary>Asserts that the request is refused as a restricted record's: 403 <c>patient.restricted</c>.</summary>
    public static async Task ShouldBeRefusedAsync(ApiClient user, HttpMethod method, string path, object? body = null)
    {
        var refused = await ClinicalRecordTestData.RefusalAsync(user, method, path, body);
        (refused.Status, refused.Code).ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"), $"{method} {path} on a restricted patient's record");
    }

    /// <summary>
    /// Approving <paramref name="asked"/>, a change to the restricted (VIP) patient's record asked for while the record was
    /// open to the one who asked, as <paramref name="approver"/>, who holds the permission to approve it but may not open
    /// the record: refused (403 <c>patient.restricted</c>), with the request left waiting for one who may and nothing of the
    /// patient's changed. Once the approver breaks the glass, their approval makes the change. The request as approved.
    /// </summary>
    public static async Task<ApprovalRequestDto> ApprovedOnceTheGlassIsBrokenAsync(HospitalServer server, ApiClient approver, ApprovalRequestDto asked, Guid patientId)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var before = await FootprintAsync(server, patientId);
        await ShouldBeRefusedAsync(approver, HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve", new ApproveRequest(null, asked.Version));
        var waiting = await approver.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        (waiting.Status, waiting.CanDecide).ShouldBe((ApprovalStatus.Pending, true), $"{asked.Kind}: a refusal about the approver leaves the request waiting for one who may open the record");
        (await FootprintAsync(server, patientId)).ShouldBe(before, $"{asked.Kind}: a refused approval changes nothing of the patient's");

        await BreakGlassAsync(approver, patientId);
        return await MakerChecker.ApproveAsync(approver, waiting);
    }

    /// <summary>
    /// What the patient's records hold, to tell whether a refused request changed any: for each record of a module that
    /// carries the patient's id (and the registration), how many rows there are and each one's row version (PostgreSQL's
    /// <c>xmin</c>, which any change moves). The audit trail and other platform records are not the patient's records.
    /// </summary>
    public static async Task<string> FootprintAsync(HospitalServer server, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var tables = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entity in db.Model.GetEntityTypes().Where(e => !e.IsOwned() && e.GetTableName() is not null))
        {
            var isPatient = entity.ClrType == typeof(Patient);
            if (!isPatient && (entity.FindProperty("PatientId") is null
                || entity.ClrType.Assembly.GetName().Name?.StartsWith("HyFib.HealthCare360.Modules.", StringComparison.Ordinal) != true))
            {
                continue;
            }

            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            var column = entity.FindProperty(isPatient ? "Id" : "PatientId")!.GetColumnName(table)!;
            tables.Add($"{(entity.GetSchema() is { } schema ? $"\"{schema}\"." : string.Empty)}\"{entity.GetTableName()}\"\t{column}");
        }

        var footprint = new StringBuilder();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(Ct);
        foreach (var entry in tables)
        {
            var (table, column) = (entry.Split('\t')[0], entry.Split('\t')[1]);
            await using var command = new NpgsqlCommand(
                $"SELECT count(*)::text || ':' || coalesce(string_agg(xmin::text, ',' ORDER BY xmin::text), '') FROM {table} WHERE \"{column}\" = @patient", connection);
            command.Parameters.AddWithValue("patient", patientId);
            footprint.Append(table).Append('=').Append(await command.ExecuteScalarAsync(Ct)).Append('\n');
        }

        return footprint.ToString();
    }

    private static async Task<ApiClient> AccountAsync(HospitalServer server, string work, IReadOnlyList<string> permissions)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var role = await server.CreateRoleAsync(await server.SignInAsync(HospitalServer.Users.Admin),
            new SaveRoleRequest($"IT {work} {suffix}", $"{work} (restricted-record tests)", permissions, Version: null));
        return await server.CreateStaffAccountAsync("it-rr-" + suffix, role.Name);
    }
}
