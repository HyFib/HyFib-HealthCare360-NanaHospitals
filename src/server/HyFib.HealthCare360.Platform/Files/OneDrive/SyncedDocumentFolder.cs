using System.Security.Cryptography;
using System.Text.Json;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.WindowsInterop;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>What Windows says of the folder the OneDrive app syncs, and of the files in it (<see cref="CloudFiles"/>).</summary>
internal interface ISyncedFileStates
{
    /// <summary>Whether a OneDrive app on this server looks after <paramref name="folder"/>.</summary>
    bool IsLookedAfter(string folder);

    CloudFileState StateOf(string path);
}

/// <summary>As Windows' Cloud Files says.</summary>
internal sealed class WindowsSyncedFileStates : ISyncedFileStates
{
    public bool IsLookedAfter(string folder) => CloudFiles.IsLookedAfter(folder);

    public CloudFileState StateOf(string path) => CloudFiles.StateOf(path);
}

/// <summary>
/// The folder on this server that the OneDrive app uploads (<see cref="DocumentCopyOptions.SyncedFolder"/>): the copies of a
/// hospital without Microsoft 365. HC360 puts each document there, encrypted with the hospital's keys, and the OneDrive app,
/// signed in to a personal account by its owner, takes it from there: HC360 has no sign-in of its own and no way into the
/// account. A file there is on this server still. That OneDrive holds it is Windows' word (<see cref="StateOf"/>), once the app
/// has marked it in sync. Each document is written under a name ending in .tmp, which OneDrive never uploads, and renamed once
/// it is whole and on the disk.
/// </summary>
internal sealed class SyncedDocumentFolder(IOptions<PlatformOptions> options, ISyncedFileStates states)
{
    /// <summary>The file that says whose folder it is, and tells one folder from another (<see cref="IdAsync"/>).</summary>
    public const string MarkerFile = "HC360-documents.json";

    private const string TemporaryExtension = ".tmp";

    private const string MarkerNote =
        "HC360 keeps encrypted copies of its documents in this folder, and OneDrive uploads them. Do not change, move or delete anything here.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>How often, and how long apart, a deletion is tried: the OneDrive app holds a file open while it uploads it.</summary>
    private const int DeleteTries = 10;

    private static readonly TimeSpan DeleteEvery = TimeSpan.FromSeconds(1);

    public bool Enabled => options.Value.DocumentCopy.IsSyncedFolder;

    public string Root => Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.Value.DocumentCopy.SyncedFolder!.Trim()));

    /// <summary>Where the copy at <paramref name="path"/> (<c>files/yyyy/MM/&lt;id&gt;.bin</c>) is on this server.</summary>
    public string FullPath(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Throws an <see cref="OneDriveException"/> saying why the folder takes no copies: it is gone, or no OneDrive app looks after it.</summary>
    public void Check()
    {
        if (!Directory.Exists(Root))
        {
            throw new OneDriveException(OneDriveFailure.NotFound, $"The OneDrive folder {Root} is not on this server.");
        }

        if (!states.IsLookedAfter(Root))
        {
            throw new OneDriveException(OneDriveFailure.Credentials, $"No OneDrive app on this server looks after {Root}.");
        }
    }

    /// <summary>
    /// Puts a document's copy in the folder, in place of an older one. One that is there already, byte for byte, is left as
    /// it is, so that OneDrive does not upload it a second time.
    /// </summary>
    public async Task PutAsync(string path, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        Check();
        var target = FullPath(path);
        var temporary = target + TemporaryExtension;
        var replaces = File.Exists(target);
        try
        {
            if (replaces && await HoldsAsync(target, content, ct))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                await DurableFile.ReplaceAsync(target, content, temporary, ct);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new OneDriveException(FailureOf(e, replaces), $"HC360 could not write to the OneDrive folder {Root}: {e.Message}", e);
        }
    }

    /// <summary>What Windows says of the copy at <paramref name="path"/>: in sync once OneDrive holds it.</summary>
    public CloudFileState StateOf(string path) => states.StateOf(FullPath(path));

    /// <summary>Deletes the copy at <paramref name="path"/>, here and so in OneDrive, trying again while the OneDrive app holds it open.</summary>
    public async Task DeleteAsync(string path, CancellationToken ct)
    {
        var target = FullPath(path);
        for (var tried = 1; ; tried++)
        {
            try
            {
                if (File.Exists(target))
                {
                    File.Delete(target);
                }

                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tried == DeleteTries)
                {
                    throw new OneDriveException(FailureOf(e, replaces: true), $"{target} could not be deleted: {e.Message}", e);
                }
            }

            await Task.Delay(DeleteEvery, ct);
        }
    }

    /// <summary>
    /// The folder's own id, in its <see cref="MarkerFile"/>, which is made when it is not there: another folder, or this one
    /// made anew for another account, has another id, and holds none of the copies made before.
    /// </summary>
    public async Task<string> IdAsync(CancellationToken ct)
    {
        Check();
        var path = Path.Combine(Root, MarkerFile);
        try
        {
            if (File.Exists(path) && ReadId(await File.ReadAllBytesAsync(path, ct)) is { } id)
            {
                return id;
            }

            var marker = new Marker(Guid.NewGuid().ToString("N"), MarkerNote);
            var temporary = path + TemporaryExtension;
            try
            {
                await DurableFile.ReplaceAsync(path, JsonSerializer.SerializeToUtf8Bytes(marker, Json), temporary, ct);
            }
            finally
            {
                File.Delete(temporary);
            }

            return marker.Id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new OneDriveException(FailureOf(e, replaces: false), $"{path} could not be read or written: {e.Message}", e);
        }
    }

    private static string? ReadId(byte[] content)
    {
        try
        {
            return JsonSerializer.Deserialize<Marker>(content, Json) is { Id: { Length: > 0 } id } ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<bool> HoldsAsync(string path, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        if (new FileInfo(path).Length != content.Length)
        {
            return false;
        }

        var held = await File.ReadAllBytesAsync(path, ct);
        return CryptographicOperations.FixedTimeEquals(held, content.Span);
    }

    /// <summary>
    /// Whose trouble it is: the disk's (full), the folder's (gone, or HC360's account may not write there), or, when a file
    /// there already could not be replaced, that file's alone: the OneDrive app holds it open a moment.
    /// </summary>
    private static OneDriveFailure FailureOf(Exception e, bool replaces) => e switch
    {
        // ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL.
        IOException when (e.HResult & 0xFFFF) is 0x70 or 0x27 => OneDriveFailure.Full,
        DirectoryNotFoundException or DriveNotFoundException => OneDriveFailure.NotFound,
        UnauthorizedAccessException when !replaces => OneDriveFailure.Refused,
        _ => OneDriveFailure.Other,
    };

    private sealed record Marker(string Id, string Note);
}
