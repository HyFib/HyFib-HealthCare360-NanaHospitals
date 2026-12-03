using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Platform.Identity;

/// <summary>
/// The patient a portal account is: its user's <c>PatientId</c>, which its tokens name (the <c>pat</c> claim the
/// real-time topics read). The account keeps the patient it has while that record is still one it is shown on its own
/// number (<see cref="StillShownAsync"/>). Once it is not, it takes the one the number finds now
/// (<see cref="IPortalAccountResolver"/>, as a first sign-in would) if the account is shown that one, else the earliest
/// record it is shown, else none (review ID-6). Following the resolver alone moved an account whenever an older record on a
/// shared number was verified later, and could put it back on a record in a protected category once another patient came
/// to share the number: the account is never shown such a record then.
/// </summary>
internal static class PortalAccountPatient
{
    /// <summary>
    /// The account's patient now: <paramref name="current"/> while it is still shown to the account of
    /// <paramref name="phone"/>; else the resolver's, if shown; else the earliest record shown; else none (null).
    /// </summary>
    public static async Task<PortalAccount?> FollowAsync(
        HospitalDbContext db, IPortalAccountResolver resolver, string phone, Guid? current, CancellationToken ct)
    {
        if (current is { } kept && await StillShownAsync(db, phone, kept, ct))
        {
            return new PortalAccount(kept, string.Empty);
        }

        if (await resolver.ResolveAsync(phone, ct) is { PatientId: { } found } account && await StillShownAsync(db, phone, found, ct))
        {
            return account;
        }

        return await EarliestShownAsync(db, phone, ct);
    }

    /// <summary>
    /// Whether <paramref name="patientId"/> is still a record the portal account of <paramref name="phone"/> is shown on its
    /// own number: registered with that number, active, not deleted and not merged into another, its number verified and
    /// still the one verified, and not in a protected category while another active patient has the number (verified or
    /// not: any of them may hold the phone). This is the Patients module's rule for a record on the account's own number
    /// (<c>PortalPatientScope.Shown</c> with <c>SharedNumbers.ShownToAccount</c>, over the records its query filter keeps),
    /// read here from its table because the platform cannot reach the module's types. Keep the two the same.
    /// </summary>
    public static Task<bool> StillShownAsync(HospitalDbContext db, string phone, Guid patientId, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM patients.patients p
                WHERE p.id = {patientId} AND p.phone = {phone} AND p.is_active AND NOT p.is_deleted AND p.merged_into_patient_id IS NULL
                  AND p.phone_verified_at IS NOT NULL AND p.phone_verified_number = p.phone
                  AND (p.sensitive_categories = 0 OR NOT EXISTS (
                      SELECT 1 FROM patients.patients other
                      WHERE other.id <> p.id AND other.phone = p.phone AND other.is_active AND NOT other.is_deleted
                        AND other.merged_into_patient_id IS NULL))
            ) AS "Value"
            """).SingleAsync(ct);

    /// <summary>The earliest registered record the account of <paramref name="phone"/> is shown (as <see cref="StillShownAsync"/>), if any, with its name.</summary>
    private static async Task<PortalAccount?> EarliestShownAsync(HospitalDbContext db, string phone, CancellationToken ct)
    {
        var id = await db.Database.SqlQuery<Guid?>($"""
            SELECT p.id AS "Value" FROM patients.patients p
            WHERE p.phone = {phone} AND p.is_active AND NOT p.is_deleted AND p.merged_into_patient_id IS NULL
              AND p.phone_verified_at IS NOT NULL AND p.phone_verified_number = p.phone
              AND (p.sensitive_categories = 0 OR NOT EXISTS (
                  SELECT 1 FROM patients.patients other
                  WHERE other.id <> p.id AND other.phone = p.phone AND other.is_active AND NOT other.is_deleted
                    AND other.merged_into_patient_id IS NULL))
            ORDER BY p.registered_at, p.id
            LIMIT 1
            """).FirstOrDefaultAsync(ct);
        if (id is not { } patientId)
        {
            return null;
        }

        // Gone between the two reads (deleted, say): no name, and the account takes the masked number (AuthService).
        var name = await db.Database.SqlQuery<string>($"""SELECT p.full_name AS "Value" FROM patients.patients p WHERE p.id = {patientId}""")
            .FirstOrDefaultAsync(ct);
        return new PortalAccount(patientId, name ?? string.Empty);
    }
}
