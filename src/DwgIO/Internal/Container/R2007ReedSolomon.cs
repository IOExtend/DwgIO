namespace DwgIO.Internal.Container;

/// <summary>
/// Checks and repairs the Reed–Solomon codewords of AC1021 pages (ODA DWG specification §5.13).
/// System pages use (255, 239) and repair up to 8 bytes per codeword; data pages use (255, 251) and
/// repair up to 2. The two codes are built over different fields.
/// </summary>
internal sealed class R2007ReedSolomon
{
    public const int CodewordBytes = 255;

    /// <summary>The code of the file header, page map and section map.</summary>
    public static readonly R2007ReedSolomon System = new(0x169, 16);

    /// <summary>The code of data section pages.</summary>
    public static readonly R2007ReedSolomon Data = new(0x11d, 4);

    private readonly int _parityBytes;
    private readonly byte[] _powers = new byte[2 * CodewordBytes];
    private readonly byte[] _logs = new byte[256];
    private readonly byte[][] _rootFactors;

    private R2007ReedSolomon(int polynomial, int parityBytes)
    {
        _parityBytes = parityBytes;
        int value = 1;
        for (int i = 0; i < CodewordBytes; i++)
        {
            _powers[i] = _powers[i + CodewordBytes] = (byte)value;
            _logs[value] = (byte)i;
            value <<= 1;
            if (value > 255)
            {
                value ^= polynomial;
            }
        }

        // The generator's roots are the consecutive powers 1..parityBytes of the field generator.
        _rootFactors = new byte[parityBytes][];
        for (int r = 0; r < parityBytes; r++)
        {
            var factor = new byte[256];
            for (int n = 0; n < factor.Length; n++)
            {
                factor[n] = Multiply((byte)n, _powers[r + 1]);
            }

            _rootFactors[r] = factor;
        }
    }

    /// <summary>Data bytes of one codeword.</summary>
    public int DataBytes => CodewordBytes - _parityBytes;

    /// <summary>
    /// Decodes a page whose codewords are interleaved byte by byte: byte <c>i</c> of codeword <c>b</c>
    /// is stored at <c>i * blocks + b</c>. Returns the data bytes of all codewords in order.
    /// </summary>
    public byte[] DecodeInterleaved(ReadOnlySpan<byte> source, int blocks, out int repairedBytes)
    {
        if (blocks <= 0 || blocks > source.Length / CodewordBytes)
        {
            throw new DwgException("R2007 interleaved page is truncated.");
        }

        repairedBytes = 0;
        var result = new byte[blocks * DataBytes];
        Span<byte> codeword = stackalloc byte[CodewordBytes];
        for (int block = 0; block < blocks; block++)
        {
            for (int i = 0; i < CodewordBytes; i++)
            {
                codeword[i] = source[(i * blocks) + block];
            }

            repairedBytes += Repair(codeword, DataBytes);
            codeword[..DataBytes].CopyTo(result.AsSpan(block * DataBytes));
        }

        return result;
    }

    /// <summary>
    /// Decodes a page that stores its <paramref name="dataLength"/> data bytes in order, followed by the
    /// parity bytes of each codeword. A short last codeword is completed with <paramref name="fill"/>,
    /// which the page does not store.
    /// </summary>
    public byte[] DecodeSequential(ReadOnlySpan<byte> source, int dataLength, ReadOnlySpan<byte> fill, out int repairedBytes)
    {
        long blocks = ((long)dataLength + DataBytes - 1) / DataBytes;
        if (dataLength <= 0 || dataLength + (blocks * _parityBytes) > source.Length)
        {
            throw new DwgException("R2007 sequential page is truncated.");
        }

        repairedBytes = 0;
        var result = source[..dataLength].ToArray();
        Span<byte> codeword = stackalloc byte[CodewordBytes];
        for (int block = 0; block < blocks; block++)
        {
            int start = block * DataBytes;
            int stored = Math.Min(DataBytes, dataLength - start);
            result.AsSpan(start, stored).CopyTo(codeword);
            fill[..(DataBytes - stored)].CopyTo(codeword[stored..]);
            source.Slice(dataLength + (block * _parityBytes), _parityBytes).CopyTo(codeword[DataBytes..]);
            repairedBytes += Repair(codeword, stored);
            codeword[..stored].CopyTo(result.AsSpan(start));
        }

        return result;
    }

