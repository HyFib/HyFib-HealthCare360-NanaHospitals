using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Files;

namespace HyFib.HealthCare360.Modules.Patients.Services;

/// <summary>
/// Whose photo a stored file is. The staff app uploads a patient's photo before the patient is registered, so the file
/// names no patient (<see cref="StoredFile.PatientId"/>); the patient's record names the file
/// (<see cref="Patient.PhotoFileId"/>). Told so, the file endpoints open a photo under its patient's restricted-record rules
/// and write the viewing to the patient's access log, as for the patient's documents. Any patient's record counts, whatever
/// the facility, merged or not: the endpoints then decide whether the user may open it.
/// </summary>
internal sealed class PatientPhotoOwner(HospitalDbContext db) : IStoredFileOwner
{
    public async Task<StoredFileOwner?> OwnerOfAsync(Guid fileId, CancellationToken cancellationToken)
    {
        var patientId = await db.Set<Patient>().IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.PhotoFileId == fileId)
            .OrderBy(p => p.CreatedAt)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return patientId is { } id ? new StoredFileOwner(id, "photo") : null;
    }
}
