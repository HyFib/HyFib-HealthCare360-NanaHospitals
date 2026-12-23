using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Billing.Domain;

/// <summary>
/// The heads the services of a stay are listed under on its bills and on the provisional bill given to the family, in the
/// order the hospital asked for (Nana Hospitals, 17, 22 and 23 Dec 2026). Not the insurer's heads (<see cref="ClaimHead"/>).
/// </summary>
public enum BillHead
{
    /// <summary>Intensive care with its nursing, theatre, doctor visits, diet, and everything no other head takes.</summary>
    General = 0,

    Laboratory,

    /// <summary>Medicines and consumables the pharmacy issued to the ward; its counter credit bills print beside them.</summary>
    Pharmacy,

    /// <summary>Beds outside intensive care, and the nursing of their days.</summary>
    Rooms,

    /// <summary>X-ray and scan, with ECG, echo and the other heart tests.</summary>
    Imaging,
}

/// <summary>Which head of a stay's bill, and of the family's provisional bill, a service goes under.</summary>
public static class BillHeads
{
    /// <summary>The codes the pharmacy charges a ward issue under: medicines, and consumables.</summary>
    private static readonly IReadOnlySet<string> WardIssueCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PHARM-MED", "PHARM-CONS" };

    /// <summary>Medicines and consumables the pharmacy issued to the ward, and what came back of them.</summary>
    public static bool IsWardIssue(string serviceCode) => WardIssueCodes.Contains(serviceCode);

    /// <summary>
    /// The head of each line, in the order given. A day's nursing goes with that day's bed: under General when the bed was in
    /// intensive care, as the insurer's heads tell the two apart (<see cref="ClaimHeads.Assign"/>), else under Rooms.
    /// </summary>
    public static IReadOnlyList<BillHead> Assign(IReadOnlyList<ClaimLine> lines)
    {
        var claimed = ClaimHeads.Assign(lines);
        return [.. lines.Select((line, i) => For(line, claimed[i]))];
    }

    private static BillHead For(ClaimLine line, ClaimHead claimed) => IsWardIssue(line.ServiceCode)
        ? BillHead.Pharmacy
        : line.Category switch
        {
            ServiceCategory.Laboratory => BillHead.Laboratory,
            ServiceCategory.Radiology or ServiceCategory.Cardiology => BillHead.Imaging,
            ServiceCategory.BedCharge or ServiceCategory.Nursing when claimed != ClaimHead.IntensiveCare => BillHead.Rooms,
            _ => BillHead.General,
        };
}
