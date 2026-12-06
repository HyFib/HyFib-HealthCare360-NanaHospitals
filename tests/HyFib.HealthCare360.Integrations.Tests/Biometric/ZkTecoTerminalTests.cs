using System.Net;
using System.Net.Sockets;
using HyFib.HealthCare360.Integrations.Biometric;
using HyFib.HealthCare360.Integrations.Tests.TestSupport;
using HyFib.HealthCare360.Platform.Integrations;
using static HyFib.HealthCare360.Integrations.Biometric.ZkTecoProtocol;

namespace HyFib.HealthCare360.Integrations.Tests.Biometric;

public sealed class ZkTecoTerminalTests : IAsyncLifetime
{
    private static readonly BiometricSettings Settings = new() { Enabled = true, Provider = "zkteco", TimeoutSeconds = 10 };

    /// <summary>The commands that only read, plus connecting and leaving.</summary>
    private static readonly ushort[] ReadOnlyCommands =
        [CmdConnect, CmdAuth, CmdOptionsRead, CmdGetVersion, CmdGetTime, CmdGetFreeSizes, CmdPrepareBuffer, CmdReadBuffer, CmdFreeData, CmdExit];

    private readonly FakeZkTecoTerminal _device = new();
    private readonly Tracing _tracing = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ZkTecoTerminal Provider => new(_tracing.Trace);

    private AttendanceTerminal Terminal => new(Guid.NewGuid(), "CQZ7232460163", "127.0.0.1", _device.Port);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _device.DisposeAsync();

    [Fact]
    public async Task Reads_every_punch_in_pieces_and_only_reads()
    {
        // 2,000 punches do not fit one piece (65,472 bytes), so they come in two, each as announced data packets.
        var start = new DateTime(2026, 9, 1, 8, 0, 0);
        _device.Records = [.. Enumerable.Range(0, 2000).SelectMany(i => FakeZkTecoTerminal.LongRecord((ushort)i, $"{1000 + (i % 50)}", start.AddMinutes(i * 30)))];

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Success.ShouldBeTrue(read.Error);
        read.TerminalTime.ShouldBe(new DateTime(2026, 10, 8, 9, 30, 0));
        read.Records.Count.ShouldBe(2000);
        read.Records[0].ShouldBe(new TerminalPunchRecord("1000", start, 0, 1, null));
        read.Records[^1].ShouldBe(new TerminalPunchRecord("1049", start.AddMinutes(1999 * 30), 0, 1, null));
        _device.Commands.Count(c => c == CmdReadBuffer).ShouldBe(2);
        _device.Commands.ShouldAllBe(c => ReadOnlyCommands.Contains(c));
        _device.Commands[^1].ShouldBe(CmdExit);

        var log = _tracing.Entries.ShouldHaveSingleItem();
        (log.Integration, log.Provider, log.Operation, log.Success, log.Reference).ShouldBe(("biometric", "zkteco", "terminal.read", true, "CQZ7232460163"));
        log.Response.ShouldBe("punches=2000 unreadable=0");
    }

    [Fact]
    public async Task Reads_a_small_buffer_sent_at_once_and_skips_the_buffer_when_there_are_no_punches()
    {
        _device.SendBufferAtOnce = true;
        _device.Records = FakeZkTecoTerminal.LongRecord(1, "1001", new DateTime(2026, 10, 8, 9, 2, 15));

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Records.ShouldHaveSingleItem().Pin.ShouldBe("1001");
        _device.Commands.ShouldNotContain(CmdReadBuffer);

        _device.Records = [];
        var empty = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        empty.Success.ShouldBeTrue();
        empty.Records.ShouldBeEmpty();
        _device.Commands.Count(c => c == CmdPrepareBuffer).ShouldBe(1);
    }

    [Fact]
    public async Task Gives_the_communication_key_the_terminal_asks_for()
    {
        _device.CommKey = 123456;

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets { CommKey = " 123456 " }, Ct);

