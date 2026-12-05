using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Employees;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the roster tests share: a department of the test's own, employees in it, the facility's seeded shifts, and periods on
/// days far ahead that no other test plans (another period met there moves the test on to other days).
/// </summary>
internal static class RosterSteps
{
    public const string Roster = "/api/v1/hr/roster";
    public const string Periods = "/api/v1/hr/roster/periods";

    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static DateOnly Today => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(India).DateTime);

    /// <summary>A clinical department only this test rosters.</summary>
    public static async Task<Guid> DepartmentAsync(HospitalServer server)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var code = "RS" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return (await admin.PostAsync<JsonElement>("/api/v1/masters/departments", new SaveDepartmentRequest(
            code, $"Roster ward {code}", DepartmentKind.Clinical, null, null, null, null, null, 900, true, null))).GetProperty("id").GetGuid();
    }

    /// <summary>An employee of the department, on the rolls since 1 December 2025.</summary>
    public static async Task<EmployeeCreated> EmployeeAsync(ApiClient hr, Guid? departmentId, string firstName, Guid? designationId = null, Guid? practitionerId = null) =>
        await hr.PostAsync<EmployeeCreated>($"{HrReviewSteps.Employees}/", HrReviewSteps.Employee("Roster") with
        {
            FirstName = firstName,
            DepartmentId = departmentId,
            DesignationId = designationId,
            PractitionerId = practitionerId,
        });

    public static async Task<Dictionary<string, ShiftDto>> ShiftsAsync(ApiClient hr) =>
        (await hr.GetAsync<List<ShiftDto>>("/api/v1/hr/shifts")).Where(s => s.IsActive).ToDictionary(s => s.Code);

    public static async Task<Dictionary<string, Guid>> DesignationsAsync(ApiClient hr) =>
        (await hr.GetAsync<List<JsonElement>>("/api/v1/hr/designations"))
            .ToDictionary(d => d.GetProperty("code").GetString()!, d => d.GetProperty("id").GetGuid());

    /// <summary>
    /// A draft period of <paramref name="days"/> days for the department (the whole facility when null), starting on a day years
    /// ahead that no period of the department (or the facility) covers yet.
    /// </summary>
    public static async Task<RosterPeriodDto> PeriodAsync(ApiClient hr, Guid? departmentId, int days = 14)
    {
        for (var attempt = 0; ; attempt++)
        {
            var from = Today.AddDays(3000 + Random.Shared.Next(4000));
            using var created = await hr.SendRawAsync(HttpMethod.Post, $"{Periods}/", new CreateRosterPeriodRequest(departmentId, from, from.AddDays(days - 1), null));
            if (created.StatusCode == HttpStatusCode.Conflict && attempt < 5)
            {
                continue;
            }

            created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
            var id = await created.Content.ReadFromJsonAsync<Guid>(ApiClient.Json, Ct);
            return await hr.GetAsync<RosterPeriodDto>($"{Periods}/{id}");
        }
    }

    public static RosterAssignmentInput Duty(Guid employeeId, DateOnly day, ShiftDto shift) => new(employeeId, day, shift.Id, false, null);

    public static RosterAssignmentInput Off(Guid employeeId, DateOnly day) => new(employeeId, day, null, true, null);

    public static Task<List<RosterEntryDto>> EntriesAsync(ApiClient hr, Guid employeeId, DateOnly from, DateOnly to) =>
        hr.GetAsync<List<RosterEntryDto>>($"{Roster}?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&employeeId={employeeId}");

    /// <summary>The request is refused with the status and the error code; returns the problem's data.</summary>
    public static async Task<JsonElement> RefusedAsync(ApiClient client, HttpMethod method, string path, object? body, HttpStatusCode status, string code)
    {
        using var response = await client.SendRawAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(status, text);
        var problem = JsonSerializer.Deserialize<JsonElement>(text, ApiClient.Json);
        problem.GetProperty("code").GetString().ShouldBe(code, text);
        return problem.TryGetProperty("data", out var data) ? data : default;
    }
}
