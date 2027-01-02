using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HyFib.HealthCare360.Platform.Hosting;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// The server's <c>documents mirror</c> command: fills this standby's documents folder from the OneDrive folder once
/// (<see cref="DocumentMirror"/>). Exit code 0 when every document came, 1 when the copy is not set up here, 2 when some
/// document did not come (it says why; the next run fetches it).
/// </summary>
public static class DocumentMirrorCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, TextWriter error, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (!(services.GetService(typeof(Microsoft.Extensions.Options.IOptions<PlatformOptions>)) is Microsoft.Extensions.Options.IOptions<PlatformOptions> options
            && options.Value.DocumentCopy.UsesGraph))
        {
            await error.WriteLineAsync($"The copy of documents to OneDrive is not set up on this server ({DocumentCopyOptions.Section}): run Enable-HC360DocumentCopy.ps1 -Standby.");
            return 1;
        }

        var mirror = (DocumentMirror)services.GetService(typeof(DocumentMirror))!;
        var run = await mirror.RunAsync(Environment.MachineName, ct);
        await output.WriteLineAsync($"Documents from OneDrive: {run.Fetched} fetched, {run.Kept} here already, {run.Failed} not fetched.");
        if (run.Error is not null)
        {
            await error.WriteLineAsync(run.Error);
        }

        return run.Failed == 0 ? 0 : 2;
    }
}

/// <summary>What one fill of the standby's documents folder did.</summary>
internal sealed record DocumentMirrorRun(int Fetched, int Kept, int Failed, string? Error);

/// <summary>
/// What a standby says of its documents folder, in the OneDrive folder (<c>status/&lt;machine&gt;.json</c>), for the
/// primary's System health: when it last filled it, and how that went.
/// </summary>
internal sealed record DocumentMirrorStatus(string Server, DateTimeOffset At, int Fetched, int Failed, string? Error);

/// <summary>
/// Fills the warm standby's documents folder from the OneDrive folder (gap review D2: "keep the standby's documents
/// folder filled from that second copy continuously"), so that a failover finds the documents with the database. HC360
/// does not run on the standby: the server's <c>documents mirror</c> command does this, every minute, by a scheduled
/// task <c>Enable-HC360DocumentCopy.ps1 -Standby</c> sets up. Each run reads what changed in the folder since the last
/// (Graph's delta, with the drive's folders by ID through which each file is placed: <see cref="OneDriveFolder.ChangesAsync"/>),
/// fetches each document the standby lacks or holds otherwise, checks it by its QuickXorHash, writes it to the disk before
/// going on, and tells the primary how it went. It takes only what HC360 stores, a <c>files/yyyy/MM/&lt;id&gt;.bin</c>:
/// nothing else in the folder is written anywhere on the standby. A run that could not fetch everything looks again from
/// the same point the next time; one that met files it could not place in a folder looks at the drive whole. Once a day
/// (<see cref="WholeEvery"/>) a run looks at the drive whole too: a folder renamed or moved into the folder comes in
/// Graph's delta without what is in it, and the documents in it would otherwise never be fetched.
/// </summary>
internal sealed partial class DocumentMirror(OneDriveFolder folder, DataDirectories directories, TimeProvider time, ILogger<DocumentMirror> logger)
{
    public const string StatusFolder = "status";

    /// <summary>How often a run reads the whole drive rather than what changed since the last.</summary>
    public static readonly TimeSpan WholeEvery = TimeSpan.FromDays(1);

    private const string DocumentsPrefix = "files/";

    public string StateFile => Path.Combine(directories.Root, "documents-mirror", "state.json");

    /// <summary>Where a server says how its documents folder is filled.</summary>
    public static string StatusPath(string server) => $"{StatusFolder}/{server}.json";

