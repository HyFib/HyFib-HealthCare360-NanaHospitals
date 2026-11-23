using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Persistence;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// PMS-03, two desks checking in the same patient at the same moment: an out-patient has one open visit (and so one queue
/// token) per facility, department and hospital day. The desk looks for it under the patient's lock, and the database
/// refuses a second one even from a path that took no lock: a unique index over the patient, the facility, the department
/// and the visit's date in India, for visits waiting or in consultation. Checked on the model with the Npgsql provider,
/// without a connection.
/// </summary>
public sealed class CheckInRuleTests : IDisposable
{
    private readonly HospitalDbContext _db;

    public CheckInRuleTests()
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=hc360_model_check")
            .UseSnakeCaseNamingConvention()
            .Options;
        _db = new HospitalDbContext(options, new ModuleCatalog([new PatientsModule()]));
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public void The_database_holds_one_open_out_patient_visit_per_patient_facility_department_and_day()
    {
        // The design-time model, as migrations read it: the runtime model drops what only the schema needs.
        var index = _db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Visit))!.GetIndexes()
            .SingleOrDefault(i => i.GetDatabaseName() == VisitConfiguration.OneOpenVisitPerDay)
            .ShouldNotBeNull("a unique index refuses a second open visit even from a path that took no lock");

        index.IsUnique.ShouldBeTrue();
        index.Properties.Select(p => p.Name).ShouldBe([nameof(Visit.PatientId), nameof(Visit.FacilityId), nameof(Visit.DepartmentId), VisitConfiguration.VisitDate]);
        index.GetFilter().ShouldBe("type = 'OutPatient' AND status IN ('Open', 'InProgress') AND is_deleted = false AND visit_date >= DATE '2026-11-22'");
        index.GetAreNullsDistinct().ShouldBe(false, "a visit without a department is the same visit as another without one, as the desk's check has it");
    }

    /// <summary>
    /// The race the index closes could already have left two open visits of one patient on a day before it: built over them,
    /// the index would fail, and with it the migration and the server's start. It holds from the update's day; earlier
    /// duplicates stay for the desk to close.
    /// </summary>
    [Fact]
    public void The_index_holds_from_the_day_of_the_update_so_two_open_visits_left_from_before_do_not_stop_it_being_built()
    {
        VisitConfiguration.OneOpenVisitPerDayFrom.ShouldBe(new DateOnly(2026, 11, 22));
        _db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Visit))!.GetIndexes()
            .Single(i => i.GetDatabaseName() == VisitConfiguration.OneOpenVisitPerDay)
            .GetFilter().ShouldNotBeNull().ShouldEndWith("visit_date >= DATE '2026-11-22'");
    }

    [Fact]
    public void The_visit_day_is_the_hospitals_date_worked_out_by_the_database()
    {
        var property = _db.Model.FindEntityType(typeof(Visit))!.FindProperty(VisitConfiguration.VisitDate).ShouldNotBeNull();

        property.GetComputedColumnSql().ShouldBe("(visited_at AT TIME ZONE 'Asia/Kolkata')::date");
        property.GetIsStored().ShouldBe(true);
    }

    [Fact]
    public void The_desk_looks_for_the_open_visit_the_index_holds()
    {
        var sql = VisitService.OpenOutPatientVisits(_db, Guid.CreateVersion7(), Guid.CreateVersion7(), new DateOnly(2026, 11, 21)).ToQueryString();
        var where = sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..];

        where.ShouldContain("visit_date =", Case.Sensitive, "the same hospital day as the index, not the time the visit started");
        where.ShouldNotContain("visited_at");
        where.ShouldContain("'OutPatient'");
        where.ShouldContain("'InProgress'");
        where.ShouldContain("department_id");
    }

    [Fact]
    public void A_second_open_visit_refused_by_the_database_is_told_apart_from_other_failures()
    {
        static DbUpdateException Refused(string constraint) => new("save failed",
            new PostgresException("duplicate key value violates unique constraint", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation,
                constraintName: constraint));

        VisitConfiguration.SecondOpenVisit(Refused(VisitConfiguration.OneOpenVisitPerDay)).ShouldBeTrue();
        VisitConfiguration.SecondOpenVisit(Refused("ix_visits_visit_number")).ShouldBeFalse();
        VisitConfiguration.SecondOpenVisit(new DbUpdateException("save failed")).ShouldBeFalse();
    }

    [Fact]
    public void Each_patient_checked_in_has_a_lock_of_their_own()
    {
        var patient = Guid.CreateVersion7();

        FrontDeskLocks.CheckIn(patient).ShouldBe(FrontDeskLocks.CheckIn(patient));
        FrontDeskLocks.KeyOf(FrontDeskLocks.CheckIn(patient)).ShouldNotBe(FrontDeskLocks.KeyOf(FrontDeskLocks.CheckIn(Guid.CreateVersion7())));
    }
}
