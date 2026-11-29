// Trims the target model of every migration but the first and the newest two. EF Core writes a whole copy of the model into
// each migration's .Designer.cs (BuildTargetModel): at 172 migrations those copies were 325 MB of the server's source, and the
// compiler needed over 17 GB to build it, more than a CI runner has, so the build never finished. A trimmed Designer keeps the
// class, its [DbContext] and [Migration] attributes and the model's header (ProductVersion and the model's annotations); only
// the entity types go. Applying a migration reads nothing else of its target model: EF Core reads ProductVersion to trust an
// AlterColumn's old column, and the migration's own operations carry the rest (docs/architecture/ARCHITECTURE.md, "Migrations").
//
// Kept whole:
//   - the first migration: start-up adopts a database created before migrations existed by its target model (MigrationBaseline);
//   - the newest two: `dotnet ef migrations remove` compares the newest with the model snapshot and makes the snapshot again
//     from the one before it. To remove two migrations, first put back the whole Designer of the one before them, from the
//     commit before the one that trimmed it (git log -- <file>).
//
// Run from the repository root after `dotnet ef migrations add`:
//   dotnet run tools/trim-migration-target-models.cs
// It changes only Designers not trimmed yet and names each one. MigrationTargetModelTests fails while one is left untrimmed.

using System.Text;

const string Folder = "src/server/HyFib.HealthCare360.Server/Persistence/Migrations";
const int NewestKept = 2;
const string BuildTargetModel = "        protected override void BuildTargetModel(ModelBuilder modelBuilder)";
const string EntityType = "            modelBuilder.Entity(";
const string PragmaRestore = "#pragma warning restore 612, 618";
string[] note =
[
    "            // Trimmed by tools/trim-migration-target-models.cs: the entity types EF Core wrote here, a whole copy of the model as",
    "            // this migration left it, are gone. Applying the migration does not read them; the header above stays, as EF Core",
    "            // reads ProductVersion for AlterColumn (docs/architecture/ARCHITECTURE.md, \"Migrations\").",
];

if (!Directory.Exists(Folder))
{
    Console.Error.WriteLine($"Run this from the repository root: {Folder} was not found here.");
    return 1;
}

var designers = Directory.EnumerateFiles(Folder, "*.Designer.cs")
    .Where(path => Path.GetFileName(path) is { Length: > 15 } name && name[..14].All(char.IsAsciiDigit) && name[14] == '_')
    .Order(StringComparer.Ordinal)
    .ToList();

var trimmed = 0;
for (var i = 1; i < designers.Count - NewestKept; i++)
{
    var path = designers[i];
    var bytes = File.ReadAllBytes(path);
    var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
    var text = Encoding.UTF8.GetString(bom ? bytes[3..] : bytes);
    var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
    var lines = text.Split(newline).ToList();

    var start = lines.IndexOf(BuildTargetModel);
    var firstEntity = start < 0 ? -1 : lines.FindIndex(start, line => line.StartsWith(EntityType, StringComparison.Ordinal));
    if (start >= 0 && firstEntity < 0)
    {
        continue; // Trimmed already.
    }

    var restore = lines.LastIndexOf(PragmaRestore);
    if (start < 0 || restore < firstEntity || !lines.Skip(restore + 1).SequenceEqual(["        }", "    }", "}", ""]))
    {
        Console.Error.WriteLine($"{path} is not laid out as EF Core writes a migration's Designer: trim it by hand, as the others are.");
        return 1;
    }

    var header = lines.Take(firstEntity).ToList();
    while (header[^1].Length == 0)
    {
        header.RemoveAt(header.Count - 1);
    }

    var result = string.Join(newline, header.Concat(note).Concat(lines.Skip(restore)));
    File.WriteAllBytes(path, [.. bom ? Encoding.UTF8.Preamble : [], .. Encoding.UTF8.GetBytes(result)]);
    Console.WriteLine($"Trimmed {Path.GetFileName(path)}");
    trimmed++;
}

Console.WriteLine(trimmed == 0
    ? "Nothing to trim: every migration but the first and the newest two is trimmed already."
    : $"Trimmed {trimmed} migration(s). The first and the newest two keep their whole target model.");
return 0;
