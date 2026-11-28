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

    public LabMessageSpoolTests()
    {
        _spool = new LabMessageSpool(new DataDirectories(new PlatformOptions { DataDirectory = _root }), new FlippingProtector(), _clock, NullLogger<LabMessageSpool>.Instance);
    }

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

    /// <summary>A stand-in for the field key: reversible, and never the plain bytes.</summary>
    private sealed class FlippingProtector : IFieldProtector
    {
        public byte[] ProtectBytes(ReadOnlySpan<byte> plaintext, string purpose) => [.. plaintext.ToArray().Select(b => (byte)(b ^ 0x5A))];

        public byte[] UnprotectBytes(ReadOnlySpan<byte> protectedData, string purpose) => [.. protectedData.ToArray().Select(b => (byte)(b ^ 0x5A))];

        public string Protect(string plaintext) => throw new NotSupportedException();

        public string? Unprotect(string? protectedValue) => throw new NotSupportedException();

        public string BlindIndex(string normalizedValue) => throw new NotSupportedException();

        public IReadOnlyList<string> BlindIndexes(string normalizedValue) => throw new NotSupportedException();

        public string FixedBlindIndex(string normalizedValue) => throw new NotSupportedException();

        public byte[] DeriveKey(string purpose) => throw new NotSupportedException();
    }
}
