using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using static HyFib.HealthCare360.Integrations.Biometric.ZkTecoProtocol;

namespace HyFib.HealthCare360.Integrations.Biometric;

/// <summary>
/// One conversation with a terminal over TCP: connect (and give the communication key when it asks), then read-only
/// commands, then exit. Each command waits for its reply; replies are read frame by frame by their announced length,
/// and a buffer larger than <see cref="MaxBufferBytes"/> is refused.
/// </summary>
internal sealed class ZkTecoSession : IAsyncDisposable
{
    /// <summary>About 400,000 punches in 40-byte records: far more than a terminal holds.</summary>
    public const int MaxBufferBytes = 16 * 1024 * 1024;

    private readonly TcpClient _client;
    private readonly Stream _stream;
    private ushort _sessionId;
    private ushort _replyId = ushort.MaxValue - 1;
    private bool _connected;

    private ZkTecoSession(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
    }

    /// <param name="commKey">The terminals' COMM Key, or null when none is set in HC360.</param>
    public static async Task<ZkTecoSession> ConnectAsync(IPAddress address, int port, uint? commKey, CancellationToken cancellationToken)
    {
        var client = new TcpClient(address.AddressFamily) { NoDelay = true };
        try
        {
            await client.ConnectAsync(address, port, cancellationToken);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        var session = new ZkTecoSession(client);
        try
        {
            var reply = await session.SendAsync(CmdConnect, [], cancellationToken);
            session._sessionId = reply.SessionId;
            if (reply.Command == AckUnauthorized)
            {
                if (commKey is null)
                {
                    throw new ZkTecoException(
                        "The terminal asks for a communication key (COMM Key). Enter it in Administration › Integrations › Biometric attendance.");
                }

                reply = await session.SendAsync(CmdAuth, CommKey(commKey.Value, session._sessionId), cancellationToken);
                if (reply.Command == AckUnauthorized)
                {
                    throw new ZkTecoException(
                        "The terminal refused the communication key. Check the COMM Key in Administration › Integrations › Biometric attendance against the terminal's menu.");
                }
            }

            if (!IsOk(reply.Command))
            {
                throw new ZkTecoException("The terminal refused the connection.");
            }

            session._connected = true;
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <summary>The serial number the terminal reports, or null when it does not say.</summary>
    public Task<string?> SerialNumberAsync(CancellationToken cancellationToken) => OptionAsync("~SerialNumber", cancellationToken);

    /// <summary>The value of one of the terminal's options (<c>~DeviceName</c>, say), or null when it does not say.</summary>
    public async Task<string?> OptionAsync(string name, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(CmdOptionsRead, Encoding.ASCII.GetBytes(name + "\0"), cancellationToken);
        return IsOk(reply.Command) ? OptionValue(reply.Data) : null;
    }

    /// <summary>The firmware version the terminal reports (<c>Ver 6.60 Apr 28 2017</c>, say), or null.</summary>
    public async Task<string?> FirmwareAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync(CmdGetVersion, [], cancellationToken);
        return IsOk(reply.Command) ? Printable(Encoding.ASCII.GetString(reply.Data)) : null;
    }

    public async Task<DateTime?> ClockAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync(CmdGetTime, [], cancellationToken);
        return IsOk(reply.Command) && reply.Data.Length >= 4 ? DecodeTime(BinaryPrimitives.ReadUInt32LittleEndian(reply.Data)) : null;
    }

    public async Task SetClockAsync(DateTime localTime, CancellationToken cancellationToken)
    {
        var data = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, EncodeTime(localTime));
        var reply = await SendAsync(CmdSetTime, data, cancellationToken);
        if (!IsOk(reply.Command))
        {
            throw new ZkTecoException("The terminal did not accept the new time.");
        }
    }

