using HyFib.HealthCare360.Modules.Inpatient.Features.Rounds;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Reads one patient's line off the doctor's ward round. The round comes a page at a time, the patients admitted first
/// coming first, and the tests share the seeded doctor, whose round holds every patient they leave in that doctor's
/// care: the newest, the test's own, is on a later page once the round has grown past one. The reader asks for pages
/// until it finds the admission, so the checks do not drift toward failing as other tests add patients.
/// </summary>
internal static class RoundReader
{
    public static async Task<WardRoundPatient> PatientAsync(ApiClient doctor, Guid admissionId)
    {
        string? cursor = null;
        do
        {
            var round = await doctor.GetAsync<WardRound>(
                cursor is null ? "/api/v1/inpatient/rounds" : $"/api/v1/inpatient/rounds?cursor={Uri.EscapeDataString(cursor)}");
            if (round.Patients.FirstOrDefault(p => p.AdmissionId == admissionId) is { } found)
            {
                return found;
            }

            cursor = round.NextCursor;
        }
        while (cursor is not null);

        throw new InvalidOperationException($"Admission {admissionId} is on no page of the doctor's ward round.");
    }
}
