using HyFib.HealthCare360.Modules.Patients.Domain;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// What the record kept takes from the duplicate merged into it (<see cref="PatientRegistrationService"/>). The duplicate's
/// whole record moves onto it, so it takes what protects that record too:
/// <list type="bullet">
/// <item>a restriction (VIP): lifting one waits for someone who may open restricted records
/// (<see cref="PatientRecordApprovals"/>), and a merge needs only <c>patients.merge</c>, so a merge never lifts one;</item>
/// <item>the sensitive categories that keep its clinical record confidential (R-4);</item>
/// <item>its ABHA number and Aadhaar, when the record kept has none;</item>
/// <item>its death: one person, so a death recorded on the duplicate (in the emergency department, say) is the kept record's,
/// and its bookings end as they do when a death is recorded (review finding platform-integrity-1).</item>
/// </list>
/// </summary>
internal static class MergeCarryOver
{
    /// <summary>Puts on <paramref name="kept"/> what it takes from <paramref name="duplicate"/>; returns what the caller audits.</summary>
    public static MergeCarried Apply(Patient duplicate, Patient kept)
    {
        var restriction = duplicate.IsVip && !kept.IsVip;
        kept.IsVip |= duplicate.IsVip;
        kept.SensitiveCategories |= duplicate.SensitiveCategories;

        var abhaNumber = kept.AbhaNumberCipher is null && duplicate.AbhaNumberCipher is not null;
        if (abhaNumber)
        {
            (kept.AbhaNumberCipher, kept.AbhaNumberIndex, kept.AbhaNumberMasked) = (duplicate.AbhaNumberCipher, duplicate.AbhaNumberIndex, duplicate.AbhaNumberMasked);
        }

        // The Aadhaar number moves whole: the full number is then kept once, on the record kept.
        if (kept.AadhaarIndex is null && duplicate.AadhaarIndex is not null)
        {
            (kept.AadhaarLast4, kept.AadhaarCipher, kept.AadhaarIndex, kept.AadhaarConsentAt, kept.AadhaarConsentBy) =
                (duplicate.AadhaarLast4, duplicate.AadhaarCipher, duplicate.AadhaarIndex, duplicate.AadhaarConsentAt, duplicate.AadhaarConsentBy);
            duplicate.AadhaarCipher = null;
        }

        var death = duplicate.IsDeceased && !kept.IsDeceased;
        if (death)
        {
            kept.SetDeceased(true, duplicate.DeceasedAt);
        }

        return new MergeCarried(restriction, abhaNumber, death);
    }
}

/// <param name="Restriction">The record kept became restricted because the duplicate was.</param>
/// <param name="AbhaNumber">The record kept took the duplicate's ABHA number.</param>
/// <param name="Death">The record kept became deceased because the duplicate was.</param>
internal sealed record MergeCarried(bool Restriction, bool AbhaNumber, bool Death = false);
