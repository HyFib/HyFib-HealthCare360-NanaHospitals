using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using static HyFib.HealthCare360.Modules.Diagnostics.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>
/// An analyser result a lab user puts on a test from the unmatched results (<see cref="AssignedResults"/>): it says why a
/// person chose the test, and it keeps what the test said of its tube before (DX-8).
/// </summary>
public sealed class AssignedResultTests
{
    /// <summary>
    /// The analyser's value came for a tube numbered before the check digit, so the test carries the notice to check the
    /// tube's label. A value of another of the analyser's messages put on it by hand replaces the value, not the doubt about
    /// the tube: the notice stays beside why a person chose the test, and the verification still asks for it.
    /// </summary>
    [Fact]
    public void A_result_put_on_its_test_by_hand_keeps_the_notice_about_its_tubes_number()
    {
        var result = Result(LabResultStatus.Entered, ResultFlag.Normal);
        result.HoldForReview([AutoValidationPolicy.NoCheckDigitNotice, "Today's QC for this test on this analyser is missing or not accepted."]);

        result.Record(Capture("4.4", 4.4m) with { InstrumentCode = "EM360", Reading = new AnalyserReading("mmol/L", "N", "F", null) }, UserId, Now)
            .IsSuccess.ShouldBeTrue();
        result.AddHeldReasons(UnmatchedResultService.HeldReasons(new UnmatchedLabResult
        {
            InstrumentCode = "EM360",
            ChannelCode = "K",
            Value = "4.4",
            ReceivedAt = Now,
            Reason = UnmatchedResultReason.NoSampleId,
            Detail = "EM360 sent the result without a sample id.",
        }));

        result.HeldReasons.ShouldBe([AutoValidationPolicy.NoCheckDigitNotice, UnmatchedResultService.AssignedReason]);
        result.CarriesTubeNumberNotice.ShouldBeTrue("the doubt is about the tube");
        result.AssignedFromUnmatched.ShouldBeTrue();
    }

    [Fact]
    public void Reasons_added_again_are_not_repeated()
    {
        var result = Result(LabResultStatus.Entered, ResultFlag.Normal);
        result.HoldForReview([UnmatchedResultService.AssignedReason]);

        result.AddHeldReasons([UnmatchedResultService.AssignedReason, $"{UnmatchedResultService.PatientMismatchReason} EM360 sent sample 1000000005 for VERMA RAVI."]);

        result.HeldReasons.ShouldBe([UnmatchedResultService.AssignedReason, $"{UnmatchedResultService.PatientMismatchReason} EM360 sent sample 1000000005 for VERMA RAVI."]);
    }

    /// <summary>What the server tells the screen of a result: put on its test by hand, by any of the reasons it stores for that.</summary>
    [Theory]
    [InlineData(UnmatchedResultReason.NoSampleId)]
    [InlineData(UnmatchedResultReason.UnknownSample)]
    [InlineData(UnmatchedResultReason.SampleNotInLab)]
    [InlineData(UnmatchedResultReason.NoMatchingTest)]
    [InlineData(UnmatchedResultReason.DiffersFromVerified)]
    [InlineData(UnmatchedResultReason.InvalidValue)]
    [InlineData(UnmatchedResultReason.RepeatedInMessage)]
    [InlineData(UnmatchedResultReason.PatientMismatch)]
    [InlineData(UnmatchedResultReason.MistypedTubeNumber)]
    public void Every_reason_a_result_is_put_on_its_test_by_hand_for_is_told(UnmatchedResultReason reason)
    {
        var kept = new UnmatchedLabResult
        {
            InstrumentCode = "EM360",
            SampleBarcode = "1000000005",
            ChannelCode = "K",
            Value = "4.4",
            ReceivedAt = Now,
            Reason = reason,
            Detail = "EM360 sent sample 1000000005 for VERMA RAVI, not the sample's patient.",
        };

        AssignedResults.AssignedByHand(AssignedResults.HeldReasons(kept)).ShouldBeTrue();
        AssignedResults.AssignedByHand([AutoValidationPolicy.NoCheckDigitNotice, "Auto-validation is switched off for this test."]).ShouldBeFalse();
    }
}
