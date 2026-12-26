using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Camps;

namespace HyFib.HealthCare360.Modules.Pharmacy.Services;

/// <summary>
/// The people seen at a medical camp (<see cref="CampVisitor"/>). Several staff record at once, so each new person is
/// numbered under the camp's row lock, which closing and cancelling the camp take too: the camp's version does not move, so
/// nobody recording, or issuing medicines meanwhile, is refused for a change that was not theirs.
/// Every staff role enters people but may not open them again, so a correction of theirs is of what they have just typed.
/// </summary>
public sealed class CampVisitorService(HospitalDbContext db, IFieldProtector protector, ICurrentUser currentUser, IPermissionService permissions, TimeProvider time)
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
        var aadhaar = request.AadhaarDigits();
        if (!request.ConfirmedNotRepeated && await RepeatedAsync(campId, details, aadhaar, ct) is { } repeated)
        {
            return repeated;
        }

        var last = await db.Set<CampVisitor>().IgnoreQueryFilters().Where(v => v.CampId == campId).MaxAsync(v => (int?)v.SerialNumber, ct) ?? 0;
        var recorded = CampVisitor.Record(camp, last + 1, details);
        if (recorded.IsFailure)
        {
            return recorded.Error!;
        }

        Link(recorded.Value, aadhaar, request.AadhaarConsent);
        db.Add(recorded.Value);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Saved(recorded.Value, camp);
    }

    /// <summary>
    /// Corrects a person's details. The administration corrects anyone; whoever entered a person corrects that one, while the
    /// camp is open (<see cref="PharmacyPermissions.CampRecordsEnter"/>).
    /// </summary>
    public async Task<Result<CampVisitorSaved>> CorrectAsync(Guid id, SaveCampVisitorRequest request, CancellationToken ct)
    {
        var visitor = await db.Set<CampVisitor>().FirstOrDefaultAsync(v => v.Id == id, ct);
        var camp = visitor is null ? null : await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == visitor.CampId, ct);
        if (camp is null || visitor is null)
        {
            return Error.NotFound(nameof(CampVisitor), id);
        }

        if (currentUser.UserId is not { } me
            || (!await permissions.HasPermissionAsync(me, PharmacyPermissions.CampRecordsManage, ct) && (visitor.CreatedBy != me || !camp.IsOpen)))
        {
            return Error.Forbidden("camp_visitor.not_yours", "Only an administrator can change a person someone else recorded, or one at a closed camp.");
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

        if (request.RemoveAadhaar)
        {
            visitor.KeepAadhaar(null, consent: null);
        }
        else if (request.AadhaarDigits() is { } aadhaar)
        {
            Link(visitor, aadhaar, request.AadhaarConsent);
        }

        await db.SaveChangesAsync(ct);
        return Saved(visitor, camp);
    }

    public async Task<Result> MarkEnteredInErrorAsync(Guid id, CampVisitorErrorRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.Set<CampVisitor>().FirstOrDefaultAsync(v => v.Id == id, ct) is not { } visitor)
        {
            return Error.NotFound(nameof(CampVisitor), id);
        }

        await LockCampAsync(db, visitor.CampId, ct);
        if (await db.Set<MedicalCamp>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == visitor.CampId, ct) is not { } camp)
        {
            return Error.NotFound(nameof(MedicalCamp), visitor.CampId);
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

    /// <summary>
    /// The refusal when the person looks already recorded at the camp: the same name on one of the same phone numbers (a family
    /// shares a phone, so both must match), or the same Aadhaar number. It gives their number at the camp and nothing more.
    /// </summary>
    private async Task<Error?> RepeatedAsync(Guid campId, CampVisitorDetails details, string? aadhaar, CancellationToken ct)
    {
        var here = db.Set<CampVisitor>().AsNoTracking().Where(v => v.CampId == campId && !v.IsEnteredInError);
        if (aadhaar is not null)
        {
            var index = protector.FixedBlindIndex(aadhaar);
            if (await here.Where(v => v.AadhaarIndex == index).Select(v => (int?)v.SerialNumber).FirstOrDefaultAsync(ct) is { } linked)
            {
                return Repeated($"This Aadhaar number is already recorded at this camp, for No. {linked}.");
            }
        }

        string[] phones = [.. new[] { details.Phone, details.AlternatePhone }.OfType<string>()];
        if (phones.Length == 0)
        {
            return null;
        }

        var name = details.Name.Trim();
        var samePhone = await here
            .Where(v => (v.Phone != null && phones.Contains(v.Phone)) || (v.AlternatePhone != null && phones.Contains(v.AlternatePhone)))
            .OrderBy(v => v.SerialNumber)
            .Select(v => new { v.SerialNumber, v.Name })
            .ToListAsync(ct);
        return samePhone.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) is { } earlier
            ? Repeated($"{name} is already recorded at this camp as No. {earlier.SerialNumber}, with the same phone number.")
            : null;
    }

    private static Error Repeated(string message) => Error.Conflict("camp_visitor.repeated", message);

    private void Link(CampVisitor visitor, string? aadhaar, bool agreed) =>
        visitor.KeepAadhaar(aadhaar is null ? null : protector.KeepAadhaar(aadhaar), agreed ? new AadhaarConsent(time.GetUtcNow(), currentUser.UserId) : null);

    private static CampVisitorSaved Saved(CampVisitor visitor, MedicalCamp camp) =>
        new(visitor.Id, visitor.SerialNumber, visitor.Flags(camp.CampDate), visitor.Version);
}
