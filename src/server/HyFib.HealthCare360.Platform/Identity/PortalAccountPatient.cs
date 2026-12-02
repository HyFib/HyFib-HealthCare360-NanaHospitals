using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Identity;

/// <summary>
/// The patient a portal account is: its user's <c>PatientId</c>, which its tokens name (the <c>pat</c> claim the
/// real-time topics read). The account keeps the patient it has while that record is still one it is shown on its own
/// number (<see cref="StillShownAsync"/>), and only once it is not does it take the one the number finds now
/// (<see cref="IPortalAccountResolver"/>), as a first sign-in would (review ID-6). Following the resolver alone moved an
/// account whenever an older record on a shared number was verified later, a record in a protected category among them,
/// which the account is never shown while another patient shares the number.
/// </summary>
internal static class PortalAccountPatient
{
    /// <summary>
    /// Whether <paramref name="patientId"/> is still a record the portal account of <paramref name="phone"/> is shown on its
    /// own number: registered with that number, active and not merged into another, its number verified and still the one
    /// verified, and not in a protected category while another active patient has the number (verified or not: any of
    /// them may hold the phone). This is the Patients module's rule for a record on the account's own number
    /// (<c>PortalPatientScope.Shown</c> with <c>SharedNumbers.ShownToAccount</c>), read here from its table because the
    /// platform cannot reach the module's types. Keep the two the same.
    /// </summary>
    public static Task<bool> StillShownAsync(HospitalDbContext db, string phone, Guid patientId, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM patients.patients p
                WHERE p.id = {patientId} AND p.phone = {phone} AND p.is_active AND p.merged_into_patient_id IS NULL
                  AND p.phone_verified_at IS NOT NULL AND p.phone_verified_number = p.phone
                  AND (p.sensitive_categories = 0 OR NOT EXISTS (
                      SELECT 1 FROM patients.patients other
                      WHERE other.id <> p.id AND other.phone = p.phone AND other.is_active AND other.merged_into_patient_id IS NULL))
            ) AS "Value"
            """).SingleAsync(ct);
}
