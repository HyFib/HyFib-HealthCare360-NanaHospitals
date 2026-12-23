using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// The people seen at a medical camp (<see cref="CampVisitor"/>). Several staff record at once, so each new person is
/// numbered under the camp's row lock, which closing and cancelling the camp take too: the camp's version does not move, so
/// nobody recording, or issuing medicines meanwhile, is refused for a change that was not theirs.
/// </summary>
public sealed class CampVisitorService(HospitalDbContext db)
{
    /// <summary>Holds the camp until the transaction ends: people are added and counted, and the camp closed, one at a time.</summary>
    internal static Task LockCampAsync(HospitalDbContext db, Guid campId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM pharmacy.medical_camps WHERE id = {campId} FOR NO KEY UPDATE", ct);

    /// <summary>The people recorded at the camp, less those entered in error.</summary>
    internal static Task<int> CountAsync(HospitalDbContext db, Guid campId, CancellationToken ct) =>
        db.Set<CampVisitor>().CountAsync(v => v.CampId == campId && !v.IsEnteredInError, ct);

    public async Task<Result<CampVisitorSaved>> RecordAsync(Guid campId, SaveCampVisitorRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockCampAsync(db, campId, ct);
        var camp = await db.Set<MedicalCamp>().FirstOrDefaultAsync(c => c.Id == campId, ct);
        if (camp is null)
        {
            return Error.NotFound(nameof(MedicalCamp), campId);
        }

        var details = request.ToDetails();
        if (!request.ConfirmedNotRepeated && await RepeatedAsync(campId, details, ct) is { } earlier)
        {
            return Error.Conflict("camp_visitor.repeated",
                $"{details.Name.Trim()} is already recorded at this camp as No. {earlier}, with the same phone number.");
        }

        var last = await db.Set<CampVisitor>().IgnoreQueryFilters().Where(v => v.CampId == campId).MaxAsync(v => (int?)v.SerialNumber, ct) ?? 0;
        var recorded = CampVisitor.Record(camp, last + 1, details);
        if (recorded.IsFailure)
        {
            return recorded.Error!;
        }

        db.Add(recorded.Value);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Saved(recorded.Value, camp);
    }

    public async Task<Result<CampVisitorSaved>> CorrectAsync(Guid campId, Guid id, SaveCampVisitorRequest request, CancellationToken ct)
    {
        var camp = await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == campId, ct);
        var visitor = await db.Set<CampVisitor>().FirstOrDefaultAsync(v => v.Id == id && v.CampId == campId, ct);
        if (camp is null || visitor is null)
        {
            return Error.NotFound(nameof(CampVisitor), id);
        }

        if (request.Version is { } version)
        {
            db.SetExpectedVersion(visitor, version);
        }

        var corrected = visitor.Correct(request.ToDetails());
        if (corrected.IsFailure)
        {
            return corrected.Error!;
        }

        await db.SaveChangesAsync(ct);
        return Saved(visitor, camp);
    }

    public async Task<Result> MarkEnteredInErrorAsync(Guid campId, Guid id, CampVisitorErrorRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockCampAsync(db, campId, ct);
        var camp = await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == campId, ct);
        var visitor = await db.Set<CampVisitor>().FirstOrDefaultAsync(v => v.Id == id && v.CampId == campId, ct);
        if (camp is null || visitor is null)
        {
            return Error.NotFound(nameof(CampVisitor), id);
        }

        db.SetExpectedVersion(visitor, request.Version);
        var marked = visitor.MarkEnteredInError(camp, request.Reason);
        if (marked.IsFailure)
        {
            return marked;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result.Success();
    }

    /// <summary>The number of someone already recorded with the same name and phone number: a family shares a phone, so both must match.</summary>
    private async Task<int?> RepeatedAsync(Guid campId, CampVisitorDetails details, CancellationToken ct)
    {
        if (details.Phone is null)
        {
            return null;
        }

        var name = details.Name.Trim();
        var samePhone = await db.Set<CampVisitor>().AsNoTracking()
            .Where(v => v.CampId == campId && !v.IsEnteredInError && v.Phone == details.Phone)
            .Select(v => new { v.SerialNumber, v.Name })
            .ToListAsync(ct);
        return samePhone.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))?.SerialNumber;
    }

    private static CampVisitorSaved Saved(CampVisitor visitor, MedicalCamp camp) => new(visitor.Id, visitor.SerialNumber, visitor.Flags(camp.CampDate));
}
