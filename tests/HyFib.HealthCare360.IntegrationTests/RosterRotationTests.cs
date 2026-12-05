using System.Net;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using static HyFib.HealthCare360.IntegrationTests.RosterSteps;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// ROS-05: a rotation of shift codes, applied to a department's staff each from a step of their own, fills a draft period's
/// days; days already planned are kept unless the planner overwrites them; a published period is not filled.
/// </summary>
public sealed class RosterRotationTests(HospitalServer server)
{
    private const string Rotations = "/api/v1/hr/roster/rotations";

    [Fact]
    public async Task A_rotation_fills_a_draft_period_for_its_staff_each_from_their_own_step()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);
        var priya = await EmployeeAsync(hr, department, "Priya");
        var kavya = await EmployeeAsync(hr, department, "Kavya");
        var outsider = await EmployeeAsync(hr, await DepartmentAsync(server), "Outsider");

        // Steps are shift codes, or OFF; an unknown code is refused, and codes are kept in capitals.
        using (var unknown = await hr.SendRawAsync(HttpMethod.Post, $"{Rotations}/", new SaveRotationPatternRequest("Unknown", ["MOR", "SURGERY"])))
        {
            unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        var name = "Ward " + Guid.NewGuid().ToString("N")[..8];
        var patternId = await hr.PostAsync<Guid>($"{Rotations}/", new SaveRotationPatternRequest(name, ["mor", "MOR", "EVE", "EVE", "OFF"]));
        var pattern = (await hr.GetAsync<List<RotationPatternDto>>($"{Rotations}/")).Single(p => p.Id == patternId);
        pattern.Steps.ShouldBe(["MOR", "MOR", "EVE", "EVE", "OFF"]);

        // Kavya's first day is planned already.
        var period = await PeriodAsync(hr, department, days: 7);
        var day = period.FromDate;
        await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest([Duty(kavya.Id, day, shifts["GEN"])]));

        // Someone of another department is not in this period.
        using (var outside = await hr.SendRawAsync(HttpMethod.Post, $"{Periods}/{period.Id}/rotation", new ApplyRotationRequest(patternId, [new(outsider.Id, 0)])))
        {
            outside.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // Priya from the first step, Kavya from the third: every day but Kavya's first is filled.
        var applied = await hr.PostAsync<RosterSaveResult>($"{Periods}/{period.Id}/rotation", new ApplyRotationRequest(patternId, [new(priya.Id, 0), new(kavya.Id, 2)]));
        (applied.Saved, applied.Replaced).ShouldBe((13, 0));
        (await CodesAsync(hr, priya.Id, day)).ShouldBe(["MOR", "MOR", "EVE", "EVE", "OFF", "MOR", "MOR"]);
        (await CodesAsync(hr, kavya.Id, day)).ShouldBe(["GEN", "EVE", "OFF", "MOR", "MOR", "EVE", "EVE"]);

        // Overwriting, Kavya's first day follows the rotation too.
        var overwritten = await hr.PostAsync<RosterSaveResult>($"{Periods}/{period.Id}/rotation", new ApplyRotationRequest(patternId, [new(kavya.Id, 2)], Overwrite: true));
        (overwritten.Saved, overwritten.Replaced).ShouldBe((7, 7));
        (await CodesAsync(hr, kavya.Id, day)).ShouldBe(["EVE", "EVE", "OFF", "MOR", "MOR", "EVE", "EVE"]);

        // Once published, the period is changed cell by cell with a reason, not filled by a rotation.
        period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
        await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, "Rotation agreed with the ward"));
        await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/{period.Id}/rotation", new ApplyRotationRequest(patternId, [new(priya.Id, 1)], Overwrite: true),
            HttpStatusCode.UnprocessableEntity, RotationService.NotDraftCode);

        using var removed = await hr.SendRawAsync(HttpMethod.Delete, $"{Rotations}/{patternId}");
        removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private static async Task<string[]> CodesAsync(ApiClient hr, Guid employeeId, DateOnly day) =>
        [.. (await EntriesAsync(hr, employeeId, day, day.AddDays(6))).OrderBy(e => e.Date).Select(e => e.ShiftCode ?? "OFF")];
}
