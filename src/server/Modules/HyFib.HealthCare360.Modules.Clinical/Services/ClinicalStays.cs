using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;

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

    /// <summary>
    /// Why the stay, encounter or visit a record of the patient's episode names (a coding, a discharge summary) is another
    /// patient's: a field error that names neither that patient nor their record. Null when each is the patient's own, or
    /// one HC360 does not know, which holds nothing to read. Asked in any facility, of a stay that has ended too: such a
    /// record is often made after the discharge. The record's own reads (a coding's suggestions, a summary's prefill) go by
    /// these ids under the patient's rights, so another patient's episode would show that patient's record.
    /// </summary>
    public static async Task<Error?> OtherPatientsEpisodeAsync(
        HospitalDbContext db, IAdmissionDirectory admissions, Guid patientId, Guid? admissionId, Guid? encounterId, Guid? visitId, CancellationToken ct)
    {
        if (admissionId is { } id && await admissions.FindAsync(id, ct) is { } stay && StayOwnership.Refusal(stay, patientId) is { } wrongStay)
        {
            return wrongStay;
        }

        if (encounterId is { } encounter
            && await db.Set<Encounter>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(e => e.Id == encounter && e.PatientId != patientId, ct))
        {
            return Error.Field("encounterId", "This encounter is not this patient's. Choose the patient's own encounter.");
        }

        return visitId is { } visit
               && await db.Set<Visit>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AnyAsync(v => v.Id == visit && v.PatientId != patientId, ct)
            ? Error.Field("visitId", "This visit is not this patient's. Choose the patient's own visit.")
            : null;
    }
}
