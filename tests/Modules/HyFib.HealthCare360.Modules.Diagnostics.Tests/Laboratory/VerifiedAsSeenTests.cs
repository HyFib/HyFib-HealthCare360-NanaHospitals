using System.Text.Json;
using HyFib.HealthCare360.Modules.Diagnostics.Domain;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using static HyFib.HealthCare360.Modules.Diagnostics.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>
/// L5: a verification signs off each result as the verifier saw it. The request names, for each result, the version its
/// screen showed (the result's concurrency token, which moves on with every change to it). A result still to verify whose
/// version has moved on since (entered again by hand or by an analyser, corrected, withdrawn, reopened) is not verified,
/// and with it nothing in the request is: the verifier opens the results again and looks.
/// </summary>
public sealed class VerifiedAsSeenTests
{
    private static readonly CriticalCallDetails Call = new(
        "Dr. Meena Iyer", "Duty doctor, casualty", null, CommunicationMethod.Phone, Now.AddMinutes(-2), ReadBackConfirmed: true, null);

    [Fact]
    public void A_result_entered_again_since_the_sheet_was_read_has_changed_and_one_left_alone_has_not()
    {
        var potassium = Waiting(version: 812);
        var sodium = Waiting(version: 811);

        LabResultService.ChangedSinceShown([potassium, sodium], [new(potassium.Id, 790), new(sodium.Id, 811)]).ShouldBe([potassium]);
    }

    [Fact]
    public void A_result_withdrawn_since_the_sheet_was_read_has_changed()
    {
        var withdrawn = Waiting(version: 905);
        withdrawn.Status = LabResultStatus.Pending;

        LabResultService.ChangedSinceShown([withdrawn], [new(withdrawn.Id, 870)]).ShouldBe([withdrawn]);
    }

    [Fact]
    public void A_result_verified_since_is_not_signed_off_again_whatever_version_is_named()
    {
        var verified = Waiting(version: 940);
        verified.Status = LabResultStatus.Verified;

        LabResultService.ChangedSinceShown([verified], [new(verified.Id, 901)]).ShouldBeEmpty();
    }

    [Fact]
    public void A_result_named_twice_is_unchanged_only_when_both_name_the_version_it_has()
    {
        var potassium = Waiting(version: 812);

        LabResultService.ChangedSinceShown([potassium], [new(potassium.Id, 812), new(potassium.Id, 812)]).ShouldBeEmpty();
        LabResultService.ChangedSinceShown([potassium], [new(potassium.Id, 812), new(potassium.Id, 790)]).ShouldBe([potassium]);
    }

    /// <summary>
    /// The save checks each result's version again: a potassium entered again while the verification ran (between being read
    /// and saved) fails it, and the request is refused as one made after the change is (one code for both), naming it.
    /// </summary>
    [Fact]
    public void A_result_entered_again_while_the_verification_was_saved_is_refused_as_changed_and_named()
    {
        var tube = Guid.CreateVersion7();
        var potassium = Waiting(version: 812, tube);
        var sodium = Waiting(version: 811, tube);
        sodium.TestName = "Sodium";

        var refused = LabResultService.ChangedOnSave(
            [potassium, sodium], [new(potassium.Id, 790), new(sodium.Id, 811)], new Dictionary<Guid, string> { [tube] = "1000012342" });

        (refused.Code, refused.Type).ShouldBe(("lab.result_changed", ErrorType.Conflict));
        refused.Message.ShouldBe(
            "Potassium on tube 1000012342 changed since the results were opened, so nothing was verified. Open the results again and look at them as they are now before verifying.");
        var named = JsonSerializer.SerializeToElement(refused.Data, JsonSerializerOptions.Web).GetProperty("results").EnumerateArray().ToList();
        named.Select(r => r.GetProperty("id").GetGuid()).ShouldBe([potassium.Id]);
        named.Single().GetProperty("sampleId").GetGuid().ShouldBe(tube);
    }

    [Fact]
    public void A_save_that_found_another_row_changed_is_refused_as_any_concurrent_change_is()
    {
        // The results are as the verifier saw them: the accession or its report changed at the same moment (another tube of the
        // accession entered or verified), or a result was verified by another pathologist meanwhile.
        var potassium = Waiting(version: 812);
        var verified = Waiting(version: 950);
        verified.Status = LabResultStatus.Verified;

        LabResultService.ChangedOnSave([potassium, verified], [new(potassium.Id, 812), new(verified.Id, 930)], new Dictionary<Guid, string>())
            .ShouldBe(Error.ConcurrencyConflict);
    }

    [Fact]
    public void A_verification_across_samples_other_than_a_bulk_one_is_refused_and_names_the_tubes()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        var refused = LabResultService.OneSampleOnly(
            [Waiting(812, second), Waiting(813, first), Waiting(814, second)],
            new Dictionary<Guid, string> { [first] = "1000012342", [second] = "1000012350" });

        (refused.Code, refused.Type).ShouldBe(("lab.verify_one_sample", ErrorType.BusinessRule));
        refused.Message.ShouldStartWith(
            "A verification signs off the results of one sample, as its result sheet shows them, so nothing was verified: these are on 2 tubes (1000012342, 1000012350).");
    }

    [Fact]
    public void A_verification_names_the_version_of_every_result_it_signs_off()
    {
        var validator = new VerifyResultsRequestValidator();

        validator.Validate(Request([new(Guid.CreateVersion7(), 812)])).IsValid.ShouldBeTrue();
        validator.Validate(Request([new(Guid.CreateVersion7(), 812), new(Guid.CreateVersion7(), 0)])).Errors
            .ShouldHaveSingleItem().PropertyName.ShouldBe("Results[1].Version");
        validator.Validate(Request([])).IsValid.ShouldBeFalse();
        validator.Validate(Request(null!)).IsValid.ShouldBeFalse("a request in the old shape, with result ids and no versions");
    }

    [Fact]
    public void A_bulk_verification_documents_no_call_and_acknowledges_no_tube_number_notice()
    {
        var validator = new VerifyResultsRequestValidator();
        var resultId = Guid.CreateVersion7();
        var bulk = Request([new(resultId, 812)]) with { Bulk = true };

        validator.Validate(bulk).IsValid.ShouldBeTrue();
        validator.Validate(bulk with { QcOverrideReason = "Control vial reconstituted wrongly; patient results checked" }).IsValid.ShouldBeTrue();
        validator.Validate(bulk with { CriticalCall = Call }).Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("CriticalCall");
        validator.Validate(bulk with { AcknowledgedTubeNumberNoticeIds = [resultId] }).Errors.ShouldHaveSingleItem()
            .PropertyName.ShouldBe("AcknowledgedTubeNumberNoticeIds");
        validator.Validate(bulk with { AcknowledgedTubeNumberNoticeIds = [] }).IsValid.ShouldBeTrue();
        validator.Validate(bulk with { Bulk = false, CriticalCall = Call, AcknowledgedTubeNumberNoticeIds = [resultId] }).IsValid
            .ShouldBeTrue("the sample's own result sheet documents the call and acknowledges the notice it showed");
    }

    private static VerifyResultsRequest Request(IReadOnlyList<VerifiedResult> results) => new(results, null, null, Release: false);

    private static LabResult Waiting(uint version, Guid? sampleId = null)
    {
        var result = Result(LabResultStatus.Entered, ResultFlag.Normal);
        result.ValueText = "4.2";
        result.Version = version;
        result.SampleId = sampleId;
        return result;
    }
}
