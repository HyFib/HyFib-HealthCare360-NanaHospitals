using HyFib.HealthCare360.Integrations.Laboratory;
using HyFib.HealthCare360.Integrations.Laboratory.Astm;
using HyFib.HealthCare360.Modules.Diagnostics;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabMasters;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Outsourcing;
using HyFib.HealthCare360.Modules.Diagnostics.Features.UnmatchedResults;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's lab order, report or result opens their record, as opening it does (EHR-07):
/// retrying their order's charges, cancelling its test, receiving a reference laboratory's report of it, releasing or
/// amending their report, putting an analyser's unmatched result on their test, and putting a value the analyser read from
/// their tube on another patient's test (the unmatched list withholds it) are refused to a user who may not open the record,
/// and nothing of the patient's changes; a break-the-glass grant, or the restricted-read permission, lets them through.
/// Their siblings (opening the order and the report, entering, verifying and reopening a result) already checked; these six
/// did not when the check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class LabActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string FastingSugar = "LAB-FBS";

    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["retry-charges", "cancel-item", "receive-report", "release", "amend", "assign", "assign-from"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync(action);
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "lab " + action, Permission(action));
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Post, Path(action, record), Body(action, record));
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");
        (await DoneAsync(action, record)).ShouldBeFalse($"a refused {action} is not done");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await user.PostAsync(Path(action, record), Body(action, record));
        (await DoneAsync(action, record)).ShouldBeTrue($"{action} is done once the glass is broken");

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync(action);
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "lab " + action, Permission(action));
        await mayOpen.PostAsync(Path(action, another), Body(action, another));
        (await DoneAsync(action, another)).ShouldBeTrue($"{action} is done by one who may open the record");
    }

    private static string Permission(string action) => action switch
    {
        "retry-charges" or "cancel-item" => DiagnosticsPermissions.LabOrdersCreate,
        "receive-report" or "assign" or "assign-from" => DiagnosticsPermissions.LabResultsEnter,
        "release" or "amend" => DiagnosticsPermissions.LabResultsVerify,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static string Path(string action, Record record) => action switch
    {
        "retry-charges" => $"/api/v1/lab/orders/{record.OrderId}/charges/retry",
        "cancel-item" => $"/api/v1/lab/orders/items/{record.ItemId}/cancel",
        "receive-report" => $"/api/v1/lab/outsourcing/items/{record.ItemId}/receive",
        "release" => $"/api/v1/lab/reports/{record.ReportId}/release",
        "amend" => $"/api/v1/lab/reports/{record.ReportId}/amend",
        "assign" or "assign-from" => $"/api/v1/lab/unmatched-results/{record.UnmatchedId}/assign",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object? Body(string action, Record record) => action switch
    {
        "retry-charges" or "release" => null,
        "cancel-item" => new CancelLabItemRequest("Ordered in error at the counter"),
        "receive-report" => new ReceiveExternalReportRequest("MRL-RR-" + Digits(6), null),
        "amend" => new AmendReportRequest("Transcription error: the analyser printout reads 96", [new AmendmentChange(record.ResultId, "96", null, null, null)], null),
        "assign" or "assign-from" => new AssignUnmatchedResultRequest(record.ResultId),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>Whether the action's change is in the database; read there, as the patient's order item carries no patient id of its own.</summary>
    private async Task<bool> DoneAsync(string action, Record record)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var items = db.Set<LabOrderItem>().IgnoreQueryFilters().AsNoTracking().Where(i => i.Id == record.ItemId);
        var reports = db.Set<LabReport>().IgnoreQueryFilters().AsNoTracking().Where(r => r.Id == record.ReportId);
        return action switch
        {
            "retry-charges" => await items.AnyAsync(i => i.ChargeId != null && i.ChargeError == null, Ct),
            "cancel-item" => await items.AnyAsync(i => i.Status == LabOrderItemStatus.Cancelled, Ct),
            "receive-report" => await items.AnyAsync(i => i.ExternalReportReceivedAt != null, Ct),
            "release" => await reports.AnyAsync(r => r.Status == LabReportStatus.Released, Ct),
            "amend" => await reports.AnyAsync(r => r.Status == LabReportStatus.Amended && r.Revision == 1, Ct),
            "assign" or "assign-from" => await db.Set<LabResult>().IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(r => r.Id == record.ResultId && r.Status == LabResultStatus.Entered && r.ValueText == "93", Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
    }

    /// <summary>
    /// A new patient with what the action works on, made through the API as the lab's own staff make it while the record is
    /// open (<see cref="LabVerificationTests"/>), then made restricted (VIP): a fasting sugar ordered at the counter, its
    /// charge then lost as when Billing did not answer, to retry and to cancel; its tube
    /// received and sent to the reference laboratory, for the laboratory's report; its result entered and verified, to
    /// release, and released, to amend; an analyser's glucose for no tube, kept aside, to put on the tube's test; and one the
    /// analyser read from the patient's tube on a channel none of its tests maps, kept aside, to put on another patient's test.
    /// </summary>
    private async Task<Record> RestrictedRecordAsync(string action)
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var patient = (await LabVerificationTests.RegisterPatientAsync(server)).Id;
        var record = action switch
        {
            "retry-charges" or "cancel-item" => await OrderedAsync(lab, patient, chargeLost: action == "retry-charges"),
            "receive-report" => await SentOutAsync(lab, patient),
            "release" or "amend" => await VerifiedAsync(lab, patient, released: action == "amend"),
            "assign" => await KeptAsideAsync(patient),
            "assign-from" => await KeptFromTubeAsync(patient),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
        await RestrictedRecords.MakeVipAsync(server, patient);
        return record;
    }

    private async Task<Record> OrderedAsync(ApiClient lab, Guid patientId, bool chargeLost)
    {
        var order = await lab.PostAsync<LabOrderCreated>("/api/v1/lab/orders", new CreateLabOrderRequest(
            patientId, null, [await FastingSugarAsync(lab)], OrderPriority.Routine, LabOrderSource.WalkIn, null, null, null));
        order.ChargeWarnings.ShouldBeEmpty("the counter order is charged");
        var record = new Record(patientId) { OrderId = order.Id, ItemId = await OnlyItemAsync(patientId) };
        if (chargeLost)
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<LabOrderItem>().IgnoreQueryFilters()
                .Where(i => i.Id == record.ItemId)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ChargeId, (Guid?)null).SetProperty(i => i.ChargeError, "Billing did not answer (test)"), Ct);
        }

        return record;
    }

    private async Task<Record> SentOutAsync(ApiClient lab, Guid patientId)
    {
        await LabVerificationTests.ReceivedSampleAsync(server, FastingSugar, patientId);
        var record = new Record(patientId) { ItemId = await OnlyItemAsync(patientId) };
        var referenceLab = (await lab.GetAsync<List<ReferralLabDto>>("/api/v1/lab/referral-labs")).Single(l => l.Code == "MRL").Id;
        await lab.PostAsync($"/api/v1/lab/outsourcing/items/{record.ItemId}/send", new SendOutRequest(referenceLab, "AWB-" + Digits(8)));
        return record;
    }

    private async Task<Record> VerifiedAsync(ApiClient lab, Guid patientId, bool released)
    {
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, FastingSugar, patientId);
        var lines = await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { [FastingSugar] = "92" });
        await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest(lines.AsSeen(), null, null, Release: released));
        await using var scope = server.Services.CreateAsyncScope();
        var reportId = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<LabReport>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.PatientId == patientId).Select(r => r.Id).SingleAsync(Ct);
        return new Record(patientId) { ReportId = reportId, ResultId = lines.ShouldHaveSingleItem().ResultId };
    }

    private async Task<Record> KeptAsideAsync(Guid patientId)
    {
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, FastingSugar, patientId);

        // On a channel of this test alone, so the kept value is found among the facility's unmatched results.
        var channel = "G" + Letters(6).ToUpperInvariant();
        var raw = string.Join("\r", @"H|\^&|||EM360|||||||P|1", "O|1||||R", $"R|1|^^^{channel}|93|mg/dL||N||F", "L|1|N");
        var results = AstmMessageMapper.MapResults(AstmRecords.Parse(raw), "EM360", raw, DateTimeOffset.UtcNow, India);
        var instrument = new LabInstrumentSettings { Code = "EM360", Name = "EM360", Protocol = LabProtocol.Astm };
        (await server.Services.GetRequiredService<ILabMessageProcessor>().SubmitResultsAsync(instrument, results, raw, Ct)).Accepted.ShouldBeTrue();

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return new Record(patientId)
        {
            ResultId = await db.Set<LabResult>().IgnoreQueryFilters().AsNoTracking().Where(r => r.SampleId == tube.Id).Select(r => r.Id).SingleAsync(Ct),
            UnmatchedId = await db.Set<UnmatchedLabResult>().IgnoreQueryFilters().AsNoTracking().Where(u => u.ChannelCode == channel).Select(u => u.Id).SingleAsync(Ct),
        };
    }

    /// <summary>
    /// A glucose the analyser read from the patient's tube on a channel none of its tests maps, kept aside with the tube's
    /// patient (<see cref="UnmatchedResultReason.NoMatchingTest"/>), and another patient's fasting sugar to put it on.
    /// </summary>
    private async Task<Record> KeptFromTubeAsync(Guid patientId)
    {
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, FastingSugar, patientId);
        var other = (await LabVerificationTests.RegisterPatientAsync(server)).Id;
        var otherTube = await LabVerificationTests.ReceivedSampleAsync(server, FastingSugar, other);

        var channel = "G" + Letters(6).ToUpperInvariant();
        var raw = string.Join("\r", @"H|\^&|||EM360|||||||P|1", $"O|1|{tube.Barcode}||^^^GLU|R", $"R|1|^^^{channel}|93|mg/dL||N||F", "L|1|N");
        var results = AstmMessageMapper.MapResults(AstmRecords.Parse(raw), "EM360", raw, DateTimeOffset.UtcNow, India);
        var instrument = new LabInstrumentSettings { Code = "EM360", Name = "EM360", Protocol = LabProtocol.Astm };
        (await server.Services.GetRequiredService<ILabMessageProcessor>().SubmitResultsAsync(instrument, results, raw, Ct)).Accepted.ShouldBeTrue();

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var kept = await db.Set<UnmatchedLabResult>().IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.ChannelCode == channel, Ct);
        kept.PatientId.ShouldBe(patientId, "the kept value names the tube's patient");
        return new Record(patientId)
        {
            ResultId = await db.Set<LabResult>().IgnoreQueryFilters().AsNoTracking().Where(r => r.SampleId == otherTube.Id).Select(r => r.Id).SingleAsync(Ct),
            UnmatchedId = kept.Id,
        };
    }

    private static async Task<Guid> FastingSugarAsync(ApiClient lab) =>
        (await lab.GetAsync<PagedResult<LabTestListItem>>($"/api/v1/lab/tests?search={FastingSugar}")).Items.Single(t => t.Code == FastingSugar).Id;

    /// <summary>The one test the new patient has been ordered.</summary>
    private async Task<Guid> OnlyItemAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await db.Set<LabOrderItem>().IgnoreQueryFilters()
            .Where(i => db.Set<LabOrder>().IgnoreQueryFilters().Any(o => o.Id == i.LabOrderId && o.PatientId == patientId))
            .Select(i => i.Id).SingleAsync(Ct);
    }

    /// <summary>The patient and what of theirs the action works on.</summary>
    private sealed record Record(Guid PatientId)
    {
        public Guid OrderId { get; init; }
        public Guid ItemId { get; init; }
        public Guid ReportId { get; init; }
        public Guid ResultId { get; init; }
        public Guid UnmatchedId { get; init; }
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
