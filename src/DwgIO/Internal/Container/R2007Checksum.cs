using System.Buffers.Binary;

namespace DwgIO.Internal.Container;

/// <summary>The 64-bit CRCs, page checksum and random fill of AC1021 files (ODA DWG specification §5.4.1, §5.11 and §5.12).</summary>
internal static class R2007Checksum
{
    private const ulong Multiplier = 0x343fd;
    private const ulong Increment = 0x269ec3;

    private static readonly ulong[] ForwardTable = CreateForwardTable();
    private static readonly ulong[] ReflectedTable = CreateReflectedTable();

    /// <summary>
    /// CRC of the file header, used for its compressed bytes and for its decompressed bytes. The latter
    /// hold the CRC itself, which must be zeroed first.
    /// </summary>
    public static ulong HeaderCrc(ReadOnlySpan<byte> data)
    {
        ulong length = (ulong)data.Length;
        ulong seed = (length * Multiplier) + Increment;
        seed = (seed * ((1UL << 32) + Multiplier)) + length + Increment;
        ulong crc = ~seed;
        for (int i = 0; i < data.Length; i++)
        {
            crc = ForwardTable[(byte)(crc >> 56) ^ data[Order(i, data.Length)]] ^ (crc << 8);
        }

        return ~crc;
    }

    /// <summary>CRC of a map or of the stored bytes of a data page, without padding.</summary>
    public static ulong PageCrc(ReadOnlySpan<byte> data, ulong seed)
    {
        seed = ((seed + (ulong)data.Length) * Multiplier) + Increment;
        seed |= (seed * (Multiplier << 32)) + (Increment << 32);
        ulong crc = ~seed;
        for (int i = 0; i < data.Length; i++)
        {
            crc = ReflectedTable[(byte)crc ^ data[Order(i, data.Length)]] ^ (crc >> 8);
        }

        return crc;
    }

    /// <summary>Checksum of the decompressed bytes of a data page.</summary>
    public static uint PageChecksum(ReadOnlySpan<byte> data, ulong seed)
    {
        const int chunkSize = 0x15b0;
        const uint modulus = 0xfff1;
        seed = ((seed + (ulong)data.Length) * Multiplier) + Increment;
        uint sum1 = (uint)seed & 0xffff;
        uint sum2 = (uint)(seed >> 16) & 0xffff;
        while (!data.IsEmpty)
        {
            var chunk = data[..Math.Min(chunkSize, data.Length)];
            for (int i = 0; i < chunk.Length; i++)
            {
                sum1 += chunk[Order(i, chunk.Length)];
                sum2 += sum1;
            }

            sum1 %= modulus;
            sum2 %= modulus;
            data = data[chunk.Length..];
        }

        return (sum2 << 16) | sum1;
    }

    /// <summary>Extracts the 10-bit CRC seed that the file header spreads over a random 64-bit value (§5.11).</summary>
    public static ulong DecodeSeed(ulong encoded)
    {
        ulong seed = 0;
        for (int bit = 5; bit < 64; bit += 6)
        {
            seed = (seed << 1) | ((encoded >> bit) & 1);
        }

        return seed;
    }

    /// <summary>
    /// Pseudo-random bytes that complete the last codeword of a sequential page. Writers derive them from
    /// the random seed in the file header and do not store them.
    /// </summary>
    public static byte[] CreateFill(ulong randomSeed)
    {
        var fill = new byte[256];
        uint value = 0;
        for (int i = 0; i < fill.Length / sizeof(uint); i++)
        {
            value = i switch
            {
                0 => ((uint)randomSeed * (uint)Multiplier) + (uint)Increment,
                1 => ((uint)(randomSeed >> 32) * (uint)Multiplier) + (uint)Increment,
                _ => (((value >> 30) ^ value) * 0x6c078965) + (uint)i,
            };
            BinaryPrimitives.WriteUInt32LittleEndian(fill.AsSpan(i * sizeof(uint)), value);
        }

        return fill;
    }

    // Whole 8-byte groups are read as four byte pairs from the last to the first. A remainder of four or
    // more bytes starts with its first two pairs swapped; anything after that is read in order.
    private static int Order(int index, int length)
    {
        int whole = length & ~7;
        if (index < whole)
        {
            return index ^ 6;
        }

        return length - whole >= 4 && index - whole < 4 ? index ^ 2 : index;
    }

    private static ulong[] CreateForwardTable()
    {
        const ulong polynomial = 0x42f0e1eba9ea3693;
        var table = new ulong[256];
        for (int n = 0; n < table.Length; n++)
        {
            ulong value = (ulong)n << 56;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value << 1) ^ (value >> 63 != 0 ? polynomial : 0);
            }

            table[n] = value;
        }

        return table;
    }

    private static ulong[] CreateReflectedTable()
    {
        const ulong polynomial = 0x95ac9329ac4bc9b5;
        var table = new ulong[256];
        for (int n = 0; n < table.Length; n++)
        {
            ulong value = (ulong)n;
            for (int bit = 0; bit < 8; bit++)
            {
                value = (value >> 1) ^ ((value & 1) != 0 ? polynomial : 0);
            }

            table[n] = value;
        }

        return table;
    }
}
