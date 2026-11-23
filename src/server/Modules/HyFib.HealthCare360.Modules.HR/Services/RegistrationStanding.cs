using HyFib.HealthCare360.Modules.HR.Domain;

namespace HyFib.HealthCare360.Modules.HR.Services;

/// <summary>
/// HR's answer to the other modules' question about a practitioner's council registration (<see cref="IRegistrationStanding"/>):
/// the registrations recorded on the employee record that links the practitioner (<see cref="Employee.PractitionerId"/>, one
/// at most), in any facility, read by <see cref="CouncilRegistrations"/>. A practitioner no employee record links has none
/// recorded, and so none lapsed. A removed credential or employee record does not count.
/// </summary>
internal sealed class RegistrationStanding(HospitalDbContext db) : IRegistrationStanding
{
    public async Task<LapsedRegistration?> LapsedOnAsync(Guid practitionerId, ProfessionalCouncil council, DateOnly day, CancellationToken cancellationToken)
    {
        var type = CouncilRegistrations.TypeOf(council);
        var registrations = await Recorded(db, practitionerId, type).ToListAsync(cancellationToken);
        return CouncilRegistrations.LapsedOn(registrations, type, day) is { } lapsed ? CouncilRegistrations.ToLapsed(lapsed) : null;
    }

    /// <summary>The practitioner's registrations of <paramref name="type"/>, on the employee record that links them, in any facility.</summary>
    internal static IQueryable<Credential> Recorded(HospitalDbContext db, Guid practitionerId, CredentialType type)
    {
        var employees = db.Set<Employee>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(e => e.PractitionerId == practitionerId)
            .Select(e => e.Id);
        return db.Set<Credential>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => employees.Contains(c.EmployeeId) && c.Type == type);
    }

    /// <summary>
    /// The medical and nursing council registrations of <paramref name="employeeIds"/>, in any facility: a renewal counts
    /// wherever HR recorded it. The roster reads them (<see cref="RosterService"/>).
    /// </summary>
    internal static IQueryable<Credential> Recorded(HospitalDbContext db, IReadOnlyCollection<Guid> employeeIds) =>
        db.Set<Credential>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(c => employeeIds.Contains(c.EmployeeId)
                        && (c.Type == CredentialType.MedicalCouncilRegistration || c.Type == CredentialType.NursingCouncil));
}
