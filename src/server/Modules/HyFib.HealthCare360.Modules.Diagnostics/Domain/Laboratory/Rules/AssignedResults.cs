namespace HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

/// <summary>
/// An analyser result a lab user put on a test from the unmatched results (INT-LAB, LIS-04; pure, unit-tested). The
/// result keeps why in its held reasons, so the pathologist verifying it sees that a person, not the tube number, chose
/// where it went, and why the analyser's message could not go on the tube by itself: the analyser named another patient
/// for the sample (and whom), or the tube number typed on it does not check. Such a result is never verified
/// automatically, nor in bulk (<see cref="BulkVerification"/>): only on its sample's own result sheet, with these reasons
/// in front of the pathologist. A value typed in again replaces the analyser's, and these reasons go with it.
/// </summary>
internal static class AssignedResults
{
    /// <summary>Stored on every result put on its test by hand, and shown to whoever verifies it.</summary>
    internal const string AssignedReason = "A lab user put this analyser result on the test from the unmatched results, so a person verifies it.";

    /// <summary>
    /// Stored as well on a result kept as a patient mismatch and put on its test by hand, followed by what the analyser
    /// sent: the pathologist verifying it sees that the analyser named another patient for the sample, and whom.
    /// </summary>
    internal const string PatientMismatchReason = "The analyser named another patient for the sample:";

    /// <summary>
    /// Stored as well on a result kept for a mistyped tube number and put on its test by hand, followed by the number the
    /// analyser sent: the pathologist verifying it sees that a person, not the tube number, chose the tube.
    /// </summary>
    internal const string MistypedTubeNumberReason = "The analyser sent a tube number whose check digit does not match, so a person chose the tube:";

    /// <summary>
    /// Why a result put on its test by hand waits for a person: always that a person chose where it goes, and a patient
    /// mismatch or a mistyped tube number when the analyser's message was kept for one.
    /// </summary>
    internal static IReadOnlyList<string> HeldReasons(UnmatchedLabResult unmatched) => unmatched.Reason switch
    {
        UnmatchedResultReason.PatientMismatch => [AssignedReason, $"{PatientMismatchReason} {unmatched.Detail}"],
        UnmatchedResultReason.MistypedTubeNumber => [AssignedReason, $"{MistypedTubeNumberReason} {unmatched.SampleBarcode} was typed on the analyser."],
        _ => [AssignedReason],
    };

    /// <summary>True when the held reasons say that a lab user put the result on its test from the unmatched results.</summary>
    internal static bool AssignedByHand(IEnumerable<string> heldReasons) => heldReasons.Any(IsAssignmentReason);

    /// <summary>
    /// Why a bulk verification leaves a result put on its test by hand for its own sheet: that a person put it there and,
    /// when the analyser's message was kept for one, that the analyser named another patient or was given a tube number
    /// that does not check. Empty for any other result.
    /// </summary>
    internal static IReadOnlyList<string> WhyNotNormal(IReadOnlyCollection<string> heldReasons)
    {
        if (!AssignedByHand(heldReasons))
        {
            return [];
        }

        var reasons = new List<string> { "put on this test by hand from the unmatched results" };
        if (heldReasons.Any(IsPatientMismatch))
        {
            reasons.Add("the analyser named another patient for the sample");
        }

        if (heldReasons.Any(IsMistypedTubeNumber))
        {
            reasons.Add("the tube number typed on the analyser does not check, so a person chose the tube");
        }

        return reasons;
    }

    private static bool IsAssignmentReason(string reason) =>
        reason == AssignedReason || IsPatientMismatch(reason) || IsMistypedTubeNumber(reason);

    private static bool IsPatientMismatch(string reason) => reason.StartsWith(PatientMismatchReason, StringComparison.Ordinal);

    private static bool IsMistypedTubeNumber(string reason) => reason.StartsWith(MistypedTubeNumberReason, StringComparison.Ordinal);
}