    /// <summary>What the terminal holds and has room for: people, fingerprints, faces and attendance records.</summary>
    public async Task<TerminalSizes> SizesAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync(CmdGetFreeSizes, [], cancellationToken);
        return IsOk(reply.Command) && Sizes(reply.Data) is { } sizes
            ? sizes
            : throw new ZkTecoException("The terminal did not say how many punches it holds.");
    }

    /// <summary>Every attendance record, read in pieces through the terminal's buffer, which is freed afterwards.</summary>
    public Task<byte[]> AttendanceBufferAsync(CancellationToken cancellationToken) =>
        BufferAsync(CmdAttLogRead, 0, "punches", cancellationToken);

    /// <summary>Every person enrolled (never their fingerprints or faces), read like the attendance records.</summary>
    public Task<byte[]> UsersBufferAsync(CancellationToken cancellationToken) =>
        BufferAsync(CmdUserRead, FctUser, "list of people", cancellationToken);

    /// <summary>What <paramref name="command"/> reads, through the terminal's buffer; <paramref name="what"/> names it for HR staff.</summary>
    private async Task<byte[]> BufferAsync(ushort command, int function, string what, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(CmdPrepareBuffer, PrepareBufferRequest(command, function), cancellationToken);
        if (reply.Command == CmdData)
        {
            return reply.Data;
        }

        if (reply.Command != AckOk || reply.Data.Length < 5)
        {
            throw new ZkTecoException($"The terminal would not prepare its {what} for reading.");
        }

        var size = BinaryPrimitives.ReadUInt32LittleEndian(reply.Data.AsSpan(1));
        if (size > MaxBufferBytes)
        {
            throw new ZkTecoException(command == CmdAttLogRead
                ? "The terminal holds more punches than HC360 reads at once. Clear its old attendance records on the terminal, after they have reached HC360."
                : $"The terminal's {what} is larger than HC360 reads at once.");
        }

        var buffer = new byte[size];
        for (var start = 0; start < size;)
        {
            var chunk = await ChunkAsync(start, (int)Math.Min(MaxChunk, size - start), what, cancellationToken);
            chunk.CopyTo(buffer.AsSpan(start));
            start += chunk.Length;
        }

        await SendAsync(CmdFreeData, [], cancellationToken);
        return buffer;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connected)
        {
            _connected = false;
            try
            {
                using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendAsync(CmdExit, [], exit.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ZkTecoException or ObjectDisposedException)
            {
                // The terminal closes idle connections itself; a missed goodbye costs nothing.
            }
        }

        await _stream.DisposeAsync();
        _client.Dispose();
    }

    /// <summary>One piece of the prepared buffer: in the reply itself, or announced and sent as data packets.</summary>
    private async Task<byte[]> ChunkAsync(int start, int size, string what, CancellationToken cancellationToken)
    {
        var reply = await SendAsync(CmdReadBuffer, ReadBufferRequest(start, size), cancellationToken);
        if (reply.Command == CmdData)
        {
            return Checked(reply.Data, size);
        }

        if (reply.Command != CmdPrepareData || reply.Data.Length < 4)
        {
            throw new ZkTecoException($"The terminal stopped sending its {what} part way.");
        }

        var expected = BinaryPrimitives.ReadUInt32LittleEndian(reply.Data);
        if (expected > size)
        {
            throw new ZkTecoException("The terminal sent more than was asked for.");
        }

        using var data = new MemoryStream((int)expected);
        while (data.Length < expected)
        {
            var packet = await ReceiveAsync(cancellationToken);
            if (packet.Command != CmdData)
            {
                throw new ZkTecoException($"The terminal stopped sending its {what} part way.");
            }

            data.Write(packet.Data);
        }

        if ((await ReceiveAsync(cancellationToken)).Command != AckOk)
        {
            throw new ZkTecoException($"The terminal did not confirm the end of its {what}.");
        }

        return Checked(data.ToArray(), size);
    }

    private static byte[] Checked(byte[] chunk, int size) =>
        chunk.Length == size ? chunk : throw new ZkTecoException("The terminal sent a different amount of data than was asked for.");

    private async Task<ZkTecoPacket> SendAsync(ushort command, byte[] data, CancellationToken cancellationToken)
    {
        var packet = Packet(command, _sessionId, _replyId, data);
        await _stream.WriteAsync(Frame(packet), cancellationToken);
        var reply = await ReceiveAsync(cancellationToken);
        _replyId = reply.ReplyId;
        return reply;
    }

    private async Task<ZkTecoPacket> ReceiveAsync(CancellationToken cancellationToken)
    {
        var top = new byte[FrameTopLength];
        await _stream.ReadExactlyAsync(top, cancellationToken);
        var length = FrameLength(top);
        if (length is < HeaderLength or > MaxBufferBytes + HeaderLength)
        {
            throw new ZkTecoException(length < 0
                ? "The device at this address does not answer like an attendance terminal."
                : "The terminal sent a reply HC360 cannot read.");
        }

        var packet = new byte[length];
        await _stream.ReadExactlyAsync(packet, cancellationToken);
        return ParsePacket(packet);
    }
}
