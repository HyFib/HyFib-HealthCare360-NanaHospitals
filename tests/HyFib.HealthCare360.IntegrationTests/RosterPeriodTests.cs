using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.RosterSteps;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// ROS-01: a department's roster for a stretch of days is planned as a draft (staff do not see it), published (warnings need
/// the publisher's reason), changed after only with a reason kept as a revision naming who changed which cells, and locked
/// read-only for attendance and payroll.
/// </summary>
public sealed class RosterPeriodTests(HospitalServer server)
{
    [Fact]
    public async Task A_period_is_drafted_published_revised_with_a_reason_and_locked_read_only()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);
        var priya = await EmployeeAsync(hr, department, "Priya");
        var kavya = await EmployeeAsync(hr, department, "Kavya");

        var period = await PeriodAsync(hr, department);
        var day = period.FromDate;
        (period.Status, period.Entries, period.RevisionCount).ShouldBe((RosterPeriodStatus.Draft, 0, 0));

        // No second period of the department, nor one of the whole facility, shares its days.
        await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/", new CreateRosterPeriodRequest(department, day.AddDays(13), day.AddDays(20), null),
            HttpStatusCode.Conflict, "roster.period_overlap");
        await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/", new CreateRosterPeriodRequest(null, day.AddDays(3), day.AddDays(4), null),
            HttpStatusCode.Conflict, "roster.period_overlap");

        // In the draft, a night followed by a morning (no rest) is saved without being confirmed: it waits for publishing.
        var draft = await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest(
            [Duty(priya.Id, day, shifts["NGT"]), Duty(priya.Id, day.AddDays(1), shifts["MOR"]), Duty(kavya.Id, day, shifts["GEN"])]));
        draft.Saved.ShouldBe(3);
        draft.Warnings.ShouldContain(w => w.Kind == RosterConflictKind.InsufficientRest && w.EmployeeId == priya.Id);
        (await EntriesAsync(hr, priya.Id, day, day.AddDays(1))).ShouldAllBe(e => e.PeriodId == period.Id);

        // Publishing names the warning and wants a reason; a stale version is refused.
        period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
        var review = await hr.GetAsync<RosterPeriodReview>($"{Periods}/{period.Id}/review");
        (review.CanPublish, review.NeedsReason).ShouldBe((true, true));
        var unacknowledged = await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, null),
            HttpStatusCode.Conflict, "roster.publish_unacknowledged");
        unacknowledged.GetProperty("conflicts").EnumerateArray().ShouldContain(c => c.GetProperty("kind").GetString() == nameof(RosterConflictKind.InsufficientRest));
        await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version + 1, "Agreed with the ward in charge"),
            HttpStatusCode.Conflict, "concurrency");
        period = await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, "Agreed with the ward in charge"));
        (period.Status, period.RevisionCount, period.Entries).ShouldBe((RosterPeriodStatus.Published, 1, 3));

        // A change to the published roster needs a reason, and is kept as revision 2 with the cell before and after.
        var change = new SaveRosterRequest([Duty(kavya.Id, day, shifts["EVE"])], Replacing: [Version(await EntriesAsync(hr, kavya.Id, day, day))]);
        await RefusedAsync(hr, HttpMethod.Put, Roster, change, HttpStatusCode.UnprocessableEntity, RosterPeriodRules.ReasonRequiredCode);
        (await hr.PutAsync<RosterSaveResult>(Roster, change with { ChangeReason = "Kavya swaps to evenings for training" })).Saved.ShouldBe(1);
        var revisions = await hr.GetAsync<List<RosterRevisionDto>>($"{Periods}/{period.Id}/revisions");
        revisions.Select(r => (r.Number, r.Kind)).ShouldBe([(2, RosterRevisionKind.Changed), (1, RosterRevisionKind.Published)]);
        var changed = revisions[0].Changes.ShouldHaveSingleItem();
        (changed.EmployeeId, changed.Date, changed.Before, changed.After).ShouldBe((kavya.Id, day, "GEN", "EVE"));
        revisions[0].Reason.ShouldBe("Kavya swaps to evenings for training");
        revisions[1].Acknowledged!.ShouldContain("rest");

        // Clearing a published cell is a change too: with a reason it is revision 3.
        var priyaMorning = (await EntriesAsync(hr, priya.Id, day.AddDays(1), day.AddDays(1))).ShouldHaveSingleItem();
        await RefusedAsync(hr, HttpMethod.Delete, $"{Roster}/{priyaMorning.Id}", null, HttpStatusCode.UnprocessableEntity, RosterPeriodRules.ReasonRequiredCode);
        using (var cleared = await hr.SendRawAsync(HttpMethod.Delete, $"{Roster}/{priyaMorning.Id}?reason={Uri.EscapeDataString("Rest after the night duty")}"))
        {
            cleared.StatusCode.ShouldBe(HttpStatusCode.NoContent, await cleared.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        // Locked, nothing in it changes.
        period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
        period = await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/lock", new LockRosterPeriodRequest(period.Version));
        (period.Status, period.RevisionCount).ShouldBe((RosterPeriodStatus.Locked, 4));
        await RefusedAsync(hr, HttpMethod.Put, Roster, new SaveRosterRequest([Duty(priya.Id, day.AddDays(5), shifts["GEN"])], ChangeReason: "Extra cover for the audit"),
            HttpStatusCode.UnprocessableEntity, RosterPeriodRules.LockedCode);
        var night = (await EntriesAsync(hr, priya.Id, day, day)).ShouldHaveSingleItem();
        await RefusedAsync(hr, HttpMethod.Delete, $"{Roster}/{night.Id}?reason={Uri.EscapeDataString("Taken off after all")}", null,
            HttpStatusCode.UnprocessableEntity, RosterPeriodRules.LockedCode);
        await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/{period.Id}/lock", new LockRosterPeriodRequest(period.Version),
            HttpStatusCode.UnprocessableEntity, "roster.period_not_published");
    }

    [Fact]
    public async Task Staff_see_their_duties_only_once_the_roster_is_published()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var nurse = await server.SignInAsync(HospitalServer.Users.SecondNurse);
        var own = await HrReviewSteps.OwnEmployeeAsync(server, nurse);
        var shifts = await ShiftsAsync(hr);

        // Her record may be in no department: the whole facility's period plans her.
        var period = await PeriodAsync(hr, null, days: 7);
        var day = period.FromDate;
        await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest([Duty(own.Id, day, shifts["GEN"]), Off(own.Id, day.AddDays(1))]));
        var mine = $"/api/v1/hr/me/roster?from={day:yyyy-MM-dd}&to={day.AddDays(6):yyyy-MM-dd}";
        (await nurse.GetAsync<List<RosterEntryDto>>(mine)).ShouldBeEmpty("a draft is HR's, not yet the staff's");

        period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
        await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, null));
        var published = await nurse.GetAsync<List<RosterEntryDto>>(mine);
        published.Select(e => (e.Date, e.ShiftCode, e.IsWeekOff)).ShouldBe([(day, "GEN", false), (day.AddDays(1), null, true)]);
    }

    [Fact]
    public async Task Cells_planned_before_the_period_join_it_and_only_hr_opens_periods()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);
        var meena = await EmployeeAsync(hr, department, "Meena");

        // A period's days are found first, then freed: the cell planned there before the period exists joins it when it opens.
        var probe = await PeriodAsync(hr, department, days: 3);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<RosterPeriod>().IgnoreQueryFilters().Where(p => p.Id == probe.Id).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest([Duty(meena.Id, probe.FromDate, shifts["GEN"])]));
        (await EntriesAsync(hr, meena.Id, probe.FromDate, probe.FromDate)).ShouldHaveSingleItem().PeriodId.ShouldBeNull();
        var created = await hr.PostAsync<Guid>($"{Periods}/", new CreateRosterPeriodRequest(department, probe.FromDate, probe.ToDate, "Ward — test"));
        var period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{created}");
        (period.Name, period.Entries).ShouldBe(("Ward — test", 1));
        (await EntriesAsync(hr, meena.Id, probe.FromDate, probe.FromDate)).ShouldHaveSingleItem().PeriodId.ShouldBe(period.Id);

        using var refused = await nurse.SendRawAsync(HttpMethod.Post, $"{Periods}/", new CreateRosterPeriodRequest(department, probe.FromDate.AddDays(10), probe.FromDate.AddDays(12), null));
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_month_board_lists_its_periods_newest_first_then_by_department()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var ward = await DepartmentAsync(server);
        var theatre = await DepartmentAsync(server);

        // The ward's first week and the week after it, and the theatre's period on the ward's first week.
        var first = await PeriodAsync(hr, ward, days: 7);
        var next = await hr.PostAsync<Guid>($"{Periods}/", new CreateRosterPeriodRequest(ward, first.ToDate.AddDays(1), first.ToDate.AddDays(7), null));
        var alongside = await hr.PostAsync<Guid>($"{Periods}/", new CreateRosterPeriodRequest(theatre, first.FromDate, first.ToDate, null));
        HashSet<Guid> ours = [first.Id, next, alongside];
        var range = $"from={first.FromDate:yyyy-MM-dd}&to={first.ToDate.AddDays(7):yyyy-MM-dd}";

        // All departments, as the board asks for a month: the later period first, then the same days by department name.
        var all = (await hr.GetAsync<List<RosterPeriodDto>>($"{Periods}?{range}")).Where(p => ours.Contains(p.Id)).ToList();
        all.Count.ShouldBe(3);
        all[0].Id.ShouldBe(next);
        var sameDays = all.Skip(1).Select(p => p.DepartmentName!).ToList();
        sameDays.ShouldBe([.. sameDays.Order(StringComparer.Ordinal)]);
        all.ShouldContain(p => p.Id == alongside && p.DepartmentId == theatre && p.Entries == 0);

        // One department: only its own periods (and any of the whole facility), newest first.
        var wardOnly = await hr.GetAsync<List<RosterPeriodDto>>($"{Periods}?{range}&departmentId={ward}");
        wardOnly.Where(p => ours.Contains(p.Id)).Select(p => p.Id).ShouldBe([next, first.Id]);
        wardOnly.ShouldAllBe(p => p.DepartmentId == ward || p.DepartmentId == null);
    }

    [Fact]
    public async Task The_board_pages_the_staff_on_the_server_and_filters_by_department_and_category()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);
        var designations = await DesignationsAsync(hr);
        var anu = await EmployeeAsync(hr, department, "Anu", designations["SN"]);
        var bindu = await EmployeeAsync(hr, department, "Bindu", designations["SN"]);
        var chitra = await EmployeeAsync(hr, department, "Chitra", designations["SN"]);
        var deepak = await EmployeeAsync(hr, department, "Deepak", designations["CONS"]);
        var period = await PeriodAsync(hr, department, days: 7);
        var day = period.FromDate;
        await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest([Duty(anu.Id, day, shifts["GEN"]), Off(anu.Id, day.AddDays(1))]));

        // ROS-08: the department's four, two a page, each once; no cap but the page.
        var board = $"{Roster}/board?from={day:yyyy-MM-dd}&to={day.AddDays(6):yyyy-MM-dd}&departmentId={department}";
        var first = await hr.GetAsync<PagedResult<RosterBoardRowDto>>($"{board}&pageSize=2");
        var second = await hr.GetAsync<PagedResult<RosterBoardRowDto>>($"{board}&pageSize=2&page=2");
        (first.TotalCount, first.Items.Count, second.Items.Count).ShouldBe((4L, 2, 2));
        first.Items.Concat(second.Items).Select(r => r.EmployeeId).ShouldBe([anu.Id, bindu.Id, chitra.Id, deepak.Id], ignoreOrder: true);

        // By staff category (the designation's), with each one's cells and the period they belong to.
        var nursing = await hr.GetAsync<PagedResult<RosterBoardRowDto>>($"{board}&category=Nursing");
        nursing.Items.Select(r => r.EmployeeId).ShouldBe([anu.Id, bindu.Id, chitra.Id], ignoreOrder: true);
        nursing.Items.ShouldAllBe(r => r.Category == StaffCategory.Nursing && r.DepartmentId == department);
        nursing.Items.Single(r => r.EmployeeId == anu.Id).Entries.Select(e => (e.Date, e.ShiftCode, e.IsWeekOff, e.PeriodId))
            .ShouldBe([(day, "GEN", false, (Guid?)period.Id), (day.AddDays(1), null, true, (Guid?)period.Id)]);
        (await hr.GetAsync<PagedResult<RosterBoardRowDto>>($"{board}&category=Medical")).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(deepak.Id);
        (await hr.GetAsync<PagedResult<RosterBoardRowDto>>($"{board}&search=Bindu")).Items.ShouldHaveSingleItem().EmployeeId.ShouldBe(bindu.Id);

        // At most six weeks at a time; and the board is HR's (and attendance's), not every member of staff's.
        await RefusedAsync(hr, HttpMethod.Get, $"{Roster}/board?from={day:yyyy-MM-dd}&to={day.AddDays(42):yyyy-MM-dd}", null, HttpStatusCode.BadRequest, "validation");
        using var refused = await nurse.SendRawAsync(HttpMethod.Get, board);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static RosterEntryVersion Version(IReadOnlyList<RosterEntryDto> entries)
    {
        var entry = entries.ShouldHaveSingleItem();
        return new RosterEntryVersion(entry.Id, entry.Version);
    }
}
