using System.Reflection;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// EF Core writes a whole copy of the model into each migration's .Designer.cs (BuildTargetModel). At 172 migrations the copies
/// were 98% of the server's source and its build needed more memory than a CI runner has, so the target model of every migration
/// but the first and the newest is trimmed to the model's header (tools/trim-migration-target-models.cs;
/// docs/architecture/ARCHITECTURE.md, "Migrations"). Applying a migration reads nothing else of it: EF Core reads ProductVersion
/// to trust an AlterColumn's old column, and finds the rest in the migration's operations, as long as they name their columns'
/// types. These tests keep both so.
/// </summary>
public sealed class MigrationTargetModelTests
{
    /// <summary>The newest migrations the tool keeps whole: <c>dotnet ef migrations remove</c> reads them.</summary>
    private const int NewestKept = 2;

    /// <summary>
    /// The newest migrations that may keep their whole target model: one more than the tool keeps, so that two pull requests that
    /// each add a migration can both merge without trimming again.
    /// </summary>
    private const int NewestWhole = NewestKept + 1;

    /// <summary>The operations whose SQL EF Core and Npgsql generate from the operation alone, given the checks below.</summary>
    private static readonly HashSet<Type> KnownOperations =
    [
        typeof(AddCheckConstraintOperation),
        typeof(AddColumnOperation),
        typeof(AddForeignKeyOperation),
        typeof(AddPrimaryKeyOperation),
        typeof(AddUniqueConstraintOperation),
        typeof(AlterColumnOperation),
        typeof(AlterDatabaseOperation),
        typeof(CreateIndexOperation),
        typeof(CreateTableOperation),
        typeof(DropCheckConstraintOperation),
        typeof(DropColumnOperation),
        typeof(DropForeignKeyOperation),
        typeof(DropIndexOperation),
        typeof(DropPrimaryKeyOperation),
        typeof(DropTableOperation),
        typeof(DropUniqueConstraintOperation),
        typeof(EnsureSchemaOperation),
        typeof(RenameColumnOperation),
        typeof(RenameIndexOperation),
        typeof(SqlOperation),
    ];

    [Fact]
    public void Every_migration_but_the_first_and_the_newest_has_its_target_model_trimmed()
    {
        var designers = Designers();
        var problems = new List<string>();
        if (!IsWhole(designers[0].Source))
        {
            problems.Add($"{designers[0].Id} lost its target model, by which start-up adopts a database created before migrations existed (MigrationBaseline).");
        }

        problems.AddRange(designers.Skip(1).SkipLast(NewestWhole)
            .Where(designer => IsWhole(designer.Source))
            .Select(designer => $"{designer.Id} keeps its whole target model."));
        problems.AddRange(designers.TakeLast(NewestKept)
            .Where(designer => !IsWhole(designer.Source))
            .Select(designer =>
                $"{designer.Id} lost its target model, which `dotnet ef migrations remove` reads: put its whole Designer back from the " +
                "commit before the one that trimmed it (git log -- <file>)."));
        problems.AddRange(designers.Skip(1)
            .Where(designer => !IsWhole(designer.Source) && !designer.Source.Contains(".HasAnnotation(\"ProductVersion\", \"", StringComparison.Ordinal))
            .Select(designer => $"{designer.Id} lost its ProductVersion, which EF Core reads to generate an AlterColumn."));

        problems.ShouldBeEmpty(
            "Run `dotnet run tools/trim-migration-target-models.cs` from the repository root after adding a migration " +
            "(docs/architecture/ARCHITECTURE.md, \"Migrations\")");
    }

    [Fact]
    public void Every_migration_names_what_its_SQL_needs_so_its_target_model_can_be_trimmed()
    {
        var migrations = MigrationsInAssembly();
        migrations.Select(migration => migration.Id).ShouldBe(Designers().Select(designer => designer.Id));

        var problems = new List<string>();
        foreach (var (id, migration) in migrations)
        {
            problems.AddRange(migration.UpOperations.SelectMany(NeedsTargetModel).Select(problem => $"{id} Up {problem}"));
            problems.AddRange(migration.DownOperations.SelectMany(NeedsTargetModel).Select(problem => $"{id} Down {problem}"));
        }

        problems.ShouldBeEmpty(
            "Name each column's type as `dotnet ef migrations add` does (type:, and oldType: for AlterColumn; columnTypes: for data), " +
            "so that EF Core generates the same SQL once the migration's target model is trimmed");
    }

