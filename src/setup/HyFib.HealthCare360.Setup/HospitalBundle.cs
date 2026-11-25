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
internal sealed partial record HospitalBundle(string Folder, string Name, string Version, string Runtime, bool Signed)
{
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
                $"There is no bundle.json beside HC360-Setup.exe (in {folder}). Extract the whole hospital bundle zip first " +
                "(right-click it, Extract All), then run HC360-Setup.exe from the folder that makes.");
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
        return new HospitalBundle(folder, Text(root, "Bundle"), version, runtime, signed);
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

    /// <summary>
    /// Extracts the server package to <see cref="ServerFolder"/> unless it is there already, and says whether it did. It
    /// goes to a folder of its own first, so an extraction that stops half way leaves nothing that looks whole.
    /// </summary>
    public bool ExtractServerPackage()
    {
        if (File.Exists(GuidedInstaller))
        {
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
    /// The guided installer's arguments: those HC360-Setup.exe was given, after <c>-Mode TestServer</c> for an unsigned
    /// build, which the guided installer refuses a live server, unless a -Mode is among them.
    /// </summary>
    public IReadOnlyList<string> GuidedArguments(IReadOnlyList<string> given)
    {
        var hasMode = given.Any(argument => argument.Equals("-Mode", StringComparison.OrdinalIgnoreCase)
            || argument.StartsWith("-Mode:", StringComparison.OrdinalIgnoreCase));
        return Signed || hasMode ? [.. given] : ["-Mode", "TestServer", .. given];
    }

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
