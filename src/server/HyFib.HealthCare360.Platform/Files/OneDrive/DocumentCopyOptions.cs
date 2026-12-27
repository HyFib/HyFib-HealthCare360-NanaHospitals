using HyFib.HealthCare360.Platform.Hosting;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>Whose OneDrive the documents are copied to (<see cref="DocumentCopyOptions.Account"/>).</summary>
public enum DocumentCopyAccount
{
    /// <summary>A OneDrive for work or school, of the hospital's Microsoft 365: HC360 signs in as an app registration, with a certificate.</summary>
    Organization,

    /// <summary>
    /// A personal Microsoft account's OneDrive, for a hospital without Microsoft 365: an administrator signs in to it once,
    /// in HC360 (<see cref="PersonalOneDriveConnection"/>), and HC360 reaches its own folder there and nothing else.
    /// </summary>
    Personal,
}

/// <summary>
/// The copy of every stored document in a OneDrive for work or school folder (gap review D2, the hospital's decision of
/// 1 December 2026): made, and checked by its QuickXorHash, before the document's row commits, so that a document is on
/// two machines before anyone sees it saved; the standby's documents folder is filled from it. HC360 signs in to
/// Microsoft Graph as an app registration of the hospital's Microsoft 365, with a certificate of this server's
/// (<c>Enable-HC360DocumentCopy.ps1</c> sets it all up). Off while <see cref="ClientId"/> is empty.
/// A hospital without Microsoft 365 may use a personal account's OneDrive instead (<see cref="Account"/>), which needs the
/// <see cref="ClientId"/> alone and an administrator's sign-in in HC360.
/// </summary>
public sealed class DocumentCopyOptions
{
    public const string Section = PlatformOptions.SectionName + ":DocumentCopy";

    /// <summary>Whose OneDrive: the hospital's Microsoft 365 (the default), or a personal account's.</summary>
    public DocumentCopyAccount Account { get; set; } = DocumentCopyAccount.Organization;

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

    public bool Enabled => !string.IsNullOrWhiteSpace(ClientId);

    /// <summary>The copy is on, to a personal account's OneDrive.</summary>
    public bool IsPersonal => Enabled && Account == DocumentCopyAccount.Personal;

    /// <summary>Problems with these settings, each a sentence; none while the copy is off.</summary>
    public IReadOnlyList<string> Problems()
    {
        if (!Enabled)
        {
            return [];
        }

        var problems = new List<string>();
        if (!Guid.TryParse(ClientId, out _))
        {
            problems.Add($"{Section}:ClientId is '{ClientId}'; it must be the app registration's application (client) ID, a GUID.");
        }

        // A personal account has no tenant, no certificate and no drive to name: the administrator's sign-in says whose it is.
        if (Account == DocumentCopyAccount.Organization)
        {
            AddOrganizationProblems(problems);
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

    private void AddOrganizationProblems(List<string> problems)
    {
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
