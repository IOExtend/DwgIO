namespace DwgIO.Internal.Container;

/// <summary>Decodes the R2007 (AC1021) LZ77 stream for an already bounded destination.</summary>
internal static class R2007LzDecoder
{
    // ODA DWG specification §5.10. Each pair selects a source run within the final
    // literal block. The 2-, 3- and 16-byte runs also have an internal byte order.
    private static readonly byte[][] LiteralRuns =
    [
        [],
        [0, 1],
        [0, 2],
        [0, 3],
        [0, 4],
        [4, 1, 0, 4],
        [5, 1, 1, 4, 0, 1],
        [5, 2, 1, 4, 0, 1],
        [0, 8],
        [8, 1, 0, 8],
        [9, 1, 1, 8, 0, 1],
        [9, 2, 1, 8, 0, 1],
        [8, 4, 0, 8],
        [12, 1, 8, 4, 0, 8],
        [13, 1, 9, 4, 1, 8, 0, 1],
        [13, 2, 9, 4, 1, 8, 0, 1],
        [0, 16],
        [9, 8, 8, 1, 0, 8],
        [17, 1, 1, 16, 0, 1],
        [16, 3, 0, 16],
        [16, 4, 0, 16],
        [20, 1, 16, 4, 0, 16],
        [20, 2, 16, 4, 0, 16],
        [20, 3, 16, 4, 0, 16],
        [16, 8, 0, 16],
        [17, 8, 16, 1, 0, 16],
        [25, 1, 17, 8, 16, 1, 0, 16],
        [25, 2, 17, 8, 16, 1, 0, 16],
        [24, 4, 16, 8, 0, 16],
        [28, 1, 24, 4, 16, 8, 0, 16],
        [28, 2, 24, 4, 16, 8, 0, 16],
        [30, 1, 26, 4, 18, 8, 2, 16, 0, 2],
    ];

    public static void Decode(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (destination.IsEmpty)
        {
            if (!source.IsEmpty)
            {
                throw new DwgException("R2007 LZ data has no destination.");
            }

            return;
        }

        int src = 0;
        int dst = 0;
        int opcode = Read(source, ref src);
        int literalLength = 0;
        if ((opcode >> 4) == 2)
        {
            _ = ReadWord(source, ref src);
            literalLength = Read(source, ref src) & 7;
        }

        while (dst < destination.Length)
        {
            if (literalLength == 0)
            {
                literalLength = ReadLiteralLength(opcode, source, ref src, destination.Length - dst);
            }

            CopyLiterals(source, ref src, destination, ref dst, literalLength);
            if (dst == destination.Length)
            {
                break;
            }

            opcode = Read(source, ref src);
            while (true)
            {
                var (distance, length, tail) = ReadMatch(opcode, source, ref src);
                if (distance <= 0 || distance > dst || length <= 0 || length > destination.Length - dst)
                {
                    throw new DwgException("R2007 LZ back-reference is out of range.");
                }

                // A match is allowed to extend into bytes emitted by that same match.
                for (int i = 0; i < length; i++, dst++)
                {
                    destination[dst] = destination[dst - distance];
                }

                literalLength = tail & 7;
                if (dst == destination.Length)
                {
                    if (literalLength != 0)
                    {
                        throw new DwgException("R2007 LZ stream truncated.");
                    }

                    break;
                }

                if (literalLength != 0)
                {
                    break;
                }

                opcode = Read(source, ref src);
                if (opcode < 16)
                {
                    break;
                }

                if (opcode >= 240)
                {
                    opcode &= 15;
                }
            }
        }

        if (src != source.Length)
        {
            throw new DwgException("R2007 LZ stream has trailing data.");
        }
    }

    private static int ReadLiteralLength(int opcode, ReadOnlySpan<byte> source, ref int src, int remaining)
    {
        int length = opcode + 8;
        if (length == 23)
        {
            int extra = Read(source, ref src);
            length += extra;
            if (extra == 255)
            {
                do
                {
                    extra = ReadWord(source, ref src);
                    if (extra > remaining - length)
                    {
                        throw new DwgException("R2007 LZ literal length exceeds the destination.");
                    }

                    length += extra;
                }
                while (extra == 65535);
            }
        }

        return length;
    }

    private static (int Distance, int Length, int Tail) ReadMatch(int opcode, ReadOnlySpan<byte> source, ref int src)
    {
        int high = opcode >> 4;
        int low = opcode & 15;
        if (high <= 1)
        {
            int baseDistance = Read(source, ref src);
            int tail = Read(source, ref src);
            return high == 0
                ? (1 + baseDistance + ((tail & 0x78) << 5), 19 + low + ((tail >> 3) & 16), tail)
                : (1 + baseDistance + ((tail & 0xf8) << 5), 3 + low, tail);
        }

        if (high == 2)
        {
            int distance = ReadWord(source, ref src);
            if ((low & 8) == 0)
            {
                int tail = Read(source, ref src);
                return (distance, (low & 7) + (tail & 0xf8), tail);
            }

            int baseLength = Read(source, ref src);
            int longTail = Read(source, ref src);
            return (distance + 1, 256 + (low & 7) + (baseLength << 3) + ((longTail & 0xf8) << 8), longTail);
        }

        int suffix = Read(source, ref src);
        return (1 + low + ((suffix & 0xf8) << 1), high, suffix);
    }

    private static void CopyLiterals(ReadOnlySpan<byte> source, ref int src, Span<byte> destination, ref int dst, int length)
    {
        if (length > source.Length - src || length > destination.Length - dst)
        {
            throw new DwgException("R2007 LZ literal exceeds its buffer.");
        }

        while (length >= 32)
        {
            CopyLiteralRun(source.Slice(src + 16, 16), destination, ref dst);
            CopyLiteralRun(source.Slice(src, 16), destination, ref dst);
            src += 32;
            length -= 32;
        }

        var runs = LiteralRuns[length];
        for (int i = 0; i < runs.Length; i += 2)
        {
            CopyLiteralRun(source.Slice(src + runs[i], runs[i + 1]), destination, ref dst);
        }

        src += length;
    }

    private static void CopyLiteralRun(ReadOnlySpan<byte> run, Span<byte> destination, ref int dst)
    {
        var output = destination.Slice(dst, run.Length);
        switch (run.Length)
        {
            case 2 or 3:
                for (int i = 0; i < run.Length; i++)
                {
                    output[i] = run[^(i + 1)];
                }

                break;
            case 16:
                run[8..].CopyTo(output);
                run[..8].CopyTo(output[8..]);
                break;
            default:
                run.CopyTo(output);
                break;
        }

        dst += run.Length;
    }

    private static int Read(ReadOnlySpan<byte> source, ref int src)
    {
        if (src >= source.Length)
        {
            throw new DwgException("R2007 LZ stream truncated.");
        }

        return source[src++];
    }

    private static int ReadWord(ReadOnlySpan<byte> source, ref int src) =>
        Read(source, ref src) | (Read(source, ref src) << 8);
}
