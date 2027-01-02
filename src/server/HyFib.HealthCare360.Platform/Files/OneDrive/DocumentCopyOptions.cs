using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Jobs;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// The copy of every stored document in a OneDrive for work or school folder (gap review D2, the hospital's decision of
/// 1 December 2026): made, and checked by its QuickXorHash, before the document's row commits, so that a document is on
/// two machines before anyone sees it saved; the standby's documents folder is filled from it. HC360 signs in to
/// Microsoft Graph as an app registration of the hospital's Microsoft 365, with a certificate of this server's
/// (<c>Enable-HC360DocumentCopy.ps1</c> sets it all up).
/// A hospital without Microsoft 365 gives <see cref="SyncedFolder"/> instead: a folder on this server that the OneDrive app
/// uploads to a personal account. HC360 then signs in to nothing, and a document counts as copied once Windows says that
/// OneDrive holds it. Off while neither is set.
/// </summary>
public sealed class DocumentCopyOptions
{
    public const string Section = PlatformOptions.SectionName + ":DocumentCopy";

    /// <summary>
    /// The folder on this server that the OneDrive app uploads (<see cref="SyncedDocumentFolder"/>), in place of the hospital's
    /// Microsoft 365: <c>C:\Users\…\OneDrive\HC360 documents</c>.
    /// </summary>
    public string? SyncedFolder { get; set; }

    /// <summary>
    /// How much the account of <see cref="SyncedFolder"/> stores, in GB (a free one 5), which HC360 cannot see: System health
    /// says in time that the documents fill it. 0 when nobody need be told.
    /// </summary>
    public double SyncedStorageGb { get; set; } = 5;

    /// <summary>The hospital's Microsoft Entra tenant: its ID, or a domain of it (nanahospitals.onmicrosoft.com).</summary>
    public string? TenantId { get; set; }

    /// <summary>The app registration's application (client) ID.</summary>
    public string? ClientId { get; set; }

    /// <summary>
    /// The thumbprint of this server's certificate for the app registration, in the Local Computer's Personal store, its
    /// private key readable by HC360's account. Its public part is uploaded to the app registration.
    /// </summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>The ID (Microsoft Graph's) of the OneDrive the copies go to: the drive of an account kept for HC360 alone.</summary>
    public string? DriveId { get; set; }

    /// <summary>The folder of that OneDrive the copies go in (default <c>HC360</c>).</summary>
    public string Folder { get; set; } = "HC360";

    /// <summary>
    /// How long a save waits for its document's copy (default 15 seconds) before it goes on without it: the document is
    /// then on this server alone until the copy is made in the background, and System health says so.
    /// </summary>
    public int UploadSeconds { get; set; } = 15;

    /// <summary>Where HC360 signs in: Microsoft Entra ID's global endpoint, unless the tenant is in a national cloud.</summary>
    public string LoginHost { get; set; } = "https://login.microsoftonline.com";

    /// <summary>Microsoft Graph's global endpoint, unless the tenant is in a national cloud.</summary>
    public string GraphHost { get; set; } = "https://graph.microsoft.com";

    public bool Enabled => UsesGraph || IsSyncedFolder;

    /// <summary>The copies go through the OneDrive app's folder on this server.</summary>
    public bool IsSyncedFolder => !string.IsNullOrWhiteSpace(SyncedFolder);

    /// <summary>The copies go to the hospital's Microsoft 365, through Microsoft Graph.</summary>
    public bool UsesGraph => !string.IsNullOrWhiteSpace(ClientId) && !IsSyncedFolder;

