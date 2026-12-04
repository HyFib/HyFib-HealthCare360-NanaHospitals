using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Identity;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>Facility letterhead printed on prescriptions, discharge summaries and checkup reports (UX-09).</summary>
public sealed record FacilityLetterhead(
    Guid FacilityId,
    string Code,
    string Name,
    string? LegalName,
    string Address,
    string? Phone,
    string? Email,
    string? Website,
    string? RegistrationNumber,
    string? NabhNumber,
    string? HfrId,
    Guid? LogoFileId,
    string? LetterheadNote);

/// <summary>Prescriber block required on Indian prescriptions (name, qualification, council registration number).</summary>
public sealed record PrescriberInfo(
    Guid PractitionerId,
    string DisplayName,
    string? Qualification,
    string? RegistrationCouncil,
    string? RegistrationNumber,
    string? Department,
    string? Specialty,
    Guid? SignatureFileId);

public static class PrintQueries
{
    public static async Task<FacilityLetterhead?> LetterheadAsync(HospitalDbContext db, Guid facilityId, CancellationToken ct)
    {
        var f = await db.Set<Facility>().AsNoTracking().IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == facilityId, ct);
        return f is null
            ? null
            : new FacilityLetterhead(f.Id, f.Code, f.Name, f.LegalName, f.Address.ToString(), f.Phone, f.Email, f.Website, f.RegistrationNumber,
                f.NabhNumber, f.HfrId, f.LogoFileId, f.LetterheadNote);
    }

    /// <summary>
    /// The doctor who signed, removed or not, with their department and specialty as they are, removed or not: a print shows
    /// who signed it. Every source says so itself, as EF Core ignores a query filter for the whole query.
    /// </summary>
    public static async Task<PrescriberInfo?> PrescriberAsync(HospitalDbContext db, Guid practitionerId, CancellationToken ct) =>
        await (
                from p in db.Set<Practitioner>().IgnoreQueryFilters().AsNoTracking()
                join d in db.Set<Department>().IgnoreQueryFilters() on p.DepartmentId equals d.Id into departments
                from d in departments.DefaultIfEmpty()
                join s in db.Set<Specialty>().IgnoreQueryFilters() on p.SpecialtyId equals s.Id into specialties
                from s in specialties.DefaultIfEmpty()
                where p.Id == practitionerId
                select new PrescriberInfo(p.Id, p.DisplayName, p.Qualification, p.RegistrationCouncil, p.RegistrationNumber,
                    d != null ? d.Name : null, s != null ? s.Name : null, p.SignatureFileId))
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// The prescriber of <paramref name="prescription"/>, with the registration number and council it was signed with
    /// (<see cref="Prescription.PrescriberRegistrationNumber"/>): a reprint, the portal and the QR check show what the
    /// prescription carried, whatever the practitioner record says now. A draft, or a prescription signed before HC360
    /// kept them, shows the record as it is.
    /// </summary>
    public static async Task<PrescriberInfo?> PrescriberAsync(HospitalDbContext db, Prescription prescription, CancellationToken ct)
    {
        var prescriber = await PrescriberAsync(db, prescription.PractitionerId, ct);
        return prescriber is not null && prescription.PrescriberRegistrationNumber is { } number
            ? prescriber with { RegistrationNumber = number, RegistrationCouncil = prescription.PrescriberRegistrationCouncil }
            : prescriber;
    }

    /// <summary>Display names for a set of practitioners (lists and timelines).</summary>
    public static async Task<Dictionary<Guid, string>> PractitionerNamesAsync(HospitalDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        if (list.Count == 0)
        {
            return [];
        }

        return await db.Set<Practitioner>().AsNoTracking().Where(p => list.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
    }

    /// <summary>
    /// The name a person's act on a record is shown under (an amendment, say): their doctor's name when their account is
    /// linked to one, removed or not, else their account's; null for no one, or an account that no longer exists.
    /// </summary>
    public static async Task<string?> UserNameAsync(HospitalDbContext db, Guid? userId, CancellationToken ct)
    {
        if (userId is not { } id)
        {
            return null;
        }

        var user = await db.Set<User>().IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == id)
            .Select(u => new { u.DisplayName, u.PractitionerId })
            .FirstOrDefaultAsync(ct);
        if (user is null)
        {
            return null;
        }

        var doctor = user.PractitionerId is { } practitionerId
            ? await db.Set<Practitioner>().IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == practitionerId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        return doctor ?? user.DisplayName;
    }

    public static async Task<Dictionary<Guid, string>> DepartmentNamesAsync(HospitalDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        if (list.Count == 0)
        {
            return [];
        }

        return await db.Set<Department>().AsNoTracking().IgnoreQueryFilters().Where(d => list.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
    }
}
