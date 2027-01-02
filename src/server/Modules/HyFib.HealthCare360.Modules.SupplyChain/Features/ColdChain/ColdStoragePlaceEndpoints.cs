using HyFib.HealthCare360.Modules.SupplyChain.Domain;

namespace HyFib.HealthCare360.Modules.SupplyChain.Features.ColdChain;

/// <summary>A cold-chain medicine of a store and where it is kept there.</summary>
/// <param name="OnHand">What the store holds of it now, in base units.</param>
/// <param name="UnitId">The refrigerator it is kept in; none while no place is set, or its refrigerator left the store.</param>
/// <param name="UnitInUse">False when the refrigerator is out of use: its stock was moved, and the place needs setting again.</param>
/// <param name="Version">To save a change with; none before the first.</param>
public sealed record ColdStoragePlaceDto(
    Guid StoreId,
    string StoreName,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string BaseUnit,
    decimal OnHand,
    Guid? UnitId,
    string? UnitName,
    bool UnitInUse,
    string? Rack,
    uint? Version);

/// <param name="Version">The version loaded; leave empty when the medicine has no place in the store yet.</param>
public sealed record SaveColdStoragePlaceRequest(Guid UnitId, string Rack, uint? Version);

public sealed class SaveColdStoragePlaceRequestValidator : AbstractValidator<SaveColdStoragePlaceRequest>
{
    public SaveColdStoragePlaceRequestValidator()
    {
        RuleFor(x => x.UnitId).NotEmpty().WithMessage("Choose the refrigerator.");
        RuleFor(x => x.Rack).NotEmpty().WithMessage("Enter the rack.").SafeText(ColdStoragePlace.MaxRackLength);
    }
}

/// <summary>/api/v1/inventory/cold-chain/places — in which refrigerator, and on which rack, a store keeps each cold-chain medicine.</summary>
internal static class ColdStoragePlaceEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/inventory/cold-chain/places").WithTags("Inventory").RequireFeature(FeatureKeys.Stores);

        group.MapGet("/", List).RequireAnyPermission(SupplyChainPermissions.ColdChainReaders);
        group.MapPut("/{storeId:guid}/{itemId:guid}", Save)
            .RequirePermission(SupplyChainPermissions.ColdChainManage).WithValidation<SaveColdStoragePlaceRequest>().FirstSaveCreates();
    }

    /// <summary>
    /// The cold-chain medicines each store that has a refrigerator holds now, and those it has given a place though none is in
    /// stock, by store and name. One without a place is listed too, so that it is given one.
    /// </summary>
    private static async Task<IResult> List(Guid? storeId, HospitalDbContext db, CancellationToken ct)
    {
        var units = await db.Set<ColdStorageUnit>().AsNoTracking()
            .Where(u => storeId == null || u.StoreId == storeId)
            .Select(u => new { u.Id, u.StoreId, u.Name, u.IsActive })
            .ToListAsync(ct);
        var storeIds = units.Select(u => u.StoreId).Distinct().ToList();
        var stores = await db.Set<Store>().AsNoTracking().Where(s => storeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var places = await db.Set<ColdStoragePlace>().AsNoTracking().Where(p => storeIds.Contains(p.StoreId)).ToListAsync(ct);
        var held = await (
                from batch in db.Set<StockBatch>().AsNoTracking()
                join item in db.Set<Item>().AsNoTracking() on batch.ItemId equals item.Id
                where item.IsColdChain && batch.QuantityOnHand > 0 && storeIds.Contains(batch.StoreId)
                group batch.QuantityOnHand by new { batch.StoreId, batch.ItemId } into g
                select new { g.Key.StoreId, g.Key.ItemId, OnHand = g.Sum() })
            .ToListAsync(ct);

        var keys = held.Select(h => (h.StoreId, h.ItemId)).Union(places.Select(p => (p.StoreId, p.ItemId))).ToList();
        var itemIds = keys.Select(k => k.ItemId).Distinct().ToList();
        var items = await db.Set<Item>().AsNoTracking().Where(i => itemIds.Contains(i.Id))
            .Select(i => new { i.Id, i.Code, i.Name, i.BaseUnit }).ToDictionaryAsync(i => i.Id, ct);
        var onHand = held.ToDictionary(h => (h.StoreId, h.ItemId), h => h.OnHand);
        var placed = places.ToDictionary(p => (p.StoreId, p.ItemId));
        var rows = keys
            .Where(k => items.ContainsKey(k.ItemId))
            .Select(k =>
            {
                var item = items[k.ItemId];
                var place = placed.GetValueOrDefault(k);

                // A refrigerator moved to another store takes no place with it: the medicine is still in this one.
                var unit = place is null ? null : units.FirstOrDefault(u => u.Id == place.UnitId && u.StoreId == k.StoreId);
                return new ColdStoragePlaceDto(
                    k.StoreId, stores.GetValueOrDefault(k.StoreId) ?? string.Empty, item.Id, item.Code, item.Name, item.BaseUnit, onHand.GetValueOrDefault(k),
                    unit?.Id, unit?.Name, unit?.IsActive ?? false, unit is null ? null : place!.Rack, place?.Version);
            })
            .OrderBy(r => r.StoreName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.ItemName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return TypedResults.Ok(rows);
    }

    private static async Task<IResult> Save(Guid storeId, Guid itemId, SaveColdStoragePlaceRequest request, HospitalDbContext db, CancellationToken ct)
    {
        var unit = await db.Set<ColdStorageUnit>().AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.UnitId, ct);
        if (unit is null || unit.StoreId != storeId || !unit.IsActive)
        {
            return Error.Field("unitId", "Choose a refrigerator of this store that is in use.").ToProblem();
        }

        var item = await db.Set<Item>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null)
        {
            return Error.NotFound(nameof(Item), itemId).ToProblem();
        }

        if (!item.IsColdChain)
        {
            return Error.Rule("cold_chain.not_cold_chain",
                $"{item.Name} is not marked as a cold-chain item. Mark it in the item master first, so that its temperature is watched too.").ToProblem();
        }

        var place = await db.Set<ColdStoragePlace>().FirstOrDefaultAsync(p => p.StoreId == storeId && p.ItemId == itemId, ct);
        var isNew = place is null;
        if (place is null)
        {
            place = new ColdStoragePlace { FacilityId = unit.FacilityId, StoreId = storeId, ItemId = itemId };
            db.Add(place);
        }

        db.SetExpectedVersion(place, request.Version);
        place.UnitId = unit.Id;
        place.Rack = request.Rack.Trim();
        await db.SaveChangesAsync(ct);
        return isNew ? TypedResults.Created($"/api/v1/inventory/cold-chain/places?storeId={storeId}", new { place.Id }) : TypedResults.NoContent();
    }
}