        read.Success.ShouldBeTrue(read.Error);
        _device.Commands.ShouldContain(CmdAuth);
        _tracing.AllText.ShouldNotContain("123456");
    }

    [Fact]
    public async Task Says_when_the_terminal_wants_a_key_HC360_does_not_have_or_refuses_the_one_it_has()
    {
        _device.CommKey = 123456;

        var none = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);
        var wrong = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets { CommKey = "654321" }, Ct);
        var invalid = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets { CommKey = "12ab" }, Ct);

        none.Error.ShouldBe("The terminal asks for a communication key (COMM Key). Enter it in Administration › Integrations › Biometric attendance.");
        wrong.Error!.ShouldStartWith("The terminal refused the communication key.");
        invalid.Error!.ShouldContain("must be a number from 0 to 999999");
        _tracing.Entries.Count(e => !e.Success).ShouldBe(3);
    }

    [Fact]
    public async Task Does_not_read_a_terminal_that_reports_another_serial_number()
    {
        _device.SerialNumber = "OTHER0001";
        _device.Records = FakeZkTecoTerminal.LongRecord(1, "1001", new DateTime(2026, 10, 8, 9, 2, 15));

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Success.ShouldBeFalse();
        read.Error.ShouldBe($"The terminal at 127.0.0.1:{_device.Port} has serial number OTHER0001, not CQZ7232460163. Check the address registered for this terminal.");
        _device.Commands.ShouldNotContain(CmdPrepareBuffer);
    }

    [Fact]
    public async Task Says_what_is_wrong_when_nothing_or_something_else_answers()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        _device.Banner = "SSH-2.0-OpenSSH_9.6\r\n"u8.ToArray();

        var refused = await Provider.ReadAsync(Terminal with { Port = port }, Settings, new BiometricSecrets(), Ct);
        var other = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);
        var name = await Provider.ReadAsync(Terminal with { Host = "terminal.local" }, Settings, new BiometricSecrets(), Ct);

        refused.Error.ShouldBe($"The terminal at 127.0.0.1:{port} refused the connection. Check the address and that the terminal's TCP port is {port}.");
        other.Error.ShouldBe("The device at this address does not answer like an attendance terminal.");
        name.Error.ShouldBe("Enter the terminal's IP address in HR › Attendance terminals.");
    }

    [Fact]
    public async Task Says_which_firmware_cannot_be_read()
    {
        _device.Records = new byte[80];
        _device.RecordCount = 10;

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Error!.ShouldStartWith("This terminal's firmware keeps attendance in a form too old to read.");
    }

    [Fact]
    public async Task Reads_what_the_terminal_says_about_itself_with_its_punches()
    {
        _device.Records = FakeZkTecoTerminal.LongRecord(1, "1001", new DateTime(2026, 10, 8, 9, 2, 15));
        _device.UserCount = 212;
        (_device.UserCapacity, _device.RecordCapacity) = (3000, 100_000);
        (_device.Fingerprints, _device.FingerprintCapacity) = (390, 3000);
        (_device.Faces, _device.FaceCapacity) = (180, 1200);

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Success.ShouldBeTrue(read.Error);
        read.Info.ShouldBe(new TerminalInfo("Ver 6.60 Apr 28 2017", "SpeedFace-V5L", 212, 3000, 390, 3000, 180, 1200, 1, 100_000));
        _device.Commands.ShouldAllBe(c => ReadOnlyCommands.Contains(c));
    }

    [Fact]
    public async Task Keeps_the_punches_of_a_terminal_that_cannot_say_its_firmware_model_or_room()
    {
        _device.Records = FakeZkTecoTerminal.LongRecord(1, "1001", new DateTime(2026, 10, 8, 9, 2, 15));
        (_device.Firmware, _device.DeviceName) = (null, null);

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Success.ShouldBeTrue(read.Error);
        read.Records.ShouldHaveSingleItem();
        // No capacities reported (a terminal without faces has no room for them): unknown, not none.
        read.Info.ShouldBe(new TerminalInfo(null, null, 0, null, 0, null, null, null, 1, null));
    }

    [Fact]
    public async Task Keeps_the_punches_of_a_terminal_that_does_not_answer_when_asked_its_firmware()
    {
        _device.Records = FakeZkTecoTerminal.LongRecord(1, "1001", new DateTime(2026, 10, 8, 9, 2, 15));
        _device.Unanswered.Add(CmdGetVersion);

        var read = await Provider.ReadAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Success.ShouldBeTrue(read.Error);
        read.Records.ShouldHaveSingleItem();
        read.Info.ShouldNotBeNull();
        read.Info.Firmware.ShouldBeNull();
        read.Info.DeviceName.ShouldBeNull();
        read.Info.Records.ShouldBe(1);
        // Nothing more was asked once the question went unanswered (a late answer could be taken for another's), but goodbye.
        _device.Commands.SkipWhile(c => c != CmdGetVersion).Skip(1).ShouldAllBe(c => c == CmdExit);
    }

    [Fact]
    public async Task Reads_the_people_enrolled_in_pieces_and_never_their_passwords_card_numbers_or_fingerprints()
    {
        // 1,000 people in 72-byte entries do not fit one piece, so they come in two.
        _device.Users =
        [
            .. FakeZkTecoTerminal.UserEntry(1, "1001", "Anitha Rajan", privilege: 14, password: "p@ss81", card: 7_654_321),
            .. FakeZkTecoTerminal.UserEntry(2, "1002", "Bala K", privilege: 1),
            .. FakeZkTecoTerminal.UserEntry(3, "1003", null),
            .. FakeZkTecoTerminal.UserEntry(4, "", "No number"),
            .. Enumerable.Range(5, 996).SelectMany(i => FakeZkTecoTerminal.UserEntry((ushort)i, $"{1000 + i}", $"Staff {i}")),
        ];

        var read = await Provider.UsersAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Success.ShouldBeTrue(read.Error);
        read.Users.Count.ShouldBe(999);
        read.Users[0].ShouldBe(new TerminalUser("1001", "Anitha Rajan", true, false));
        read.Users[1].ShouldBe(new TerminalUser("1002", "Bala K", false, true));
        read.Users[2].ShouldBe(new TerminalUser("1003", null, false, false));
        read.Users[^1].ShouldBe(new TerminalUser("2000", "Staff 1000", false, false));
        _device.Commands.Count(c => c == CmdReadBuffer).ShouldBe(2);
        _device.Commands.ShouldAllBe(c => ReadOnlyCommands.Contains(c));

        var log = _tracing.Entries.ShouldHaveSingleItem();
        (log.Operation, log.Success, log.Response).ShouldBe(("terminal.users", true, "users=999 unreadable=1"));
        _tracing.AllText.ShouldNotContain("Anitha");
        _tracing.AllText.ShouldNotContain("p@ss81");
        _tracing.AllText.ShouldNotContain("7654321");
    }

    [Fact]
    public async Task Reads_the_people_of_older_firmware_and_does_not_ask_when_there_are_none()
    {
        _device.SendBufferAtOnce = true;
        _device.Users = [.. FakeZkTecoTerminal.ShortUserEntry(1, 1001, "Anitha", privilege: 14, password: "4321", card: 99), .. FakeZkTecoTerminal.ShortUserEntry(2, 1002, "Bala")];
        _device.UserCount = 2;

        var older = await Provider.UsersAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        older.Users.ShouldBe([new TerminalUser("1001", "Anitha", true, false), new TerminalUser("1002", "Bala", false, false)]);

        (_device.Users, _device.UserCount) = ([], null);
        var none = await Provider.UsersAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        none.Success.ShouldBeTrue(none.Error);
        none.Users.ShouldBeEmpty();
        _device.Commands.Count(c => c == CmdPrepareBuffer).ShouldBe(1);
    }

    [Fact]
    public async Task Does_not_read_the_people_of_a_terminal_that_reports_another_serial_number()
    {
        _device.SerialNumber = "OTHER0001";
        _device.Users = FakeZkTecoTerminal.UserEntry(1, "1001", "Anitha Rajan");

        var read = await Provider.UsersAsync(Terminal, Settings, new BiometricSecrets(), Ct);

        read.Success.ShouldBeFalse();
        read.Error!.ShouldStartWith($"The terminal at 127.0.0.1:{_device.Port} has serial number OTHER0001");
        read.Users.ShouldBeEmpty();
        _device.Commands.ShouldNotContain(CmdPrepareBuffer);
    }

    [Fact]
    public async Task Sets_the_clock_only_on_the_registered_terminal()
    {
        var error = await Provider.SetClockAsync(Terminal, new DateTime(2026, 10, 8, 9, 31, 5), Settings, new BiometricSecrets(), Ct);

        error.ShouldBeNull();
        _device.ClockSetTo.ShouldBe(new DateTime(2026, 10, 8, 9, 31, 5));
        _tracing.Entries.ShouldHaveSingleItem().Operation.ShouldBe("terminal.set_clock");

        _device.SerialNumber = "OTHER0001";
        var other = await Provider.SetClockAsync(Terminal, new DateTime(2026, 10, 8, 10, 0, 0), Settings, new BiometricSecrets(), Ct);

        other.ShouldNotBeNull();
        _device.ClockSetTo.ShouldBe(new DateTime(2026, 10, 8, 9, 31, 5));
    }
}
