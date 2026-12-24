using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Setup;

/// <summary>
/// The hospital bundle HC360-Setup.exe sits in (tools/release/New-HC360HospitalBundle.ps1): its bundle.json, the
/// release's SHA256SUMS.txt beside it, and the server package, which it extracts beside itself as START-HERE.txt does.
/// A problem with the bundle is an <see cref="InvalidOperationException"/> whose message says what to do.
/// </summary>
internal sealed partial record HospitalBundle(string Folder, string Name, string Version, string Runtime, bool Signed, int? Build = null)
{
    /// <summary>The version as HC360 shows it: "1.0.0 (build 83)", or "1.0.0" for a build made without a number.</summary>
    public string VersionText => Build is { } build ? $"{Version} (build {build})" : Version;

    /// <summary>This program, as the bundle has it.</summary>
    public string SetupExe => Path.Combine(Folder, $"HC360-Setup-{Version}-{Runtime}.exe");

    /// <summary>The server package's name, as the release names it.</summary>
    public string ServerPackage => $"HC360-Server-{Version}-{Runtime}";

    public string ServerZip => Path.Combine(Folder, ServerPackage + ".zip");

    /// <summary>Where the server package is extracted: in the bundle's folder, as START-HERE.txt has it done.</summary>
    public string ServerFolder => Path.Combine(Folder, ServerPackage);

    public string GuidedInstaller => Path.Combine(ServerFolder, "deploy", "Invoke-HC360Deployment.ps1");

