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

    /// <summary>
    /// DX-1 (review): the doubt about the sample is kept whatever value the test is given later; why a person chose the test
    /// for the analyser's value is not, and neither are the other reasons, which were about that value.
    /// </summary>
    [Fact]
    public void Only_the_doubts_about_the_sample_are_kept_whatever_value_comes_next()
    {
        var mismatch = $"{UnmatchedResultService.PatientMismatchReason} EM360 sent sample 1000000005 for VERMA RAVI.";
        var mistyped = $"{UnmatchedResultService.MistypedTubeNumberReason} 1000000006 was typed on the analyser.";
        var result = Result(LabResultStatus.Entered, ResultFlag.Normal);
        result.HoldForReview([AutoValidationPolicy.NoCheckDigitNotice, UnmatchedResultService.AssignedReason, mismatch, mistyped, "The result is flagged High."]);

        result.Record(Capture("4.4", 4.4m) with { InstrumentCode = "EM360", Reading = new AnalyserReading("mmol/L", "N", "F", null) }, null, Now)
            .IsSuccess.ShouldBeTrue();

        result.HeldReasons.ShouldBe([AutoValidationPolicy.NoCheckDigitNotice, mismatch, mistyped]);
        (AssignedResults.IsSampleDoubt(mismatch), AssignedResults.IsSampleDoubt(mistyped)).ShouldBe((true, true));
        (AssignedResults.IsSampleDoubt(UnmatchedResultService.AssignedReason), AssignedResults.IsSampleDoubt(AutoValidationPolicy.NoCheckDigitNotice))
            .ShouldBe((false, false));
    }

    /// <summary>
    /// Item 5 of the review: a value HC360 calculated is held back with the result put on its test by hand that it is worked
    /// from, on the same order and tube, through a calculated result it reads too (the A/G ratio reads the globulin, worked
    /// from the total protein). One worked from other tests, or on another order or tube, is not.
    /// </summary>
    [Fact]
    public void A_value_calculated_from_a_result_put_on_its_test_by_hand_is_held_back_with_it()
    {
        var order = Guid.NewGuid();
        var tube = Guid.NewGuid();
        var ratio = Calculated("AGR", order, tube);

        AssignedResults.CalculatedFromAssigned(ratio, [(order, tube, "TP")]).ShouldBeTrue("the A/G ratio reads the globulin, worked from the total protein");
        AssignedResults.CalculatedFromAssigned(ratio, [(order, tube, "alb")]).ShouldBeTrue("analyte codes are read in any case");
        AssignedResults.CalculatedFromAssigned(ratio, [(order, tube, "CHOL")]).ShouldBeFalse("not worked from the cholesterol");
        AssignedResults.CalculatedFromAssigned(ratio, [(Guid.NewGuid(), tube, "TP")]).ShouldBeFalse("another order's total protein");
        AssignedResults.CalculatedFromAssigned(ratio, [(order, Guid.NewGuid(), "TP")]).ShouldBeFalse("another tube's total protein");

        var typed = Calculated("AGR", order, tube);
        typed.HoldForReview([]);
        AssignedResults.CalculatedFromAssigned(typed, [(order, tube, "TP")]).ShouldBeFalse("a value typed in for it stands, and is not calculated");
        var verified = Calculated("AGR", order, tube);
        verified.Status = LabResultStatus.Verified;
        AssignedResults.CalculatedFromAssigned(verified, [(order, tube, "TP")]).ShouldBeFalse("verified already");

        ResultFormulas.WorkedFrom("AGR").Order(StringComparer.Ordinal).ShouldBe(["ALB", "GLOB", "TP"]);
        ResultFormulas.WorkedFrom("LDL").Order(StringComparer.Ordinal).ShouldBe(["CHOL", "HDL", "TG"]);
        ResultFormulas.WorkedFrom("ALB").ShouldBeEmpty("measured");
    }

    /// <summary>A value HC360 calculated for the analyte <paramref name="code"/>, waiting for a person.</summary>
    private static LabResult Calculated(string code, Guid order, Guid tube)
    {
        var result = Result(LabResultStatus.Entered, ResultFlag.Normal);
        result.TestCode = code;
        result.LabOrderId = order;
        result.SampleId = tube;
        result.ValueText = "1.32";
        result.HoldForReview([$"{CalculatedResults.NotePrefix}Albumin ÷ Globulin = 4.1 ÷ 3.1 = 1.32."]);
        return result;
    }
}
