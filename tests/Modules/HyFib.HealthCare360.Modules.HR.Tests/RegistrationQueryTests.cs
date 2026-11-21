using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The council registrations the prescribing check and the roster read translate to PostgreSQL (checked with the Npgsql
/// provider, without a connection): a practitioner's from the employee record that links them, an employee's own, in any
/// facility, and never a removed credential or employee record.
/// </summary>
public sealed class RegistrationQueryTests : IDisposable
{
    private readonly HospitalDbContext _db = new(
        new DbContextOptionsBuilder<HospitalDbContext>().UseNpgsql("Host=localhost;Database=hc360_model_check").UseSnakeCaseNamingConvention().Options,
        new ModuleCatalog([new HRModule()]));

    public void Dispose() => _db.Dispose();

    [Fact]
    public void A_practitioners_registrations_are_read_from_the_employee_record_that_links_them()
    {
        var sql = RegistrationStanding.Recorded(_db, Guid.CreateVersion7(), CredentialType.MedicalCouncilRegistration).ToQueryString();

        sql.ShouldContain("hr.credentials");
        sql.ShouldContain("hr.employees");
        sql.ShouldContain("practitioner_id");
        sql.ShouldContain("@type='MedicalCouncilRegistration'", Case.Sensitive, "Enums are compared as their stored text.");
        sql.ShouldContain("NOT (c.is_deleted)", Case.Sensitive, "A removed credential does not count.");
        sql.ShouldContain("NOT (e.is_deleted)", Case.Sensitive, "Nor does one of a removed employee record.");
        sql.ShouldNotContain("facility_id =", Case.Sensitive, "A registration counts in every facility.");
    }

    [Fact]
    public void An_employees_medical_and_nursing_registrations_are_read_for_the_roster()
    {
        var sql = RegistrationStanding.Recorded(_db, [Guid.CreateVersion7()]).ToQueryString();

        sql.ShouldContain("hr.credentials");
        sql.ShouldContain("employee_id");
        sql.ShouldContain("'MedicalCouncilRegistration'", Case.Sensitive);
        sql.ShouldContain("'NursingCouncil'", Case.Sensitive);
        sql.ShouldContain("NOT (c.is_deleted)", Case.Sensitive);
        sql.ShouldNotContain("facility_id =", Case.Sensitive);
    }
}
