using HyFib.HealthCare360.Modules.Patients.Features.Patients;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// A registration the duplicate check holds (FO-01): a strong match (75 or more) stops it until the desk has looked at the
/// records found and confirms the patient is somebody else. Confirming takes a reason of at least
/// <see cref="MinimumReason"/> characters, which the audit trail keeps with the records named, and names the records the
/// desk was shown (<c>notDuplicateOf</c>): it covers only those, so one registered since (by another desk, a moment before),
/// or any a caller confirms without naming what it showed, is shown first and the registration waits. Anyone who may
/// register patients may confirm; HC360 has no narrower permission for it (merging records, which
/// <see cref="PatientsPermissions.Merge"/> covers, is another matter).
/// </summary>
internal static class DuplicateConfirmation
{
    public const int MinimumReason = 10;

    public const string NeedsReason = "Say why this patient is not the person in the records shown (at least 10 characters).";

    /// <summary>
    /// Why the registration may not go ahead over the <paramref name="strong"/> matches found, or null when it may: none
    /// were found, or the desk confirmed, with a reason, against records it was <paramref name="shown"/>. A confirmation that
    /// names no records was shown none, so every strong match is shown (409) before it goes ahead.
    /// </summary>
    public static Error? Refusal(IReadOnlyList<DuplicateCandidate> strong, bool confirmed, string? reason, IReadOnlyCollection<Guid>? shown)
    {
        if (strong.Count == 0)
        {
            return null;
        }

        if (!confirmed)
        {
            return Error.Conflict("patient.possible_duplicate", "This patient may already be registered. Review the matches before continuing.", strong);
        }

        if (shown is null || shown.Count == 0)
        {
            return Error.Conflict("patient.possible_duplicate",
                "This patient may already be registered. Review the matches, then confirm against the records shown.", strong);
        }

        if (strong.Any(c => !shown.Contains(c.Id)))
        {
            return Error.Conflict("patient.possible_duplicate",
                "Another record that may be this patient was registered after the matches were shown. Review the matches again before continuing.", strong);
        }

        return (reason?.Trim().Length ?? 0) < MinimumReason
            ? Error.Validation("patient.not_duplicate_reason", NeedsReason, new Dictionary<string, string[]> { ["notDuplicateReason"] = [NeedsReason] })
            : null;
    }
}
