using HyFib.HealthCare360.Modules.Clinical;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.SupplyChain;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// The ward round's queries translate to PostgreSQL (checked with the Npgsql provider, without a connection), so a
/// change EF cannot translate fails here and not on the morning round; so do the early warning's (a stay's earlier sets,
/// and the maternity stay Clinical asks for), with the platform's query filter guard watching as on the server.
/// </summary>
public sealed class WardRoundQueryTests : IDisposable
{
    private readonly HospitalDbContext _db;

    public WardRoundQueryTests()
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=hc360_model_check")
            .UseSnakeCaseNamingConvention()
            .Options;
        _db = new HospitalDbContext(options, new ModuleCatalog([new PatientsModule(), new SupplyChainModule(), new ClinicalModule(), new InpatientModule()]));
    }

    public void Dispose() => _db.Dispose();

    private Patients.Services.PatientAccessGuard Guard => new(
        _db, Substitute.For<ICurrentUser>(), Substitute.For<IPermissionService>(), Substitute.For<Platform.Auditing.IAuditLogger>(),
        Substitute.For<Platform.Notifications.INotificationService>(), TimeProvider.System);

    private WardRoundQueries Queries => new(_db, Guard, EarlyWarning, TimeProvider.System);

    private EarlyWarningService EarlyWarning => new(_db, Substitute.For<Platform.Notifications.INotificationService>(), Substitute.For<Platform.Auditing.IAuditLogger>(),
        Substitute.For<ICurrentUser>(), Guard, TimeProvider.System);

    [Fact]
    public void A_doctors_round_covers_their_admissions_and_the_ones_they_visited()
    {
        var sql = Queries.Admissions(Guid.CreateVersion7(), null).ToQueryString();

        sql.ShouldContain("inpatient.admissions");
        sql.ShouldContain("'Admitted'", Case.Sensitive, "Enums are compared as their stored text.");
        sql.ShouldContain("'DischargeInitiated'");
        sql.ShouldContain("consultant_practitioner_id");
        sql.ShouldContain("inpatient.consultant_visits");
        sql.ShouldContain("clinical.allergies");
        sql.ShouldContain("LEFT JOIN");
        sql.ShouldContain("is_deleted");
    }

    [Fact]
    public void A_departments_round_translates() =>
        Queries.Admissions(null, Guid.CreateVersion7()).ToQueryString().ShouldContain("department_id");

    [Fact]
    public void Only_each_patients_latest_vital_signs_are_read()
    {
        var sql = Queries.LatestVitals([Guid.CreateVersion7(), Guid.CreateVersion7()], DateTimeOffset.UtcNow.AddDays(-3)).ToQueryString();

        sql.ShouldContain("clinical.vital_signs");
        sql.ShouldContain("ROW_NUMBER() OVER(PARTITION BY");
        sql.ShouldContain("is_entered_in_error");
    }

    [Fact]
    public void A_stays_earlier_sets_are_read_newest_first_with_something_a_chart_scores()
    {
        var sql = EarlyWarning.ScorableSets([Guid.CreateVersion7()], DateTimeOffset.UtcNow.AddDays(-3)).ToQueryString();

        sql.ShouldContain("clinical.vital_signs");
        sql.ShouldContain("is_entered_in_error");
        sql.ShouldContain("respiratory_distress");
        sql.ShouldContain("on_supplemental_oxygen", Case.Sensitive, "oxygen alone is something MEWS escalates on");
        sql.ShouldContain("recorded_at DESC");
    }

    [Fact]
    public void A_maternity_stay_is_found_in_every_facility_by_its_admission_type_or_its_ward()
    {
        var sql = new AdmissionDirectory(_db).MaternityStays(Guid.CreateVersion7(), new DateOnly(2026, 11, 22)).ToQueryString();

        sql.ShouldContain("inpatient.admissions");
        sql.ShouldContain("inpatient.wards");
        sql.ShouldContain("'Maternity'", Case.Sensitive, "the admission type and the ward type, as their stored text");
        sql.ShouldContain("'Cancelled'");
        sql.ShouldContain("discharged_at");
        sql.ShouldContain("is_deleted", Case.Sensitive, "only the facility filter is lifted");
        sql.ShouldNotContain("facility_id", Case.Sensitive, "a stay at any of the hospital's facilities counts");
    }

    [Fact]
    public void A_pages_cursor_reads_back_as_the_admission_it_names()
    {
        var cursor = new RoundCursor(new DateTimeOffset(2026, 12, 9, 4, 30, 15, 123, TimeSpan.Zero).AddTicks(4560), Guid.CreateVersion7());

        RoundCursor.TryParse(cursor.ToString(), out var read).ShouldBeTrue();
        read.ShouldBe(cursor);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-page")]
    [InlineData("12_34")]
    [InlineData("-1_00000000000000000000000000000000")]
    [InlineData("99999999999999999999_00000000000000000000000000000000")]
    public void A_cursor_the_server_did_not_give_is_not_read(string text) => RoundCursor.TryParse(text, out _).ShouldBeFalse();
}
