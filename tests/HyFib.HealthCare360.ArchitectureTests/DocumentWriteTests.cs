using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// A stored document's row is committed durably: PostgreSQL flushes its WAL at every commit. A document still in Windows'
/// write cache when the power goes leaves that row naming a file that is empty or torn, and the next backup copies it as
/// it is. So code that writes into the documents folder writes through <c>DurableFile</c>, which flushes to the disk
/// before the caller goes on, and never with <c>File.WriteAllBytes</c> or <c>File.Copy</c>, which do not.
/// </summary>
public sealed partial class DocumentWriteTests
{
    [Fact]
    public void Code_that_writes_documents_flushes_them_to_the_disk()
    {
        var source = Path.Combine(RepositoryRoot(), "src", "server");
        var found = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(path => (Path: path, Code: File.ReadAllText(path)))
            .Where(file => DocumentsFolder().IsMatch(file.Code))
            .SelectMany(file => UnflushedWrites(file.Code).Select(line => $"{Path.GetRelativePath(source, file.Path)}:{line}"))
            .ToList();

        found.ShouldBeEmpty("Write documents with DurableFile.CreateAsync or DurableFile.ReplaceAsync, which flush them to the disk");
    }

    [Fact]
    public void The_check_finds_an_unflushed_write_however_it_is_written()
    {
        UnflushedWrites("await File.WriteAllBytesAsync(fullPath, encrypted, cancellationToken);").ShouldBe([1]);
        UnflushedWrites("\nFile.WriteAllBytes(temp, encrypted);").ShouldBe([2]);
        UnflushedWrites("System.IO.File.Copy(source, target, overwrite: true);").ShouldBe([1]);
        UnflushedWrites("await File.WriteAllTextAsync(path, text);").ShouldBe([1]);
        UnflushedWrites("await DurableFile.CreateAsync(fullPath, encrypted, cancellationToken);").ShouldBeEmpty();
        UnflushedWrites("var stored = await File.ReadAllBytesAsync(path, cancellationToken);").ShouldBeEmpty();
    }

    [Fact]
    public void The_check_finds_the_code_that_names_the_documents_folder()
    {
        DocumentsFolder().IsMatch("var fullPath = Path.Combine(directories.Files, file.StoragePath);").ShouldBeTrue();
        DocumentsFolder().IsMatch("BackupArchive.ListDocuments(directories.Files)").ShouldBeTrue();
        DocumentsFolder().IsMatch("var path = Path.Combine(directories.Root, \"keys\");").ShouldBeFalse();
    }

    /// <summary>The lines of <paramref name="code"/> that write a file without flushing it to the disk.</summary>
    private static List<int> UnflushedWrites(string code) =>
        [.. UnflushedWrite().Matches(code).Select(match => code.AsSpan(0, match.Index).Count('\n') + 1)];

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

    [GeneratedRegex(@"\b[Dd]irectories\.Files\b")]
    private static partial Regex DocumentsFolder();

    [GeneratedRegex(@"\bFile\.(?:WriteAllBytes|WriteAllText|WriteAllLines|AppendAllText|AppendAllLines|Copy)(?:Async)?\s*\(")]
    private static partial Regex UnflushedWrite();
}
