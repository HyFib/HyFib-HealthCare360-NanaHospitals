using System.Net;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Integrations.Laboratory;
using HyFib.HealthCare360.Integrations.Laboratory.Astm;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.UnmatchedResults;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A lab result written with a decimal comma (review of 2 December 2026, DX-5): "9,0" was read as digit grouping, 90. A
/// comma groups digits only the Indian way (1,20,000) or the Western way (120,000), so "9,0" is not a number, from an
/// analyser or typed in, and is never stored, flagged and verified as 90. An analyser never groups digits, so any comma it
/// sends is refused.
/// </summary>
public sealed class LabDecimalCommaTests(HospitalServer server)
{
    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// DX-5: an analyser set up with a decimal comma sends a fasting sugar of "9,0". It was read as 90, a normal value that
    /// QC accepted could release with nobody looking. It is not a number: the analyser's message is kept for the lab, the
    /// test waits for its value, a person cannot put "9,0" on it, and a technician who types it is told how to write it.
    /// </summary>
    [Fact]
    public async Task A_value_with_a_decimal_comma_is_never_read_as_digits_from_an_analyser_or_typed_in()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS");

        (await AnalyserSendsAsync("EM360", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|9,0|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (line.Status, line.Value).ShouldBe((LabResultStatus.Pending, null));
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.Reason, kept.Value).ShouldBe((UnmatchedResultReason.InvalidValue, "9,0"));

        using (var assigned = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{kept.Id}/assign", new AssignUnmatchedResultRequest(line.ResultId)))
        {
            assigned.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            JsonNode.Parse(await assigned.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull()["code"]!.GetValue<string>().ShouldBe("lab.unmatched_value_invalid");
        }

        using (var typed = await lab.SendRawAsync(HttpMethod.Post, "/api/v1/lab/results", new EnterResultsRequest([new ResultEntry(line.ResultId, "9,0", null, null, null, null)])))
        {
            typed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await typed.Content.ReadAsStringAsync(Ct)).ShouldContain("write decimals with a point (3.5, not 3,5)");
        }

        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBeNull();
        var typedRight = (await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results",
            new EnterResultsRequest([new ResultEntry(line.ResultId, "90.0", null, null, null, null)]))).ShouldHaveSingleItem();
        typedRight.Value.ShouldBe("90", "written with a point, the same value is read as it is meant");
    }

    /// <summary>
    /// DX-5 (review): an analyser set to a decimal comma with three decimals sends "1,234" for 1.234. That is valid Western
    /// grouping, so it was stored as 1234, a thousand times the value. An analyser never groups digits (HL7 NM, ASTM), so any
    /// comma it sends is refused: the message is kept for the lab as an invalid value and cannot be put on the test by hand.
    /// A person who types "1,234" still means one thousand two hundred and thirty-four.
    /// </summary>
    [Fact]
    public async Task An_analysers_value_with_a_comma_is_never_read_as_grouped_digits_though_a_person_may_group_them()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, "LAB-FBS");

        (await AnalyserSendsAsync("EM360", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|1,234|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (line.Status, line.Value).ShouldBe((LabResultStatus.Pending, null), "not stored as 1234");
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.Reason, kept.Value).ShouldBe((UnmatchedResultReason.InvalidValue, "1,234"));
        kept.Detail.ShouldContain("a comma from an analyser may be a decimal comma");

        using (var assigned = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{kept.Id}/assign", new AssignUnmatchedResultRequest(line.ResultId)))
        {
            assigned.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            JsonNode.Parse(await assigned.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull()["code"]!.GetValue<string>().ShouldBe("lab.unmatched_value_invalid");
        }

        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBeNull();
        var typed = (await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results",
            new EnterResultsRequest([new ResultEntry(line.ResultId, "1,234", null, null, null, null)]))).ShouldHaveSingleItem();
        typed.Value.ShouldBe("1234", "a person groups digits the Western way");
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

    private static Task<ResultSheet> SheetAsync(ApiClient api, CreatedSample tube) => api.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");

    /// <summary>The facility's analyser results kept aside and still open, found by sample barcode, analyser or channel.</summary>
    private static async Task<IReadOnlyList<UnmatchedResultDto>> UnmatchedAsync(ApiClient lab, string search) =>
        (await lab.GetAsync<PagedResult<UnmatchedResultDto>>(
            $"/api/v1/lab/unmatched-results?search={Uri.EscapeDataString(search)}&status={UnmatchedResultStatus.Open}&pageSize=50")).Items;
}
