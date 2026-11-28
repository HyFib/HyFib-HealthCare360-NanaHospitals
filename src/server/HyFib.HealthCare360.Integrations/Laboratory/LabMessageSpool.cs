using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Platform.Networking;

namespace HyFib.HealthCare360.Integrations.Laboratory;

/// <summary>An analyser message kept because it could not be stored (<see cref="LabMessageSpool"/>).</summary>
/// <param name="Path">Its file in the spool.</param>
/// <param name="InstrumentCode">The analyser that sent it.</param>
/// <param name="RawMessage">The message as received: its records, separated by carriage returns.</param>
/// <param name="KeptAt">When it was kept.</param>
internal sealed record KeptLabMessage(string Path, string InstrumentCode, string RawMessage, DateTimeOffset KeptAt);

/// <summary>
/// Analyser messages the analyser was told were received, but the LIS could not store. An analyser that ends its message
/// with EOT and no terminator (L) record has had every frame acknowledged before HC360 can try to store it (see
/// <see cref="Astm.AstmSession"/>), so a message the LIS cannot take then (the database down, the laboratory module not
/// loaded) can no longer be refused, and the analyser will not send it again. It is kept here, on the server's disk, and
/// tried again until it is stored. Each is encrypted with the field key, as stored documents are, since it carries
/// patients' results, and written whole: under a temporary name, flushed to the disk, then renamed, so a power cut leaves
/// no half message under a message's name.
/// </summary>
internal sealed class LabMessageSpool(DataDirectories directories, IFieldProtector protector, TimeProvider time, ILogger<LabMessageSpool> logger)
{
    private const string Purpose = "lab-unstored";
    private const string Extension = ".msg";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The folder the messages are kept in: <c>lab\unstored</c> in the data folder.</summary>
    public string Folder { get; } = System.IO.Path.Combine(directories.Root, "lab", "unstored");

    /// <summary>Keeps a message <paramref name="instrument"/> sent, on the disk before it returns.</summary>
    public async Task KeepAsync(LabInstrumentSettings instrument, string rawMessage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        Directory.CreateDirectory(Folder);
        var now = time.GetUtcNow();
        var name = string.Create(CultureInfo.InvariantCulture, $"{Prefix(instrument.Code)}{now.UtcTicks:D19}-{Guid.NewGuid():N}{Extension}");
        var content = protector.ProtectBytes(JsonSerializer.SerializeToUtf8Bytes(new KeptFile(instrument.Code, now, rawMessage), Json), Purpose);
        var target = System.IO.Path.Combine(Folder, name);
        var temporary = target + ".tmp";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await file.WriteAsync(content, cancellationToken);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporary, target);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// The messages kept for <paramref name="instrument"/>, oldest first, at most <paramref name="max"/>. One that cannot be
    /// read (encrypted with a key retired since, say) is left in the folder, logged, and counted by
    /// <see cref="Summary"/>.
    /// </summary>
    public IReadOnlyList<KeptLabMessage> Kept(LabInstrumentSettings instrument, int max)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        var kept = new List<KeptLabMessage>();
        foreach (var path in Files(Prefix(instrument.Code)))
        {
            if (kept.Count >= max)
            {
                break;
            }

            if (Read(path) is { } message)
            {
                kept.Add(message);
            }
        }

        return kept;
    }

    /// <summary>Forgets a message once it is stored.</summary>
    public void Forget(KeptLabMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        File.Delete(message.Path);
    }

    /// <summary>How many messages are kept, of every analyser, and when the oldest was.</summary>
    public (int Count, DateTimeOffset? Oldest) Summary()
    {
        var files = Files(string.Empty);
        DateTimeOffset? oldest = null;
        foreach (var path in files)
        {
            if (KeptAtOf(path) is { } at && (oldest is null || at < oldest))
            {
                oldest = at;
            }
        }

        return (files.Count, oldest);
    }

    /// <summary>The kept messages' files whose names start with <paramref name="prefix"/>, in the order they were kept.</summary>
    private List<string> Files(string prefix)
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        return [.. Directory.EnumerateFiles(Folder)
            .Where(path => System.IO.Path.GetFileName(path) is var name && name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(Extension, StringComparison.Ordinal))
            .OrderBy(path => KeptAtOf(path) ?? DateTimeOffset.MaxValue)
            .ThenBy(path => path, StringComparer.Ordinal)];
    }

    private KeptLabMessage? Read(string path)
    {
        try
        {
            var kept = JsonSerializer.Deserialize<KeptFile>(protector.UnprotectBytes(File.ReadAllBytes(path), Purpose), Json);
            return kept is null ? null : new KeptLabMessage(path, kept.Instrument, kept.Raw, kept.KeptAt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            logger.LogWarning(ex, "The kept analyser message {Path} could not be read; it stays where it is", path);
            return null;
        }
    }

    /// <summary>A file name's own start: the analyser's code in hexadecimal (any code makes a file name), then a hyphen.</summary>
    private static string Prefix(string instrumentCode) => Convert.ToHexString(Encoding.UTF8.GetBytes(instrumentCode)) + "-";

    /// <summary>When the message in <paramref name="path"/> was kept, from its name; null for a name that does not say.</summary>
    private static DateTimeOffset? KeptAtOf(string path)
    {
        var parts = System.IO.Path.GetFileNameWithoutExtension(path).Split('-');
        return parts.Length == 3 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                                 && ticks is > 0 and <= 3_155_378_975_999_999_999
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;
    }

    private sealed record KeptFile(string Instrument, DateTimeOffset KeptAt, string Raw);
}

/// <summary>
/// System health while analyser messages wait in the spool (<see cref="LabMessageSpool"/>): their results are not on the
/// samples, and the doctors do not see them. Critical once the oldest has waited <see cref="Grace"/>, which tells IT
/// on-call: a database that was down for a moment is back by then, and the message stored.
/// </summary>
internal sealed class LabMessageSpoolWarnings(LabMessageSpool spool, TimeProvider time) : IHealthWarningSource
{
    public const string Code = "lab.results_kept";

    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    public Task<IReadOnlyList<HealthWarning>> WarningsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HealthWarning>>(Warning(spool.Summary(), time.GetUtcNow()) is { } warning ? [warning] : []);

    /// <summary>The warning for <paramref name="kept"/> at <paramref name="now"/>; null while nothing has waited <see cref="Grace"/>.</summary>
    internal static HealthWarning? Warning((int Count, DateTimeOffset? Oldest) kept, DateTimeOffset now)
    {
        if (kept.Count == 0 || kept.Oldest is not { } oldest || now - oldest < Grace)
        {
            return null;
        }

        var messages = kept.Count == 1 ? "1 message of results from an analyser" : string.Create(CultureInfo.InvariantCulture, $"{kept.Count} messages of results from analysers");
        return new HealthWarning(Code, "critical",
            string.Create(CultureInfo.InvariantCulture,
                $"{messages} could not be stored, after the analyser was told they were received, and wait on this server since {oldest.ToUniversalTime():yyyy-MM-dd HH:mm} UTC: their results are not on the samples yet. HC360 tries them again every minute while the analyser is connected. Check that the database and the laboratory module are up; if they stay, enter the results from the analyser by hand."));
    }
}