    /// <summary>
    /// Repairs one codeword in place and returns the number of changed bytes. Bytes from
    /// <paramref name="storedData"/> up to the parity are not in the file, so they cannot be damaged.
    /// </summary>
    internal int Repair(Span<byte> codeword, int storedData)
    {
        Span<byte> syndromes = stackalloc byte[_parityBytes];
        if (ReadSyndromes(codeword, syndromes))
        {
            return 0;
        }

        Span<byte> locator = stackalloc byte[_parityBytes + 1];
        int errors = FindLocator(syndromes, locator);
        if (errors > _parityBytes / 2)
        {
            throw Unrepairable();
        }

        // Evaluator = syndromes * locator, reduced to the number of syndromes.
        Span<byte> evaluator = stackalloc byte[_parityBytes];
        for (int i = 0; i < _parityBytes; i++)
        {
            for (int j = 0; j <= Math.Min(i, errors); j++)
            {
                evaluator[i] ^= Multiply(locator[j], syndromes[i - j]);
            }
        }

        int found = 0;
        for (int position = 0; position < CodewordBytes; position++)
        {
            int inverse = (CodewordBytes - position) % CodewordBytes;
            if (Evaluate(locator[..(errors + 1)], inverse) != 0)
            {
                continue;
            }

            // Only odd powers survive differentiation in a field of characteristic 2.
            byte derivative = 0;
            for (int i = 1; i <= errors; i += 2)
            {
                derivative ^= Multiply(locator[i], _powers[(inverse * (i - 1)) % CodewordBytes]);
            }

            if (derivative == 0 || (position >= storedData && position < DataBytes))
            {
                throw Unrepairable();
            }

            codeword[position] ^= Divide(Evaluate(evaluator, inverse), derivative);
            found++;
        }

        if (found != errors || !ReadSyndromes(codeword, syndromes))
        {
            throw Unrepairable();
        }

        return found;
    }

    private static DwgException Unrepairable() =>
        new("R2007 page parity does not match and the damage is too large to repair.");

    // The first stored byte is the lowest-degree coefficient, so Horner's method runs backwards.
    private bool ReadSyndromes(ReadOnlySpan<byte> codeword, Span<byte> syndromes)
    {
        int any = 0;
        for (int r = 0; r < syndromes.Length; r++)
        {
            var factor = _rootFactors[r];
            byte sum = 0;
            for (int i = CodewordBytes - 1; i >= 0; i--)
            {
                sum = (byte)(factor[sum] ^ codeword[i]);
            }

            syndromes[r] = sum;
            any |= sum;
        }

        return any == 0;
    }

    // Berlekamp–Massey: the shortest recurrence that generates the syndromes. Returns its length.
    private int FindLocator(ReadOnlySpan<byte> syndromes, Span<byte> locator)
    {
        Span<byte> previous = stackalloc byte[locator.Length];
        Span<byte> saved = stackalloc byte[locator.Length];
        locator.Clear();
        locator[0] = previous[0] = 1;
        int length = 0;
        int shift = 1;
        byte previousDiscrepancy = 1;
        for (int n = 0; n < syndromes.Length; n++)
        {
            byte discrepancy = syndromes[n];
            for (int i = 1; i <= length; i++)
            {
                discrepancy ^= Multiply(locator[i], syndromes[n - i]);
            }

            if (discrepancy == 0)
            {
                shift++;
                continue;
            }

            locator.CopyTo(saved);
            byte scale = Divide(discrepancy, previousDiscrepancy);
            for (int i = shift; i < locator.Length; i++)
            {
                locator[i] ^= Multiply(scale, previous[i - shift]);
            }

            if (2 * length > n)
            {
                shift++;
                continue;
            }

            length = n + 1 - length;
            saved.CopyTo(previous);
            previousDiscrepancy = discrepancy;
            shift = 1;
        }

        return length;
    }

    private byte Evaluate(ReadOnlySpan<byte> coefficients, int logarithm)
    {
        byte sum = 0;
        for (int i = coefficients.Length - 1; i >= 0; i--)
        {
            sum = (byte)(Multiply(sum, _powers[logarithm]) ^ coefficients[i]);
        }

        return sum;
    }

    private byte Multiply(byte a, byte b) =>
        a == 0 || b == 0 ? (byte)0 : _powers[_logs[a] + _logs[b]];

    private byte Divide(byte a, byte b) =>
        a == 0 ? (byte)0 : _powers[_logs[a] + CodewordBytes - _logs[b]];
}
