using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SupplyChain.Services;

/// <summary>
/// Whether goods moving between stores (or to a department) cross between the pharmacy's own GST registration and the
/// hospital's on a day (<see cref="PharmacyStoreSupplies"/>), and the item details the pharmacy's document needs.
/// </summary>
public sealed class PharmacyStoreRegistration(HospitalDbContext db, ISettingsService settings)
{
    /// <summary>
    /// The pharmacy's GSTIN when goods from <paramref name="fromStoreId"/> to <paramref name="toStoreId"/> (null: a
    /// department, which is the hospital's) cross between the registrations on <paramref name="day"/>, and whether they go
    /// back into the pharmacy (its credit note). Null when they stay on one side or the pharmacy has no registration then.
    /// </summary>
    public async Task<(string? Gstin, bool IsReturn)> ForMoveAsync(Guid facilityId, Guid fromStoreId, Guid? toStoreId, DateOnly day, CancellationToken ct)
    {
        var storeIds = toStoreId is { } to ? new[] { fromStoreId, to } : [fromStoreId];
        var pharmacies = await db.Set<Store>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => storeIds.Contains(s.Id) && s.Type == StoreType.Pharmacy).Select(s => s.Id).ToListAsync(ct);
        var fromPharmacy = pharmacies.Contains(fromStoreId);
        var toPharmacy = toStoreId is { } target && pharmacies.Contains(target);
        if (!PharmacyStoreSupplies.Crosses(fromPharmacy, toPharmacy))
        {
            return (null, false);
        }

        var seller = await PharmacyGstRegistrations.SellerOnAsync(settings, facilityId, day, ct);
        return (seller?.Gstin, toPharmacy);
    }

    /// <summary>The items' HSN codes and GST rates in the item master, for the lines of the pharmacy's document.</summary>
    public async Task<IReadOnlyDictionary<Guid, (string? HsnCode, decimal GstRate)>> ItemsAsync(IEnumerable<Guid> itemIds, CancellationToken ct)
    {
        var ids = itemIds.Distinct().ToList();
        return await db.Set<Item>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => (i.HsnCode, i.GstRate), ct);
    }
}
