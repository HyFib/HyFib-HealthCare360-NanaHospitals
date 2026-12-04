using System.Text.Json;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using static HyFib.HealthCare360.Modules.Diagnostics.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>
/// L5: the results a pathologist may verify together, without an individual look. The server verifies nothing in a bulk
/// verification that names any other, so no client verifies an abnormal result in bulk. The cases are the staff app's too
/// (src/web/apps/staff/src/modules/lab/bulkVerification.json, read by flags.test.ts): the server holds back exactly the
/// results the worklist's "Verify normal results" leaves for the sample's own result sheet.
/// </summary>
public sealed class BulkVerificationTests
{
    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (var (name, _, normal) in Load())
        {
            data.Add(name, normal);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_result_is_normal_exactly_when_the_worklist_would_verify_it_in_bulk(string name, bool normal)
    {
        var line = Load().Single(c => c.Name == name).Line;

        var reasons = BulkVerification.WhyNotNormal(line.Result, line.TubeNumberNotice, line.Calls, line.CalculatedFromAssigned);

        if (normal)
        {
            reasons.ShouldBeEmpty(name);
        }
        else
        {
            reasons.ShouldNotBeEmpty(name);
        }
    }

    [Fact]
    public void A_high_result_with_remarks_says_both()
    {
        var result = Entered(ResultFlag.High);
        result.Remarks = "Repeated, same value.";

        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, calls: []).ShouldBe(["flagged high", "with remarks"]);
    }

    [Theory]
    [InlineData(ResultFlag.CriticalHigh)]
    [InlineData(ResultFlag.CriticalLow)]
    [InlineData(ResultFlag.Critical)]
    public void A_critical_result_is_named_critical(ResultFlag flag) =>
        BulkVerification.WhyNotNormal(Entered(flag), tubeNumberNotice: false, calls: []).ShouldBe(["critical"]);

