using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Billing.Domain;

/// <summary>
/// The heads of the provisional bill given to a patient's family, in the order the hospital asked for (Nana Hospitals,
/// 17 and 22 Dec 2026). Not the insurer's heads (<see cref="ClaimHead"/>).
/// </summary>
public enum BillHead
{
    /// <summary>Intensive care, theatre, doctor visits, nursing, diet, and everything no other head takes.</summary>
    General = 0,

    Laboratory,

    /// <summary>Medicines and consumables the pharmacy issued to the ward; its counter credit bills print beside them.</summary>
    Pharmacy,

    /// <summary>Beds outside intensive care.</summary>
    Rooms,

    /// <summary>X-ray and scan.</summary>
    Imaging,
}

/// <summary>Which head of the family's provisional bill a service goes under.</summary>
public static class BillHeads
{
    /// <summary>The codes the pharmacy charges a ward issue under: medicines, and consumables.</summary>
    private static readonly IReadOnlySet<string> WardIssueCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PHARM-MED", "PHARM-CONS" };

    /// <summary>Medicines and consumables the pharmacy issued to the ward, and what came back of them.</summary>
    public static bool IsWardIssue(string serviceCode) => WardIssueCodes.Contains(serviceCode);

    public static BillHead For(string serviceCode, ServiceCategory category, RoomCharge? room)
    {
        if (IsWardIssue(serviceCode))
        {
            return BillHead.Pharmacy;
        }

        return category switch
        {
            ServiceCategory.Laboratory => BillHead.Laboratory,
            ServiceCategory.Radiology => BillHead.Imaging,

            // A bed in intensive care is general, as the insurer's heads tell the two apart.
            ServiceCategory.BedCharge when ClaimHeads.For(new ClaimLine(serviceCode, category, room, default), criticalCareDay: false) != ClaimHead.IntensiveCare
                => BillHead.Rooms,
            _ => BillHead.General,
        };
    }
}
