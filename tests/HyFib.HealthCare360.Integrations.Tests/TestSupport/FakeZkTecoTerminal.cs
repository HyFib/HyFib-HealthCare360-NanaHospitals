using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HyFib.HealthCare360.Integrations.Biometric;
using static HyFib.HealthCare360.Integrations.Biometric.ZkTecoProtocol;

namespace HyFib.HealthCare360.Integrations.Tests.TestSupport;

/// <summary>
/// An attendance terminal on a loopback port that speaks the ZKTeco protocol as terminals do: it checks every
/// packet's checksum, asks for the communication key when it has one, and sends its buffer either in the reply or as
/// announced data packets. It records the commands it was sent.
/// </summary>
internal sealed class FakeZkTecoTerminal : IAsyncDisposable
{
    private const ushort Session = 0x1234;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _serving;
    private readonly List<ushort> _commands = [];

    public FakeZkTecoTerminal()
    {
        _listener.Start();
        _serving = ServeAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public string SerialNumber { get; set; } = "CQZ7232460163";

    public uint? CommKey { get; set; }

    public DateTime Clock { get; set; } = new(2026, 10, 8, 9, 30, 0);

    /// <summary>The attendance records, without the length in front.</summary>
    public byte[] Records { get; set; } = [];

    /// <summary>What the terminal says it holds; the record count of <see cref="Records"/> in 40-byte records when null.</summary>
    public int? RecordCount { get; set; }

    /// <summary>The people enrolled, without the length in front.</summary>
    public byte[] Users { get; set; } = [];

    /// <summary>How many people the terminal says it holds; <see cref="Users"/> in 72-byte entries when null.</summary>
    public int? UserCount { get; set; }

    /// <summary>What else the terminal reports holding and having room for (0: none reported).</summary>
    public int UserCapacity { get; set; }

    public int RecordCapacity { get; set; }

    public int Fingerprints { get; set; }

    public int FingerprintCapacity { get; set; }

    public int Faces { get; set; }

    public int FaceCapacity { get; set; }

    /// <summary>The firmware version and model name it reports; null when it does not know the question.</summary>
    public string? Firmware { get; set; } = "Ver 6.60 Apr 28 2017";

    public string? DeviceName { get; set; } = "SpeedFace-V5L";

    /// <summary>Sends the whole buffer in the reply to the prepare request, as terminals do with a small one.</summary>
    public bool SendBufferAtOnce { get; set; }

    /// <summary>Commands it never answers, as a terminal may leave a question it does not know.</summary>
    public HashSet<ushort> Unanswered { get; } = [];

    /// <summary>Answers a connection with these bytes instead of the protocol (another kind of device).</summary>
    public byte[]? Banner { get; set; }

    public DateTime? ClockSetTo { get; private set; }

    public IReadOnlyList<ushort> Commands
    {
        get
        {
            lock (_commands)
            {
                return [.. _commands];
            }
        }
    }

    /// <summary>A 40-byte record: uid, user id (24, text), verification, time, punch state, reserved.</summary>
    public static byte[] LongRecord(ushort uid, string pin, DateTime time, byte punchState = 0, byte verify = 1)
    {
        var record = new byte[ZkTecoProtocol.LongRecord];
        BinaryPrimitives.WriteUInt16LittleEndian(record, uid);
        Encoding.ASCII.GetBytes(pin).CopyTo(record, 2);
        record[26] = verify;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(27), EncodeTime(time));
        record[31] = punchState;
        return record;
    }

