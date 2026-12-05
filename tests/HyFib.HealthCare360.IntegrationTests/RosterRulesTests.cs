using System.Net;
using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using static HyFib.HealthCare360.IntegrationTests.RosterSteps;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// ROS-03: HR sets the roster rules per facility and staff category, each a warning or a block. A draft holds a breach until
/// publishing; publishing is refused while a block stands; a published roster never takes one.
/// </summary>
public sealed class RosterRulesTests(HospitalServer server)
{
    private const string Rules = "/api/v1/hr/roster/rules";

    [Fact]
    public async Task A_block_set_for_a_staff_category_holds_publishing_until_the_roster_is_fixed()
    {
        var hr = await server.SignInAsync(HospitalServer.Users.HrManager);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var department = await DepartmentAsync(server);
        var shifts = await ShiftsAsync(hr);
        var muthu = await EmployeeAsync(hr, department, "Muthu", (await DesignationsAsync(hr))["GDA"]);

        // The facility's rules for everyone come first, then each staff category's, set or as they fall back.
        var listed = await hr.GetAsync<List<RosterRulesDto>>(Rules);
        listed.Select(r => r.Scope).ShouldBe(["default", .. Enum.GetNames<StaffCategory>()]);
        var before = listed.Single(r => r.Category == StaffCategory.Support);
        using (var forbidden = await nurse.SendRawAsync(HttpMethod.Get, Rules, null))
        {
            forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // Support staff: at most 10 hours a day and 2 nights in a row, both blocks.
        var block = new SaveRosterRulesRequest(8, RuleSeverity.Warn, 10, RuleSeverity.Block, 48, RuleSeverity.Warn, 2, RuleSeverity.Block,
            RuleSeverity.Warn, RuleSeverity.Warn, before.Version);
        try
        {
            using (var invalid = await hr.SendRawAsync(HttpMethod.Put, $"{Rules}/Support", block with { MinimumRestHours = 30 }))
            {
                invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            }

            using (var unknown = await hr.SendRawAsync(HttpMethod.Put, $"{Rules}/Surgeons", block))
            {
                unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            }

            var saved = await hr.PutAsync<RosterRulesDto>($"{Rules}/Support", block);
            (saved.IsSet, saved.MaxHoursPerDay, saved.MaxConsecutiveNights, saved.NightsSeverity).ShouldBe((true, (int?)10, (int?)2, RuleSeverity.Block));
            await RefusedAsync(hr, HttpMethod.Put, $"{Rules}/Support", block with { Version = null }, HttpStatusCode.Conflict, "concurrency");
            await RefusedAsync(hr, HttpMethod.Delete, $"{Rules}/default", null, HttpStatusCode.UnprocessableEntity, "roster.rules_default");

            // In the draft, three nights in a row are saved: the block waits for publishing.
            var period = await PeriodAsync(hr, department, days: 7);
            var day = period.FromDate;
            var draft = await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest(
                [Duty(muthu.Id, day, shifts["NGT"]), Duty(muthu.Id, day.AddDays(1), shifts["NGT"]), Duty(muthu.Id, day.AddDays(2), shifts["NGT"])]));
            draft.Saved.ShouldBe(3);
            var nights = draft.Warnings.ShouldHaveSingleItem();
            (nights.Kind, nights.Severity, nights.Date).ShouldBe((RosterConflictKind.ConsecutiveNights, ConflictSeverity.Error, day.AddDays(2)));

            // Publishing is refused while it stands, whatever the reason.
            period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
            (await hr.GetAsync<RosterPeriodReview>($"{Periods}/{period.Id}/review")).CanPublish.ShouldBeFalse();
            await RefusedAsync(hr, HttpMethod.Post, $"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, "Short of staff this week"),
                HttpStatusCode.Conflict, RosterPeriodService.BlockedCode);

            // With the third night off, it publishes with nothing to acknowledge.
            var third = (await EntriesAsync(hr, muthu.Id, day.AddDays(2), day.AddDays(2))).ShouldHaveSingleItem();
            await hr.PutAsync<RosterSaveResult>(Roster, new SaveRosterRequest([Off(muthu.Id, day.AddDays(2))], Replacing: [new(third.Id, third.Version)]));
            period = await hr.GetAsync<RosterPeriodDto>($"{Periods}/{period.Id}");
            period = await hr.PostAsync<RosterPeriodDto>($"{Periods}/{period.Id}/publish", new PublishRosterPeriodRequest(period.Version, null));
            period.Status.ShouldBe(RosterPeriodStatus.Published);

            // The published roster never takes the block back, with a reason or without.
            var off = (await EntriesAsync(hr, muthu.Id, day.AddDays(2), day.AddDays(2))).ShouldHaveSingleItem();
            var refused = await RefusedAsync(hr, HttpMethod.Put, Roster, new SaveRosterRequest(
                    [Duty(muthu.Id, day.AddDays(2), shifts["NGT"])], AcknowledgeWarnings: true, Replacing: [new(off.Id, off.Version)], ChangeReason: "Short of staff this week"),
                HttpStatusCode.Conflict, "roster.conflicts");
            refused.EnumerateArray().ShouldContain(c => c.GetProperty("kind").GetString() == nameof(RosterConflictKind.ConsecutiveNights));
        }
        finally
        {
            // The facility's support staff go back to the rules they had.
            var now = (await hr.GetAsync<List<RosterRulesDto>>(Rules)).Single(r => r.Category == StaffCategory.Support);
            if (before.IsSet)
            {
                await hr.PutAsync<RosterRulesDto>($"{Rules}/Support", new SaveRosterRulesRequest(before.MinimumRestHours, before.RestSeverity, before.MaxHoursPerDay,
                    before.DailySeverity, before.MaxHoursPerWeek, before.WeeklySeverity, before.MaxConsecutiveNights, before.NightsSeverity, before.LeaveSeverity,
                    before.RegistrationSeverity, now.Version));
            }
            else if (now.IsSet)
            {
                using var cleared = await hr.SendRawAsync(HttpMethod.Delete, $"{Rules}/Support", null);
                cleared.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }
        }
    }
}
