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
/// tried again until it is stored.
/// <para>
/// Each carries patients' results, so it is encrypted (AES-256-GCM) with a key derived from the original master key
/// (<see cref="IFieldProtector.DeriveKey"/>), which every backup escrows and which is never rotated or retired: a message
/// still waiting when the data key is rotated, and the old key retired, stays readable, though nothing counts the spool's
/// files when a key is retired. Each is written whole: under a temporary name, flushed to the disk, then renamed.
/// </para>
/// <para>
/// At its first use, before it keeps anything, the spool settles the temporary copies an earlier run left (see
/// <see cref="RecoverOnce"/>): one that reads whole was on the disk when the server stopped, before its rename, and is
/// renamed now; one cut short is deleted. Nothing of this run is being written then, so no file times are compared: they
/// are coarser than the clock, and a copy made just after the start could read as older than it.
/// </para>
/// </summary>
internal sealed class LabMessageSpool(DataDirectories directories, IFieldProtector protector, TimeProvider time, ILogger<LabMessageSpool> logger)
{
    private const string Purpose = "lab-unstored";
    private const string Extension = ".msg";
    private const string TemporaryExtension = ".tmp";
    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What every kept message is bound to besides its key, so that nothing else sealed with the key reads as one.</summary>
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("hc360:lab-unstored:1");

    private readonly Lock _recovery = new();
    private bool _recovered;

    /// <summary>The folder the messages are kept in: <c>lab\unstored</c> in the data folder.</summary>
    public string Folder { get; } = System.IO.Path.Combine(directories.Root, "lab", "unstored");

    /// <summary>Keeps a message <paramref name="instrument"/> sent, on the disk before it returns.</summary>
    public async Task KeepAsync(LabInstrumentSettings instrument, string rawMessage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        Directory.CreateDirectory(Folder);
        RecoverOnce();
        var now = time.GetUtcNow();
        var name = string.Create(CultureInfo.InvariantCulture, $"{Prefix(instrument.Code)}{now.UtcTicks:D19}-{Guid.NewGuid():N}{Extension}");
        var content = Seal(JsonSerializer.SerializeToUtf8Bytes(new KeptFile(instrument.Code, now, rawMessage), Json));
        var target = System.IO.Path.Combine(Folder, name);
        var temporary = target + TemporaryExtension;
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
    /// read (changed on the disk, or another installation's) is left in the folder, logged, and counted by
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

            if (Read(path) is not { } message)
            {
                continue;
            }

            if (!string.Equals(message.InstrumentCode, instrument.Code, StringComparison.Ordinal))
            {
                logger.LogWarning("The kept analyser message {Path} is named for {Instrument} but holds a message from {Sender}; it stays where it is", path, instrument.Code, message.InstrumentCode);
                continue;
            }

            kept.Add(message);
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

        RecoverOnce();

        return [.. Directory.EnumerateFiles(Folder)
            .Where(path => System.IO.Path.GetFileName(path) is var name && name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(Extension, StringComparison.Ordinal))
            .OrderBy(path => KeptAtOf(path) ?? DateTimeOffset.MaxValue)
            .ThenBy(path => path, StringComparer.Ordinal)];
    }

