using System.Net;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.RosterSteps;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// ROS-06: a nurse asks, from self-service, to swap a duty of a published roster with a colleague of her ward; the colleague
/// agrees; HR approves in the approvals inbox; the roster changes as a revision of the period and both are told. A change of
/// one's own duty goes to HR at once; HR may reject it. Drafts, duties already asked about and answered requests are refused.
/// </summary>
public sealed class RosterSwapTests(HospitalServer server)
{
    private const string MySwaps = "/api/v1/hr/me/roster/swaps";

    [Fact]
    public async Task A_swap_agreed_by_the_colleague_and_approved_by_hr_changes_the_published_roster_and_tells_both()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var colleague = await server.SignInAsync(HospitalServer.Users.SecondNurse);
        var priya = await HrReviewSteps.OwnEmployeeAsync(server, nurse);
        var kavya = await HrReviewSteps.OwnEmployeeAsync(server, colleague);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);

        // Both nurses work in a ward of this test's own while it runs (their records are shared with other tests).
        var before = await MoveAsync([priya.Id, kavya.Id], department);
        try
        {
            var period = await PeriodAsync(hr, department, days: 7);
            var day = period.FromDate;
            await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest([Duty(priya.Id, day, shifts["MOR"]), Duty(kavya.Id, day, shifts["EVE"])]));
            var priyaDuty = (await EntriesAsync(hr, priya.Id, day, day)).Single();
            var kavyaDuty = (await EntriesAsync(hr, kavya.Id, day, day)).Single();
            var swap = new CreateRosterSwapRequest(RosterSwapKind.Swap, priyaDuty.Id, kavyaDuty.Id, null, false, "Family function that evening");

            // A draft is HR's: nothing in it is swapped.
            await RefusedAsync(nurse, HttpMethod.Post, $"{MySwaps}", swap, HttpStatusCode.UnprocessableEntity, RosterSwapService.NotPublishedCode);

            period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
            await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, null));

            // Published, the colleague's duty is listed to swap with, and the swap is asked for once.
            var colleagues = await nurse.GetAsync<List<ColleagueDutyDto>>($"/api/v1/hr/me/roster/colleagues?from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}");
            colleagues.ShouldContain(c => c.EntryId == kavyaDuty.Id && c.Duty == "EVE");
            var swapId = await nurse.PostAsync<Guid>($"{MySwaps}", swap);
            await RefusedAsync(nurse, HttpMethod.Post, $"{MySwaps}", swap, HttpStatusCode.Conflict, RosterSwapService.OpenCode);

            // Only the colleague answers it; she agrees, and it goes to HR.
            var asked = (await colleague.GetAsync<List<RosterSwapDto>>(MySwaps)).Single(s => s.Id == swapId);
            asked.Status.ShouldBe(RosterSwapStatus.AwaitingColleague);
            using (var notHers = await nurse.SendRawAsync(HttpMethod.Post, $"{MySwaps}/{swapId}/accept", new RespondRosterSwapRequest(asked.Version)))
            {
                notHers.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            }

            var agreed = await colleague.PostAsync<RosterSwapDto>($"{MySwaps}/{swapId}/accept", new RespondRosterSwapRequest(asked.Version, "Happy to help"));
            agreed.Status.ShouldBe(RosterSwapStatus.AwaitingApproval);
            (await hr.GetAsync<List<RosterSwapDto>>("/api/v1/hr/roster/swaps?status=AwaitingApproval")).ShouldContain(s => s.Id == swapId);

            // HR approves: the two duties change places, as a revision of the period, and both nurses are told.
            await hr.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{agreed.ApprovalId}/approve", new ApproveRequest(null, agreed.ApprovalVersion!.Value));
            (await EntriesAsync(hr, priya.Id, day, day)).Single().ShiftCode.ShouldBe("EVE");
            (await EntriesAsync(hr, kavya.Id, day, day)).Single().ShiftCode.ShouldBe("MOR");
            var revision = (await hr.GetAsync<List<RosterRevisionDto>>($"{Periods}/{period.Id}/revisions")).Single(r => r.Kind == RosterRevisionKind.Swap);
            revision.Changes.Select(c => (c.EmployeeId, c.Before, c.After)).ShouldBe([(kavya.Id, "EVE", "MOR"), (priya.Id, "MOR", "EVE")], ignoreOrder: true);
            revision.Reason.ShouldContain("Family function that evening");
            foreach (var told in new[] { nurse, colleague })
            {
                (await told.GetAsync<PagedResult<UserNotificationDto>>("/api/v1/notifications?pageSize=100")).Items
                    .ShouldContain(n => n.Title == "Your roster swap was approved" && n.Body!.Contains($"{day:dd MMM}"));
            }

            var approved = (await nurse.GetAsync<List<RosterSwapDto>>(MySwaps)).Single(s => s.Id == swapId);
            approved.Status.ShouldBe(RosterSwapStatus.Approved);
            await RefusedAsync(colleague, HttpMethod.Post, $"{MySwaps}/{swapId}/decline", new RespondRosterSwapRequest(approved.Version),
                HttpStatusCode.UnprocessableEntity, RosterSwapService.NotAwaitingCode);

            // A change of her own duty goes to HR at once; once there she cannot take it back here, and HR may reject it.
            var mine = (await EntriesAsync(hr, priya.Id, day, day)).Single();
            var changeId = await nurse.PostAsync<Guid>($"{MySwaps}", new CreateRosterSwapRequest(RosterSwapKind.Change, mine.Id, null, null, true, "Exam on the morning after"));
            var change = (await nurse.GetAsync<List<RosterSwapDto>>(MySwaps)).Single(s => s.Id == changeId);
            change.Status.ShouldBe(RosterSwapStatus.AwaitingApproval);
            await RefusedAsync(nurse, HttpMethod.Post, $"{MySwaps}/{changeId}/cancel", new RespondRosterSwapRequest(change.Version),
                HttpStatusCode.UnprocessableEntity, RosterSwapService.WithHrCode);
            await hr.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{change.ApprovalId}/reject", new RejectApprovalRequest("The ward is short that day", change.ApprovalVersion!.Value));
            (await nurse.GetAsync<List<RosterSwapDto>>(MySwaps)).Single(s => s.Id == changeId).Status.ShouldBe(RosterSwapStatus.Rejected);
            (await EntriesAsync(hr, priya.Id, day, day)).Single().ShiftCode.ShouldBe("EVE");
        }
        finally
        {
            await RestoreAsync(before);
        }
    }

    private async Task<Dictionary<Guid, Guid?>> MoveAsync(IReadOnlyCollection<Guid> employeeIds, Guid departmentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var before = await db.Set<Employee>().IgnoreQueryFilters().Where(e => employeeIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.DepartmentId, TestContext.Current.CancellationToken);
        await db.Set<Employee>().IgnoreQueryFilters().Where(e => employeeIds.Contains(e.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.DepartmentId, departmentId), TestContext.Current.CancellationToken);
        return before;
    }

    private async Task RestoreAsync(Dictionary<Guid, Guid?> departments)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        foreach (var (employeeId, departmentId) in departments)
        {
            await db.Set<Employee>().IgnoreQueryFilters().Where(e => e.Id == employeeId)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.DepartmentId, departmentId), TestContext.Current.CancellationToken);
        }
    }
}
