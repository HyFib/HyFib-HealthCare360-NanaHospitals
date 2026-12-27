using System.Security.Cryptography;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// The server's <c>documents check</c> command, which <c>Enable-HC360DocumentCopy.ps1</c> runs before it turns the copy on
/// (gap review D2): it signs in to Microsoft 365 as the app registration with this server's certificate, puts a file in
/// the OneDrive folder, reads it back, compares it and its QuickXorHash with what it sent, finds it among the folder's
/// changes as the standby will (Graph's delta of the drive, the file placed by its folders' IDs), and deletes it. So the
/// copy is turned on only once the hospital's own tenant has shown that it takes HC360's copies and gives them to the
/// standby, and each step that fails says what to put right. Exit code 0 when every step went, 1 when the settings cannot
/// work, 2 when a step failed.
/// </summary>
public static class DocumentCopyCheckCommand
{
    /// <summary>How many times the folder's changes are read for the file put, and how long apart: Graph may list it a moment late.</summary>
    private const int ListedTries = 6;

    private static readonly TimeSpan ListedEvery = TimeSpan.FromSeconds(5);

    public static Task<int> RunAsync(DocumentCopyOptions copy, TextWriter output, TextWriter error, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(copy);
        var options = Options.Create(new PlatformOptions { DocumentCopy = copy });
        return RunAsync(copy, new OutboundClients(), new StoreDocumentCopyCertificate(options), output, error, ListedEvery, ct);
    }

    internal static Task<int> RunAsync(
        DocumentCopyOptions copy, IHttpClientFactory clients, IDocumentCopyCertificate certificate, TextWriter output, TextWriter error, CancellationToken ct) =>
        RunAsync(copy, clients, certificate, output, error, ListedEvery, ct);

    internal static async Task<int> RunAsync(
        DocumentCopyOptions copy, IHttpClientFactory clients, IDocumentCopyCertificate certificate, TextWriter output, TextWriter error, TimeSpan listedEvery,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (copy.IsPersonal)
        {
            await error.WriteLineAsync("A personal account's OneDrive is checked when an administrator connects it, in Administration › Backups › Documents in OneDrive.");
            return 1;
        }

        var problems = copy.Problems();
        if (problems.Count > 0 || !copy.Enabled)
        {
            foreach (var problem in problems.DefaultIfEmpty($"{DocumentCopyOptions.Section}:ClientId is empty: name the app registration."))
            {
                await error.WriteLineAsync(problem);
            }

            return 1;
        }

        var options = Options.Create(new PlatformOptions { DocumentCopy = copy });
        var folder = new OneDriveFolder(options, new GraphTokens(options, clients, certificate, TimeProvider.System), clients);
        var path = $"check/{Environment.MachineName}-{Guid.NewGuid():N}.bin";
        var sent = RandomNumberGenerator.GetBytes(4096);
        var step = "signing in to Microsoft 365 and putting a file in the folder";
        try
        {
            await output.WriteLineAsync($"Signing in to Microsoft 365 ({copy.TenantId}) as the app registration {copy.ClientId}, and putting a file in {copy.Folder}/check");
            var put = await folder.PutAsync(path, sent, ct);
            if (!string.Equals(put.QuickXorHash, QuickXorHash.Of(sent), StringComparison.Ordinal) || put.Size != sent.Length)
            {
                await error.WriteLineAsync($"OneDrive holds the file otherwise than it was sent ({put.Size} bytes, QuickXorHash {put.QuickXorHash ?? "none"}): HC360 could not check its copies there.");
                return 2;
            }

            step = "reading the file back";
            await output.WriteLineAsync("    OneDrive holds it as it was sent (its size and QuickXorHash). Reading it back");
            var back = await folder.ReadAsync(path, ct);
            if (back is null || !back.AsSpan().SequenceEqual(sent))
            {
                await error.WriteLineAsync("The file read back from OneDrive is not the one put there: the standby could not be filled from it.");
                return 2;
            }

            step = "finding the file among the folder's changes";
            await output.WriteLineAsync("    It reads back whole. Finding it among the folder's changes, as the standby will");
            if (!await ListedAsync(folder, path, listedEvery, ct))
            {
                await error.WriteLineAsync(
                    $"Microsoft Graph's changes of the drive ({copy.DriveId}) do not list {copy.Folder}/{path}, so the standby could not find the documents to fill " +
                    "its documents folder from. Check that the drive ID is the OneDrive's the folder is in; if it is, run the check again in a few minutes.");
                await folder.DeleteAsync(path, ct);
                return 2;
            }

            step = "deleting the file";
            await output.WriteLineAsync("    The standby would find it. Deleting it");
            await folder.DeleteAsync(path, ct);
            await output.WriteLineAsync("The OneDrive folder takes HC360's copies.");
            return 0;
        }
        catch (OneDriveException e)
        {
            await error.WriteLineAsync($"Failed {step}: {e.Message}");
            await error.WriteLineAsync(Advice(e.Failure, copy));
            return 2;
        }
    }

    /// <summary>
    /// Whether the folder's changes list the file at <paramref name="path"/>: read from the start once, as a standby's first
    /// run reads them, then from where that read left off, as its later runs do; up to <see cref="ListedTries"/> times,
    /// <paramref name="every"/> apart.
    /// </summary>
    private static async Task<bool> ListedAsync(OneDriveFolder folder, string path, TimeSpan every, CancellationToken ct)
    {
        var changes = await folder.ChangesAsync(null, ct);
        for (var tried = 1; ; tried++)
        {
            if (changes.Files.Any(f => string.Equals(f.Path, path, StringComparison.Ordinal)))
            {
                return true;
            }

            if (tried == ListedTries)
            {
                return false;
            }

            await Task.Delay(every, ct);
            changes = await folder.ChangesAsync(changes.Next, ct);
        }
    }

    private static string Advice(OneDriveFailure failure, DocumentCopyOptions copy) => failure switch
    {
        OneDriveFailure.Credentials =>
            "Upload this server's certificate (the .cer file Enable-HC360DocumentCopy.ps1 wrote) to the app registration, under Certificates & secrets, " +
            "and check its tenant and client IDs; Microsoft 365 takes a new certificate within a few minutes.",
        OneDriveFailure.Refused =>
            "The app registration is not let into the OneDrive: have the Microsoft 365 administrator give it Sites.Selected, with admin consent, and write " +
            "access to the OneDrive's site (DEPLOYMENT.md, \"Documents in OneDrive\").",
        OneDriveFailure.NotFound => $"There is no drive {copy.DriveId}: give the drive ID of the account's OneDrive.",
        OneDriveFailure.Full => "The OneDrive is full: have the Microsoft 365 administrator give the account more storage.",
        OneDriveFailure.Unreachable =>
            $"This server cannot reach Microsoft 365: let it through the firewall, or the hospital's proxy, to {new Uri(copy.LoginHost).Host}, " +
            $"{new Uri(copy.GraphHost).Host} and the OneDrive's own host (<tenant>-my.sharepoint.com), over https.",
        _ => "See what Microsoft Graph said, above.",
    };

    /// <summary>Clients as the server's own: https only, TLS 1.2 and later, no redirect followed by itself.</summary>
    private sealed class OutboundClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(OutboundHttp.CreateHandler()) { Timeout = OneDriveFolder.RequestTimeout };
    }
}
