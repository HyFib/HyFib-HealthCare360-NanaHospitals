using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Persistence;

/// <summary>
/// The stay's tests drawn and not resulted, which hold its planned discharge (<see cref="PendingResultDischargeHolds"/>), are
/// read in one query that the query filter guard and the PostgreSQL provider translate (checked without a database, as
/// for a request in a facility): the tests, their accessions and their tubes, in every facility, removed rows left out.
/// </summary>
public sealed class PendingResultQueryTests
{
    [Fact]
    public async Task The_stays_tests_drawn_and_not_released_are_one_query_in_every_facility()
    {
        await using var db = Context();
        var patientId = Guid.CreateVersion7();
        var sql = new PendingResultDischargeHolds(db, Substitute.For<IAdmissionDirectory>())
            .PendingTests(Guid.CreateVersion7(), patientId, Guid.CreateVersion7())
            .ToQueryString();

        sql.ShouldContain("FROM diagnostics.lab_order_items");
        sql.ShouldContain("diagnostics.lab_orders");
        sql.ShouldContain("diagnostics.lab_samples");
        sql.ShouldContain("LEFT JOIN", Case.Sensitive, "a test drawn without a tube on record still holds");
        sql.ShouldContain("admission_id");
        sql.ShouldContain("visit_id", Case.Sensitive, "a counter test on the stay's own visit is the stay's");
        sql.ShouldNotContain("facility_id", Case.Sensitive, "the stay is what it is, whoever asks");
        sql.ShouldContain("is_deleted");
        sql.ShouldContain("patient_id", Case.Sensitive, "another patient's order tagged with this stay does not hold it, and is not named");
        sql.ShouldContain(patientId.ToString(), Case.Insensitive, "the stay's own patient");
    }

    private static HospitalDbContext Context()
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only")
            .UseSnakeCaseNamingConvention()
            .Options;
        var user = Substitute.For<ICurrentUser>();
        user.FacilityId.Returns(Guid.CreateVersion7());
        return new HospitalDbContext(options, new ModuleCatalog([new PatientsModule(), new DiagnosticsModule()]), user);
    }
}
