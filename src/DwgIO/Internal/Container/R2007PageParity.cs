namespace DwgIO.Internal.Container;

/// <summary>Checks the Reed–Solomon codewords carried by AC1021 pages (ODA DWG specification §5.13).</summary>
internal static class R2007PageParity
{
    private const int CodewordBytes = 255;
    private static readonly byte[][] SystemFactors = CreateFactors(0x169, 16);
    private static readonly byte[][] DataFactors = CreateFactors(0x11d, 4);

    public static void Verify(ReadOnlySpan<byte> source, int lanes, int dataBytes)
    {
        if (lanes <= 0 || lanes > source.Length / CodewordBytes)
        {
            throw new DwgException("R2007 parity page is truncated.");
        }

        var factors = dataBytes switch
        {
            239 => SystemFactors,
            251 => DataFactors,
            _ => throw new ArgumentOutOfRangeException(nameof(dataBytes)),
        };

        // The stored codeword starts at the low-degree coefficient. Horner's
        // method runs in reverse order over each of the interleaved lanes.
        for (int lane = 0; lane < lanes; lane++)
        {
            foreach (var factor in factors)
            {
                int syndrome = 0;
                for (int i = CodewordBytes - 1; i >= 0; i--)
                {
                    syndrome = factor[syndrome] ^ source[(i * lanes) + lane];
                }

                if (syndrome != 0)
                {
                    throw new DwgException("R2007 page parity does not match.");
                }
            }
        }
    }

    private static byte[][] CreateFactors(int polynomial, int count)
    {
        var factors = new byte[count][];
        int root = 1;
        for (int r = 0; r < count; r++)
        {
            root = Multiply(root, 2, polynomial);
            var factor = new byte[256];
            for (int n = 0; n < factor.Length; n++)
            {
                factor[n] = (byte)Multiply(n, root, polynomial);
            }

            factors[r] = factor;
        }

        return factors;
    }

    private static int Multiply(int a, int b, int polynomial)
    {
        int result = 0;
        while (b != 0)
        {
            if ((b & 1) != 0)
            {
                result ^= a;
            }

            a <<= 1;
            if ((a & 256) != 0)
            {
                a ^= polynomial;
            }

            b >>= 1;
        }

        return result;
    }
}
