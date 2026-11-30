using System.Security.Cryptography;
using System.Text;
using HyFib.HealthCare360.Integrations.Laboratory;
using HyFib.HealthCare360.Integrations.Tests.TestSupport;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.Integrations.Tests.Laboratory;

/// <summary>
/// The server's keeping of analyser messages it acknowledged and could not store (an analyser that ends its messages
/// without a terminator record, while the LIS cannot take them): on the disk, encrypted, each written whole, read back
/// oldest first for the analyser that sent them, and gone once stored.
/// </summary>
public sealed class LabMessageSpoolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-tests", Guid.NewGuid().ToString("N"));
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 28, 4, 30, 0, TimeSpan.Zero));
    private readonly LabMessageSpool _spool;

    private static readonly string Raw = string.Join("\r", LabSamples.AstmResultRecords.Where(r => !r.StartsWith('L')));

    public LabMessageSpoolTests() => _spool = NewSpool();

    /// <summary>A spool as a server starting now has it.</summary>
    private LabMessageSpool NewSpool(IFieldProtector? protector = null) =>
        new(new DataDirectories(new PlatformOptions { DataDirectory = _root }), protector ?? new OriginalKeyOnly(), _clock, NullLogger<LabMessageSpool>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_kept_message_is_on_the_disk_encrypted_and_read_back_for_its_analyser()
    {
        await _spool.KeepAsync(LabSamples.AstmInstrument, Raw, Ct);

        var file = Directory.GetFiles(_spool.Folder).ShouldHaveSingleItem();
        Path.GetExtension(file).ShouldBe(".msg", "written whole under a temporary name, then renamed");
        Encoding.Latin1.GetString(await File.ReadAllBytesAsync(file, Ct)).ShouldNotContain("SMP-26090042", Case.Insensitive, "it carries patients' results");
        var kept = _spool.Kept(LabSamples.AstmInstrument, 10).ShouldHaveSingleItem();
        kept.RawMessage.ShouldBe(Raw);
        kept.InstrumentCode.ShouldBe(LabSamples.AstmInstrument.Code);
        kept.KeptAt.ShouldBe(_clock.Now);
        _spool.Kept(LabSamples.AstmInstrument with { Code = "OTHER-1" }, 10).ShouldBeEmpty("another analyser's are not its");
    }

    [Fact]
    public async Task Kept_messages_come_back_oldest_first_and_go_once_stored()
    {
        await _spool.KeepAsync(LabSamples.AstmInstrument, "first", Ct);
        _clock.Advance(TimeSpan.FromSeconds(5));
        await _spool.KeepAsync(LabSamples.AstmInstrument, "second", Ct);

        var kept = _spool.Kept(LabSamples.AstmInstrument, 10);
        kept.Select(k => k.RawMessage).ShouldBe(["first", "second"]);
        _spool.Kept(LabSamples.AstmInstrument, 1).ShouldHaveSingleItem().RawMessage.ShouldBe("first");
        _spool.Summary().ShouldBe((2, (DateTimeOffset?)_clock.Now.AddSeconds(-5)));

        _spool.Forget(kept[0]);

        _spool.Kept(LabSamples.AstmInstrument, 10).ShouldHaveSingleItem().RawMessage.ShouldBe("second");
        _spool.Summary().Count.ShouldBe(1);
    }

    [Fact]
    public void Nothing_kept_reads_as_nothing()
    {
        _spool.Kept(LabSamples.AstmInstrument, 10).ShouldBeEmpty();
        _spool.Summary().ShouldBe((0, (DateTimeOffset?)null));
    }

    [Fact]
    public async Task A_file_cut_short_by_a_power_cut_is_not_read_as_a_message()
    {
        await _spool.KeepAsync(LabSamples.AstmInstrument, Raw, Ct);
        await File.WriteAllBytesAsync(Path.Combine(_spool.Folder, "cut-short.msg.tmp"), [1, 2, 3], Ct);

        _spool.Kept(LabSamples.AstmInstrument, 10).ShouldHaveSingleItem().RawMessage.ShouldBe(Raw);
    }

    [Fact]
    public async Task A_message_flushed_but_not_yet_renamed_when_the_server_stopped_is_recovered_at_the_next_start()
    {
        // The power went after the copy was on the disk under its temporary name, before it was renamed.
        await _spool.KeepAsync(LabSamples.AstmInstrument, Raw, Ct);
        var kept = Directory.GetFiles(_spool.Folder).ShouldHaveSingleItem();
        File.Move(kept, kept + ".tmp");
        var torn = Path.Combine(_spool.Folder, Path.GetFileName(kept).Replace(".msg", "-2.msg", StringComparison.Ordinal) + ".tmp");
        await File.WriteAllBytesAsync(torn, [1, 2, 3], Ct);

        var restarted = NewSpool();

        restarted.Kept(LabSamples.AstmInstrument, 10).ShouldHaveSingleItem().RawMessage.ShouldBe(Raw);
        File.Exists(kept).ShouldBeTrue("renamed to the name it was being given");
        File.Exists(torn).ShouldBeFalse("a copy cut short was never whole: the message it held was not kept, and nothing can be read from it");
        restarted.Summary().Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_message_kept_while_the_spool_settles_an_earlier_runs_copies_waits_for_it()
    {
        // So a copy being written is never taken for one an earlier run left. File times would not tell them apart: they
        // are coarser than the clock, and a copy made just after the start can read as older than it.
        await _spool.KeepAsync(LabSamples.AstmInstrument, "left by the earlier run", Ct);
        var left = Directory.GetFiles(_spool.Folder).ShouldHaveSingleItem();
        File.Move(left, left + ".tmp");
        using var settling = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var keys = 0;
        var restarted = NewSpool(new OriginalKeyOnly(onKey: () =>
        {
            // The first key is the one the settling asks for: it is held there until released.
            if (Interlocked.Increment(ref keys) == 1)
            {
                settling.Set();
                release.Wait(Ct);
            }
        }));

        var looking = Task.Run(() => restarted.Summary(), Ct);
        settling.Wait(Ct);
        var keeping = Task.Run(() => restarted.KeepAsync(LabSamples.AstmInstrument, "kept as it starts", Ct), Ct);

        (await Task.WhenAny(keeping, Task.Delay(TimeSpan.FromMilliseconds(300), Ct))).ShouldNotBe(keeping, "it waits while the earlier run's copies are settled");
        release.Set();
        await keeping;
        await looking;
        restarted.Kept(LabSamples.AstmInstrument, 10).Select(k => k.RawMessage).Order(StringComparer.Ordinal)
            .ShouldBe(["kept as it starts", "left by the earlier run"]);
        Directory.GetFiles(restarted.Folder, "*.tmp").ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_the_key_nothing_an_earlier_run_left_is_touched()
    {
        await _spool.KeepAsync(LabSamples.AstmInstrument, Raw, Ct);
        var kept = Directory.GetFiles(_spool.Folder).ShouldHaveSingleItem();
        File.Move(kept, kept + ".tmp");

        var restarted = NewSpool(new OriginalKeyOnly(loaded: false));

        restarted.Summary().ShouldBe((0, (DateTimeOffset?)null));
        File.Exists(kept + ".tmp").ShouldBeTrue("a copy that cannot be read without the key may still be whole: it waits for the next start");
        NewSpool().Kept(LabSamples.AstmInstrument, 10).ShouldHaveSingleItem().RawMessage.ShouldBe(Raw);
    }

    [Fact]
    public async Task A_kept_message_stays_readable_whatever_happens_to_the_rotating_data_keys()
    {
        // The data key in use when a message is kept may be rotated and retired before the message is stored; nothing
        // counts the spool's files when a key is retired. So the spool uses none of them, only a key derived from the
        // original master key, which is never rotated or retired (OriginalKeyOnly refuses the rotating keys).
        await _spool.KeepAsync(LabSamples.AstmInstrument, Raw, Ct);

        NewSpool().Kept(LabSamples.AstmInstrument, 10).ShouldHaveSingleItem().RawMessage.ShouldBe(Raw);
    }

    [Fact]
    public async Task A_kept_message_changed_on_the_disk_is_not_read()
    {
        await _spool.KeepAsync(LabSamples.AstmInstrument, Raw, Ct);
        var file = Directory.GetFiles(_spool.Folder).ShouldHaveSingleItem();
        var bytes = await File.ReadAllBytesAsync(file, Ct);
        bytes[^1] ^= 0x01;
        await File.WriteAllBytesAsync(file, bytes, Ct);

        _spool.Kept(LabSamples.AstmInstrument, 10).ShouldBeEmpty();
        _spool.Summary().Count.ShouldBe(1, "it is still there, and System health still counts it");
    }

    [Fact]
    public void System_health_is_critical_once_a_kept_message_has_waited()
    {
        var now = new DateTimeOffset(2026, 11, 28, 4, 30, 0, TimeSpan.Zero);

        LabMessageSpoolWarnings.Warning((0, null), now).ShouldBeNull();
        LabMessageSpoolWarnings.Warning((1, now.AddMinutes(-2)), now).ShouldBeNull("a database down for a moment is back by then, and the message stored");
        var warning = LabMessageSpoolWarnings.Warning((3, now.AddMinutes(-6)), now).ShouldNotBeNull();
        warning.Code.ShouldBe(LabMessageSpoolWarnings.Code);
        warning.Severity.ShouldBe("critical");
        warning.Message.ShouldContain("3 messages of results from analysers could not be stored");
        warning.Message.ShouldContain("since 2026-11-28 04:24 UTC");
        warning.Message.ShouldContain("not on the samples yet");
        warning.Message.ShouldContain("enter the results from the analyser by hand");
        LabMessageSpoolWarnings.Warning((1, now.AddMinutes(-6)), now).ShouldNotBeNull().Message.ShouldStartWith("1 message of results from an analyser");
    }

    /// <summary>
    /// A stand-in for the field protector that gives only keys derived from the original master key, the same for a
    /// purpose every time, and refuses the rotating data keys. Not <paramref name="loaded"/>, it gives none: the master
    /// key could not be read. <paramref name="onKey"/> runs each time a key is asked for.
    /// </summary>
    private sealed class OriginalKeyOnly(bool loaded = true, Action? onKey = null) : IFieldProtector
    {
        public byte[] DeriveKey(string purpose)
        {
            onKey?.Invoke();
            return loaded
                ? SHA256.HashData(Encoding.UTF8.GetBytes("original master key:" + purpose))
                : throw new CryptographicException("The master key could not be read.");
        }

        public byte[] ProtectBytes(ReadOnlySpan<byte> plaintext, string purpose) => throw new NotSupportedException("a rotating data key");

        public byte[] UnprotectBytes(ReadOnlySpan<byte> protectedData, string purpose) => throw new NotSupportedException("a rotating data key");

        public string Protect(string plaintext) => throw new NotSupportedException();

        public string? Unprotect(string? protectedValue) => throw new NotSupportedException();

        public string BlindIndex(string normalizedValue) => throw new NotSupportedException();

        public IReadOnlyList<string> BlindIndexes(string normalizedValue) => throw new NotSupportedException();

        public string FixedBlindIndex(string normalizedValue) => throw new NotSupportedException();
    }
}