    /// <summary>Problems with these settings, each a sentence; none while the copy is off.</summary>
    public IReadOnlyList<string> Problems()
    {
        if (!Enabled)
        {
            return [];
        }

        if (IsSyncedFolder)
        {
            return SyncedFolderProblems();
        }

        var problems = new List<string>();
        if (!Guid.TryParse(ClientId, out _))
        {
            problems.Add($"{Section}:ClientId is '{ClientId}'; it must be the app registration's application (client) ID, a GUID.");
        }

        if (string.IsNullOrWhiteSpace(TenantId) || TenantId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.')))
        {
            problems.Add($"{Section}:TenantId is '{TenantId}'; it must be the Microsoft Entra tenant's ID, or a domain of it.");
        }

        if (CertificateThumbprint is null || CertificateThumbprint.Count(Uri.IsHexDigit) != 40
            || CertificateThumbprint.Any(c => !Uri.IsHexDigit(c) && !char.IsWhiteSpace(c)))
        {
            problems.Add($"{Section}:CertificateThumbprint must be the 40 hexadecimal digits of this server's certificate for the app registration.");
        }

        if (string.IsNullOrWhiteSpace(DriveId) || DriveId.Any(c => char.IsWhiteSpace(c) || c is '/' or '?' or '#'))
        {
            problems.Add($"{Section}:DriveId must be the OneDrive's drive ID, as Microsoft Graph gives it (b!…).");
        }

        if (FolderProblem(Folder) is { } folder)
        {
            problems.Add($"{Section}:Folder is '{Folder}': {folder}");
        }

        if (UploadSeconds is < 1 or > 120)
        {
            problems.Add($"{Section}:UploadSeconds is {UploadSeconds}; it must be between 1 and 120.");
        }

        foreach (var (name, value) in new[] { ("LoginHost", LoginHost), ("GraphHost", GraphHost) })
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.AbsolutePath != "/")
            {
                problems.Add($"{Section}:{name} is '{value}'; it must be an https address with no path.");
            }
        }

        return problems;
    }

    /// <summary>
    /// Problems with the synced folder among the server's other settings, each a sentence: OneDrive uploads whatever is in it,
    /// so HC360's keys, its data and its backups must be elsewhere; and it is on one server, so several cannot share it.
    /// </summary>
    public static IReadOnlyList<string> SyncedFolderProblems(PlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var copy = options.DocumentCopy;
        if (!copy.IsSyncedFolder || copy.SyncedFolderProblems().Count > 0)
        {
            return [];
        }

        var problems = new List<string>();
        if (options.Cluster.IsShared)
        {
            problems.Add($"{Section}:SyncedFolder is set, but HC360 runs on several servers here: the OneDrive app's folder is on one of them alone. Use the hospital's Microsoft 365 instead.");
        }

        var folder = Path.GetFullPath(Environment.ExpandEnvironmentVariables(copy.SyncedFolder!.Trim()));
        var directories = new DataDirectories(options);
        foreach (var (name, path) in new[]
                 {
                     ("data directory", directories.Root), ("backup folder", directories.Backups), ("backups' second copy", options.Backup.SecondaryDirectory),
                 })
        {
            if (!string.IsNullOrWhiteSpace(path) && BackupSecondary.Overlap(folder, Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()))))
            {
                problems.Add($"{Section}:SyncedFolder ('{folder}') and the server's {name} ('{path}') overlap: OneDrive would upload what is there. Give the documents a folder of their own in the OneDrive.");
            }
        }

        return problems;
    }

    private List<string> SyncedFolderProblems()
    {
        var problems = new List<string>();
        if (!string.IsNullOrWhiteSpace(ClientId))
        {
            problems.Add($"{Section}:SyncedFolder and {Section}:ClientId are both set: the documents are copied through the OneDrive app's folder or to the hospital's Microsoft 365, not both.");
        }

        if (SystemHealthBackups.VolumeRoot(SyncedFolder!.Trim(), out var host) is null || host is not null)
        {
            problems.Add($"{Section}:SyncedFolder is '{SyncedFolder}'; it must be a full path on this server's own disk, in the folder the OneDrive app syncs (C:\\Users\\…\\OneDrive\\HC360 documents).");
        }

        if (!(SyncedStorageGb is >= 0 and <= 1_000_000))
        {
            problems.Add($"{Section}:SyncedStorageGb is {SyncedStorageGb}; it must be how many GB the OneDrive account stores, or 0.");
        }

        return problems;
    }

    private static string? FolderProblem(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return "name a folder.";
        }

        var segments = folder.Split('/');
        return segments.Any(s => s.Length == 0 || s.Trim() != s || s is "." or ".." || s.Any(c => char.IsControl(c) || "\\:*?\"<>|#%".Contains(c, StringComparison.Ordinal)))
            ? "it must be a path of folder names separated by /, with none empty and none holding \\ : * ? \" < > | # %."
            : null;
    }
}
