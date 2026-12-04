using System.Net;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Integrations.Laboratory;
using HyFib.HealthCare360.Integrations.Laboratory.Astm;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Quality;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabMasters;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.QualityControl;
using HyFib.HealthCare360.Modules.Diagnostics.Features.UnmatchedResults;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Analyser results a lab user puts on a test from the unmatched results (review of 2 December 2026: DX-1, DX-8). A value
/// put on a test by hand is verified only on its sample's own result sheet, where the pathologist reads why (the analyser
/// may have named another patient for the sample), never in bulk; and it keeps the notice about its tube's number.
/// </summary>
public sealed class LabAssignedResultTests(HospitalServer server)
{
    private const string VerifyPath = "/api/v1/lab/results/verify";

    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// DX-1: the analyser named another registered patient for the tube, and the technician, sure the analyser held stale
    /// details, put the value on the tube anyway. It is a normal value, so the worklist's "Verify normal results" verified
    /// it with nobody reading whom the analyser named. Now a bulk verification leaves it, saying why, and the sample's own
    /// sheet, which shows the reasons, verifies it.
    /// </summary>
    [Fact]
    public async Task A_value_put_on_a_tube_after_the_analyser_named_another_patient_is_never_verified_in_bulk()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS");
        (await AnalyserSendsAsync("EM360", $"P|1|{other.Uhid}", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|90|mg/dL||N||F"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        kept.Reason.ShouldBe(UnmatchedResultReason.PatientMismatch);

        await AssignAsync(lab, kept.Id, (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().ResultId);
        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (line.Status, line.Value, line.Flag, line.AssignedFromUnmatched).ShouldBe((LabResultStatus.Entered, "90", (ResultFlag?)ResultFlag.Normal, true));
        line.HeldReasons.ShouldBe([UnmatchedResultService.AssignedReason, $"{UnmatchedResultService.PatientMismatchReason} {kept.Detail}"]);

        using (var bulk = await pathologist.SendRawAsync(HttpMethod.Post, VerifyPath, new VerifyResultsRequest([line.AsSeen()], null, null, Release: false, Bulk: true)))
        {
            bulk.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "a normal value, but a person chose its tube over the analyser's word");
            var refusal = JsonNode.Parse(await bulk.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull();
            refusal["code"]!.GetValue<string>().ShouldBe("lab.bulk_not_normal");
            refusal["detail"]!.GetValue<string>().ShouldContain("put on this test by hand from the unmatched results; the analyser named another patient for the sample");
        }

        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Status.ShouldBe(LabResultStatus.Entered, "the refused bulk verification verified nothing");
        (await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest([line.AsSeen()], null, null, Release: false)))
            .Verified.ShouldBe(1, "on the sample's own sheet, with the reasons in front of the pathologist");
    }

    /// <summary>
    /// DX-8: the analyser's value came for a tube numbered before the check digit, so its test carries the notice to check
    /// the tube's label. A rerun the analyser sent without a sample id, put on the same test by hand, replaced the notice
    /// with why a person chose the test, and the verification no longer asked for the tube to be checked. The notice stays.
    /// </summary>
    [Fact]
    public async Task A_value_put_by_hand_on_a_tube_whose_number_may_have_been_mistyped_keeps_the_notice_about_the_tube()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS");
        var old = await MakeOldTubeAsync(tube, DateTimeOffset.UtcNow.AddDays(-1));
        try
        {
            (await AnalyserSendsAsync("EM360", $"O|1|{old}||^^^GLU|R", "R|1|^^^GLU|91|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
            var noticed = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
            noticed.HeldReasons.ShouldBe([TubeNumbers.NoCheckDigitNotice]);

            // A channel of this test alone, so the kept value is found among the facility's unmatched results.
            var channel = "G" + Letters(6).ToUpperInvariant();
            (await AnalyserSendsAsync("EM360", "O|1||||R", $"R|1|^^^{channel}|93|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
            await AssignAsync(lab, (await UnmatchedAsync(lab, channel)).ShouldHaveSingleItem().Id, noticed.ResultId);

            var assigned = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
            assigned.Value.ShouldBe("93");
            assigned.HeldReasons.ShouldBe([TubeNumbers.NoCheckDigitNotice, UnmatchedResultService.AssignedReason]);
            (assigned.TubeNumberNotice, assigned.AssignedFromUnmatched).ShouldBe((true, true));
            using var unacknowledged = await pathologist.SendRawAsync(HttpMethod.Post, VerifyPath, new VerifyResultsRequest([assigned.AsSeen()], null, null, Release: false));
            unacknowledged.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            JsonNode.Parse(await unacknowledged.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull()["code"]!.GetValue<string>().ShouldBe("lab.tube_number_notice");
        }
        finally
        {
            await RestoreTubeSwitchAsync();
        }
    }

    /// <summary>
    /// DX-1 (review): the technician corrects the value of a result put on its tube over the analyser's word that the sample
    /// was another patient's. The correction replaced the analyser's value and, with it, every reason the result held: the
    /// patient mismatch disappeared and the corrected value went through "Verify normal results". The doubt is about the
    /// tube, not the value, so it stays, as the tube-number notice does; why a person chose the test goes with the value.
    /// </summary>
    [Fact]
    public async Task A_value_typed_in_again_keeps_the_analysers_word_that_the_sample_was_another_patients()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS");
        (await AnalyserSendsAsync("EM360", $"P|1|{other.Uhid}", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|90|mg/dL||N||F"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        var resultId = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().ResultId;
        await AssignAsync(lab, kept.Id, resultId);

        await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results", new EnterResultsRequest([new ResultEntry(resultId, "92", null, null, null, null)]));

        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (line.Value, line.InstrumentCode, line.Flag, line.AssignedFromUnmatched).ShouldBe(("92", (string?)null, (ResultFlag?)ResultFlag.Normal, true));
        line.HeldReasons.ShouldBe([$"{UnmatchedResultService.PatientMismatchReason} {kept.Detail}"], "why a person chose the test went with the analyser's value");
        using (var bulk = await pathologist.SendRawAsync(HttpMethod.Post, VerifyPath, new VerifyResultsRequest([line.AsSeen()], null, null, Release: false, Bulk: true)))
        {
            bulk.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "a normal value typed in, on a tube the analyser said was another patient's");
            var refusal = JsonNode.Parse(await bulk.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull();
            refusal["code"]!.GetValue<string>().ShouldBe("lab.bulk_not_normal");
            refusal["detail"]!.GetValue<string>().ShouldContain("(the analyser named another patient for the sample)");
        }

        (await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest([line.AsSeen()], null, null, Release: false)))
            .Verified.ShouldBe(1, "on the sample's own sheet, with the doubt in front of the pathologist");
    }

    /// <summary>
    /// DX-1 (review): the analyser sends the tube again, now under no patient's name, with its QC accepted and the value
    /// normal. It was auto-validated, the doubt erased with the value it came with. The doubt stays, and the result waits.
    /// </summary>
    [Fact]
    public async Task An_analysers_next_value_is_never_auto_validated_over_its_word_that_the_sample_was_another_patients()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS");
        (await AnalyserSendsAsync("EM360", $"P|1|{other.Uhid}", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|90|mg/dL||N||F"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        await AssignAsync(lab, kept.Id, (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().ResultId);
        await Em360RanGlucoseQcTodayAsync(lab);

        (await AnalyserSendsAsync("EM360", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|91|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (line.Value, line.InstrumentCode, line.Status, line.AutoValidated).ShouldBe(("91", "EM360", LabResultStatus.Entered, false),
            "QC passed today and the value is normal, yet it waits for a person");
        line.HeldReasons.ShouldBe([$"{UnmatchedResultService.PatientMismatchReason} {kept.Detail}"]);
        line.AssignedFromUnmatched.ShouldBeTrue();
    }

    /// <summary>
    /// Review item 5: an albumin the analyser sent under another patient's name, put on the tube by hand, and the globulin
    /// and A/G ratio HC360 calculates from it once the total protein is typed in. The calculated values are worked from that
    /// doubt, so "Verify normal results" leaves them for the sample's own sheet too; the total protein is not.
    /// </summary>
    [Fact]
    public async Task A_value_calculated_from_a_result_put_on_its_test_by_hand_is_never_verified_in_bulk()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var other = await LabVerificationTests.RegisterPatientAsync(server);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-LFT");
        (await AnalyserSendsAsync("EM360", $"P|1|{other.Uhid}", $"O|1|{tube.Barcode}||^^^ALB|R", "R|1|^^^ALB|4.1|g/dL||N||F"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        var sheet = await SheetAsync(lab, tube);
        await AssignAsync(lab, kept.Id, sheet.Lines.Single(l => l.TestCode == "ALB").ResultId);

        await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results",
            new EnterResultsRequest([new ResultEntry(sheet.Lines.Single(l => l.TestCode == "TP").ResultId, "7.2", null, null, null, null)]));

        sheet = await SheetAsync(lab, tube);
        var globulin = sheet.Lines.Single(l => l.TestCode == "GLOB");
        (globulin.Value, globulin.IsCalculated, globulin.CalculatedFromAssigned, globulin.AssignedFromUnmatched).ShouldBe(("3.1", true, true, false));
        sheet.Lines.Single(l => l.TestCode == "AGR").CalculatedFromAssigned.ShouldBeTrue("the A/G ratio reads the albumin too");
        sheet.Lines.Single(l => l.TestCode == "TP").CalculatedFromAssigned.ShouldBeFalse("typed in, and not worked from the albumin");
        using var bulk = await pathologist.SendRawAsync(HttpMethod.Post, VerifyPath, new VerifyResultsRequest([globulin.AsSeen()], null, null, Release: false, Bulk: true));
        bulk.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await bulk.Content.ReadAsStringAsync(Ct)).ShouldContain("(calculated from a result put on its test by hand from the unmatched results)");
    }

    /// <summary>
    /// The EM 360 runs each of its glucose controls today, on its target mean, so today's QC for glucose on it is accepted
    /// and its results may auto-validate.
    /// </summary>
    private static async Task Em360RanGlucoseQcTodayAsync(ApiClient lab)
    {
        var fbs = (await lab.GetAsync<PagedResult<LabTestListItem>>("/api/v1/lab/tests?search=LAB-FBS")).Items.Single(t => t.Code == "LAB-FBS");
        var controls = (await lab.GetAsync<List<QcLotDto>>($"/api/v1/lab/qc/lots?labTestId={fbs.Id}"))
            .Where(l => l.InstrumentCode == "EM360" && !l.IsExpired).ToList();
        controls.ShouldNotBeEmpty();
        foreach (var control in controls)
        {
            (await lab.PostAsync<QcRunDto>("/api/v1/lab/qc/runs", new RecordQcRunRequest(control.Id, control.TargetMean, null))).Outcome.ShouldBe(QcOutcome.Accepted);
        }
    }

    /// <summary>
    /// An ASTM E1394 message from the analyser, read by the gateway's own mapper and handed to the LIS as the analyser's
    /// session hands it. Null when the gateway found no results in it.
    /// </summary>
    private async Task<LabSubmitOutcome?> AnalyserSendsAsync(string code, params string[] records)
    {
        var raw = string.Join("\r", [$@"H|\^&|||{code}|||||||P|1", .. records, "L|1|N"]);
        var results = AstmMessageMapper.MapResults(AstmRecords.Parse(raw), code, raw, DateTimeOffset.UtcNow, India);
        if (results.Count == 0)
        {
            return null;
        }

        var instrument = new LabInstrumentSettings { Code = code, Name = code, Protocol = LabProtocol.Astm };
        return await server.Services.GetRequiredService<ILabMessageProcessor>().SubmitResultsAsync(instrument, results, raw, Ct);
    }

    /// <summary>
    /// Makes <paramref name="tube"/> a tube from before the check digit: a number of the old series with no check digit, made
    /// three days before <paramref name="since"/>, the moment tube numbers gained their check digit. Returns the number.
    /// </summary>
    private async Task<string> MakeOldTubeAsync(CreatedSample tube, DateTimeOffset since)
    {
        string old;
        do
        {
            old = "95" + Digits(8);
        }
        while (DammCheckDigit.Verifies(old));

        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetAsync<DateTimeOffset?>(TubeNumbers.CheckDigitSinceSetting, since, cancellationToken: Ct);
        await settings.RemoveAsync(TubeNumbers.LegacyGraceDaysSetting, null, Ct);
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<LabSample>().IgnoreQueryFilters().Where(s => s.Id == tube.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Barcode, old).SetProperty(x => x.CreatedAt, since.AddDays(-3)), Ct))
            .ShouldBe(1);
        return old;
    }

    /// <summary>The tests' database numbers every tube with a check digit: no switch is recorded, and the grace period is the default.</summary>
    private async Task RestoreTubeSwitchAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.RemoveAsync(TubeNumbers.CheckDigitSinceSetting, null, Ct);
        await settings.RemoveAsync(TubeNumbers.LegacyGraceDaysSetting, null, Ct);
    }

    private static Task<ResultSheet> SheetAsync(ApiClient api, CreatedSample tube) => api.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");

    /// <summary>The facility's analyser results kept aside and still open, found by sample barcode, analyser or channel.</summary>
    private static async Task<IReadOnlyList<UnmatchedResultDto>> UnmatchedAsync(ApiClient lab, string search) =>
        (await lab.GetAsync<PagedResult<UnmatchedResultDto>>(
            $"/api/v1/lab/unmatched-results?search={Uri.EscapeDataString(search)}&status={UnmatchedResultStatus.Open}&pageSize=50")).Items;

    private static async Task AssignAsync(ApiClient lab, Guid unmatchedId, Guid resultId)
    {
        using var assigned = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{unmatchedId}/assign", new AssignUnmatchedResultRequest(resultId));
        assigned.StatusCode.ShouldBe(HttpStatusCode.NoContent, await assigned.Content.ReadAsStringAsync(Ct));
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
