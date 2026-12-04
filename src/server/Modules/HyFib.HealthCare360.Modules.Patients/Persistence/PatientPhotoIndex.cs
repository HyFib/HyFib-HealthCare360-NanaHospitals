using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;

namespace HyFib.HealthCare360.Modules.Patients.Persistence;

/// <summary>
/// The patients by their photo: opening a photo looks its patient up by the file (<see cref="PatientPhotoOwner"/>), on every
/// patient banner that shows one, which without the index would read the whole table each time. Applied with the patient's
/// own configuration (<see cref="PatientConfiguration"/>): EF applies every configuration of a type.
/// </summary>
internal sealed class PatientPhotoIndex : IEntityTypeConfiguration<Patient>
{
    public void Configure(EntityTypeBuilder<Patient> b) =>
        b.HasIndex(x => x.PhotoFileId).HasFilter("photo_file_id IS NOT NULL");
}
