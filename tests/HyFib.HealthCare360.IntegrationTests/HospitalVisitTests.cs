using System.Net;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// People who come to meet the management and people who come for repair work, over the real API and database: they are
/// kept in the visitor register beside the patients' visitors, a repair person leaves only with what they did recorded, and
/// a repair stays on the open list until then, even after its pass ran out. The front office, nurses and hospital
/// administrators enter and see them; the other roles are refused.
/// </summary>
public sealed class HospitalVisitTests(HospitalServer server)
{
    private const string Visits = "/api/v1/front-office/hospital-visits";
    private const string Passes = "/api/v1/front-office/visitor-passes";
    private const string Overview = "/api/v1/front-office/dashboard";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_management_visitor_is_recorded_found_and_checked_out()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var name = "Visitor " + Letters(8);
        var company = "Supplies " + Letters(8);

        var recorded = await frontOffice.PostAsync<Recorded>(Visits, new RecordHospitalVisitRequest(
            VisitorKind.Management, $" {name} ", $" {company} ", "9" + Digits(9), " Managing director ", " Rate contract ", " ",
            "Company ID", "EMP-12 0417", ValidHours: 4));

        // Hospital administration sees it, with who recorded it, found by the company as well as by the name.
        var visit = (await PassesAsync(admin, company)).ShouldHaveSingleItem();
        (visit.Id, visit.PassNumber, visit.Kind, visit.Status).ShouldBe((recorded.Id, recorded.PassNumber, VisitorKind.Management, VisitorPassStatus.Active));
        (visit.VisitorName, visit.Organisation, visit.PersonToMeet, visit.Purpose, visit.Location).ShouldBe(
            (name, company, "Managing director", "Rate contract", null));
        (visit.IdProofType, visit.IdProofLast4, visit.PatientId, visit.IsAttendant).ShouldBe(("Company ID", "0417", null, false));
        visit.IssuedBy.ShouldNotBeNullOrWhiteSpace();

        await RefusedAsync(frontOffice, $"{Visits}/{recorded.Id}/repair-done", new FinishRepairRequest("Nothing", true), "visitor.not_repair");
        await frontOffice.PostAsync($"{Passes}/{recorded.Id}/checkout");

        (await PassesAsync(frontOffice, name)).ShouldBeEmpty();
        var left = (await PassesAsync(frontOffice, name, "activeOnly=false")).ShouldHaveSingleItem();
        left.Status.ShouldBe(VisitorPassStatus.CheckedOut);
        left.CheckedOutAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_repair_leaves_only_with_what_was_done_even_after_its_pass_ran_out()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var name = "Technician " + Letters(8);
        var recorded = await frontOffice.PostAsync<Recorded>(Visits, RepairBy(name));

        await RefusedAsync(frontOffice, $"{Passes}/{recorded.Id}/checkout", null, "visitor.work_needed");
        await RunOutAsync(recorded.Id);

        (await PassesAsync(nurse, name)).ShouldHaveSingleItem().Status.ShouldBe(VisitorPassStatus.Expired, "It stays on the open list until the work is recorded.");
        await nurse.PostAsync($"{Visits}/{recorded.Id}/repair-done", new FinishRepairRequest(" Gas refilled; fan to be replaced ", false));