    [Fact]
    public void An_operation_without_its_column_types_is_found()
    {
        var untyped = new AddColumnOperation { Schema = "billing", Table = "bills", Name = "note", ClrType = typeof(string) };
        var alteredFromUntyped = new AlterColumnOperation
        {
            Schema = "billing",
            Table = "bills",
            Name = "note",
            ClrType = typeof(string),
            ColumnType = "text",
            OldColumn = new AddColumnOperation { Schema = "billing", Table = "bills", Name = "note", ClrType = typeof(string) },
        };
        var insert = new InsertDataOperation { Schema = "billing", Table = "bills", Columns = ["id"], Values = new object?[1, 1] };

        NeedsTargetModel(untyped).ShouldBe(["adds the column billing.bills.note without its type"]);
        NeedsTargetModel(alteredFromUntyped).ShouldBe(["alters the column billing.bills.note without its type and its old type"]);
        NeedsTargetModel(insert).ShouldBe(["writes rows of billing.bills without the columns' types"]);
        NeedsTargetModel(new DropSequenceOperation { Name = "bill_numbers" }).ShouldHaveSingleItem().ShouldStartWith("has a DropSequenceOperation");
        NeedsTargetModel(new AddColumnOperation { Table = "bills", Name = "note", ClrType = typeof(string), ColumnType = "text" }).ShouldBeEmpty();
    }

    /// <summary>What EF Core would look up in the target model to generate <paramref name="operation"/>'s SQL.</summary>
    private static IEnumerable<string> NeedsTargetModel(MigrationOperation operation) => operation switch
    {
        InsertDataOperation { ColumnTypes: null } or UpdateDataOperation { ColumnTypes: null } or UpdateDataOperation { KeyColumnTypes: null }
            or DeleteDataOperation { KeyColumnTypes: null } =>
            [$"writes rows of {Name(((ITableMigrationOperation)operation).Schema, ((ITableMigrationOperation)operation).Table)} without the columns' types"],
        InsertDataOperation or UpdateDataOperation or DeleteDataOperation => [],
        _ when !KnownOperations.Contains(operation.GetType()) =>
            [$"has a {operation.GetType().Name}: check that EF Core generates its SQL without the target model, then add it to {nameof(KnownOperations)}."],
        CreateTableOperation table => table.Columns
            .Where(column => column.ColumnType is null)
            .Select(column => $"creates the column {Name(table.Schema, table.Name)}.{column.Name} without its type"),
        AddColumnOperation { ColumnType: null } column => [$"adds the column {Name(column.Schema, column.Table)}.{column.Name} without its type"],
        AlterColumnOperation column when column.ColumnType is null || column.OldColumn.ColumnType is null =>
            [$"alters the column {Name(column.Schema, column.Table)}.{column.Name} without its type and its old type"],
        _ => [],
    };

    private static string Name(string? schema, string name) => $"{schema ?? "public"}.{name}";

    private static bool IsWhole(string designer) => designer.Contains("modelBuilder.Entity(", StringComparison.Ordinal);

    /// <summary>Each migration's .Designer.cs, by the migration's file name without ".cs", oldest first.</summary>
    private static List<(string Id, string Source)> Designers()
    {
        var folder = Path.Combine(RepositoryRoot(), "src", "server", "HyFib.HealthCare360.Server", "Persistence", "Migrations");
        return [.. Directory.EnumerateFiles(folder, "*.Designer.cs")
            .Select(path => (Id: Path.GetFileName(path)[..^".Designer.cs".Length], Path: path))
            .Where(designer => designer.Id.Length > 15 && designer.Id[..14].All(char.IsAsciiDigit) && designer.Id[14] == '_')
            .OrderBy(designer => designer.Id, StringComparer.Ordinal)
            .Select(designer => (designer.Id, File.ReadAllText(designer.Path)))];
    }

    /// <summary>The server's migrations, oldest first, each ready to build its operations as EF Core does for PostgreSQL.</summary>
    private static List<(string Id, Migration Migration)> MigrationsInAssembly() =>
        [.. typeof(InitialCreate).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(Migration)) && !type.IsAbstract)
            .Select(type => (Id: type.GetCustomAttribute<MigrationAttribute>()?.Id, Type: type))
            .Where(migration => migration.Id is not null)
            .OrderBy(migration => migration.Id, StringComparer.Ordinal)
            .Select(migration =>
            {
                var instance = (Migration)Activator.CreateInstance(migration.Type)!;
                instance.ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
                return (migration.Id!, instance);
            })];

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
