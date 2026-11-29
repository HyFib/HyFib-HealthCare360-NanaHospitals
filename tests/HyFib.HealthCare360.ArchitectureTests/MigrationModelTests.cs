namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// <c>dotnet ef migrations add</c> writes a full copy of the EF model into each migration's .Designer.cs. With 172
/// migrations the copies were 98% of the server project, and in November 2026 CI's Windows runners stopped finishing
/// its compile. Applying a migration needs only the model's own settings (ProductVersion above all), not its tables, so
/// tools/database/Remove-OldMigrationModels.ps1 removes the tables from every copy except the first migration's, which
/// MigrationBaseline uses to adopt a database created before migrations, and the newest three, which
/// <c>dotnet ef migrations remove</c> uses.
/// </summary>
public sealed class MigrationModelTests
{
    // The newest migrations that may keep their whole model: Remove-OldMigrationModels.ps1 keeps the same number.
    private const int Newest = 3;

    [Fact]
    public void Only_the_first_and_the_newest_migrations_keep_the_tables_in_their_model()
    {
        var designers = Designers();

        designers.Skip(1).SkipLast(Newest).Where(HasTables).Select(Path.GetFileName).ShouldBeEmpty(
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
    public void Every_migration_keeps_the_model_settings_EF_needs_to_generate_its_SQL()
    {
        Designers().Where(path => !File.ReadAllText(path).Contains(".HasAnnotation(\"ProductVersion\", \"", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ShouldBeEmpty("Without ProductVersion in its model EF no longer trusts a migration's record of a column's old type, and alters the type again");
    }

    private static List<string> Designers() =>
        [.. Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", "server", "HyFib.HealthCare360.Server", "Persistence", "Migrations"), "*.Designer.cs")
            .Order(StringComparer.Ordinal)];

    private static bool HasTables(string path) => File.ReadAllText(path).Contains("modelBuilder.Entity(", StringComparison.Ordinal);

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
