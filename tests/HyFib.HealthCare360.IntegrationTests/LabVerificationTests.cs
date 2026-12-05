using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Quality;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabMasters;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Diagnostics.Features.QualityControl;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The pathologist's sign-off over the real API: a critical value is verified only once the call to the clinician is
/// documented with read-back (LIS-05), so it can never reach the report without anyone having been told; and while
/// today's QC of an assay has failed, its results are verified only with a pathologist's audited override, or once QC
/// passes again (LIS-06).
/// </summary>
public sealed class LabVerificationTests(HospitalServer server)
{
    private const string VerifyPath = "/api/v1/lab/results/verify";
    private const string OverrideReason = "Patient values match the previous run and the level 2 control is in range";

    /// <summary>An adult's electrolytes, every value within its interval.</summary>
    private static readonly Dictionary<string, string> NormalElectrolytes = new() { ["NA"] = "138", ["K"] = "4.2", ["CL"] = "101", ["HCO3"] = "24" };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_critical_value_is_verified_only_once_the_call_to_the_doctor_is_documented()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);

        // The technician enters a tube of electrolytes: the potassium is critically high, sodium, chloride and bicarbonate
        // are normal.
        var tube = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var lines = await EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "138", ["K"] = "7.2", ["CL"] = "101", ["HCO3"] = "24" });
        var potassium = lines.Single(l => l.TestCode == "K");
        potassium.Flag.ShouldBe(ResultFlag.CriticalHigh);
        potassium.IsCritical.ShouldBeTrue();
        lines.Where(l => l.TestCode != "K").ShouldAllBe(l => !l.IsCritical);
        var tubeResults = lines.AsSeen();

        // Nobody has told the doctor yet: the pathologist cannot verify the tube, and the refusal names the critical value.
        var refused = await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest(tubeResults, null, null, Release: false));
        refused.GetProperty("code").GetString().ShouldBe("lab.critical_call_required");
        refused.GetProperty("data").GetProperty("results").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ShouldBe([potassium.ResultId]);
        (await SheetAsync(lab, tube)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered, "nothing on the tube is verified");

        // The technician phones the duty doctor, who reads the value back, and documents the call.
        await lab.PostAsync<Guid>($"/api/v1/lab/results/{potassium.ResultId}/critical-calls", new CriticalCallDetails(
            "Dr. Meena Iyer", "Duty doctor, casualty", null, CommunicationMethod.Phone, DateTimeOffset.UtcNow.AddMinutes(-2), ReadBackConfirmed: true,
            "Repeat sample and ECG advised"));
        (await SheetAsync(lab, tube)).Lines.Single(l => l.TestCode == "K").HasCriticalCall.ShouldBeTrue();

        // Now the tube is verified, and the call is not asked for again.
        var verified = await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(tubeResults, null, null, Release: false));
        verified.Verified.ShouldBe(4);
        verified.CriticalCallsRecorded.ShouldBe(0, "the call was documented before the verification");
        (await SheetAsync(lab, tube)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Verified);

        // The critical call register shows what was found, who was told, how, and that the value was read back.
        var call = await RegisteredCallAsync(pathologist, potassium.ResultId);
        call.Finding.ShouldBe("Potassium 7.2 mmol/L (CriticalHigh)");
        (call.InformedPersonName, call.Method, call.ReadBackConfirmed).ShouldBe(("Dr. Meena Iyer", CommunicationMethod.Phone, true));
    }

    [Fact]
    public async Task Where_the_lab_asks_for_a_second_person_whoever_entered_a_result_does_not_verify_it()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId
                         ?? throw new InvalidOperationException("The hospital administrator has no facility.");
        var own = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var entered = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var normal = new Dictionary<string, string> { ["NA"] = "138", ["K"] = "4.2", ["CL"] = "101", ["HCO3"] = "24" };
        var ownResults = (await EnterAsync(pathologist, own, normal)).AsSeen();
        var labResults = (await EnterAsync(lab, entered, normal)).AsSeen();

        await server.SaveSettingAsync(admin, LabResultService.SeparateVerifierSetting, new SaveSettingRequest(JsonValue.Create(true), facilityId, false, null));
        try
        {
            var refused = await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest(ownResults, null, null, Release: false));
            refused.GetProperty("code").GetString().ShouldBe("lab.verify_own_result");
            (await SheetAsync(pathologist, own)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered);

            (await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(labResults, null, null, Release: false))).Verified.ShouldBe(4);
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(LabResultService.SeparateVerifierSetting, facilityId, Ct);
        }

        // A lab with one pathologist, the default: the pathologist verifies what they entered.
        (await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(ownResults, null, null, Release: false))).Verified.ShouldBe(4);
    }

    [Fact]
    public async Task A_call_documented_with_the_verification_is_recorded_before_the_critical_value_is_verified()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var me = await pathologist.GetAsync<AuthUser>("/api/v1/auth/me");

        var tube = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var lines = await EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "141", ["K"] = "2.1", ["CL"] = "99", ["HCO3"] = "25" });
        var potassium = lines.Single(l => l.TestCode == "K");
        potassium.Flag.ShouldBe(ResultFlag.CriticalLow);

        // The pathologist phones the ward and documents the call in the same step as the verification.
        var verified = await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(
            lines.AsSeen(), null,
            new CriticalCallDetails("Sr. Kavitha Nair", "Ward sister, medical ward", null, CommunicationMethod.Phone, DateTimeOffset.UtcNow.AddMinutes(-1),
                ReadBackConfirmed: true, null),
            Release: false));
        verified.Verified.ShouldBe(4);
        verified.CriticalCallsRecorded.ShouldBe(1);

        var sheet = await SheetAsync(lab, tube);
        sheet.Lines.ShouldAllBe(l => l.Status == LabResultStatus.Verified);
        sheet.Lines.Single(l => l.TestCode == "K").HasCriticalCall.ShouldBeTrue();
        var call = await RegisteredCallAsync(pathologist, potassium.ResultId);
        (call.InformedPersonName, call.ReadBackConfirmed, call.CalledBy).ShouldBe(("Sr. Kavitha Nair", true, me.DisplayName));
    }

    /// <summary>
    /// L2: a call counts only for the value it was made for. A critical potassium phoned to the doctor and then entered
    /// again as a value that is not critical is verified only once a new call tells them so; a sodium phoned critically
    /// low and corrected to critically high needs a new call too, which can be documented with the verification.
    /// </summary>
    [Fact]
    public async Task A_critical_value_phoned_and_then_changed_is_verified_only_after_a_call_with_the_value_as_it_is_now()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var lines = await EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "118", ["K"] = "7.2", ["CL"] = "101", ["HCO3"] = "24" });
        var potassium = lines.Single(l => l.TestCode == "K");
        var sodium = lines.Single(l => l.TestCode == "NA");
        (potassium.Flag, sodium.Flag).ShouldBe((ResultFlag.CriticalHigh, ResultFlag.CriticalLow));
        var call = new CriticalCallDetails(
            "Dr. Meena Iyer", "Duty doctor, casualty", null, CommunicationMethod.Phone, DateTimeOffset.UtcNow.AddMinutes(-20), ReadBackConfirmed: true, null);
        await lab.PostAsync<Guid>($"/api/v1/lab/results/{potassium.ResultId}/critical-calls", call);
        await lab.PostAsync<Guid>($"/api/v1/lab/results/{sodium.ResultId}/critical-calls", call);

        // The sample was haemolysed: rerun, the potassium is 2.7 (low, not critical) and the sodium 168 (critically high).
        lines = await EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "168", ["K"] = "2.7", ["CL"] = "101", ["HCO3"] = "24" });
        (lines.Single(l => l.TestCode == "K").Flag, lines.Single(l => l.TestCode == "NA").Flag).ShouldBe((ResultFlag.Low, ResultFlag.CriticalHigh));
        lines.Where(l => l.TestCode is "K" or "NA").ShouldAllBe(l => !l.HasCriticalCall, "the calls told other values");

        var ids = lines.AsSeen();
        var refused = await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest(ids, null, null, Release: false));
        refused.GetProperty("code").GetString().ShouldBe("lab.critical_call_required");
        var asked = refused.GetProperty("data").GetProperty("results").EnumerateArray()
            .ToDictionary(r => r.GetProperty("id").GetGuid(), r => r.GetProperty("told").GetString());
        asked.ShouldBe(new Dictionary<Guid, string?>
        {
            [potassium.ResultId] = "Potassium 7.2 mmol/L (CriticalHigh)",
            [sodium.ResultId] = "Sodium 118 mmol/L (CriticalLow)",
        }, ignoreOrder: true);
        refused.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("The doctor was told another value");
        (await SheetAsync(lab, tube)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered, "nothing on the tube is verified");

        // The technician phones the doctor with the corrected potassium; the pathologist documents the sodium's call with
        // the verification.
        await lab.PostAsync<Guid>($"/api/v1/lab/results/{potassium.ResultId}/critical-calls", call with { InformedAt = DateTimeOffset.UtcNow.AddMinutes(-2) });
        var verified = await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(ids, null,
            call with { InformedPersonName = "Sr. Kavitha Nair", InformedAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, Release: false));
        (verified.Verified, verified.CriticalCallsRecorded).ShouldBe((4, 1));

        var calls = (await pathologist.GetAsync<PagedResult<CriticalCallDto>>(CriticalCallRegister)).Items;
        calls.Where(c => c.LabResultId == potassium.ResultId).Select(c => c.Finding).ShouldBe(
            ["Potassium 7.2 mmol/L (CriticalHigh)", "Potassium 2.7 mmol/L (Low), correcting Potassium 7.2 mmol/L (CriticalHigh)"], ignoreOrder: true);
        calls.Where(c => c.LabResultId == sodium.ResultId).Select(c => c.Finding).ShouldBe(
            ["Sodium 118 mmol/L (CriticalLow)", "Sodium 168 mmol/L (CriticalHigh), correcting Sodium 118 mmol/L (CriticalLow)"], ignoreOrder: true);
        (await SheetAsync(lab, tube)).Lines.Where(l => l.TestCode is "K" or "NA").ShouldAllBe(l => l.HasCriticalCall);
    }

    [Fact]
    public async Task While_qc_has_failed_results_are_verified_only_with_a_pathologists_audited_override_or_once_qc_passes()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var pathologistId = (await pathologist.GetAsync<AuthUser>("/api/v1/auth/me")).Id;

        // Two patients' fasting sugars are entered, both normal.
        var first = (await EnterAsync(lab, await ReceivedSampleAsync(server, "LAB-FBS"), new Dictionary<string, string> { ["LAB-FBS"] = "92" })).Single().AsSeen();
        var second = (await EnterAsync(lab, await ReceivedSampleAsync(server, "LAB-FBS"), new Dictionary<string, string> { ["LAB-FBS"] = "88" })).Single().AsSeen();

        // The glucose assay's level 1 control on the chemistry analyser (seeded with three weeks of accepted runs).
        var fbs = (await lab.GetAsync<PagedResult<LabTestListItem>>("/api/v1/lab/tests?search=LAB-FBS")).Items.Single(t => t.Code == "LAB-FBS");
        var lot = (await lab.GetAsync<List<QcLotDto>>($"/api/v1/lab/qc/lots?labTestId={fbs.Id}")).First(l => l.Level == 1 && !l.IsExpired);
        try
        {
            // This morning's control reads 5 SD above its target: the 1-3s rule rejects the run.
            var rejected = await RecordQcRunAsync(lab, lot, sds: 5);
            rejected.Outcome.ShouldBe(QcOutcome.Rejected);
            rejected.Violations.ShouldContain("1-3s");

            // Verification of the assay is locked, and the refusal names the assay and the rejected run.
            var locked = await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest([first], null, null, Release: false));
            locked.GetProperty("code").GetString().ShouldBe("lab.qc_lockout");
            var lockout = locked.GetProperty("data").GetProperty("lockouts").EnumerateArray().ShouldHaveSingleItem();
            lockout.GetProperty("labTestId").GetGuid().ShouldBe(fbs.Id);
            lockout.GetProperty("rejectedRunIds").EnumerateArray().Select(r => r.GetGuid()).ShouldBe([rejected.Id]);

            // Only a pathologist may override: the technician who runs the QC may not, on the QC board or when verifying.
            await ShouldBeForbiddenAsync(lab, "/api/v1/lab/qc/overrides", new QcOverrideRequest(fbs.Id, OverrideReason));
            await ShouldBeForbiddenAsync(lab, VerifyPath, new VerifyResultsRequest([first], OverrideReason, null, Release: false));
            (await QcBoardAsync(lab, lot)).Locked.ShouldBeTrue("the refused attempts recorded no override");

            // The pathologist verifies with a reason: the override is recorded against the rejected run and audited.
            var overridden = await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest([first], OverrideReason, null, Release: false));
            (overridden.Verified, overridden.QcOverrides).ShouldBe((1, 1));
            (await QcRunAsync(pathologist, lot, rejected.Id)).Overridden.ShouldBeTrue();
            var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
            var audited = (await admin.GetAsync<PagedResult<AuditEventDto>>(
                $"/api/v1/admin/audit?action=lab.qc.override&entityType=QcRun&entityId={rejected.Id}")).Items.ShouldHaveSingleItem();
            audited.UserId.ShouldBe(pathologistId);
            audited.Summary.ShouldBe($"QC lockout overridden for the day: {OverrideReason}");
            audited.Severity.ShouldBe(AuditSeverity.Warning);

            // The override was for that run only: the next control run is rejected too, and the assay is locked again.
            (await RecordQcRunAsync(lab, lot, sds: 5)).Outcome.ShouldBe(QcOutcome.Rejected);
            (await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest([second], null, null, Release: false)))
                .GetProperty("code").GetString().ShouldBe("lab.qc_lockout");

            // After recalibration the control reads on target: QC passes and the lock clears without an override.
            (await RecordQcRunAsync(lab, lot, sds: 0)).Outcome.ShouldBe(QcOutcome.Accepted);
            var verified = await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest([second], null, null, Release: false));
            (verified.Verified, verified.QcOverrides).ShouldBe((1, 0));
        }
        finally
        {
            // The server is shared by every test of the run: the assay is never left locked.
            if ((await QcBoardAsync(lab, lot)).Locked)
            {
                await RecordQcRunAsync(lab, lot, sds: 0);
            }
        }
    }

    /// <summary>
    /// L5: a verification signs off each result as the pathologist saw it. A potassium entered again after the sheet was
    /// read is not verified on the strength of the value the sheet showed, and with it nothing on the tube is; opened again,
    /// the sheet shows the new value, and that is what the pathologist verifies.
    /// </summary>
    [Fact]
    public async Task A_result_entered_again_after_the_sheet_was_read_is_verified_only_once_its_new_value_has_been_seen()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        await EnterAsync(lab, tube, NormalElectrolytes);

        // The pathologist opens the sheet: every value is normal.
        var seen = await SheetAsync(pathologist, tube);
        seen.Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered && l.Flag == ResultFlag.Normal);
        var potassium = seen.Lines.Single(l => l.TestCode == "K");

        // Meanwhile the technician enters the potassium again, from the rerun of a haemolysed aliquot: 5.9, high.
        var rerun = (await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results", new EnterResultsRequest(
            [new ResultEntry(potassium.ResultId, "5.9", null, null, null, null)]))).ShouldHaveSingleItem();
        rerun.Flag.ShouldBe(ResultFlag.High);
        rerun.Version.ShouldNotBe(potassium.Version);

        // The pathologist verifies the tube as the sheet showed it: refused, naming the potassium, and nothing is verified.
        using (var refused = await pathologist.SendRawAsync(HttpMethod.Post, VerifyPath, new VerifyResultsRequest(seen.Lines.AsSeen(), null, null, Release: true)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync(Ct));
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
            problem.GetProperty("code").GetString().ShouldBe("lab.result_changed");
            problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldStartWith($"Potassium on tube {tube.Barcode} changed since the results were opened");
            problem.GetProperty("data").GetProperty("results").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ShouldBe([potassium.ResultId]);
        }

        var reopened = await SheetAsync(pathologist, tube);
        reopened.Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered, "nothing on the tube is verified, not even the values that did not change");
        reopened.Lines.Single(l => l.TestCode == "K").Value.ShouldBe("5.9");

        // Opened again, the sheet shows the 5.9: the pathologist verifies the tube as it is now.
        (await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(reopened.Lines.AsSeen(), null, null, Release: false)))
            .Verified.ShouldBe(4);
        var signedOff = (await SheetAsync(lab, tube)).Lines.Single(l => l.TestCode == "K");
        (signedOff.Status, signedOff.Value).ShouldBe((LabResultStatus.Verified, "5.9"));
    }

    /// <summary>
    /// L5: a bulk verification (the worklist's "Verify normal results") verifies normal results only, whatever the client
    /// sends. One that names a high and a critical result among normal ones (an old screen, a script, a slip) verifies
    /// nothing, and says which results need a look on their sample's own result sheet, and why.
    /// </summary>
    [Fact]
    public async Task A_bulk_verification_that_names_an_abnormal_result_verifies_nothing_and_says_which()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var normalTube = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var abnormalTube = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        await EnterAsync(lab, normalTube, NormalElectrolytes);
        await EnterAsync(lab, abnormalTube, new Dictionary<string, string> { ["NA"] = "118", ["K"] = "5.9", ["CL"] = "101", ["HCO3"] = "24" });
        var normal = await SheetAsync(pathologist, normalTube);
        var abnormal = await SheetAsync(pathologist, abnormalTube);
        var potassium = abnormal.Lines.Single(l => l.TestCode == "K");
        var sodium = abnormal.Lines.Single(l => l.TestCode == "NA");
        (potassium.Flag, sodium.Flag).ShouldBe((ResultFlag.High, ResultFlag.CriticalLow));

        var refused = await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest(
            [.. normal.Lines.AsSeen(), .. abnormal.Lines.AsSeen()], null, null, Release: true, Bulk: true));

        refused.GetProperty("code").GetString().ShouldBe("lab.bulk_not_normal");
        var named = refused.GetProperty("data").GetProperty("results").EnumerateArray().ToDictionary(
            r => r.GetProperty("id").GetGuid(), r => r.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()).ToList());
        named.Keys.ShouldBe([potassium.ResultId, sodium.ResultId], ignoreOrder: true);
        named[potassium.ResultId].ShouldBe(["flagged high"]);
        named[sodium.ResultId].ShouldBe(["critical"]);
        var detail = refused.GetProperty("detail").GetString().ShouldNotBeNull();
        detail.ShouldContain($"Potassium 5.9 mmol/L on tube {abnormalTube.Barcode} (flagged high)");
        detail.ShouldContain($"Sodium 118 mmol/L on tube {abnormalTube.Barcode} (critical)");

        // Nothing was verified: the normal tube's results neither.
        (await SheetAsync(lab, normalTube)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered);
        (await SheetAsync(lab, abnormalTube)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered);
    }

    /// <summary>
    /// L5: a verification signs off the results of one sample, as its result sheet shows them. One that names the results of
    /// two tubes without being the worklist's bulk verification (a script, an old screen) verifies nothing, and says why;
    /// each tube is then verified on its own.
    /// </summary>
    [Fact]
    public async Task A_verification_naming_the_results_of_two_tubes_verifies_nothing_unless_it_is_a_bulk_one()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var first = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var second = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        await EnterAsync(lab, first, NormalElectrolytes);
        await EnterAsync(lab, second, NormalElectrolytes);
        var firstLines = (await SheetAsync(pathologist, first)).Lines;
        var secondLines = (await SheetAsync(pathologist, second)).Lines;

        var refused = await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest(
            [.. firstLines.AsSeen(), .. secondLines.AsSeen()], null, null, Release: true));

        refused.GetProperty("code").GetString().ShouldBe("lab.verify_one_sample");
        refused.GetProperty("detail").GetString().ShouldNotBeNull()
            .ShouldContain($"so nothing was verified: these are on 2 tubes ({string.Join(", ", new[] { first.Barcode, second.Barcode }.Order(StringComparer.Ordinal))})");
        (await SheetAsync(lab, first)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered, "nothing on either tube is verified");
        (await SheetAsync(lab, second)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered);

        // Each tube, as its own sheet sends it, is verified.
        (await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(firstLines.AsSeen(), null, null, Release: false))).Verified.ShouldBe(4);
        (await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(secondLines.AsSeen(), null, null, Release: false))).Verified.ShouldBe(4);
        (await SheetAsync(lab, second)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Verified);
    }

    /// <summary>
    /// L5: a critical potassium phoned to the doctor and then entered again as a normal value is not normal enough to verify
    /// in bulk: the doctor may have acted on the value they were told, and the call that corrects it is documented on the
    /// sample's own sheet. The sheet says what they were told; a bulk verification naming it verifies nothing and says why,
    /// and the sheet verifies it with the call.
    /// </summary>
    [Fact]
    public async Task A_value_phoned_and_entered_again_as_a_normal_one_is_not_verified_in_bulk()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var potassium = (await EnterAsync(lab, tube, new Dictionary<string, string> { ["NA"] = "138", ["K"] = "7.2", ["CL"] = "101", ["HCO3"] = "24" }))
            .Single(l => l.TestCode == "K");
        potassium.Flag.ShouldBe(ResultFlag.CriticalHigh);
        var call = new CriticalCallDetails(
            "Dr. Meena Iyer", "Duty doctor, casualty", null, CommunicationMethod.Phone, DateTimeOffset.UtcNow.AddMinutes(-20), ReadBackConfirmed: true, null);
        await lab.PostAsync<Guid>($"/api/v1/lab/results/{potassium.ResultId}/critical-calls", call);

        // The sample was haemolysed: rerun, every value is normal, the potassium 4.2.
        await EnterAsync(lab, tube, NormalElectrolytes);
        var seen = await SheetAsync(pathologist, tube);
        seen.Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered && l.Flag == ResultFlag.Normal);
        var rerun = seen.Lines.Single(l => l.TestCode == "K");
        (rerun.IsCritical, rerun.HasCriticalCall, rerun.Told).ShouldBe((false, false, "Potassium 7.2 mmol/L (CriticalHigh)"));
        seen.Lines.Where(l => l.TestCode != "K").ShouldAllBe(l => l.Told == null);

        var refused = await RefusalAsync(pathologist, VerifyPath, new VerifyResultsRequest(seen.Lines.AsSeen(), null, null, Release: true, Bulk: true));

        refused.GetProperty("code").GetString().ShouldBe("lab.bulk_not_normal");
        var named = refused.GetProperty("data").GetProperty("results").EnumerateArray().ShouldHaveSingleItem();
        named.GetProperty("id").GetGuid().ShouldBe(potassium.ResultId);
        named.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()).ShouldBe(["the doctor was told another value"]);
        refused.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain($"Potassium 4.2 mmol/L on tube {tube.Barcode} (the doctor was told another value)");
        (await SheetAsync(lab, tube)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Entered, "nothing is verified in bulk");

        // On the sample's own sheet, the pathologist documents the call that tells the doctor 4.2 with the verification.
        var verified = await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(seen.Lines.AsSeen(), null,
            call with { InformedPersonName = "Sr. Kavitha Nair", InformedAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, Release: false));
        (verified.Verified, verified.CriticalCallsRecorded).ShouldBe((4, 1));
        (await SheetAsync(lab, tube)).Lines.Single(l => l.TestCode == "K").Told.ShouldBeNull("the doctor was last told 4.2");
    }

    /// <summary>L5: a bulk verification of normal results across tubes, as the worklist sends it, verifies and releases them.</summary>
    [Fact]
    public async Task A_bulk_verification_of_normal_results_verifies_them()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var first = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        var second = await ReceivedSampleAsync(server, "LAB-ELECTROLYTES");
        await EnterAsync(lab, first, NormalElectrolytes);
        await EnterAsync(lab, second, new Dictionary<string, string> { ["NA"] = "141", ["K"] = "3.9", ["CL"] = "103", ["HCO3"] = "26" });
        var seen = (await SheetAsync(pathologist, first)).Lines.Concat((await SheetAsync(pathologist, second)).Lines).ToList();
        seen.ShouldAllBe(l => l.Flag == ResultFlag.Normal);

        var verified = await pathologist.PostAsync<VerificationOutcome>(VerifyPath, new VerifyResultsRequest(seen.AsSeen(), null, null, Release: true, Bulk: true));

        verified.Verified.ShouldBe(8);
        verified.ReleasedItemIds.Count.ShouldBe(2, "each tube's electrolytes are complete, and released");
        (await SheetAsync(lab, first)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Verified);
        (await SheetAsync(lab, second)).Lines.ShouldAllBe(l => l.Status == LabResultStatus.Verified);
    }

    /// <summary>A walk-in order for one test, its tube collected and received in the lab (the counter's payment gate waived).</summary>
    /// <summary>A received tube of the test, for <paramref name="patientId"/> or a new patient.</summary>
    /// <param name="consented">The patient consented to the test (an HIV test is drawn only then: HIV and AIDS Act 2017, s.5).</param>
    /// <param name="referringDoctor">For an outside referral, the referring doctor's name as the counter types it.</param>
    /// <param name="orderingPractitionerId">The hospital doctor the counter picked as the referring doctor, if any.</param>
    internal static async Task<CreatedSample> ReceivedSampleAsync(
        HospitalServer server, string testCode, Guid? patientId = null, bool consented = false, string? referringDoctor = null,
        Guid? orderingPractitionerId = null) =>
        (await ReceivedSamplesAsync(server, [testCode], patientId, consented, referringDoctor, orderingPractitionerId)).ShouldHaveSingleItem();

    /// <summary>One counter order of several tests (each of its own tube), all collected and received.</summary>
    internal static async Task<List<CreatedSample>> ReceivedSamplesAsync(
        HospitalServer server, IReadOnlyList<string> testCodes, Guid? patientId = null, bool consented = false, string? referringDoctor = null,
        Guid? orderingPractitionerId = null)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var patient = patientId ?? (await RegisterPatientAsync(server)).Id;
        var testIds = new List<Guid>();
        foreach (var testCode in testCodes)
        {
            testIds.Add((await lab.GetAsync<PagedResult<LabTestListItem>>($"/api/v1/lab/tests?search={testCode}")).Items.Single(t => t.Code == testCode).Id);
        }

        var order = await lab.PostAsync<LabOrderCreated>("/api/v1/lab/orders", new CreateLabOrderRequest(
            patient, null, testIds, OrderPriority.Routine, referringDoctor is null ? LabOrderSource.WalkIn : LabOrderSource.OutsideReferral, orderingPractitionerId,
            referringDoctor, null));
        var tubes = order.Samples;
        tubes.Count.ShouldBe(testCodes.Count);

        // A walk-in test is drawn only once paid; these tests are about the sign-off, so the counter waives that here.
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId
                         ?? throw new InvalidOperationException("The hospital administrator has no facility.");
        await SetPaymentGateAsync(server, admin, facilityId, required: false);
        try
        {
            var consents = consented
                ? (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{order.Id}")).Items
                    .Select(i => new TestConsentInput(i.Id, ConsentBasis.Patient, null, null, "ICTC/42")).ToList()
                : null;
            await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{order.Id}/collect", new CollectSamplesRequest(null, null, null, consents));
            var outcomes = await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([.. tubes.Select(t => t.Barcode)]));
            outcomes.Count.ShouldBe(tubes.Count);
            outcomes.ShouldAllBe(o => o.Received, "every tube is received");
        }
        finally
        {
            await SetPaymentGateAsync(server, admin, facilityId, required: true);
        }

        return [.. tubes];
    }

    /// <summary>The technician enters a value for every analyte on the tube, by test code.</summary>
    internal static async Task<List<ResultSheetLine>> EnterAsync(ApiClient lab, CreatedSample tube, IReadOnlyDictionary<string, string> values)
    {
        var sheet = await SheetAsync(lab, tube);
        return await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results", new EnterResultsRequest(
            [.. sheet.Lines.Select(l => new ResultEntry(l.ResultId, values[l.TestCode], null, null, null, null))]));
    }

    private static Task<ResultSheet> SheetAsync(ApiClient api, CreatedSample tube) => api.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");

    /// <summary>Today's entry of the critical call register for a result.</summary>
    private static async Task<CriticalCallDto> RegisteredCallAsync(ApiClient api, Guid resultId) =>
        (await api.GetAsync<PagedResult<CriticalCallDto>>(CriticalCallRegister)).Items.Single(c => c.LabResultId == resultId);

    /// <summary>
    /// The laboratory's critical call register for yesterday and today in India. Its default is today, and a test dates its
    /// calls up to 20 minutes back: in the first minutes after midnight in India such a call is yesterday's, and the register
    /// for today leaves it out (the call phoned "20 minutes ago" at 00:07 failed the test so).
    /// </summary>
    private static string CriticalCallRegister
    {
        get
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, HospitalTimeZone.Zone).DateTime);
            return $"/api/v1/lab/critical-calls?kind=Laboratory&pageSize=200&from={today.AddDays(-1):yyyy-MM-dd}&to={today:yyyy-MM-dd}";
        }
    }

    /// <summary>A control run of the lot, <paramref name="sds"/> standard deviations from its target mean.</summary>
    private static Task<QcRunDto> RecordQcRunAsync(ApiClient lab, QcLotDto lot, int sds) =>
        lab.PostAsync<QcRunDto>("/api/v1/lab/qc/runs", new RecordQcRunRequest(lot.Id, lot.TargetMean + (sds * lot.TargetSd), null));

    private static async Task<QcRunDto> QcRunAsync(ApiClient api, QcLotDto lot, Guid runId) =>
        (await api.GetAsync<PagedResult<QcRunDto>>($"/api/v1/lab/qc/runs?lotId={lot.Id}&pageSize=200")).Items.Single(r => r.Id == runId);

    /// <summary>The lot's row on today's QC board.</summary>
    private static async Task<QcStatusRow> QcBoardAsync(ApiClient api, QcLotDto lot) =>
        (await api.GetAsync<List<QcStatusRow>>("/api/v1/lab/qc/status")).Single(r => r.LotId == lot.Id);

    /// <summary>The problem details of a request the server refuses as against its rules (422).</summary>
    private static async Task<JsonElement> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
    }

    private static async Task ShouldBeForbiddenAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"POST {path}");
    }

    private static Task SetPaymentGateAsync(HospitalServer server, ApiClient admin, Guid facilityId, bool required) =>
        server.SaveSettingAsync(admin, "lab.requirePaymentBeforeCollection", new SaveSettingRequest(JsonValue.Create(required), facilityId, false, null));

    internal static async Task<PatientCreated> RegisterPatientAsync(HospitalServer server, Gender gender = Gender.Male)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        return await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: gender == Gender.Male ? "Mr." : null, FirstName: TestPatients.FirstName("Suresh"), MiddleName: null, LastName: "Verify" + Letters(8), Gender: gender,
            DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
