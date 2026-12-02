namespace HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory.Rules;

/// <summary>
/// An analyser result a lab user put on a test from the unmatched results (INT-LAB, LIS-04; pure, unit-tested). The
/// result keeps why in its held reasons, so the pathologist verifying it sees that a person, not the tube number, chose
/// where it went, and why the analyser's message could not go on the tube by itself: the analyser named another patient
/// for the sample (and whom), or the tube number typed on it does not check. Such a result is never verified
/// automatically, nor in bulk (<see cref="BulkVerification"/>): only on its sample's own result sheet, with these reasons
/// in front of the pathologist. A value typed in again replaces the analyser's, and why a person chose the test goes with
/// it; the doubt about the sample (<see cref="IsSampleDoubt"/>) stays, as the tube-number notice does. It is about the
/// tube, not the value, so neither a value typed in again nor one an analyser sends later settles it.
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

    /// <summary>
    /// True when the held reasons say that a lab user put an analyser result on the test from the unmatched results: why
    /// a person chose the test, or the doubt about the sample, which stays once a value is entered again.
    /// </summary>
    internal static bool AssignedByHand(IEnumerable<string> heldReasons) => heldReasons.Any(IsAssignmentReason);

    /// <summary>
    /// True for a doubt about the sample that an analyser's message put on its test by hand raised: the analyser named
    /// another patient for it (<see cref="PatientMismatchReason"/>), or the tube number typed on the analyser does not check
    /// (<see cref="MistypedTubeNumberReason"/>). The result keeps it whatever value it is given later (<c>LabResult.Apply</c>),
    /// and an analyser's later value is never auto-validated over it (<see cref="AutoValidationInput.SampleDoubts"/>).
    /// </summary>
    internal static bool IsSampleDoubt(string reason) => IsPatientMismatch(reason) || IsMistypedTubeNumber(reason);

    /// <summary>
    /// True when HC360 calculated <paramref name="result"/>, waiting for a person, from a result of its order and tube that a
    /// lab user put on its test by hand (<paramref name="assigned"/>: the tests holding one, by order, tube and analyte
    /// code), or from a result calculated from one (the A/G ratio from the globulin). The doubt about that result reaches
    /// what is worked from it, as the tube-number notice reaches every result on its tube: verified on the sample's own
    /// sheet, never in bulk.
    /// </summary>
    internal static bool CalculatedFromAssigned(LabResult result, IEnumerable<(Guid OrderId, Guid? SampleId, string Code)> assigned)
    {
        if (result.Status != LabResultStatus.Entered || !CalculatedResults.IsCalculated(result))
        {
            return false;
        }

        var inputs = ResultFormulas.WorkedFrom(result.TestCode);
        return assigned.Any(a => a.OrderId == result.LabOrderId && a.SampleId == result.SampleId && inputs.Contains(a.Code));
    }

    /// <summary>
    /// Why a bulk verification leaves a result put on its test by hand for its own sheet: that a person put the analyser's
    /// value there (until a value is entered again), and that the analyser named another patient for the sample or was
    /// given a tube number that does not check (whatever value the result has since). Empty for any other result.
    /// </summary>
    internal static IReadOnlyList<string> WhyNotNormal(IReadOnlyCollection<string> heldReasons)
    {
        var reasons = new List<string>();
        if (heldReasons.Contains(AssignedReason))
        {
            reasons.Add("put on this test by hand from the unmatched results");
        }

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

    private static bool IsAssignmentReason(string reason) => reason == AssignedReason || IsSampleDoubt(reason);

    private static bool IsPatientMismatch(string reason) => reason.StartsWith(PatientMismatchReason, StringComparison.Ordinal);

    private static bool IsMistypedTubeNumber(string reason) => reason.StartsWith(MistypedTubeNumberReason, StringComparison.Ordinal);
}
