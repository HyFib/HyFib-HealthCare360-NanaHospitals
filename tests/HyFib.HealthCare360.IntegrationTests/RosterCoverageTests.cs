using System.Net;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using static HyFib.HealthCare360.IntegrationTests.RosterSteps;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// ROS-04: HR sets the fewest staff of a category each department needs on a shift; the coverage view shows the days short of
/// it, and publishing a period with such a day needs the publisher's reason, kept with the publication.
/// </summary>
public sealed class RosterCoverageTests(HospitalServer server)
{
    private const string Coverage = "/api/v1/hr/roster/coverage";

    [Fact]
    public async Task A_day_short_of_the_minimum_staff_is_a_gap_and_publishing_with_it_needs_a_reason()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);
        var designations = await DesignationsAsync(hr);
        var anitha = await EmployeeAsync(hr, department, "Anitha", designations["SN"]);
        var bala = await EmployeeAsync(hr, department, "Bala", designations["SN"]);

        // Two nursing staff on the general shift, every day; a second minimum for the same shift and category is refused.
        var create = new CreateCoverageMinimumRequest(department, shifts["GEN"].Id, StaffCategory.Nursing, 2);
        var minimumId = await hr.PostAsync<Guid>($"{Coverage}/minimums", create);
        await RefusedAsync(hr, HttpMethod.Post, $"{Coverage}/minimums", create with { Minimum = 3 }, HttpStatusCode.Conflict, RosterCoverageService.ExistsCode);
        using (var forbidden = await nurse.SendRawAsync(HttpMethod.Post, $"{Coverage}/minimums", create))
        {
            forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var minimum = (await hr.GetAsync<List<CoverageMinimumDto>>($"{Coverage}/minimums?departmentId={department}")).ShouldHaveSingleItem();
        (minimum.Id, minimum.ShiftCode, minimum.Category, minimum.Minimum).ShouldBe((minimumId, "GEN", StaffCategory.Nursing, 2));

        // Over three days: both nurses on the first, one on the second (the other's week off), nobody on the third.
        var period = await PeriodAsync(hr, department, days: 3);
        var day = period.FromDate;
        await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest(
            [Duty(anitha.Id, day, shifts["GEN"]), Duty(bala.Id, day, shifts["GEN"]), Duty(anitha.Id, day.AddDays(1), shifts["GEN"]), Off(bala.Id, day.AddDays(1))]));
        var coverage = await hr.GetAsync<List<CoverageDayDto>>($"{Coverage}?from={day:yyyy-MM-dd}&to={day.AddDays(2):yyyy-MM-dd}&departmentId={department}");
        coverage.Select(c => (c.Date, c.Rostered, c.Required, c.IsShort)).ShouldBe([(day, 2, 2, false), (day.AddDays(1), 1, 2, true), (day.AddDays(2), 0, 2, true)]);
        (await hr.GetAsync<List<CoverageDayDto>>($"{Coverage}?from={day:yyyy-MM-dd}&to={day.AddDays(2):yyyy-MM-dd}&departmentId={department}&shortOnly=true"))
            .Select(c => c.Date).ShouldBe([day.AddDays(1), day.AddDays(2)]);

        // Publishing names the gaps and wants a reason; with one, the gaps are acknowledged in revision 1.
        var review = await hr.GetAsync<RosterPeriodReview>($"{Periods}/{period.Id}/review");
        (review.CanPublish, review.NeedsReason, review.Conflicts.Count, review.Gaps.Count).ShouldBe((true, true, 0, 2));
        period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
        var refused = await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, null),
            HttpStatusCode.Conflict, RosterPeriodService.UnacknowledgedCode);
        refused.GetProperty("gaps").GetArrayLength().ShouldBe(2);
        await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, "Agency nurse booked for the short days"));
        var published = (await hr.GetAsync<List<RosterRevisionDto>>($"{Periods}/{period.Id}/revisions")).ShouldHaveSingleItem();
        published.Acknowledged.ShouldNotBeNull().ShouldContain("GEN");
        published.Acknowledged.ShouldContain("1 of 2 Nursing staff");

        // The minimum changes only at the version shown, and can be taken away.
        await RefusedAsync(hr, HttpMethod.Put, $"{Coverage}/minimums/{minimumId}", new UpdateCoverageMinimumRequest(1, minimum.Version + 1), HttpStatusCode.Conflict, "concurrency");
        await hr.PutAsync($"{Coverage}/minimums/{minimumId}", new UpdateCoverageMinimumRequest(1, minimum.Version));
        (await hr.GetAsync<List<CoverageDayDto>>($"{Coverage}?from={day:yyyy-MM-dd}&to={day.AddDays(2):yyyy-MM-dd}&departmentId={department}&shortOnly=true"))
            .Select(c => c.Date).ShouldBe([day.AddDays(2)]);
        using (var removed = await hr.SendRawAsync(HttpMethod.Delete, $"{Coverage}/minimums/{minimumId}"))
        {
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await hr.GetAsync<List<CoverageMinimumDto>>($"{Coverage}/minimums?departmentId={department}")).ShouldBeEmpty();
    }
}