    // As the release names its packages (tools/release/New-HC360HospitalBundle.ps1): nothing that is part of a path.
    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?$")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^win-[a-z0-9]+$")]
    private static partial Regex RuntimePattern();

    /// <summary>The bundle in <paramref name="folder"/>, from its bundle.json.</summary>
    public static HospitalBundle Read(string folder)
    {
        var path = Path.Combine(folder, "bundle.json");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"There is no bundle.json beside HC360-Setup.exe (in {folder}). Extract the whole hospital bundle zip first, as " +
                "START-HERE.txt says in step 1, into a folder made for administrators alone, then run HC360-Setup.exe from the folder that makes.");
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        var version = Text(root, "Version");
        var runtime = Text(root, "Runtime");
        if (!VersionPattern().IsMatch(version) || !RuntimePattern().IsMatch(runtime))
        {
            throw new InvalidOperationException($"bundle.json names version '{version}' and runtime '{runtime}', which are not a release's.");
        }

        var signed = root.TryGetProperty("Signed", out var value) && value.ValueKind == JsonValueKind.True;
        int? build = root.TryGetProperty("Build", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var parsed) ? parsed : null;
        return new HospitalBundle(folder, Text(root, "Bundle"), version, runtime, signed, build);
    }

    /// <summary>
    /// The SHA-256 the release's SHA256SUMS.txt lists for <paramref name="file"/>, in lower case, or null when it lists
    /// none. Its lines are the SHA-256, white space, and the name.
    /// </summary>
    public static string? ListedSha256(string sums, string file)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && string.Equals(parts[1].TrimStart('*'), file, StringComparison.Ordinal))
            {
                return parts[0].ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>The files of the bundle's own making, beside those bundle.json lists.</summary>
    private static readonly string[] BundleOwnFiles = ["bundle.json", "SHA256SUMS.txt", "START-HERE.txt", Path.Combine("prerequisites", "SHA256SUMS.txt")];

    /// <summary>
    /// Checks that the bundle's folder holds only what bundle.json lists, with the checksum files and START-HERE.txt beside
    /// them: an installer someone added to prerequisites\ would run as Administrator. The folders extracted from the
    /// bundle's zips (the server package, which <see cref="CheckExtracted"/> checks file for file, and HC360 Desktop's for a
    /// trial workstation, which HC360-Setup.exe runs nothing from) are expected too.
    /// </summary>
    public void CheckOnlyListed()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Folder, "bundle.json")));
        if (!document.RootElement.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("bundle.json lists no files: the bundle is not whole. Extract its zip again, as START-HERE.txt says in step 1.");
        }

        var listed = new HashSet<string>(BundleOwnFiles, StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.EnumerateArray())
        {
            if (file.ValueKind == JsonValueKind.Object && file.TryGetProperty("File", out var name) && name.GetString() is { Length: > 0 } text)
            {
                listed.Add(text.Replace('/', Path.DirectorySeparatorChar));
            }
        }

        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ServerPackage, ServerPackage + ".extracting" };
        foreach (var zip in listed.Where(f => !f.Contains(Path.DirectorySeparatorChar) && f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            extracted.Add(Path.GetFileNameWithoutExtension(zip));
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(Folder))
        {
            var name = Path.GetFileName(entry);
            if (Directory.Exists(entry))
            {
                if (extracted.Contains(name))
                {
                    continue;
                }

                if (!string.Equals(name, "prerequisites", StringComparison.OrdinalIgnoreCase))
                {
                    throw NotListed(name);
                }

                foreach (var inside in Directory.EnumerateFileSystemEntries(entry))
                {
                    var relative = Path.Combine("prerequisites", Path.GetFileName(inside));
                    if (Directory.Exists(inside) || !listed.Contains(relative))
                    {
                        throw NotListed(relative);
                    }
                }
            }
            else if (!listed.Contains(name))
            {
                throw NotListed(name);
            }
        }
    }

    private InvalidOperationException NotListed(string name) => new(
        $"{Path.Combine(Folder, name)} is not a file of the bundle (bundle.json does not list it), so nothing is run from this folder: " +
        "someone may have put it there. Extract the bundle's zip again, into a new folder, as START-HERE.txt says in step 1.");

    /// <summary>
    /// Checks the server package against the release's SHA256SUMS.txt, before anything runs from it. The guided installer
    /// checks every file of the release again, and has the operator compare the values with the ones HyFib sent.
    /// </summary>
    public void CheckServerPackage()
    {
        var file = Path.GetFileName(ServerZip);
        var sums = Path.Combine(Folder, "SHA256SUMS.txt");
        if (!File.Exists(sums) || !File.Exists(ServerZip))
        {
            throw new InvalidOperationException($"The bundle has no {(File.Exists(sums) ? file : "SHA256SUMS.txt")}: it is not whole. Extract its zip again.");
        }

        var listed = ListedSha256(File.ReadAllText(sums), file)
            ?? throw new InvalidOperationException($"SHA256SUMS.txt does not list {file}: the bundle is not whole. Extract its zip again.");
        string found;
        using (var stream = File.OpenRead(ServerZip))
        {
            found = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        if (!string.Equals(found, listed, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{file} does not match its SHA-256 in SHA256SUMS.txt: the bundle is damaged, or was changed. Install nothing from it, and ask HyFib for it again.");
        }
    }

    /// <summary>The folders the guided installer writes in the package's folder: its record and the workstation kit.</summary>
    private static readonly string[] WrittenBesideThePackage = ["deployment-record", "workstation-kit"];

    /// <summary>
    /// Extracts the server package to <see cref="ServerFolder"/> unless it is there already, and says whether it did. It
    /// goes to a folder of its own first, so an extraction that stops half way leaves nothing that looks whole. A copy
    /// extracted before is used only while it holds just what the package does (<see cref="CheckExtracted"/>).
    /// </summary>
    public bool ExtractServerPackage()
    {
        if (File.Exists(GuidedInstaller))
        {
            CheckExtracted();
            return false;
        }

        if (Directory.Exists(ServerFolder))
        {
            throw new InvalidOperationException(
                $"{ServerFolder} is there, but without deploy\\Invoke-HC360Deployment.ps1. Delete that folder, then run HC360-Setup.exe again.");
        }

        var extracting = ServerFolder + ".extracting";
        if (Directory.Exists(extracting))
        {
            Directory.Delete(extracting, recursive: true);
        }

        try
        {
            // It refuses an entry that would land outside the folder.
            ZipFile.ExtractToDirectory(ServerZip, extracting);
            if (!File.Exists(Path.Combine(extracting, "deploy", "Invoke-HC360Deployment.ps1")))
            {
                throw new InvalidOperationException(
                    $"{Path.GetFileName(ServerZip)} has no deploy\\Invoke-HC360Deployment.ps1: it is not an HC360 server package.");
            }
        }
        catch
        {
            if (Directory.Exists(extracting))
            {
                Directory.Delete(extracting, recursive: true);
            }

            throw;
        }

        Directory.Move(extracting, ServerFolder);
        return true;
    }

    /// <summary>
    /// Checks that <see cref="ServerFolder"/>, extracted before, holds what the package checked against SHA256SUMS.txt
    /// holds, file for file, and nothing else but the guided installer's record and workstation kit: what is run from it as
    /// Administrator is then what HyFib released.
    /// </summary>
    public void CheckExtracted()
    {
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.GetFullPath(ServerFolder) + Path.DirectorySeparatorChar;
        using (var zip = ZipFile.OpenRead(ServerZip))
        {
            foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
            {
                var path = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    throw Changed(entry.FullName);
                }

                var relative = Path.GetRelativePath(root, path);
                expected.Add(relative);
                if (!File.Exists(path) || new FileInfo(path).Length != entry.Length || !SameContent(entry, path))
                {
                    throw Changed(relative);
                }
            }
        }

        foreach (var path in Directory.EnumerateFiles(ServerFolder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(ServerFolder, path);
            var top = relative.Split(Path.DirectorySeparatorChar)[0];
            if (!expected.Contains(relative) && !WrittenBesideThePackage.Contains(top, StringComparer.OrdinalIgnoreCase)
                && !top.StartsWith("workstation-kit.previous-", StringComparison.OrdinalIgnoreCase))
            {
                throw Changed(relative);
            }
        }
    }

    private static bool SameContent(ZipArchiveEntry entry, string path)
    {
        using var packed = entry.Open();
        using var extracted = File.OpenRead(path);
        return SHA256.HashData(packed).AsSpan().SequenceEqual(SHA256.HashData(extracted));
    }

    private InvalidOperationException Changed(string file) => new(
        $"{ServerFolder} does not hold what {Path.GetFileName(ServerZip)} does ({file} was changed or added since it was extracted), " +
        "so nothing is run from it. Move its deployment-record folder aside, delete the folder, and run HC360-Setup.exe again: it " +
        "extracts the package afresh.");

    /// <summary>
    /// The guided installer's arguments: those HC360-Setup.exe was given, after <c>-Mode TestServer</c> for an unsigned
    /// build, which the guided installer refuses a live server, unless a -Mode is among them. Where HC360 is
    /// <paramref name="installed"/> they are an update's (<c>-Mode Update</c>, for a live server and a test server), unless
    /// an installation from this bundle has begun: after its restart, say, the next run goes on with it.
    /// </summary>
    public IReadOnlyList<string> GuidedArguments(IReadOnlyList<string> given, bool installed = false)
    {
        if (HasMode(given))
        {
            return [.. given];
        }

        return Updates(given, installed) ? ["-Mode", "Update", .. given]
            : Signed ? [.. given]
            : ["-Mode", "TestServer", .. given];
    }

    /// <summary>Whether <see cref="GuidedArguments"/> has the guided installer update the HC360 that is installed.</summary>
    public bool Updates(IReadOnlyList<string> given, bool installed) =>
        installed && !HasMode(given) && !File.Exists(Path.Combine(ServerFolder, "deployment-record", "deployment-state.json"));

    private static bool HasMode(IReadOnlyList<string> given) => given.Any(argument => argument.Equals("-Mode", StringComparison.OrdinalIgnoreCase)
        || argument.StartsWith("-Mode:", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <paramref name="powerShell"/> running the guided installer with <paramref name="arguments"/>, in this window. The
    /// execution policy is set for that process only: the package's scripts were checked, and extracting them gave them
    /// no mark of the internet.
    /// </summary>
    public ProcessStartInfo GuidedInstallerStart(string powerShell, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(powerShell)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(GuidedInstaller)!,
        };
        foreach (var argument in (string[])["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", GuidedInstaller, .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private static string Text(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text
            ? text
            : throw new InvalidOperationException($"bundle.json has no {name}: the bundle is not whole. Extract its zip again.");
}
