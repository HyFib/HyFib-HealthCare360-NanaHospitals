namespace HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

/// <summary>Facts about an analyser result needed to decide whether it may bypass manual verification.</summary>
public sealed record AutoValidationInput(
    LabResultType ResultType,
    ResultFlag? Flag,
    bool TestAllowsAutoValidation,
    bool InstrumentAllowsAutoValidation,
    bool QcAcceptedToday,
    DeltaOutcome Delta,
    string? InstrumentFlags,
    bool ReadAgainstBothSexes = false)
{
    /// <summary>The unit the analyser sent with the value; null when it sent none.</summary>
    public string? InstrumentUnit { get; init; }

    /// <summary>The test master's unit, the unit its reference intervals are written in.</summary>
    public string? TestUnit { get; init; }

    /// <summary>The analyser's result status (ASTM R.9, HL7 OBX-11); null when it sent none.</summary>
    public string? InstrumentStatus { get; init; }

    /// <summary>True when the tube was numbered before tube numbers had a check digit: its result is never auto-validated.</summary>
    public bool TubeHasNoCheckDigit { get; init; }

    /// <summary>
    /// True when the tube's number is one slip (a digit wrong, two swapped) from that of a tube numbered before the check
    /// digit that is still in the lab: the analyser may have been given that tube's number mistyped. Never auto-validated.
    /// </summary>
    public bool TubeNearOldTube { get; init; }

    /// <summary>
    /// The doubts about the sample the test keeps from an analyser's message a lab user put on it by hand
    /// (<see cref="AssignedResults.IsSampleDoubt"/>: the analyser named another patient for it, or was given a tube number
    /// that does not check). Kept among the reasons, word for word, so the result is never auto-validated over them.
    /// </summary>
    public IReadOnlyList<string> SampleDoubts { get; init; } = [];
}

public sealed record AutoValidationDecision(bool Approved, IReadOnlyList<string> Reasons);

/// <summary>
/// Auto-validation rules (LIS-04, pure; unit-tested). An analyser result is verified without a pathologist only if
/// every condition holds: it is numeric, flagged Normal against an applicable interval, today's QC for the assay on
/// that analyser is accepted, the delta check passed, and the analyser raised no flag, sent the value in the test's
/// unit and reported it as final. Critical, abnormal or unflaggable results always wait for a person, and so does a
/// result read against both the male and the female interval (a patient recorded as neither), one on a tube whose number
/// may have been mistyped, and one whose test keeps a doubt about its sample (<see cref="AutoValidationInput.SampleDoubts"/>).
/// The reasons are stored on the result and tell the pathologist why it was held back.
/// </summary>
internal static class AutoValidationPolicy
{
    /// <summary>The status an analyser gives a final result, in ASTM E1394 and HL7 v2 alike.</summary>
    private const string FinalStatus = "F";

    /// <summary>What the pathologist is told about a result for a tube numbered before the check digit.</summary>
    internal const string NoCheckDigitNotice =
        "The tube number has no check digit, so a mistyped number could have found this tube: check the patient's name on the analyser against the tube's label before verifying.";

    /// <summary>What the pathologist is told about a result for a tube whose number is one slip from an old tube's, still in the lab.</summary>
    internal const string NearOldTubeNotice =
        "The tube number is one digit away from a tube numbered before the check digit that is still in the lab, so it may be that tube's number mistyped: check the patient's name on the analyser against the tube's label before verifying.";

    /// <summary>True for either notice about a tube number that may have been mistyped (<see cref="NoCheckDigitNotice"/>, <see cref="NearOldTubeNotice"/>).</summary>
    internal static bool IsTubeNumberNotice(string reason) => reason is NoCheckDigitNotice or NearOldTubeNotice;

    public static AutoValidationDecision Evaluate(AutoValidationInput input)
    {
        var reasons = new List<string>();

        if (input.TubeHasNoCheckDigit)
        {
            reasons.Add(NoCheckDigitNotice);
        }

        if (input.TubeNearOldTube)
        {
            reasons.Add(NearOldTubeNotice);
        }

        // Like the tube-number notice, a doubt about the sample is not about the value: the analyser's new value does not
        // settle it, so the pathologist reads it again before verifying.
        reasons.AddRange(input.SampleDoubts);

        if (!input.TestAllowsAutoValidation)
        {
            reasons.Add("Auto-validation is switched off for this test.");
        }

        if (!input.InstrumentAllowsAutoValidation)
        {
            reasons.Add("Auto-validation is switched off for this analyser.");
        }

        if (input.ResultType != LabResultType.Numeric)
        {
            reasons.Add("Only numeric results are auto-validated.");
        }

        if (input.Flag != ResultFlag.Normal)
        {
            reasons.Add(input.Flag is { } flag ? $"The result is flagged {flag}." : "No reference interval applies to this patient.");
        }

        if (input.ReadAgainstBothSexes)
        {
            reasons.Add("The patient is recorded as neither male nor female, so the result was read against both the male and the female interval.");
        }

        if (!input.QcAcceptedToday)
        {
            reasons.Add("Today's QC for this test on this analyser is missing or not accepted.");
        }

        if (input.Delta.Exceeded)
        {
            reasons.Add("The delta check against the previous result failed.");
        }

        if (!IsBenignInstrumentFlag(input.InstrumentFlags))
        {
            reasons.Add($"The analyser flagged the result ({input.InstrumentFlags!.Trim()}).");
        }

        if (!IsFinal(input.InstrumentStatus))
        {
            reasons.Add($"The analyser did not report the result as final (status {input.InstrumentStatus!.Trim()}).");
        }

        if (!IsSameUnit(input.InstrumentUnit, input.TestUnit))
        {
            reasons.Add(string.IsNullOrWhiteSpace(input.TestUnit)
                ? $"The analyser sent the value in {input.InstrumentUnit!.Trim()}, and the test has no unit to compare it with."
                : $"The analyser sent the value in {input.InstrumentUnit!.Trim()}, not in the test's unit, {input.TestUnit.Trim()}.");
        }

        return new AutoValidationDecision(reasons.Count == 0, reasons);
    }

    /// <summary>HL7 OBX-8 / ASTM abnormal flags: empty or "N" (normal) is benign; H, L, A, &lt;, &gt;, W… are not.</summary>
    internal static bool IsBenignInstrumentFlag(string? flags) =>
        string.IsNullOrWhiteSpace(flags) || string.Equals(flags.Trim(), "N", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Final (F), or no status at all, which many ASTM analysers send for every result. Preliminary (P), partial (S),
    /// a correction (C), a result not yet verified on the analyser (HL7 R) or anything else is not taken as final.
    /// </summary>
    internal static bool IsFinal(string? status) =>
        string.IsNullOrWhiteSpace(status) || string.Equals(status.Trim(), FinalStatus, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The analyser's unit is the test's, however it is spelt (<see cref="AnalyserUnits"/>): "mg/dl" is "mg/dL",
    /// "10^3/uL" and "K/uL" are 10³/µL, "s" is "seconds". An analyser that sent no unit has nothing to compare.
    /// </summary>
    internal static bool IsSameUnit(string? instrumentUnit, string? testUnit) => AnalyserUnits.AreSame(instrumentUnit, testUnit);
}
