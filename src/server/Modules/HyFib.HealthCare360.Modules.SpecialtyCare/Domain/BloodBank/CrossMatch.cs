using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;

/// <summary>
/// Compatibility test of one donor unit against the patient's sample (BB-06). A compatible result reserves the
/// unit for the request; it stays valid for 72 hours from when the patient's sample was DRAWN (not from the bench test),
/// because new antibodies may appear after recent transfusion or pregnancy.
/// </summary>
public sealed class CrossMatch : AuditableEntity, IFacilityScoped
{
    public static readonly TimeSpan Validity = TimeSpan.FromHours(72);

    public Guid FacilityId { get; set; }
    public Guid RequestId { get; set; }
    public Guid ComponentId { get; set; }
    public Guid PatientId { get; set; }
    public string UnitNumber { get; set; } = string.Empty;
    public CrossmatchMethod Method { get; set; }
    public CrossmatchResult Result { get; set; }
    public DateTimeOffset PerformedAt { get; set; }

    /// <summary>
    /// When the patient's sample this cross-match was tested on was drawn (the request's sample in force when it was recorded).
    /// None on rows from before it was kept: <see cref="ValidFrom"/> then counts from the earlier of the bench time and the
    /// request's draw time.
    /// </summary>
    public DateTimeOffset? SampleDrawnAt { get; set; }

    /// <summary>The officer who cross-matched, so an issue can tell whether it rests on one person's checks alone.</summary>
    public Guid? PerformedByUserId { get; set; }

    public string? PerformedByName { get; set; }
    public string? Remarks { get; set; }

    public ChargeStatus ChargeStatus { get; set; }
    public string? ChargeError { get; set; }

    /// <summary>
    /// Where the 72 hours start: the draw of the sample tested; where that is unknown, the earlier of the bench time and the
    /// draw time of the request's sample (<paramref name="requestSampleDrawnAt"/>), if it has one.
    /// </summary>
    public DateTimeOffset ValidFrom(DateTimeOffset? requestSampleDrawnAt = null) =>
        SampleDrawnAt ?? (requestSampleDrawnAt is { } drawn && drawn < PerformedAt ? drawn : PerformedAt);

    /// <summary>The last moment this cross-match stands.</summary>
    public DateTimeOffset ValidUntil(DateTimeOffset? requestSampleDrawnAt = null) => ValidFrom(requestSampleDrawnAt) + Validity;

    public bool IsValidCompatibleAt(DateTimeOffset now, DateTimeOffset? requestSampleDrawnAt = null) =>
        Result == CrossmatchResult.Compatible && now <= ValidUntil(requestSampleDrawnAt);

    /// <summary>
    /// A compatible result cannot rest on a sample drawn more than <see cref="Validity"/> ago: it would be out of date as it
    /// is recorded. A sample whose draw time was not recorded is not refused here. The way on is a fresh sample grouped on the
    /// same request (<see cref="BloodRequest.RecordGrouping"/>), which becomes its sample.
    /// </summary>
    public static Result EnsureSampleFresh(CrossmatchResult result, DateTimeOffset? sampleDrawnAt, DateTimeOffset now) =>
        result == CrossmatchResult.Compatible && sampleDrawnAt is { } drawn && now - drawn > Validity
            ? Error.Rule("bloodbank.sample_too_old",
                $"The patient's sample was drawn more than {(int)Validity.TotalHours} hours ago, too long for a cross-match to rest on it (new antibodies may have appeared). Draw a fresh sample from the patient and group it on this request (Group another sample, with its draw time): it becomes the request's sample, and a cross-match recorded after it counts {(int)Validity.TotalHours} hours from its draw.")
            : SharedKernel.Result.Success();

    /// <summary>
    /// Guards against transcription errors: "compatible" is refused when the ABO/Rh table says the unit cannot be
    /// given to this patient (the group of either the unit or the patient must be wrong and needs rechecking).
    /// </summary>
    public static Result EnsureConsistent(CrossmatchResult result, BloodComponentType component, BloodGroup unitGroup, BloodGroup patientGroup)
    {
        if (!BloodCompatibility.IsKnown(patientGroup))
        {
            return Error.Rule("bloodbank.patient_not_grouped", "Group the patient's sample before cross-matching.");
        }

        return result == CrossmatchResult.Compatible && !BloodCompatibility.IsCompatible(component, unitGroup, patientGroup)
            ? Error.Rule("bloodbank.abo_incompatible",
                $"A {unitGroup} {component} unit is ABO/Rh incompatible with a {patientGroup} patient; recheck the groups before recording a compatible cross-match.")
            : SharedKernel.Result.Success();
    }

    public void RecordCharges(ChargeStatus status, string? error)
    {
        ChargeStatus = status;
        ChargeError = error;
    }
}