    private KeptLabMessage? Read(string path)
    {
        try
        {
            if (Open(File.ReadAllBytes(path), protector.DeriveKey(Purpose)) is { } kept)
            {
                return new KeptLabMessage(path, kept.Instrument, kept.Raw, kept.KeptAt);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            logger.LogWarning(ex, "The kept analyser message {Path} could not be read; it stays where it is", path);
            return null;
        }

        logger.LogWarning("The kept analyser message {Path} does not read as one (changed on the disk, or another installation's); it stays where it is", path);
        return null;
    }

    /// <summary>
    /// Settles, once, the temporary copies an earlier run of the server left. It runs at the spool's first use, before the
    /// spool keeps anything (<see cref="KeepAsync"/> calls it first, and waits while it runs), and the server is the only
    /// writer of the folder, so every temporary copy it finds is an earlier run's. It never throws: keeping a message
    /// matters more than settling old copies.
    /// </summary>
    private void RecoverOnce()
    {
        if (Volatile.Read(ref _recovered))
        {
            return;
        }

        lock (_recovery)
        {
            if (_recovered)
            {
                return;
            }

            try
            {
                Recover();
            }
            finally
            {
                Volatile.Write(ref _recovered, true);
            }
        }
    }

    /// <summary>
    /// Each temporary copy that reads whole was on the disk when the server stopped, before its rename: it is renamed now.
    /// One that does not was cut short before it was whole, so the message it held was not kept, and it is deleted. When
    /// the key cannot be had, nothing is touched: a copy that cannot be read then may still be whole, and it waits for the
    /// next start.
    /// </summary>
    private void Recover()
    {
        List<string> temporaries;
        byte[] key;
        try
        {
            temporaries = [.. Directory.EnumerateFiles(Folder).Where(path => path.EndsWith(Extension + TemporaryExtension, StringComparison.Ordinal))];
            if (temporaries.Count == 0)
            {
                return;
            }

            key = protector.DeriveKey(Purpose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            logger.LogError(ex, "The kept analyser messages an earlier run left half-written in {Folder} could not be settled; they stay there until the next start", Folder);
            return;
        }

        foreach (var temporary in temporaries)
        {
            var target = temporary[..^TemporaryExtension.Length];
            try
            {
                if (File.Exists(target))
                {
                    // Renamed already: where a move is a second name and then the old one's removal (as .NET does it
                    // on Linux), the server stopped between the two. The message is under its own name.
                    File.Delete(temporary);
                }
                else if (Open(File.ReadAllBytes(temporary), key) is not null)
                {
                    File.Move(temporary, target);
                    logger.LogWarning("Recovered the kept analyser message {Path}: it was on the disk when the server stopped, before it was renamed", target);
                }
                else
                {
                    File.Delete(temporary);
                    logger.LogError(
                        "A message of results from the analyser {Instrument}, being kept at {KeptAt} when the server stopped, was cut short before it was on the disk whole, so it was not kept: send its results again from the analyser, or enter them by hand. Deleted {Path}",
                        InstrumentOf(temporary), KeptAtOf(temporary), temporary);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The half-written kept analyser message {Path} could not be settled; it stays there until the next start", temporary);
            }
        }
    }

    /// <summary>A message's content encrypted: the format's version, a random nonce, the tag, then the ciphertext.</summary>
    private byte[] Seal(byte[] plaintext)
    {
        var output = new byte[1 + NonceSize + TagSize + plaintext.Length];
        output[0] = FormatVersion;
        var nonce = output.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(protector.DeriveKey(Purpose), TagSize);
        aes.Encrypt(nonce, plaintext, output.AsSpan(1 + NonceSize + TagSize), output.AsSpan(1 + NonceSize, TagSize), AssociatedData);
        return output;
    }

    /// <summary>
    /// A kept message's content, decrypted with <paramref name="key"/> and read; null when it is not one, cut short or
    /// changed. The key is the caller's to get: a key this server cannot get says nothing about the file.
    /// </summary>
    private static KeptFile? Open(byte[] input, byte[] key)
    {
        if (input.Length < 1 + NonceSize + TagSize || input[0] != FormatVersion)
        {
            return null;
        }

        var plaintext = new byte[input.Length - 1 - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        try
        {
            aes.Decrypt(input.AsSpan(1, NonceSize), input.AsSpan(1 + NonceSize + TagSize), input.AsSpan(1 + NonceSize, TagSize), plaintext, AssociatedData);
            return JsonSerializer.Deserialize<KeptFile>(plaintext, Json);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>A file name's own start: the analyser's code in hexadecimal (any code makes a file name), then a hyphen.</summary>
    private static string Prefix(string instrumentCode) => Convert.ToHexString(Encoding.UTF8.GetBytes(instrumentCode)) + "-";

    /// <summary>The analyser's code a file is named for (<see cref="Prefix"/>); null for a name that does not say.</summary>
    private static string? InstrumentOf(string path)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromHexString(System.IO.Path.GetFileName(path).Split('-')[0]));
        }
        catch (FormatException)
        {
            return null;
        }
    }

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
