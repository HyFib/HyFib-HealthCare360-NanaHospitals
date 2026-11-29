using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// <c>dotnet ef migrations add</c> writes a full copy of the EF model into each migration's .Designer.cs. With 172
/// migrations the copies were 98% of the server project, and in November 2026 CI's Windows runners stopped finishing
/// its compile. Applying a migration needs only the model's own settings (ProductVersion above all), not its tables, so
/// tools/database/Remove-OldMigrationModels.ps1 removes the tables from every copy except where they are read:
/// <list type="bullet">
/// <item>the first migration's, which MigrationBaseline uses to adopt a database created before migrations;</item>
/// <item>the newest three, which <c>dotnet ef migrations remove</c> uses;</item>
/// <item>a migration that changes data, and the one before it. EF reads the tables to generate SQL that changes rows,
/// and generates a migration's Down with the previous migration's model.</item>
/// </list>
/// </summary>
public sealed partial class MigrationModelTests
{
    // The newest migrations that keep their whole model: Remove-OldMigrationModels.ps1 keeps the same number.
    private const int Newest = 3;

    [Fact]
    public void Only_the_migrations_whose_tables_are_read_keep_them_in_their_model()
    {
        var designers = Designers();
        var read = TablesRead(designers);

        designers.Where(path => HasTables(path) && !read.Contains(path)).Select(Path.GetFileName).ShouldBeEmpty(
            "Run tools/database/Remove-OldMigrationModels.ps1 after dotnet ef migrations add: these copies of the model keep " +
            "the server project too large to compile");
    }

    [Fact]
    public void The_first_migration_keeps_its_whole_model_for_adopting_a_database_made_before_migrations()
    {
        HasTables(Designers()[0]).ShouldBeTrue(
            "MigrationBaseline generates the SQL that adopts an older database from the first migration's model: restore its " +
            ".Designer.cs from git");
    }

    [Fact]
    public void A_migration_that_changes_data_keeps_its_whole_model_and_so_does_the_one_before_it()
    {
        var designers = Designers();
        var stripped = new List<string>();
        for (var i = 0; i < designers.Count; i++)
        {
            if (ChangesData(designers[i]))
            {
                stripped.AddRange(designers.GetRange(Math.Max(0, i - 1), Math.Min(i + 1, 2)).Where(path => !HasTables(path)));
            }
        }

        stripped.Select(Path.GetFileName).ShouldBeEmpty(
            "EF reads the tables in a migration's model to generate SQL that inserts, updates or deletes rows (it moves an " +
            "identity's sequence past the rows it inserts), and it generates the Down with the previous migration's model: " +
            "restore these .Designer.cs files from git");
    }

    [Fact]
    public void Every_migration_keeps_the_model_settings_EF_needs_to_generate_its_SQL()
    {
        Designers().Where(path => !File.ReadAllText(path).Contains(".HasAnnotation(\"ProductVersion\", \"", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ShouldBeEmpty("Without ProductVersion in its model EF no longer trusts a migration's record of a column's old type, and alters the type again");
    }

    private static List<string> Designers() =>
        [.. Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", "server", "HyFib.HealthCare360.Server", "Persistence", "Migrations"), "*.Designer.cs")
            .Order(StringComparer.Ordinal)];

    /// <summary>The migrations whose tables EF or HC360 reads, as Remove-OldMigrationModels.ps1 decides them.</summary>
    private static HashSet<string> TablesRead(List<string> designers)
    {
        var read = new HashSet<string>(StringComparer.Ordinal) { designers[0] };
        read.UnionWith(designers.TakeLast(Newest));
        for (var i = 0; i < designers.Count; i++)
        {
            if (ChangesData(designers[i]))
            {
                read.UnionWith(designers.GetRange(Math.Max(0, i - 1), Math.Min(i + 1, 2)));
            }
        }

        return read;
    }

    private static bool HasTables(string path) => File.ReadAllText(path).Contains("modelBuilder.Entity(", StringComparison.Ordinal);

    /// <summary>True when the migration beside <paramref name="designer"/> inserts, updates or deletes rows.</summary>
    private static bool ChangesData(string designer)
    {
        var migration = designer[..^".Designer.cs".Length] + ".cs";
        return File.Exists(migration) && DataChange().IsMatch(File.ReadAllText(migration));
    }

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

    [GeneratedRegex(@"\.(?:InsertData|UpdateData|DeleteData)\(")]
    private static partial Regex DataChange();
}