    [Fact]
    public void What_the_analyser_said_is_named_as_it_said_it()
    {
        var result = Entered(ResultFlag.Normal);
        result.InstrumentCode = "EM360";
        result.InstrumentFlags = " W ";
        result.InstrumentStatus = "P";
        result.InstrumentUnit = "mg/dL";
        result.InstrumentComment = "Lipaemic sample";

        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, calls: []).ShouldBe(
        [
            "the analyser flagged it W",
            "not final on the analyser, status P",
            "the analyser sent mg/dL, the test is in mmol/L",
            "with the analyser's comment",
        ]);
    }

    [Fact]
    public void A_result_on_a_tube_whose_number_may_have_been_mistyped_waits_for_its_own_sheet_however_normal() =>
        BulkVerification.WhyNotNormal(Entered(ResultFlag.Normal), tubeNumberNotice: true, calls: []).ShouldBe(["the tube's number may have been mistyped"]);

    /// <summary>
    /// DX-1: the analyser named another patient for the sample, and a lab user put its value on this tube anyway (the
    /// analyser held stale details, say). However normal the value, the pathologist sees that on the sample's own sheet: a
    /// bulk verification, which shows no reasons, leaves it.
    /// </summary>
    [Fact]
    public void A_result_put_on_its_test_by_hand_after_the_analyser_named_another_patient_waits_for_its_own_sheet()
    {
        var result = Entered(ResultFlag.Normal);
        result.InstrumentCode = "EM360";
        result.InstrumentFlags = "N";
        result.InstrumentStatus = "F";
        result.HoldForReview(UnmatchedResultService.HeldReasons(Kept(
            UnmatchedResultReason.PatientMismatch, "EM360 sent sample 1000000005 for VERMA RAVI, not the sample's patient Suresh Kumar (NH260000123).")));

        result.AssignedFromUnmatched.ShouldBeTrue();
        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, calls: [])
            .ShouldBe(["put on this test by hand from the unmatched results", "the analyser named another patient for the sample"]);
    }

    [Theory]
    [InlineData(UnmatchedResultReason.NoSampleId, false)]
    [InlineData(UnmatchedResultReason.UnknownSample, false)]
    [InlineData(UnmatchedResultReason.MistypedTubeNumber, true)]
    public void Every_result_put_on_its_test_by_hand_waits_for_its_own_sheet(UnmatchedResultReason why, bool mistyped)
    {
        var result = Entered(ResultFlag.Normal);
        result.HoldForReview(UnmatchedResultService.HeldReasons(Kept(why, "Kept for the lab.")));

        string[] reasons = mistyped
            ? ["put on this test by hand from the unmatched results", "the tube number typed on the analyser does not check, so a person chose the tube"]
            : ["put on this test by hand from the unmatched results"];
        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, calls: []).ShouldBe(reasons);
    }

    /// <summary>
    /// A value typed in again replaces the analyser's, and why a person chose the test goes with it, when nothing else was in
    /// doubt (the analyser sent no sample id, say); the reasons the auto-validation rules give (switched off for the test,
    /// say) never keep a result from a bulk verification by themselves.
    /// </summary>
    [Fact]
    public void Only_the_reasons_of_a_result_put_on_its_test_by_hand_hold_it_back()
    {
        var held = Entered(ResultFlag.Normal);
        held.HoldForReview(["Auto-validation is switched off for this test.", "Auto-validation is switched off for this analyser."]);
        held.AssignedFromUnmatched.ShouldBeFalse();
        BulkVerification.WhyNotNormal(held, tubeNumberNotice: false, calls: []).ShouldBeEmpty();

        var assigned = Entered(ResultFlag.Normal);
        assigned.HoldForReview(UnmatchedResultService.HeldReasons(Kept(UnmatchedResultReason.NoSampleId, "EM360 sent the result without a sample id.")));
        assigned.Record(TypedIn("5.1"), UserId, Now).IsSuccess.ShouldBeTrue();
        assigned.AssignedFromUnmatched.ShouldBeFalse("the value typed in is a person's, not the analyser's put there by hand");
        BulkVerification.WhyNotNormal(assigned, tubeNumberNotice: false, calls: []).ShouldBeEmpty();
    }

    /// <summary>
    /// DX-1 (review): the analyser named another patient for the sample, or was given a tube number that does not check,
    /// and a lab user put its value on the test anyway. A technician who corrects the value does not settle that doubt: it is
    /// about the tube, not the value, so it stays with the result, as the tube-number notice does, and a bulk verification
    /// still leaves the result for its own sheet. Why a person chose the test for the analyser's value goes with that value.
    /// </summary>
    [Theory]
    [InlineData(UnmatchedResultReason.PatientMismatch, "the analyser named another patient for the sample")]
    [InlineData(UnmatchedResultReason.MistypedTubeNumber, "the tube number typed on the analyser does not check, so a person chose the tube")]
    public void A_value_typed_in_again_keeps_the_doubt_about_the_sample_and_waits_for_its_own_sheet(UnmatchedResultReason why, string reason)
    {
        var result = Entered(ResultFlag.Normal);
        var assigned = UnmatchedResultService.HeldReasons(Kept(why, "EM360 sent sample 1000000005 for VERMA RAVI, not the sample's patient Suresh Kumar (NH260000123)."));
        result.HoldForReview(assigned);

        result.Record(TypedIn("5.1"), UserId, Now).IsSuccess.ShouldBeTrue();

        result.HeldReasons.ShouldBe([.. assigned.Skip(1)], "why a person chose the test went with the analyser's value; the doubt stays");
        result.AssignedFromUnmatched.ShouldBeTrue("the screen holds it back too");
        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, calls: []).ShouldBe([reason]);

        // Corrected once more, or amended once verified, it keeps the doubt all the same.
        result.Record(TypedIn("5.0"), UserId, Now).IsSuccess.ShouldBeTrue();
        result.HeldReasons.ShouldBe([.. assigned.Skip(1)]);
        result.Verify(UserId, Now, automatic: false).IsSuccess.ShouldBeTrue();
        result.Amend(TypedIn("4.9"), UserId, Now).IsSuccess.ShouldBeTrue();
        result.HeldReasons.ShouldBe([.. assigned.Skip(1)]);
    }

    /// <summary>
    /// Item 5 of the review: a value HC360 calculated from a result put on its test by hand (a globulin from an albumin the
    /// analyser sent under another patient's name, say) is worked from that doubt, so a bulk verification leaves it too.
    /// </summary>
    [Fact]
    public void A_value_calculated_from_a_result_put_on_its_test_by_hand_waits_for_its_own_sheet()
    {
        var result = Entered(ResultFlag.Normal);
        result.HoldForReview(["Calculated by HC360: Total protein − Albumin = 7.2 − 4.1 = 3.1 g/dL."]);

        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, calls: []).ShouldBeEmpty("calculated from values typed in");
        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, calls: [], calculatedFromAssigned: true)
            .ShouldBe(["calculated from a result put on its test by hand from the unmatched results"]);
    }

    /// <summary>
    /// The shared cases say what the server sends the screen for each result (<c>assignedFromUnmatched</c>) beside the
    /// reasons it stores: the two agree, so the staff app's hint and the server's refusal hold back the same results.
    /// </summary>
    [Fact]
    public void The_shared_cases_say_of_each_result_what_the_server_sends_for_its_reasons()
    {
        foreach (var (name, line, _) in Load())
        {
            line.Result.AssignedFromUnmatched.ShouldBe(line.AssignedFromUnmatched, name);
        }
    }

    /// <summary>
    /// A critical potassium phoned to the doctor and entered again as a normal value needs the call that tells them so
    /// (CriticalCalls.NeedsCall), on its sample's sheet: in bulk, nobody documents it, so the result is not normal for it.
    /// </summary>
    [Fact]
    public void A_value_phoned_and_entered_again_as_a_normal_one_waits_for_the_call_that_corrects_it()
    {
        var result = Entered(ResultFlag.Normal);
        CriticalCallMade[] told = [new("Potassium 7.2 mmol/L (CriticalHigh)", Now.AddMinutes(-40), Now.AddMinutes(-39))];

        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, told).ShouldBe(["the doctor was told another value"]);
        CriticalCalls.NeedsCall(result, told).ShouldBeTrue("the rule the verification asks the call by");

        // Once the corrected value is phoned, the last call told the value it has now: normal again.
        CriticalCallMade[] corrected = [.. told, new("Potassium 5.0 mmol/L (Normal), correcting Potassium 7.2 mmol/L (CriticalHigh)", Now.AddMinutes(-5), Now.AddMinutes(-4))];
        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, corrected).ShouldBeEmpty();
    }

    [Fact]
    public void A_critical_value_phoned_for_its_value_is_named_critical_only()
    {
        var result = Entered(ResultFlag.CriticalHigh);
        result.ValueText = "7.2";

        BulkVerification.WhyNotNormal(result, tubeNumberNotice: false, [new("Potassium 7.2 mmol/L (CriticalHigh)", Now.AddMinutes(-3), Now.AddMinutes(-2))])
            .ShouldBe(["critical"]);
    }

    private static LabResult Entered(ResultFlag? flag)
    {
        var result = Result(LabResultStatus.Entered, flag);
        result.ValueText = "5.0";
        return result;
    }

    /// <summary>A normal value a person typed in.</summary>
    private static ResultCapture TypedIn(string value) =>
        new(new InterpretedResult(value, decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture), ResultFlag.Normal, "3.5 - 5.1"),
            DeltaOutcome.None, null, null, null, null, null);

    /// <summary>An analyser's result kept for the lab, for the reason given.</summary>
    private static UnmatchedLabResult Kept(UnmatchedResultReason reason, string detail) => new()
    {
        InstrumentCode = "EM360",
        SampleBarcode = "1000000006",
        ChannelCode = "K",
        Value = "5.0",
        ReceivedAt = Now,
        Reason = reason,
        Detail = detail,
    };

    /// <summary>The shared cases, each as a result built from the base line with the case's changes.</summary>
    private static IEnumerable<(string Name, SharedLine Line, bool Normal)> Load()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "web", "apps", "staff", "src", "modules", "lab", "bulkVerification.json")));
        var root = document.RootElement;
        var cases = new List<(string, SharedLine, bool)>();
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            var line = new Dictionary<string, JsonElement>();
            foreach (var field in root.GetProperty("base").EnumerateObject())
            {
                line[field.Name] = field.Value.Clone();
            }

            foreach (var field in item.GetProperty("changes").EnumerateObject())
            {
                line[field.Name] = field.Value.Clone();
            }

            cases.Add((item.GetProperty("name").GetString()!, Build(line), item.GetProperty("normal").GetBoolean()));
        }

        return cases;
    }

    private static SharedLine Build(Dictionary<string, JsonElement> line)
    {
        var result = Result(Enum.Parse<LabResultStatus>(line["status"].GetString()!), Flag(line["flag"]));
        result.ResultType = Enum.Parse<LabResultType>(line["resultType"].GetString()!);
        result.ValueText = result.Status == LabResultStatus.Pending ? null : "5.0";
        result.DeltaExceeded = line["deltaExceeded"].GetBoolean();
        result.Remarks = line["remarks"].GetString();
        result.Unit = line["unit"].GetString();
        result.InstrumentUnit = line["instrumentUnit"].GetString();
        result.InstrumentFlags = line["instrumentFlags"].GetString();
        result.InstrumentStatus = line["instrumentStatus"].GetString();
        result.InstrumentComment = line["instrumentComment"].GetString();
        result.HoldForReview(line["heldReasons"].EnumerateArray().Select(r => r.GetString()!));

        // What the doctor was last told of the result (the sheet's `told`): a call documented for that value, before this one.
        IReadOnlyList<CriticalCallMade> calls = line["told"].GetString() is { } told ? [new(told, Now.AddMinutes(-40), Now.AddMinutes(-39))] : [];
        return new SharedLine(
            result, line["tubeNumberNotice"].GetBoolean(), calls, line["assignedFromUnmatched"].GetBoolean(), line["calculatedFromAssigned"].GetBoolean());
    }

    private static ResultFlag? Flag(JsonElement flag) =>
        flag.ValueKind == JsonValueKind.Null ? null : Enum.Parse<ResultFlag>(flag.GetString()!);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HyFib.HealthCare360.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (HyFib.HealthCare360.slnx) was not found above the test's folder.");
    }

    /// <summary>A shared case's result as the server stores it, and what the screen is told of it.</summary>
    private sealed record SharedLine(
        LabResult Result, bool TubeNumberNotice, IReadOnlyList<CriticalCallMade> Calls, bool AssignedFromUnmatched, bool CalculatedFromAssigned);
}
