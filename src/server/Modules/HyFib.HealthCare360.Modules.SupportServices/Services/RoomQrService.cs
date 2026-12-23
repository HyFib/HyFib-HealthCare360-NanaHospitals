using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// The food-ordering QR codes at the beds (CAN-05): an administrator makes them for many beds at once, prints them as cards
/// for the rooms, renews a card that went astray (the old one stops working) and retires a bed's code. Each code holds the
/// patient portal's page for its bed (<see cref="PortalAddress"/>), so it is printed only once the portal's address is set.
/// </summary>
public sealed class RoomQrService(HospitalDbContext db, ISettingsService settings, ICurrentUser currentUser, TimeProvider time)
{
    /// <summary>The portal page a bed's code opens, under the portal's address.</summary>
    public const string PortalPage = "room-order";

    private static Error FacilityRequired { get; } = Error.Rule("facility.required", "Select a facility first.");

    /// <summary>The facility's beds in use, ward by ward, with their codes (<paramref name="wardId"/>: one ward's only).</summary>
    public async Task<Result<RoomQrListDto>> ListAsync(Guid? wardId, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return FacilityRequired;
        }

        var baseUrl = await PortalAddress.BaseUrlAsync(settings, facilityId, ct);
        var beds = await (
                from b in db.Set<Bed>()
                join w in db.Set<Ward>() on b.WardId equals w.Id
                where b.IsActive && w.IsActive && (wardId == null || w.Id == wardId)
                select new { b.Id, b.Label, b.RoomId, b.DisplayOrder, WardId = w.Id, WardName = w.Name, WardOrder = w.DisplayOrder, w.Type })
            .AsNoTracking()
            .ToListAsync(ct);
        var roomIds = beds.Where(b => b.RoomId != null).Select(b => b.RoomId!.Value).Distinct().ToList();
        var rooms = await db.Set<Room>().AsNoTracking()
            .Where(r => roomIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => new { r.Number, r.IsIsolation }, ct);
        var bedIds = beds.Select(b => b.Id).ToList();
        var points = await db.Set<RoomOrderPoint>().AsNoTracking()
            .Where(p => bedIds.Contains(p.BedId))
            .ToDictionaryAsync(p => p.BedId, ct);

        var rows = beds
            .Select(b =>
            {
                var room = b.RoomId is { } roomId ? rooms.GetValueOrDefault(roomId) : null;
                return new
                {
                    Bed = b,
                    Dto = new RoomQrBedDto(b.Id, b.Label, b.WardId, b.WardName, room?.Number, Ward.IsCriticalCareType(b.Type), room?.IsIsolation ?? false,
                        points.GetValueOrDefault(b.Id) is { } point ? ToCode(point, baseUrl) : null),
                };
            })
            .OrderBy(r => r.Bed.WardOrder).ThenBy(r => r.Bed.WardName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Dto.RoomNumber, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Bed.DisplayOrder).ThenBy(r => r.Bed.Label, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.Dto)
            .ToList();
        return new RoomQrListDto(baseUrl is not null, rows);
    }

    /// <summary>
    /// Makes the codes of the beds that have none; a bed that has one keeps it, retired or not, so making the codes again for a
    /// ward never invalidates a card already on a wall.
    /// </summary>
    public async Task<Result<RoomQrListDto>> GenerateAsync(IReadOnlyCollection<Guid> bedIds, CancellationToken ct)
    {
        if (currentUser.FacilityId is not { } facilityId)
        {
            return FacilityRequired;
        }

        var wanted = bedIds.Distinct().ToList();
        var beds = await db.Set<Bed>().AsNoTracking().Where(b => wanted.Contains(b.Id) && b.IsActive).Select(b => b.Id).ToListAsync(ct);
        if (beds.Count != wanted.Count)
        {
            return Error.Field("bedIds", "Some of these beds are not in use any more. Refresh the list and choose the beds again.");
        }

        var existing = await db.Set<RoomOrderPoint>().Where(p => wanted.Contains(p.BedId)).Select(p => p.BedId).ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var bedId in wanted.Except(existing))
        {
            db.Add(RoomOrderPoint.For(facilityId, bedId, now));
        }

        await db.SaveChangesAsync(ct);
        return await ListAsync(null, ct);
    }

    /// <summary>A new code for the bed: the card printed with the old one stops working at once.</summary>
    public Task<Result<RoomQrCodeDto>> RotateAsync(Guid id, uint version, CancellationToken ct) =>
        ChangeAsync(id, version, point => point.Rotate(time.GetUtcNow()), ct);

    /// <summary>Puts a retired code back in use: the card printed with it works again.</summary>
    public Task<Result<RoomQrCodeDto>> ActivateAsync(Guid id, uint version, CancellationToken ct) =>
        ChangeAsync(id, version, point => point.IsActive = true, ct);

    /// <summary>Retires a bed's code: its card opens nothing until the code is put back in use. Orders already placed go on.</summary>
    public Task<Result<RoomQrCodeDto>> DeactivateAsync(Guid id, uint version, CancellationToken ct) =>
        ChangeAsync(id, version, point => point.IsActive = false, ct);

    private async Task<Result<RoomQrCodeDto>> ChangeAsync(Guid id, uint version, Action<RoomOrderPoint> change, CancellationToken ct)
    {
        var point = await db.Set<RoomOrderPoint>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (point is null)
        {
            return Error.NotFound("Room QR code", id);
        }

        db.SetExpectedVersion(point, version);
        change(point);
        await db.SaveChangesAsync(ct);
        return ToCode(point, await PortalAddress.BaseUrlAsync(settings, point.FacilityId, ct));
    }

    /// <summary>The page a code opens: <c>{portal}/portal/room-order/{token}</c>; null while the portal's address is not set.</summary>
    public static string? Url(string? baseUrl, string token) =>
        baseUrl is null ? null : PortalAddress.Page(baseUrl, $"{PortalPage}/{Uri.EscapeDataString(token)}");

    private static RoomQrCodeDto ToCode(RoomOrderPoint point, string? baseUrl) =>
        new(point.Id, Url(baseUrl, point.Token), point.IsActive, point.IssuedAt, point.Version);
}