    /// <summary>
    /// A 72-byte entry for a person: uid, privilege, password (8), name (24), card number, group, user id (24, text).
    /// </summary>
    public static byte[] UserEntry(ushort uid, string pin, string? name, byte privilege = 0, string password = "", uint card = 0)
    {
        var entry = new byte[ZkTecoProtocol.UserEntry];
        BinaryPrimitives.WriteUInt16LittleEndian(entry, uid);
        entry[2] = privilege;
        Encoding.ASCII.GetBytes(password).CopyTo(entry, 3);
        Encoding.UTF8.GetBytes(name ?? string.Empty).CopyTo(entry, 11);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(35), card);
        entry[40] = (byte)'1';
        Encoding.ASCII.GetBytes(pin).CopyTo(entry, 48);
        return entry;
    }

    /// <summary>A 28-byte entry of older firmware: uid, privilege, password (5), name (8), card number, group, time zone, user id (number).</summary>
    public static byte[] ShortUserEntry(ushort uid, uint pin, string? name, byte privilege = 0, string password = "", uint card = 0)
    {
        var entry = new byte[ZkTecoProtocol.ShortUserEntry];
        BinaryPrimitives.WriteUInt16LittleEndian(entry, uid);
        entry[2] = privilege;
        Encoding.ASCII.GetBytes(password).CopyTo(entry, 3);
        Encoding.ASCII.GetBytes(name ?? string.Empty).CopyTo(entry, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(16), card);
        entry[21] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(24), pin);
        return entry;
    }

    /// <summary>A 16-byte record: user id (number), time, verification, punch state, reserved, work code.</summary>
    public static byte[] ShortRecord(uint pin, DateTime time, byte punchState = 0, byte verify = 1, uint workCode = 0)
    {
        var record = new byte[ZkTecoProtocol.ShortRecord];
        BinaryPrimitives.WriteUInt32LittleEndian(record, pin);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), EncodeTime(time));
        record[8] = verify;
        record[9] = punchState;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(12), workCode);
        return record;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _serving;
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }

        _stop.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
            await using var stream = client.GetStream();
            try
            {
                await ConverseAsync(stream, _stop.Token);
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException)
            {
                // The client hung up.
            }
        }
    }

    private async Task ConverseAsync(Stream stream, CancellationToken ct)
    {
        if (Banner is not null)
        {
            // Like a real service, it keeps the connection open and reads until the client hangs up. Closing it with the
            // client's request unread would reset the connection, and Windows then drops the banner before it is read.
            await stream.WriteAsync(Banner, ct);
            var ignored = new byte[256];
            while (await stream.ReadAsync(ignored, ct) > 0)
            {
            }

            return;
        }

        var authorised = CommKey is null;
        ushort reply = 0;
        var prepared = Buffer(Records);
        while (true)
        {
            var top = new byte[FrameTopLength];
            await stream.ReadExactlyAsync(top, ct);
            var packet = new byte[FrameLength(top)];
            await stream.ReadExactlyAsync(packet, ct);
            CheckChecksum(packet);
            var request = ParsePacket(packet);
            lock (_commands)
            {
                _commands.Add(request.Command);
            }

            reply = request.ReplyId;
            async Task Send(ushort command, byte[] data) => await stream.WriteAsync(Frame(Reply(command, reply, data)), ct);
            if (Unanswered.Contains(request.Command))
            {
                continue;
            }

            switch (request.Command)
            {
                case CmdConnect:
                    await Send(authorised ? AckOk : AckUnauthorized, []);
                    break;
                case CmdAuth:
                    authorised = request.Data.SequenceEqual(ZkTecoProtocol.CommKey(CommKey!.Value, Session));
                    await Send(authorised ? AckOk : AckUnauthorized, []);
                    break;
                case CmdExit:
                    await Send(AckOk, []);
                    return;
                case var _ when !authorised:
                    await Send(AckUnauthorized, []);
                    break;
                case CmdOptionsRead:
                    var option = Encoding.ASCII.GetString(request.Data).TrimEnd('\0');
                    var value = option switch
                    {
                        "~SerialNumber" => SerialNumber,
                        "~DeviceName" => DeviceName,
                        _ => null,
                    };
                    await (value is null ? Send(AckError, []) : Send(AckOk, Encoding.ASCII.GetBytes($"{option}={value}\0")));
                    break;
                case CmdGetVersion:
                    await (Firmware is null ? Send(AckError, []) : Send(AckOk, Encoding.ASCII.GetBytes($"{Firmware}\0")));
                    break;
                case CmdGetTime:
                    await Send(AckOk, Time(Clock));
                    break;
                case CmdSetTime:
                    ClockSetTo = DecodeTime(BinaryPrimitives.ReadUInt32LittleEndian(request.Data));
                    await Send(AckOk, []);
                    break;
                case CmdGetFreeSizes:
                    await Send(AckOk, Sizes());
                    break;
                case CmdPrepareBuffer:
                    var reads = BinaryPrimitives.ReadUInt16LittleEndian(request.Data.AsSpan(1));
                    var function = BinaryPrimitives.ReadInt32LittleEndian(request.Data.AsSpan(3));
                    if (reads == CmdUserRead && function != FctUser)
                    {
                        // Fingerprint templates and the like are never to be asked for.
                        throw new InvalidOperationException($"Asked for user data of kind {function}");
                    }

                    prepared = Buffer(reads == CmdUserRead ? Users : Records);
                    if (SendBufferAtOnce)
                    {
                        await Send(CmdData, prepared);
                    }
                    else
                    {
                        var ready = new byte[9];
                        BinaryPrimitives.WriteUInt32LittleEndian(ready.AsSpan(1), (uint)prepared.Length);
                        await Send(AckOk, ready);
                    }

                    break;
                case CmdReadBuffer:
                    var start = BinaryPrimitives.ReadInt32LittleEndian(request.Data);
                    var size = BinaryPrimitives.ReadInt32LittleEndian(request.Data.AsSpan(4));
                    var chunk = prepared.AsSpan(start, size).ToArray();
                    var announced = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(announced, (uint)chunk.Length);
                    await Send(CmdPrepareData, announced);

                    // The data comes in two packets, as terminals send a large piece.
                    var half = chunk.Length / 2;
                    await Send(CmdData, chunk[..half]);
                    await Send(CmdData, chunk[half..]);
                    await Send(AckOk, []);
                    break;
                case CmdFreeData:
                    await Send(AckOk, []);
                    break;
                default:
                    await Send(AckError, []);
                    break;
            }
        }
    }

    private static byte[] Buffer(byte[] entries)
    {
        var buffer = new byte[4 + entries.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)entries.Length);
        entries.CopyTo(buffer, 4);
        return buffer;
    }

    /// <summary>The free-sizes reply: twenty counts, then three for faces.</summary>
    private byte[] Sizes()
    {
        var sizes = new byte[92];
        void Put(int field, int value) => BinaryPrimitives.WriteInt32LittleEndian(sizes.AsSpan(field * 4), value);
        Put(4, UserCount ?? Users.Length / ZkTecoProtocol.UserEntry);
        Put(6, Fingerprints);
        Put(8, RecordCount ?? Records.Length / ZkTecoProtocol.LongRecord);
        Put(14, FingerprintCapacity);
        Put(15, UserCapacity);
        Put(16, RecordCapacity);
        Put(20, Faces);
        Put(22, FaceCapacity);
        return sizes;
    }

    private static byte[] Time(DateTime time)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, EncodeTime(time));
        return data;
    }

    private static byte[] Reply(ushort command, ushort replyId, byte[] data)
    {
        var packet = new byte[HeaderLength + data.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(packet, command);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4), Session);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6), replyId);
        data.CopyTo(packet, HeaderLength);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), Checksum(packet));
        return packet;
    }

    /// <summary>The checksum covers the packet as it was with the previous reply number, as the terminals' SDK sends it.</summary>
    private static void CheckChecksum(byte[] packet)
    {
        var copy = packet.ToArray();
        var sent = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(2));
        var replyId = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(6));
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(6), (ushort)(replyId == 0 ? ushort.MaxValue - 1 : replyId - 1));
        if (Checksum(copy) != sent)
        {
            throw new InvalidOperationException("Bad checksum");
        }
    }
}
