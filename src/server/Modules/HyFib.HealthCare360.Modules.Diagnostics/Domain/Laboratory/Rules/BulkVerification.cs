namespace HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

/// <summary>
/// The results a pathologist may verify together, without an individual look (L5; pure, unit-tested): the worklist's
/// "Verify normal results" verifies only these, and the server verifies nothing in a bulk verification that names any
/// other, whatever the client. A result is normal when it is entered and flagged Normal against an interval that applies
/// to the patient, its delta check passed, it is not a culture, it carries no remarks, what an analyser said with it is
/// nothing to look at (no flag or N, final, in the test's unit, no comment), its tube carries no notice that its number
/// may have been mistyped, a lab user did not put an analyser's result on its test by hand from the unmatched results
/// (DX-1, <see cref="AssignedResults"/>: the analyser may have named another patient for the sample), nor on a test HC360
/// calculates it from, and no call told the doctor another value of it (<see cref="CriticalCalls.ToldOtherValue"/>: the
/// call that corrects it is due). These are the staff app's review hints (<c>reviewHints</c> and
/// <c>isReadyForBulkVerify</c> in <c>lab/flags.ts</c>), read on the result as stored; both are tested against one list of
/// cases (<c>src/web/apps/staff/src/modules/lab/bulkVerification.json</c>).
/// Anything else (high, low, abnormal or critical, no interval, a large change from the previous result...) waits for the
/// pathologist on the sample's own result sheet, where the critical call, the QC override and the tube-number notice are
/// asked for as they are for any result.
/// </summary>
internal static class BulkVerification
{
    /// <summary>Why <paramref name="result"/> needs an individual look ("flagged high", "with remarks"); empty when it is normal.</summary>
    /// <param name="result">The result as stored.</param>
    /// <param name="tubeNumberNotice">
    /// The result waits on a tube whose number may have been mistyped: it carries the notice, or another result on its tube
    /// does (<c>LabResultService.HasTubeNumberNotice</c>).
    /// </param>
    /// <param name="calls">The calls documented for the result, as the critical call register keeps them.</param>
    /// <param name="calculatedFromAssigned">
    /// HC360 calculated the result from one a lab user put on its test by hand from the unmatched results
    /// (<c>LabResultService.CalculatedFromAssignedAsync</c>): the doubt about that one reaches what is worked from it.
    /// </param>
    public static IReadOnlyList<string> WhyNotNormal(
        LabResult result, bool tubeNumberNotice, IEnumerable<CriticalCallMade> calls, bool calculatedFromAssigned = false)
    {
        var reasons = new List<string>();
        switch (result.Status)
        {
            case LabResultStatus.Pending:
                reasons.Add("no value yet");
                break;
            case LabResultStatus.Verified:
                reasons.Add("verified already");
                break;
        }

        if (tubeNumberNotice)
        {
            reasons.Add("the tube's number may have been mistyped");
        }

        // A person chose the test for the analyser's value, perhaps over the analyser's word that it was another patient's.
        reasons.AddRange(AssignedResults.WhyNotNormal(result.HeldReasons));
        if (calculatedFromAssigned)
        {
            reasons.Add("calculated from a result put on its test by hand from the unmatched results");
        }

        if (result.IsCritical)
        {
            reasons.Add("critical");
        }
        else if (result.Flag is not { } flag)
        {
            reasons.Add("no reference interval applies");
        }
        else if (flag != ResultFlag.Normal)
        {
            reasons.Add($"flagged {flag.ToString().ToLowerInvariant()}");
        }

        // A value phoned to the doctor and entered again since needs the call that tells them the value as it is now, normal
        // or not (CriticalCalls.NeedsCall): the doctor may have acted on the first one. A critical value not yet phoned is
        // "critical" above.
        if (CriticalCalls.ToldOtherValue(result, calls) is not null)
        {
            reasons.Add("the doctor was told another value");
        }

        if (result.DeltaExceeded)
        {
            reasons.Add("a large change from the previous result");
        }

        if (result.ResultType == LabResultType.Culture)
        {
            reasons.Add("a culture, its organism and antibiogram to review");
        }

        if (!string.IsNullOrEmpty(result.Remarks))
        {
            reasons.Add("with remarks");
        }

        if (!AutoValidationPolicy.IsBenignInstrumentFlag(result.InstrumentFlags))
        {
            reasons.Add($"the analyser flagged it {result.InstrumentFlags!.Trim()}");
        }

        if (!AutoValidationPolicy.IsFinal(result.InstrumentStatus))
        {
            reasons.Add($"not final on the analyser, status {result.InstrumentStatus!.Trim()}");
        }

        if (!AutoValidationPolicy.IsSameUnit(result.InstrumentUnit, result.Unit))
        {
            reasons.Add($"the analyser sent {result.InstrumentUnit!.Trim()}, the test is in {(string.IsNullOrWhiteSpace(result.Unit) ? "no unit" : result.Unit.Trim())}");
        }

        if (!string.IsNullOrEmpty(result.InstrumentComment))
        {
            reasons.Add("with the analyser's comment");
        }

        return reasons;
    }
}
