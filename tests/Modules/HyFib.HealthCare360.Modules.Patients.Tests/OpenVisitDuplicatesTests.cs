using System.Globalization;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Persistence;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace HyFib.HealthCare360.Modules.Patients.Tests;

/// <summary>
/// The upgrade's check before it builds the one-open-visit index: it looks for exactly what the index would refuse, open
/// out-patient visits of one patient on one hospital day in one facility and department from the day the index holds from,
/// so the two cannot drift apart when that day is set to the release's, and none drops out for want of the facility's or
/// the patient's row; the migration's first step stops the upgrade on what it finds, naming the visits and pointing to the
/// deployment guide; and the guide carries the same query, with the same day, for the administrator to run before. The
/// check itself runs on a database in the integration tests (CheckInRaceTests); these read the model, the SQL and the docs,
/// without a connection.
/// </summary>
public sealed class OpenVisitDuplicatesTests : IDisposable
{
    private readonly HospitalDbContext _db;

    public OpenVisitDuplicatesTests()
    {
        var options = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=localhost;Database=hc360_model_check")
            .UseSnakeCaseNamingConvention()
            .Options;
        _db = new HospitalDbContext(options, new ModuleCatalog([new PatientsModule()]));
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public void The_check_looks_for_what_the_index_refuses_from_the_day_it_holds_from()
    {
        var index = _db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Visit))!.GetIndexes()
            .Single(i => i.GetDatabaseName() == VisitConfiguration.OneOpenVisitPerDay);
        var day = $"(v.visited_at AT TIME ZONE '{HospitalTimeZone.Id}')::date";

        // The index's filter, condition by condition, over the same rows.
        index.GetFilter().ShouldBe(
            $"type = 'OutPatient' AND status IN ('Open', 'InProgress') AND is_deleted = false AND visit_date >= DATE '{VisitConfiguration.OneOpenVisitPerDayFromDate}'");
        OpenVisitDuplicates.FindSql.ShouldContain("WHERE v.type = 'OutPatient' AND v.status IN ('Open', 'InProgress') AND v.is_deleted = false");
        OpenVisitDuplicates.FindSql.ShouldContain($"AND {day} >= DATE '{VisitConfiguration.OneOpenVisitPerDayFromDate}'");

        // The index's columns, the visit's day worked out as its stored column is, so the check runs before that column exists.
        index.Properties.Select(p => p.GetColumnName()).ShouldBe(["patient_id", "facility_id", "department_id", "visit_date"]);
        OpenVisitDuplicates.FindSql.ShouldContain($"GROUP BY v.patient_id, v.facility_id, v.department_id, {day}");
        OpenVisitDuplicates.FindSql.ShouldContain("HAVING count(*) > 1");
        _db.Model.FindEntityType(typeof(Visit))!.FindProperty(VisitConfiguration.VisitDate)!.GetComputedColumnSql()
            .ShouldBe(day.Replace("v.", string.Empty, StringComparison.Ordinal));
    }

    /// <summary>
    /// A visit's facility has no foreign key, so a pair of open visits whose facility row is gone would drop out of an inner
    /// join, pass the check, and then stop the server's start when the index is built over them: the facility and the patient
    /// are joined only to name them, by their id when their row is missing.
    /// </summary>
    [Fact]
    public void No_pair_drops_out_of_the_check_for_want_of_its_facility_or_patient()
    {
        var sql = OpenVisitDuplicates.FindSql;

        sql.ShouldContain("LEFT JOIN patients.patients p ON p.id = d.patient_id");
        sql.ShouldContain("LEFT JOIN org.facilities f ON f.id = d.facility_id");
        sql.ShouldContain("LEFT JOIN org.departments dep ON dep.id = d.department_id");
        sql.ShouldContain("coalesce(p.uhid, d.patient_id::text) AS \"Uhid\"");
        sql.ShouldContain("coalesce(f.code, d.facility_id::text) AS \"Facility\"");
        Regex.IsMatch(sql, @"(?<!LEFT )JOIN ").ShouldBeFalse("every join only names what the grouped visits found");
    }

    /// <summary>
    /// The deployment guide gives the administrator the upgrade's own check to run before upgrading, with the day the index
    /// holds from in it and in words; the patients page names the same day. When that day is set to the release's, this
    /// fails until both are written again with it.
    /// </summary>
    [Fact]
    public void The_deployment_guide_carries_the_check_word_for_word_with_the_day_the_index_holds_from()
    {
        var guide = Words(File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "deployment", "DEPLOYMENT.md")));
        var patients = Words(File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "modules", "patients.md")));
        var day = VisitConfiguration.OneOpenVisitPerDayFrom.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

        guide.ShouldContain(Words(OpenVisitDuplicates.FindSql) + ";", Case.Sensitive, "the guide's query is the check's, as the upgrade runs it");
        guide.ShouldContain($"({day} in this release;");
        patients.ShouldContain($"visit_date >= DATE '{VisitConfiguration.OneOpenVisitPerDayFromDate}'");
        patients.ShouldContain($"{day} until then");
    }

    [Fact]
    public void The_index_holds_from_the_one_day_both_name()
    {
        VisitConfiguration.OneOpenVisitPerDayFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe(VisitConfiguration.OneOpenVisitPerDayFromDate);
    }

    [Fact]
    public void The_upgrade_stops_on_what_the_check_finds_naming_the_visits_and_pointing_to_the_deployment_guide()
    {
        var stop = OpenVisitDuplicates.StopUpgradeSql;

        stop.ShouldContain($"FROM ({OpenVisitDuplicates.FindSql}) d");
        stop.ShouldContain("IF found IS NOT NULL THEN");
        stop.ShouldContain("RAISE EXCEPTION");
        stop.ShouldContain("d.\"Uhid\", to_char(d.\"Day\", 'DD Mon YYYY'), d.\"Department\", d.\"Facility\", d.\"Visits\"");
        stop.ShouldContain("docs/deployment/DEPLOYMENT.md");

        // One placeholder in the message, for the visits found: any other '%' would be read as one.
        var message = stop[stop.IndexOf("RAISE EXCEPTION '", StringComparison.Ordinal)..];
        message[..message.IndexOf("', found;", StringComparison.Ordinal)].Count(c => c == '%').ShouldBe(1);
    }

    /// <summary>The text with every run of white space made one space, so that wrapping and indenting do not count.</summary>
    private static string Words(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HyFib.HealthCare360.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (HyFib.HealthCare360.slnx) was not found above the test's folder.");
    }
}
