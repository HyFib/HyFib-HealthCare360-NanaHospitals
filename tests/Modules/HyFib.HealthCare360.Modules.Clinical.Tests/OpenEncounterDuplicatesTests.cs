using System.Globalization;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// The upgrade's check before it builds the one-open-encounter index: it looks for exactly what the index would refuse,
/// unsigned encounters of one doctor on one visit started from the day the index holds from, so the two cannot drift apart
/// when that day is set to the release's, and none drops out for want of the patient's, the visit's or the doctor's row; the
/// migration runs it before it builds the index, and it stops the upgrade on what it finds, naming the encounters and
/// pointing to the deployment guide; and the guide carries the same query, with the same day, for the administrator to run
/// before. The check itself runs on a database in the integration tests (ConsultationStartTests); these read the model, the
/// SQL, the migration and the docs, without a connection.
/// </summary>
public sealed class OpenEncounterDuplicatesTests
{
    [Fact]
    public void The_check_looks_for_what_the_index_refuses_from_the_day_it_holds_from()
    {
        using var db = ClinicalModelTests.CreateContext();
        var index = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Encounter))!.GetIndexes()
            .Single(i => i.GetDatabaseName() == EncounterConfiguration.OneOpenPerVisitAndDoctor);
        var from = $"TIMESTAMPTZ '{EncounterConfiguration.OneOpenPerVisitFromDate} 00:00:00+05:30'";

        // The index: unique over the visit and the doctor, a stay's encounters (no visit) left out.
        index.IsUnique.ShouldBeTrue();
        index.Properties.Select(p => p.GetColumnName()).ShouldBe(["visit_id", "practitioner_id"]);
        index.GetFilter().ShouldBe($"visit_id IS NOT NULL AND status = 'InProgress' AND is_deleted = false AND started_at >= {from}");

        // The check: the same conditions over the same rows, grouped by the index's columns.
        OpenEncounterDuplicates.FindSql.ShouldContain("WHERE e.visit_id IS NOT NULL AND e.status = 'InProgress' AND e.is_deleted = false");
        OpenEncounterDuplicates.FindSql.ShouldContain($"AND e.started_at >= {from}");
        OpenEncounterDuplicates.FindSql.ShouldContain("GROUP BY e.visit_id, e.practitioner_id");
        OpenEncounterDuplicates.FindSql.ShouldContain("HAVING count(*) > 1");

        // An encounter's status is kept by its name, as the filter reads it.
        db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Encounter))!.FindProperty(nameof(Encounter.Status))!
            .GetProviderClrType().ShouldBe(typeof(string));
        EncounterStatus.InProgress.ToString().ShouldBe("InProgress");
    }

    /// <summary>
    /// An encounter's visit and doctor have no foreign key, so a pair whose visit or doctor row is gone would drop out of an
    /// inner join, pass the check, and then stop the server's start when the index is built over them: the patient, the
    /// visit and the doctor are joined only to name them, by their id when their row is missing.
    /// </summary>
    [Fact]
    public void No_pair_drops_out_of_the_check_for_want_of_its_patient_visit_or_doctor()
    {
        var sql = OpenEncounterDuplicates.FindSql;

        sql.ShouldContain("LEFT JOIN patients.patients p ON p.id = d.patient_id");
        sql.ShouldContain("LEFT JOIN patients.visits v ON v.id = d.visit_id");
        sql.ShouldContain("LEFT JOIN org.practitioners pr ON pr.id = d.practitioner_id");
        sql.ShouldContain("coalesce(p.uhid, d.patient_id::text) AS \"Uhid\"");
        sql.ShouldContain("coalesce(v.visit_number, d.visit_id::text) AS \"Visit\"");
        sql.ShouldContain("coalesce(pr.display_name, d.practitioner_id::text) AS \"Doctor\"");
        Regex.IsMatch(sql, @"(?<!LEFT )JOIN ").ShouldBeFalse("every join only names what the grouped encounters found");
    }

    /// <summary>
    /// The deployment guide gives the administrator the upgrade's own check to run before upgrading, with the day the index
    /// holds from in it and in words; the clinical page names the same filter and day. When that day is set to the release's,
    /// this fails until both are written again with it.
    /// </summary>
    [Fact]
    public void The_deployment_guide_carries_the_check_word_for_word_with_the_day_the_index_holds_from()
    {
        var guide = Words(File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "deployment", "DEPLOYMENT.md")));
        var clinical = Words(File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "modules", "clinical.md")));
        var day = EncounterConfiguration.OneOpenPerVisitFrom.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

        guide.ShouldContain(Words(OpenEncounterDuplicates.FindSql) + ";", Case.Sensitive, "the guide's query is the check's, as the upgrade runs it");
        guide.ShouldContain($"({day} in this release;");
        clinical.ShouldContain(EncounterConfiguration.OneOpenPerVisitFilter);
        clinical.ShouldContain($"{day} until then");
    }

    [Fact]
    public void The_index_holds_from_the_start_of_the_one_day_both_name()
    {
        EncounterConfiguration.OneOpenPerVisitFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            .ShouldBe(EncounterConfiguration.OneOpenPerVisitFromDate);
        EncounterConfiguration.OneOpenPerVisitFromInstant
            .ShouldBe($"TIMESTAMPTZ '{EncounterConfiguration.OneOpenPerVisitFromDate} 00:00:00+05:30'", "midnight in India, which keeps no summer time");
    }

    [Fact]
    public void The_upgrade_stops_on_what_the_check_finds_naming_the_encounters_and_pointing_to_the_deployment_guide()
    {
        var stop = OpenEncounterDuplicates.StopUpgradeSql;

        stop.ShouldContain($"FROM ({OpenEncounterDuplicates.FindSql}) d");
        stop.ShouldContain("IF found IS NOT NULL THEN");
        stop.ShouldContain("RAISE EXCEPTION");
        stop.ShouldContain("d.\"Uhid\", d.\"Visit\", d.\"Doctor\", d.\"Started\"");
        stop.ShouldContain("docs/deployment/DEPLOYMENT.md");

        // One placeholder in the message, for the encounters found: any other '%' would be read as one.
        var message = stop[stop.IndexOf("RAISE EXCEPTION '", StringComparison.Ordinal)..];
        message[..message.IndexOf("', found;", StringComparison.Ordinal)].Count(c => c == '%').ShouldBe(1);
    }

    /// <summary>
    /// The migration that builds the index runs the check first, in the same transaction, so a database holding pairs the
    /// index would refuse stops with them named rather than with the index's own error; a migration made again from the
    /// model alone would leave the check out.
    /// </summary>
    [Fact]
    public void The_migration_runs_the_check_before_it_builds_the_index()
    {
        var migrations = Path.Combine(RepositoryRoot(), "src", "server", "HyFib.HealthCare360.Server", "Persistence", "Migrations");
        var building = Directory.EnumerateFiles(migrations, "*.cs")
            .Where(path => !path.EndsWith(".Designer.cs", StringComparison.Ordinal) && !path.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal))
            .Select(path => (Path: path, Text: File.ReadAllText(path)))
            .Where(m => m.Text.Contains($"name: \"{EncounterConfiguration.OneOpenPerVisitAndDoctor}\"", StringComparison.Ordinal))
            .ToList();

        var migration = building.ShouldHaveSingleItem("one migration builds the index").Text;
        var up = migration[..migration.IndexOf("protected override void Down", StringComparison.Ordinal)];
        var check = up.IndexOf("migrationBuilder.Sql(OpenEncounterDuplicates.StopUpgradeSql);", StringComparison.Ordinal);
        var create = up.IndexOf($"name: \"{EncounterConfiguration.OneOpenPerVisitAndDoctor}\"", StringComparison.Ordinal);
        check.ShouldBeGreaterThan(-1, "the upgrade runs the check");
        check.ShouldBeLessThan(create, "the check runs before the index is built");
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
