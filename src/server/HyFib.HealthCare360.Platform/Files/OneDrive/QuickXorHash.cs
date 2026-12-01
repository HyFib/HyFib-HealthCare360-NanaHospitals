using System.Buffers.Binary;

namespace HyFib.HealthCare360.Platform.Files.OneDrive;

/// <summary>
/// OneDrive's QuickXorHash: the one hash Microsoft Graph gives for every file in OneDrive for work or school
/// (<c>driveItem.file.hashes.quickXorHash</c>; its SHA-256 "isn't supported"), by which a copy there is checked against
/// the bytes HC360 sent, and a download against the copy. Microsoft's reference algorithm (OneDrive code snippets,
/// "QuickXorHash"): each byte is XORed into a 160-bit block at a position 11 bits further on than the byte before,
/// circularly, and the length, little-endian, is XORed into the block's last 8 bytes. Not a cryptographic hash: it shows
/// that a copy is whole and unchanged, not that nobody could have made another file with the same hash.
/// </summary>
public sealed class QuickXorHash
{
    private const int WidthInBits = 160;
    private const int Shift = 11;
    private const int BitsInLastCell = 32;

    // 160 bits: two 64-bit cells and a last one of which 32 bits count.
    private readonly ulong[] _cells = new ulong[3];
    private long _length;
    private int _shiftSoFar;

    /// <summary>The hash, as Microsoft Graph gives it (base 64), of <paramref name="bytes"/>.</summary>
    public static string Of(ReadOnlySpan<byte> bytes)
    {
        var hash = new QuickXorHash();
        hash.Append(bytes);
        return hash.ToBase64();
    }

    /// <summary>Takes in the next bytes: hashing a file in parts gives the hash of the whole.</summary>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        var size = bytes.Length;
        var cell = _shiftSoFar / 64;
        var offset = _shiftSoFar % 64;
        var iterations = Math.Min(size, WidthInBits);
        for (var i = 0; i < iterations; i++)
        {
            var isLastCell = cell == _cells.Length - 1;
            var bitsInCell = isLastCell ? BitsInLastCell : 64;
            if (offset <= bitsInCell - 8)
            {
                // The byte fits in this cell: every 160th byte from here lands at the same place.
                for (var j = i; j < size; j += WidthInBits)
                {
                    _cells[cell] ^= (ulong)bytes[j] << offset;
                }
            }
            else
            {
                // The byte straddles this cell and the next (the first, after the last).
                byte xored = 0;
                for (var j = i; j < size; j += WidthInBits)
                {
                    xored ^= bytes[j];
                }

                _cells[cell] ^= (ulong)xored << offset;
                _cells[isLastCell ? 0 : cell + 1] ^= (ulong)xored >> (bitsInCell - offset);
            }

            offset += Shift;
            while (offset >= bitsInCell)
            {
                cell = isLastCell ? 0 : cell + 1;
                offset -= bitsInCell;
            }
        }

        _shiftSoFar = (_shiftSoFar + (Shift * (size % WidthInBits))) % WidthInBits;
        _length += size;
    }

    /// <summary>The 20 bytes of the hash.</summary>
    public byte[] ToBytes()
    {
        var result = new byte[WidthInBits / 8];
        BinaryPrimitives.WriteUInt64LittleEndian(result, _cells[0]);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(8), _cells[1]);
        Span<byte> last = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(last, _cells[2]);
        last[..4].CopyTo(result.AsSpan(16));

        Span<byte> length = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(length, _length);
        for (var i = 0; i < length.Length; i++)
        {
            result[result.Length - length.Length + i] ^= length[i];
        }

        return result;
    }

    /// <summary>The hash as Microsoft Graph gives it: base 64.</summary>
    public string ToBase64() => Convert.ToBase64String(ToBytes());
}