    public async Task<DocumentMirrorRun> RunAsync(string server, CancellationToken ct)
    {
        var state = ReadState();
        var now = time.GetUtcNow();
        var whole = state.Delta is null || state.WholeAt is not { } wholeAt || now - wholeAt >= WholeEvery;
        var from = whole ? null : state.Delta;
        var wholeAtNext = state.WholeAt;
        var (fetched, kept, failed) = (0, 0, 0);
        string? error = null;
        var next = from;
        try
        {
            var changes = await folder.ChangesAsync(from, ct);
            foreach (var file in changes.Files)
            {
                if (!file.Path.StartsWith(DocumentsPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var relative = file.Path[DocumentsPrefix.Length..];
                if (!DocumentPath().IsMatch(relative))
                {
                    logger.LogWarning("The OneDrive folder holds {Path}, which is no document HC360 stored: it is not fetched", file.Path);
                    continue;
                }

                var target = Path.Combine(directories.Files, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(target) && new FileInfo(target).Length == file.Size
                    && string.Equals(QuickXorHash.Of(await File.ReadAllBytesAsync(target, ct)), file.QuickXorHash, StringComparison.Ordinal))
                {
                    kept++;
                    continue;
                }

                var bytes = await folder.ReadAsync(file.Path, ct);
                if (bytes is null)
                {
                    // Gone since it was listed: the next look says what became of it.
                    continue;
                }

                if (!string.Equals(QuickXorHash.Of(bytes), file.QuickXorHash, StringComparison.Ordinal))
                {
                    failed++;
                    error = $"{file.Path} came from OneDrive otherwise than OneDrive lists it (QuickXorHash {QuickXorHash.Of(bytes)}, not {file.QuickXorHash}): it is fetched again.";
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target))
                {
                    await DurableFile.ReplaceAsync(target, bytes, target + ".mirror", ct);
                }
                else
                {
                    await DurableFile.CreateAsync(target, bytes, ct);
                }

                fetched++;
            }

            if (changes.Unplaced > 0)
            {
                // Any of them may be a document: the drive is looked at whole next time, which gives every folder again.
                failed += changes.Unplaced;
                error = $"Microsoft Graph listed {changes.Unplaced} changed file(s) in OneDrive in a folder it did not give, so the standby cannot tell " +
                        "whether they are documents: it looks at the whole folder again next time.";
                next = null;
            }
            else if (failed == 0)
            {
                // A run that fetched everything looks from here next time; else from where it started, for what it missed.
                next = changes.Next;
                wholeAtNext = whole ? now : wholeAtNext;
            }
        }
        catch (OneDriveException e)
        {
            failed++;
            error = e.Message;
        }

        await WriteStateAsync(new MirrorState(next, time.GetUtcNow(), next is null ? null : wholeAtNext), ct);
        var status = new DocumentMirrorStatus(server, time.GetUtcNow(), fetched, failed, error);
        try
        {
            await folder.PutAsync(StatusPath(server), JsonSerializer.SerializeToUtf8Bytes(status, Json), ct);
        }
        catch (OneDriveException e)
        {
            logger.LogWarning("The standby could not tell the primary, through OneDrive, how its documents folder was filled: {Error}", e.Message);
        }

        return new DocumentMirrorRun(fetched, kept, failed, error);
    }

    /// <summary>What the standbys say of their documents folders, those of other servers than <paramref name="server"/>.</summary>
    public async Task<IReadOnlyList<DocumentMirrorStatus>> StatusesAsync(string server, CancellationToken ct)
    {
        var statuses = new List<DocumentMirrorStatus>();
        foreach (var file in await folder.ListAsync(StatusFolder, ct))
        {
            if (string.Equals(file.Path, StatusPath(server), StringComparison.OrdinalIgnoreCase) || !file.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var bytes = await folder.ReadAsync(file.Path, ct);
                if (bytes is not null && JsonSerializer.Deserialize<DocumentMirrorStatus>(bytes, Json) is { } status)
                {
                    statuses.Add(status);
                }
            }
            catch (JsonException e)
            {
                logger.LogWarning(e, "{Path} in the OneDrive folder is not a standby's status", file.Path);
            }
        }

        return statuses;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Where the delta was left, with the drive's folders. A state written before the folders were kept holds a link alone
    /// (<c>deltaLink</c>), which is not read: the run looks at the folder whole, and so fetches what a mirror that could not
    /// place the delta's files passed over.
    /// </summary>
    private sealed record MirrorState(OneDriveDelta? Delta, DateTimeOffset? At, DateTimeOffset? WholeAt = null);

    private MirrorState ReadState()
    {
        try
        {
            var state = File.Exists(StateFile)
                ? JsonSerializer.Deserialize<MirrorState>(File.ReadAllText(StateFile, Encoding.UTF8), Json)
                : null;
            return state is { Delta: { Link.Length: > 0, RootId.Length: > 0, Folders: not null } } ? state : new MirrorState(null, state?.At);
        }
        catch (JsonException e)
        {
            logger.LogWarning(e, "The documents mirror's state ({File}) could not be read: the folder is looked at whole", StateFile);
            return new MirrorState(null, null);
        }
    }

    /// <summary>On the disk before the run ends: a power cut leaves the state before or after, never a torn one.</summary>
    private async Task WriteStateAsync(MirrorState state, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
        await DurableFile.ReplaceAsync(StateFile, JsonSerializer.SerializeToUtf8Bytes(state, Json), StateFile + ".new", ct);
    }

    /// <summary>A document as HC360 stores it: <c>yyyy/MM/&lt;32 hexadecimal digits&gt;.bin</c>, nothing else.</summary>
    [GeneratedRegex("^[0-9]{4}/[0-9]{2}/[0-9a-f]{32}\\.bin$", RegexOptions.CultureInvariant)]
    private static partial Regex DocumentPath();
}
