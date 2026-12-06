using System.Linq.Expressions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.SupportServices;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Cssd;
using HyFib.HealthCare360.Modules.SupportServices.Features.Cssd;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A recall traces a failed sterilizer load to the patients its packs were used on. A restricted (VIP) patient shows in that
/// trace as initials to a user who may not open the record, and the UHID stays; a break-the-glass grant, or the
/// restricted-read permission, shows the name. The recall's alert, kept and read later by CSSD, OT and quality staff, names such a
/// patient by the initials whoever asks. The trace and the alert named every patient in full when the restricted-record
/// check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class CssdActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string Loads = "/api/v1/cssd/loads";
    private const string Issues = "/api/v1/cssd/issues";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_recall_traces_a_restricted_patient_by_initials_until_the_glass_is_broken_and_by_name_to_one_who_may_open_the_record_and_its_alert_never_names_them()
    {
        var cssd = await server.SignInAsync(HospitalServer.Users.CssdTechnician);
        var sterilizer = $"Autoclave {Guid.NewGuid():N}";
        var major = (await cssd.GetAsync<List<InstrumentSetDto>>("/api/v1/cssd/sets")).Single(s => s.Code == "MAJOR-TRAY");
        var theatre = (await cssd.GetAsync<List<LookupItem>>("/api/v1/masters/lookups/departments"))[0].Id;
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // A load that went out early, one of its packs used on the patient; then a later load's BI fails and recalls it.
        var thursday = DateTimeOffset.UtcNow.AddHours(-2);
        await CssdSterilizers.QualifyAsync(server, cssd, sterilizer, thursday.AddDays(-3));
        var early = await RunAsync(cssd, Load(sterilizer, major.Id, 2, biologicalIndicator: false), thursday.AddDays(-2));
        early = await cssd.PostAsync<LoadDto>($"{Loads}/{early.Id}/release-early", new EarlyReleaseRequest("Elective list of the day; no BI test cycle was run on this sterilizer that morning"));
        var used = (await cssd.PostAsync<List<SetIssueDto>>(Issues, new IssuePacksRequest(theatre, null, "Scrub nurse", [early.Packs[0].Id]))).Single();
        await cssd.PostAsync($"{Issues}/{used.Id}/use", new RecordPackUseRequest(patient.Id, null));
        var test = await RunAsync(cssd, Load(sterilizer, major.Id, 1, biologicalIndicator: true), thursday);
        test = await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/release");

        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        var fullName = await RestrictedRecords.FullNameAsync(server, patient.Id);
        var since = DateTimeOffset.UtcNow;
        await cssd.PostAsync<LoadDto>($"{Loads}/{test.Id}/biological-indicator", new BiologicalIndicatorRequest(IndicatorResult.Fail, "BI-THU"));

        async Task<(string? Name, string? Uhid)> TraceAsync(ApiClient user)
        {
            var item = (await user.GetAsync<RecallReport>($"{Loads}/{test.Id}/recall")).Issues.ShouldHaveSingleItem();
            item.PatientId.ShouldBe(patient.Id);
            return (item.PatientName, item.PatientUhid);
        }

        // The alert names the patient by the initials, with the UHID, though the technician who read the BI may not open the
        // record; so does the trace, to a user who may not open it. Both are checked at once, so neither hides the other.
        var alerts = await AlertsAsync(n => n.CreatedAt >= since && n.Title.StartsWith($"CSSD recall: load {test.CycleNumber}"));
        var reader = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "cssd recall", SupportServicesPermissions.CssdRecalls);
        var traced = await TraceAsync(reader);
        alerts.ShouldSatisfyAllConditions(
            () => alerts.ShouldNotBeEmpty(),
            () => alerts.ShouldAllBe(a => a.Body != null && a.Body.Contains(PatientNames.Restricted(fullName) + $" ({patient.Uhid})") && !a.Body.Contains(fullName)),
            () => traced.ShouldBe((PatientNames.Restricted(fullName), patient.Uhid)));

        await RestrictedRecordActors.BreakGlassAsync(reader, patient.Id);
        (await TraceAsync(reader)).ShouldBe((fullName, patient.Uhid));

        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "cssd recall", SupportServicesPermissions.CssdRecalls);
        (await TraceAsync(mayOpen)).ShouldBe((fullName, patient.Uhid));
    }

    private async Task<LoadDto> RunAsync(ApiClient cssd, CreateLoadRequest request, DateTimeOffset startedAt)
    {
        var load = await cssd.PostAsync<LoadDto>(Loads, request);
        await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/start");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SterilizationLoad>().IgnoreQueryFilters()
                .Where(l => l.Id == load.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.StartedAt, startedAt).SetProperty(l => l.LoadedAt, startedAt.AddMinutes(-15)), Ct)).ShouldBe(1);
        }

        return await cssd.PostAsync<LoadDto>($"{Loads}/{load.Id}/complete", new CompleteLoadRequest(134m, 210m, 4, IndicatorResult.Pass));
    }

    private static CreateLoadRequest Load(string sterilizer, Guid setId, int packs, bool biologicalIndicator) =>
        new(sterilizer, SterilizationMethod.Steam, "134 °C instruments", false, null, null, [new LoadPackInput(setId, packs)], biologicalIndicator);

    private async Task<List<UserNotification>> AlertsAsync(Expression<Func<UserNotification, bool>> which)
    {
        for (var waited = TimeSpan.Zero; ; waited += TimeSpan.FromSeconds(1))
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var alerts = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
                    .Where(which).ToListAsync(Ct);
                if (alerts.Count > 0 || waited >= TimeSpan.FromMinutes(1))
                {
                    return alerts;
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }
    }

    private sealed record LookupItem(Guid Id, string Code, string Name);
}