        (await PassesAsync(nurse, name)).ShouldBeEmpty();
        var done = (await PassesAsync(frontOffice, name, "activeOnly=false")).ShouldHaveSingleItem();
        (done.Status, done.WorkDone, done.WorkFinished).ShouldBe((VisitorPassStatus.CheckedOut, "Gas refilled; fan to be replaced", false));
        done.CheckedOutAt.ShouldNotBeNull();
        await RefusedAsync(nurse, $"{Visits}/{recorded.Id}/repair-done", new FinishRepairRequest("Again", true), "visitor.closed");
    }

    [Fact]
    public async Task The_overview_counts_as_inside_whom_the_register_lists_a_repair_person_past_their_time_too()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var before = await InsideAsync(frontOffice);
        var repair = await frontOffice.PostAsync<Recorded>(Visits, RepairBy("Technician " + Letters(8)));
        var meeting = await frontOffice.PostAsync<Recorded>(Visits, MeetingWith("Visitor " + Letters(8)));
        (await InsideAsync(frontOffice)).ShouldBe(before + 2);

        await RunOutAsync(repair.Id);
        (await InsideAsync(frontOffice)).ShouldBe(before + 2, "A repair person is inside until the work is recorded.");
        await RunOutAsync(meeting.Id);
        (await InsideAsync(frontOffice)).ShouldBe(before + 1, "Any other visitor's pass runs out on its own.");

        await frontOffice.PostAsync($"{Visits}/{repair.Id}/repair-done", new FinishRepairRequest("Gas refilled", true));
        (await InsideAsync(frontOffice)).ShouldBe(before);
    }

    [Fact]
    public async Task The_register_is_filtered_by_kind_and_by_the_hospitals_days()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var family = Letters(10);
        await frontOffice.PostAsync<Recorded>(Visits, RepairBy("Technician " + family));
        await frontOffice.PostAsync<Recorded>(Visits, MeetingWith("Visitor " + family));
        await frontOffice.PostAsync<Recorded>(Passes, new IssueVisitorPassRequest(
            null, "Relative " + family, null, "Neighbour", null, null, "Visiting", "Ward 3", IsAttendant: false, ValidHours: 4));
        var today = server.Today;

        (await PassesAsync(frontOffice, family)).Count.ShouldBe(3);
        (await PassesAsync(frontOffice, family, "kind=Repair")).ShouldHaveSingleItem().Kind.ShouldBe(VisitorKind.Repair);
        (await PassesAsync(frontOffice, family, "kind=Management")).ShouldHaveSingleItem().Kind.ShouldBe(VisitorKind.Management);
        (await PassesAsync(frontOffice, family, "kind=Patient")).ShouldHaveSingleItem().Kind.ShouldBe(VisitorKind.Patient, "A pass issued as before is a patient's visitor.");

        // A day either side, so that a run across midnight in India still finds them.
        (await PassesAsync(frontOffice, family, $"activeOnly=false&from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}")).Count.ShouldBe(3);
        (await PassesAsync(frontOffice, family, $"activeOnly=false&from={today.AddDays(2):yyyy-MM-dd}")).ShouldBeEmpty();
        (await PassesAsync(frontOffice, family, $"activeOnly=false&to={today.AddDays(-2):yyyy-MM-dd}")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Only_the_front_office_nurses_and_hospital_administration_enter_and_see_them()
    {
        var name = "Technician " + Letters(8);
        var recorded = await (await server.SignInAsync(Users.HospitalAdmin)).PostAsync<Recorded>(Visits, RepairBy(name));
        await (await server.SignInAsync(Users.Nurse)).PostAsync<Recorded>(Visits, MeetingWith("Visitor " + Letters(8)));

        foreach (var role in new[] { Users.Doctor, Users.Lab, Users.Pharmacist, Users.Billing })
        {
            var client = await server.SignInAsync(role);
            var refusals = new (HttpMethod Method, string Path, object? Body)[]
            {
                (HttpMethod.Get, Passes, null),
                (HttpMethod.Post, Visits, RepairBy("Technician " + Letters(8))),
                (HttpMethod.Post, $"{Visits}/{recorded.Id}/repair-done", new FinishRepairRequest("Gas refilled", true)),
            };
            foreach (var (method, path, body) in refusals)
            {
                using var refused = await client.SendRawAsync(method, path, body);
                refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{role}: {method} {path}");
            }
        }

        // The refusals changed nothing.
        (await PassesAsync(await server.SignInAsync(Users.FrontOffice), name)).ShouldHaveSingleItem().WorkDone.ShouldBeNull();
    }

    private static RecordHospitalVisitRequest RepairBy(string name) => new(
        VisitorKind.Repair, name, "Example Cooling Services", null, "Duty manager", "AC not cooling", "Ward 3", null, null, ValidHours: 8);

    private static RecordHospitalVisitRequest MeetingWith(string name) => new(
        VisitorKind.Management, name, null, null, "Managing director", "Rate contract", null, null, null, ValidHours: 4);

    // As if the pass's time had run out an hour ago.
    private async Task RunOutAsync(Guid passId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var past = DateTimeOffset.UtcNow.AddHours(-1);
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<VisitorPass>().IgnoreQueryFilters()
            .Where(p => p.Id == passId)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.ValidUntil, past), Ct)).ShouldBe(1);
    }

    // The overview's figure, which is always the number of passes the register lists as active.
    private static async Task<int> InsideAsync(ApiClient client)
    {
        var inside = (await client.GetAsync<FrontOfficeDashboard>(Overview)).VisitorsInside;
        (await client.GetAsync<PagedResult<VisitorPassDto>>($"{Passes}?activeOnly=true")).TotalCount.ShouldBe(inside);
        return inside;
    }

    private static async Task RefusedAsync(ApiClient client, string path, object? body, string code)
    {
        using var refused = await client.SendRawAsync(HttpMethod.Post, path, body);
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain(code);
    }

    private static async Task<IReadOnlyList<VisitorPassDto>> PassesAsync(ApiClient client, string search, string filters = "activeOnly=true") =>
        (await client.GetAsync<PagedResult<VisitorPassDto>>($"{Passes}?{filters}&search={Uri.EscapeDataString(search)}")).Items;

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private sealed record Recorded(Guid Id, string PassNumber, DateTimeOffset ValidUntil);
}
