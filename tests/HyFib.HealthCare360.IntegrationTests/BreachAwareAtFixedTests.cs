using System.Net;
using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Modules.Privacy.Features.Breaches;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// When the hospital became aware of a breach starts the Board's 72 hours: it can be corrected while the breach is being
/// recorded, and is fixed once the Board has been told (review IV-8), so a report sent late cannot be made to look on time
/// by moving it. The rest of the breach can still be filled in.
/// </summary>
public sealed class BreachAwareAtFixedTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_time_the_hospital_became_aware_is_fixed_once_the_Board_is_told()
    {
        var officer = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var aware = DateTimeOffset.UtcNow.AddHours(-80);
        var created = await officer.PostAsync<BreachCreated>("/api/v1/privacy/breaches", Breach(aware.AddHours(-1), null));
        var path = $"/api/v1/privacy/breaches/{created.Id}";

        // Corrected while it is being recorded.
        var recorded = await officer.GetAsync<BreachDetail>(path);
        await officer.PutAsync(path, Breach(aware, recorded.Version));
        (await officer.GetAsync<BreachDetail>(path)).AwareAt.ShouldBe(aware, TimeSpan.FromMilliseconds(1));

        // The Board is told; the report is now overdue (80 hours).
        await officer.PostAsync($"{path}/board-informed", new BoardInformedRequest(aware.AddHours(2), "DPB/INT/1"));
        var informed = await officer.GetAsync<BreachDetail>(path);
        informed.ReportOverdue.ShouldBeTrue();

        // Moving it ten hours later would put the report back on time: refused, and nothing changes.
        using (var moved = await officer.SendRawAsync(HttpMethod.Put, path, Breach(aware.AddHours(10), informed.Version)))
        {
            moved.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var problem = await moved.Content.ReadAsStringAsync(Ct);
            problem.ShouldContain("awareAt");
            problem.ShouldContain("cannot change once the Board has been told");
        }

        var after = await officer.GetAsync<BreachDetail>(path);
        (after.ReportDueAt, after.ReportOverdue).ShouldBe((informed.ReportDueAt, true));

        // The rest is filled in as before, the time sent back as the form shows it, to the minute.
        var toTheMinute = new DateTimeOffset(after.AwareAt.UtcTicks - (after.AwareAt.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        await officer.PutAsync(path, Breach(toTheMinute, after.Version) with { Cause = "A member of staff chose the wrong address." });
        var filled = await officer.GetAsync<BreachDetail>(path);
        (filled.Cause, filled.ReportDueAt).ShouldBe(("A member of staff chose the wrong address.", informed.ReportDueAt));
    }

    private static SaveBreachRequest Breach(DateTimeOffset aware, uint? version) => new(
        "Discharge summaries e-mailed to the wrong address", "Two discharge summaries were e-mailed to another patient.", aware, aware.AddHours(-1), null,
        [BreachNature.Confidentiality], "Ward e-mail", [BreachDataCategory.Health], 2, null, null, null, null, null, null, null, version);
}
