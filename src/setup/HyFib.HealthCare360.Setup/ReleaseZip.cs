using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HyFib.HealthCare360.Setup;

/// <summary>
/// The hospital bundle's zip as it was downloaded, for HC360-Setup.exe run away from an extracted bundle: beside the zip,
/// or from the Start menu ("Update HealthCare360"). It does what START-HERE.txt's step 1 has the operator do by hand:
/// finds the zip, has them give the SHA-256 HyFib sent another way, and extracts it into a new folder of
/// C:\HC360-Release, which only administrators may change. The zip is copied there first and that copy is the one
/// checked and extracted, so where it was downloaded, and who may change that folder, does not matter. Nothing in it is
/// opened before its SHA-256 matches.
/// </summary>
/// <param name="releaseFolder">Where bundles are extracted: C:\HC360-Release.</param>
/// <param name="makeReleaseFolder">
/// Makes a folder for administrators alone, or checks the one there; throws when others may change it (<see cref="MakeReleaseFolder"/>).
/// </param>
/// <param name="searched">The folders a downloaded zip is looked for in, beside the program's own.</param>
internal sealed partial class ReleaseZip(string releaseFolder, Action<string> makeReleaseFolder, IReadOnlyList<string> searched)
{
    /// <summary>This program's own argument, followed by the zip to take; not passed on.</summary>
    public const string ZipArgument = "--zip";

    /// <summary>C:\HC360-Release's rights, as START-HERE.txt has it made: administrators' alone, others may read.</summary>
    private const string AdministratorsOnly = "O:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1200a9;;;BU)";

    /// <summary>How often a SHA-256 that is none, or a mistyped one, is asked for again.</summary>
    private const int Tries = 3;

