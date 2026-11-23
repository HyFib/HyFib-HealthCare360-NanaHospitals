using System.Text.Json;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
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
        var (result, tubeNumberNotice, calls) = Load().Single(c => c.Name == name).Line;

        var reasons = BulkVerification.WhyNotNormal(result, tubeNumberNotice, calls);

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

    /// <summary>The shared cases, each as a result built from the base line with the case's changes.</summary>
    private static IEnumerable<(string Name, (LabResult Result, bool TubeNumberNotice, IReadOnlyList<CriticalCallMade> Calls) Line, bool Normal)> Load()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "web", "apps", "staff", "src", "modules", "lab", "bulkVerification.json")));
        var root = document.RootElement;
        var cases = new List<(string, (LabResult, bool, IReadOnlyList<CriticalCallMade>), bool)>();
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

    private static (LabResult Result, bool TubeNumberNotice, IReadOnlyList<CriticalCallMade> Calls) Build(Dictionary<string, JsonElement> line)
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

        // What the doctor was last told of the result (the sheet's `told`): a call documented for that value, before this one.
        IReadOnlyList<CriticalCallMade> calls = line["told"].GetString() is { } told ? [new(told, Now.AddMinutes(-40), Now.AddMinutes(-39))] : [];
        return (result, line["tubeNumberNotice"].GetBoolean(), calls);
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
}
