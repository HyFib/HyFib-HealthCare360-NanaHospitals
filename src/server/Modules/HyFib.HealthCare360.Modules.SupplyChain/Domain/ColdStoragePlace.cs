namespace HyFib.HealthCare360.Modules.SupplyChain.Domain;

/// <summary>
/// Where a store keeps a cold-chain medicine: in which of its refrigerators, and on which rack of it, so whoever fetches it
/// opens the door once. One place per medicine and store; a medicine on two racks names both ("2 and 3"). It says where to
/// look and nothing else: an excursion still holds every cold-chain batch in the store, whatever refrigerator it is in.
/// </summary>
public sealed class ColdStoragePlace : AuditableEntity, IFacilityScoped
{
    public const int MaxRackLength = 40;

    public Guid FacilityId { get; set; }
    public Guid StoreId { get; set; }
    public Guid ItemId { get; set; }
    public Guid UnitId { get; set; }

    /// <summary>The rack, shelf or basket as the hospital labels it.</summary>
    public string Rack { get; set; } = string.Empty;
}
