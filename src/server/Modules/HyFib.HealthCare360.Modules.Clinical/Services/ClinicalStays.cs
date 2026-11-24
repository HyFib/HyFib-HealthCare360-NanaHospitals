namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>
/// The stay a request names beside a patient (<see cref="StayOwnership"/>), read from Inpatient's directory: the patient's own
/// stay, in the user's facility where it takes an order or a prescription (<paramref name="facilityId"/>), and, for those,
/// still going on. A record of the stay (an encounter, a chart, a coding, a birth or a death) may follow a stay that has
/// ended, so it asks only whose it is.
/// </summary>
internal static class ClinicalStays
{
    public static async Task<Error?> RefusalAsync(
        IAdmissionDirectory admissions, Guid? admissionId, Guid patientId, Guid? facilityId, bool mustGoOn, string verb, CancellationToken ct)
    {
        if (admissionId is not { } id)
        {
            return null;
        }

        var stay = await admissions.FindAsync(id, ct);
        if (StayOwnership.Refusal(stay, patientId, facilityId) is { } wrong)
        {
            return wrong;
        }

        return mustGoOn && stay!.Status != StayStatus.Open
            ? Error.Rule(stay.Status == StayStatus.Cancelled ? "admission.cancelled" : "admission.closed",
                stay.Status == StayStatus.Cancelled
                    ? $"Admission {stay.AdmissionNumber} was cancelled: nothing can be {verb} on it."
                    : $"The patient was discharged from admission {stay.AdmissionNumber}: nothing more can be {verb} on it.")
            : null;
    }
}
