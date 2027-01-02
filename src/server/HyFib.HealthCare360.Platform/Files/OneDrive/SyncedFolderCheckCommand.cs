using System.Globalization;
using System.Security.Cryptography;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.WindowsInterop;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// The server's <c>documents check --synced-folder</c> command, which <c>Enable-HC360DocumentCopy.ps1 -SyncedFolder</c> runs
/// before it turns the copy on: it puts a file in the folder the OneDrive app uploads, waits until Windows says that OneDrive
/// holds it, and deletes it. So the copy is turned on only once this server's OneDrive has shown that it uploads, and that
/// HC360 can see that it has. Exit code 0 when it did, 1 when the folder cannot be used, 2 when a step failed.
/// </summary>
public static class SyncedFolderCheckCommand
{
    private static readonly TimeSpan UploadWithin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);

    public static Task<int> RunAsync(string folder, TextWriter output, TextWriter error, CancellationToken ct) =>
        RunAsync(folder, new WindowsSyncedFileStates(), output, error, UploadWithin, LookEvery, ct);

    internal static async Task<int> RunAsync(
        string folder, ISyncedFileStates states, TextWriter output, TextWriter error, TimeSpan uploadWithin, TimeSpan lookEvery, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var copy = new DocumentCopyOptions { SyncedFolder = folder };
        var problems = copy.Problems();
        if (problems.Count > 0 || !copy.Enabled)
        {
            foreach (var problem in problems.DefaultIfEmpty("Name the folder the OneDrive app syncs: documents check --synced-folder <folder>."))
            {
                await error.WriteLineAsync(problem);
            }

            return 1;
        }

        var synced = new SyncedDocumentFolder(Options.Create(new PlatformOptions { DocumentCopy = copy }), states);
        // In the folder itself: one made for it would stay behind, as OneDrive marks folders read-only, which bars their deletion.
        var path = $"HC360-check-{Guid.NewGuid():N}.bin";
        try
        {
            await output.WriteLineAsync($"Putting a file in {synced.Root}, and waiting for the OneDrive app to upload it ({uploadWithin.TotalMinutes.ToString("0.#", CultureInfo.InvariantCulture)} minutes at most)");
            await synced.PutAsync(path, RandomNumberGenerator.GetBytes(4096), ct);
            var state = await UploadedAsync(synced, path, uploadWithin, lookEvery, ct);
            await synced.DeleteAsync(path, ct);
            if (state == CloudFileState.InSync)
            {
                await output.WriteLineAsync("    OneDrive holds it, and HC360 can see that it does. Deleted it again.");
                await output.WriteLineAsync("The OneDrive app uploads HC360's copies.");
                return 0;
            }

            await error.WriteLineAsync(state switch
            {
                CloudFileState.NotThere => "The file went from the folder before OneDrive was seen to hold it: see whether another program clears that folder.",
                CloudFileState.Pending => "The OneDrive app saw the file, and did not upload it in time.",
                _ => "The OneDrive app did not take the file up in time.",
            });
            await error.WriteLineAsync(
                "In the Windows account OneDrive is set up in, look at OneDrive's icon beside the clock: it must be signed in, not paused, and have storage left. " +
                "In OneDrive's settings, under Sync and backup > Advanced settings, Files On-Demand must be on. Then run this again.");
            return 2;
        }
        catch (Exception e) when (e is OneDriveException or IOException)
        {
            await error.WriteLineAsync(e.Message);
            if (e is OneDriveException { Failure: OneDriveFailure.Credentials })
            {
                await error.WriteLineAsync("Give a folder inside the one OneDrive made for the account signed in to it on this server (C:\\Users\\…\\OneDrive).");
            }

            return 2;
        }
    }

    /// <summary>What Windows says of the file once OneDrive holds it, it is gone, or <paramref name="within"/> has passed.</summary>
    private static async Task<CloudFileState> UploadedAsync(SyncedDocumentFolder synced, string path, TimeSpan within, TimeSpan every, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; ; waited += every)
        {
            var state = synced.StateOf(path);
            if (state is CloudFileState.InSync or CloudFileState.NotThere || waited >= within)
            {
                return state;
            }

            await Task.Delay(every, ct);
        }
    }
}