    [GeneratedRegex("^HC360-Hospital-.+\\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex ZipPattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();

    /// <summary>
    /// The zip to take: <paramref name="given"/>, else the newest hospital bundle beside the program (in
    /// <paramref name="folder"/>) or in the folders searched. A problem is an <see cref="InvalidOperationException"/>.
    /// </summary>
    public FileInfo Find(string folder, string? given)
    {
        if (given is not null)
        {
            var file = new FileInfo(given);
            return file.Exists ? file : throw new InvalidOperationException($"There is no file at {file.FullName}.");
        }

        List<FileInfo> found = [];
        foreach (var place in searched.Prepend(folder).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                found.AddRange(new DirectoryInfo(place).EnumerateFiles().Where(f => ZipPattern().IsMatch(f.Name)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not there, or not this administrator's to read.
            }
        }

        return found.OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() ?? throw new InvalidOperationException(
            "No hospital bundle was found: neither bundle.json beside this program, nor a downloaded HC360-Hospital-....zip beside it or in " +
            "anyone's Downloads folder on this computer. Download the zip HyFib sent into Downloads and start this again. " +
            "Or extract it by hand, as its START-HERE.txt says in step 1.");
    }

    /// <summary>
    /// Asks for the SHA-256 HyFib sent for <paramref name="zip"/>, as pasted: spaces and capitals do not matter. Null when
    /// the operator gives none, which stops here.
    /// </summary>
    public static string? AskSha256(FileInfo zip, bool updates, TextWriter output, TextReader input)
    {
        output.WriteLine($"Found {zip.Name}");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  in {zip.DirectoryName}, {zip.Length / 1048576.0:N0} MB, from {zip.LastWriteTime:d MMM yyyy HH:mm}."));
        output.WriteLine();
        if (updates)
        {
            output.WriteLine("HC360 stops for everyone while it updates, usually for 5 to 10 minutes. Ask staff to save their work first.");
            output.WriteLine();
        }

        for (var attempt = 1; attempt <= Tries; attempt++)
        {
            output.WriteLine(updates
                ? "To update now, paste the SHA-256 HyFib sent you for this file (64 letters and digits), and press Enter."
                : "To go on, paste the SHA-256 HyFib sent you for this file (64 letters and digits), and press Enter.");
            output.WriteLine("To stop, press Enter alone.");
            output.Write("> ");
            var answer = Sha256Of(input.ReadLine());
            if (answer.Length == 0)
            {
                return null;
            }

            if (Sha256Pattern().IsMatch(answer))
            {
                return answer;
            }

            output.WriteLine($"That is not a SHA-256: it has {answer.Length} letters and digits, not 64, or others than 0 to 9 and A to F.");
        }

        return null;
    }

    // Pasted from a chat or an e-mail, it may carry spaces, and characters that do not show.
    private static string Sha256Of(string? line)
    {
        var text = string.Concat((line ?? "").Where(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)).ToLowerInvariant();
        return text.StartsWith("sha256:", StringComparison.Ordinal) ? text[7..] : text;
    }

    /// <summary>
    /// Copies <paramref name="zip"/> into a new folder of the release folder, checks the copy against
    /// <paramref name="sha256"/> and extracts it there. Returns the bundle's folder, which holds bundle.json. When
    /// anything is wrong, the new folder is removed again.
    /// </summary>
    public string Extract(FileInfo zip, string sha256, DateTime now, TextWriter output)
    {
        makeReleaseFolder(releaseFolder);
        // Short: the bundle's folder in it has the bundle's name, and Windows PowerShell reads paths up to 260 characters.
        var target = Path.Combine(releaseFolder, "bundle-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        if (Directory.Exists(target) || File.Exists(target))
        {
            throw new InvalidOperationException($"{target} is there already: start this again.");
        }

        // The copy, what is extracted from it, and the server package extracted from that.
        var needed = zip.Length * 4;
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(releaseFolder))!).AvailableFreeSpace is var free && free < needed)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"There is not enough room for the bundle on {Path.GetPathRoot(Path.GetFullPath(releaseFolder))}: {free / 1e9:N1} GB is free, and it needs {needed / 1e9:N1} GB. Nothing was changed."));
        }

        // Administrators' too, whoever runs this: the bundle in it is refused under a folder one account owns.
        makeReleaseFolder(target);
        try
        {
            output.WriteLine("Checking the file...");
            var copy = Path.Combine(target, "downloaded.zip");
            var found = CopyAndHash(zip.FullName, copy);
            if (!string.Equals(found, sha256, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{zip.Name} is not the file HyFib sent: its SHA-256 is {found}, not the one you gave. Nothing was changed, and nothing in it was " +
                    "opened. Check that you pasted the SHA-256 sent for this file, then download it again; if it still differs, ask HyFib.");
            }

            output.WriteLine("It is the file HyFib sent. Extracting it...");
            // It refuses an entry that would land outside the folder.
            ZipFile.ExtractToDirectory(copy, target);
            File.Delete(copy);
            return Directory.EnumerateDirectories(target).Prepend(target).FirstOrDefault(folder => File.Exists(Path.Combine(folder, "bundle.json")))
                ?? throw new InvalidOperationException($"{zip.Name} holds no hospital bundle (no bundle.json in it): ask HyFib for the bundle's zip.");
        }
        catch
        {
            Directory.Delete(target, recursive: true);
            throw;
        }
    }

    // Reads the source once: what is hashed is what was written to the folder only administrators may change.
    private static string CopyAndHash(string from, string to)
    {
        using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        using var copy = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            while (source.Read(buffer) is var read and > 0)
            {
                hash.AppendData(buffer, 0, read);
                copy.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// Makes <paramref name="path"/> with administrators' rights in one step, as START-HERE.txt does, or checks the one
    /// there: Administrators', with nothing inherited, and nobody else may change it. One that is not is never taken over.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void MakeReleaseFolder(string path)
    {
        var folder = new DirectoryInfo(path);
        if (!folder.Exists)
        {
            var security = new DirectorySecurity();
            security.SetSecurityDescriptorSddlForm(AdministratorsOnly);
            folder.Create(security);
            folder.Refresh();
        }

        var rights = folder.GetAccessControl();
        var who = folder.Attributes.HasFlag(FileAttributes.ReparsePoint) ? "a link leads there"
            : !rights.AreAccessRulesProtected ? "it takes rights from the folder above it"
            : BundleAccess.WhoElseMayChange(rights) is { } other ? $"{other} may change it" : null;
        if (who is not null)
        {
            throw new InvalidOperationException(
                $"{path} is not a folder that only administrators may change ({who}), so nothing is put in it. Rename it aside, restart the " +
                "computer or sign the other users out, then start this again.");
        }
    }

    /// <summary>Where browsers put a download on this computer: the Downloads and the desktop of each Windows account.</summary>
    public static IReadOnlyList<string> DownloadFolders(string profiles)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(profiles).SelectMany(profile =>
                new[] { Path.Combine(profile, "Downloads"), Path.Combine(profile, "Desktop") })];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
