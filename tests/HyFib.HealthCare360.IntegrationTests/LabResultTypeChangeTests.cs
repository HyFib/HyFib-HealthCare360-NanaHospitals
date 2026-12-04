using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabMasters;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// DX-6: a test whose results change from numbers to text is no longer read against its critical low and high limits, so
/// the lab stops calling the doctor for such values, as when the limits are taken away. Where the lab asks for a second
/// pathologist, taking them away waits for another pathologist; changing the result type did not. Now the type changes
/// only once no critical limit is left unread: the limits are taken away under the reference intervals, as any loosening.
/// </summary>
public sealed class LabResultTypeChangeTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Where_the_lab_asks_for_a_second_pathologist_a_test_with_critical_limits_is_not_turned_into_text()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var test = await NewAnalyteAsync(admin);
        test = await RangesAsync(admin, test, Interval(criticalLow: 2.5m, criticalHigh: 6.5m));

        await using (await SeparateVerifierAsync())
        {
            using (var refused = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/lab/tests/{test.Id}", Save(test, LabResultType.Text)))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
                var problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull();
                problem["errors"]!["resultType"]![0]!.GetValue<string>().ShouldBe(
                    $"{test.Name}'s critical limits are not used once its results are free text (critical low 2.5, critical high 6.5): the lab would stop " +
                    "calling the doctor for such values. Take them away under Reference ranges first, where another pathologist approves it, then change " +
                    "the result type.");
            }

            (await TestAsync(admin, test.Id)).ResultType.ShouldBe(LabResultType.Numeric, "nothing of the refused change is saved");

            // Any other change of the test is saved as before.
            using var other = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/lab/tests/{test.Id}", Save(test, LabResultType.Numeric, tatHours: 6));
            other.StatusCode.ShouldBe(HttpStatusCode.NoContent, await other.Content.ReadAsStringAsync(Ct));
        }

        // Without a second pathologist, the one pathologist decides, as for the limits themselves.
        test = await TestAsync(admin, test.Id);
        using var alone = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/lab/tests/{test.Id}", Save(test, LabResultType.Text));
        alone.StatusCode.ShouldBe(HttpStatusCode.NoContent, await alone.Content.ReadAsStringAsync(Ct));
        (await TestAsync(admin, test.Id)).ResultType.ShouldBe(LabResultType.Text);
    }

    [Fact]
    public async Task Once_another_pathologist_has_taken_the_critical_limits_away_the_result_type_changes()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var test = await NewAnalyteAsync(admin);
        test = await RangesAsync(admin, test, Interval(criticalLow: 2.5m, criticalHigh: 6.5m));

        await using (await SeparateVerifierAsync())
        {
            using var asked = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/lab/tests/{test.Id}/ranges",
                new SetRangesRequest([Interval(null, null)], test.Version, "The test is reported in words from next month"));
            asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync(Ct));
            await MakerChecker.ApproveAsync(pathologist, (await asked.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull());

            test = await TestAsync(admin, test.Id);
            test.Ranges.ShouldHaveSingleItem().ShouldSatisfyAllConditions(r => r.CriticalLow.ShouldBeNull(), r => r.CriticalHigh.ShouldBeNull());
            using var changed = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/lab/tests/{test.Id}", Save(test, LabResultType.Text));
            changed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await changed.Content.ReadAsStringAsync(Ct));
            (await TestAsync(admin, test.Id)).ResultType.ShouldBe(LabResultType.Text);
        }
    }

    private static ReferenceRangeDto Interval(decimal? criticalLow, decimal? criticalHigh) =>
        new(null, null, 0, null, 3.5m, 5.1m, criticalLow, criticalHigh, null, null, null);

    /// <summary>A numeric analyte of this test alone, so no other test's results or limits change.</summary>
    private static async Task<LabTestDetail> NewAnalyteAsync(ApiClient admin)
    {
        var code = "TYPE" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var created = await admin.PostAsync<JsonObject>("/api/v1/lab/tests", new SaveLabTestRequest(
            code, $"Type change analyte {code}", null, LabSection.Biochemistry, SpecimenType.Serum, ContainerType.Plain, null, 4, null, null, null,
            IsOrderable: false, IsPanel: false, LabResultType.Numeric, "mmol/L", 1, null, null, null, null, AllowAutoValidation: false, null, false,
            null, null, 0, IsActive: true, null));
        return await TestAsync(admin, created["id"]!.GetValue<Guid>());
    }

    private static SaveLabTestRequest Save(LabTestDetail t, LabResultType resultType, int? tatHours = null) => new(
        t.Code, t.Name, t.ShortName, t.Section, t.SpecimenType, t.Container, t.Method, tatHours ?? t.TatHours, t.Loinc, t.LoincName, t.ServiceItemId,
        t.IsOrderable, t.IsPanel, resultType, t.Unit, t.Decimals, t.Options, t.InstrumentChannelCodes, t.QcGroup, t.DeltaThresholdPercent,
        t.AllowAutoValidation, t.Preparation, t.DrawSeparately, t.Interpretation, t.DefaultReferralLabId, t.DisplayOrder, t.IsActive, t.Version);

    private static async Task<LabTestDetail> RangesAsync(ApiClient admin, LabTestDetail test, ReferenceRangeDto range)
    {
        using var response = await admin.SendRawAsync(HttpMethod.Put, $"/api/v1/lab/tests/{test.Id}/ranges", new SetRangesRequest([range], test.Version));
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        return await TestAsync(admin, test.Id);
    }

    private static Task<LabTestDetail> TestAsync(ApiClient api, Guid id) => api.GetAsync<LabTestDetail>($"/api/v1/lab/tests/{id}");

    /// <summary>Turns on the facility's second pathologist; disposing turns it off again.</summary>
    private async Task<IAsyncDisposable> SeparateVerifierAsync()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId
                         ?? throw new InvalidOperationException("The hospital administrator has no facility.");
        await admin.SaveSettingAsync(LabResultService.SeparateVerifierSetting, new SaveSettingRequest(JsonValue.Create(true), facilityId, false, null));
        return new Restore(async () =>
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(LabResultService.SeparateVerifierSetting, facilityId, Ct);
        });
    }

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
