using DwgIO.Internal.Container;
using Xunit;

namespace DwgIO.Tests;

public sealed class R2007ReedSolomonTests
{
    private static R2007ReedSolomon Code(int parityBytes) =>
        parityBytes == 16 ? R2007ReedSolomon.System : R2007ReedSolomon.Data;

    private static byte[] Sample(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)((i * 7) + (i >> 8)))];

    [Theory]
    [InlineData(16)]
    [InlineData(4)]
    public void DeinterleavesCodewordsInOrder(int parityBytes)
    {
        byte[] data = Sample(3 * (255 - parityBytes));
        byte[] page = R2007FileBuilder.EncodeInterleaved(data, 3, parityBytes);

        // Neighbouring stored bytes belong to different codewords.
        Assert.Equal([data[0], data[255 - parityBytes], data[2 * (255 - parityBytes)]], page[..3]);
        Assert.Equal(data, Code(parityBytes).DecodeInterleaved(page, 3, out int repaired));
        Assert.Equal(0, repaired);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(4)]
    public void RepairsAsManyBytesPerCodewordAsTheCodeAllows(int parityBytes)
    {
        byte[] data = Sample(2 * (255 - parityBytes));
        byte[] page = R2007FileBuilder.EncodeInterleaved(data, 2, parityBytes);
        var random = new Random(parityBytes);
        for (int round = 0; round < 200; round++)
        {
            for (int errors = 1; errors <= parityBytes / 2; errors++)
            {
                byte[] damaged = [.. page];
                for (int block = 0; block < 2; block++)
                {
                    foreach (int position in Enumerable.Range(0, 255).OrderBy(_ => random.Next()).Take(errors))
                    {
                        damaged[(position * 2) + block] ^= (byte)random.Next(1, 256);
                    }
                }

                Assert.Equal(data, Code(parityBytes).DecodeInterleaved(damaged, 2, out int repaired));
                Assert.Equal(2 * errors, repaired);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(254)]
    public void RepairsTheFirstAndLastByteOfACodeword(int position)
    {
        byte[] data = Sample(239);
        byte[] page = R2007FileBuilder.EncodeInterleaved(data, 1, 16);
        page[position] ^= 0xff;

        Assert.Equal(data, R2007ReedSolomon.System.DecodeInterleaved(page, 1, out int repaired));
        Assert.Equal(1, repaired);
    }

    [Fact]
    public void RejectsMoreDamageThanTheCodeCanRepair()
    {
        byte[] page = R2007FileBuilder.EncodeInterleaved(Sample(239), 1, 16);
        for (int i = 0; i < 9; i++)
        {
            page[i * 20] ^= (byte)(i + 1);
        }

        Assert.Throws<DwgException>(() => R2007ReedSolomon.System.DecodeInterleaved(page, 1, out _));
    }

    [Fact]
    public void RepairsSequentialPagesWhoseLastCodewordIsCompletedByUnstoredFill()
    {
        byte[] data = Sample(600);
        byte[] fill = R2007Checksum.CreateFill(5);
        byte[] page = R2007FileBuilder.EncodeSequential(data, fill);
        Assert.Equal(600 + (3 * 4), page.Length);
        Assert.Equal(data, R2007ReedSolomon.Data.DecodeSequential(page, 600, fill, out int repaired));
        Assert.Equal(0, repaired);

        page[3] ^= 1; // first codeword
        page[598] ^= 2; // short last codeword
        page[611] ^= 3; // its parity
        Assert.Equal(data, R2007ReedSolomon.Data.DecodeSequential(page, 600, fill, out repaired));
        Assert.Equal(3, repaired);
    }

    [Fact]
    public void RejectsRepairsInsideTheUnstoredFill()
    {
        byte[] fill = R2007Checksum.CreateFill(5);
        byte[] page = R2007FileBuilder.EncodeSequential(Sample(100), fill);
        fill[10] ^= 1;

        Assert.Throws<DwgException>(() => R2007ReedSolomon.Data.DecodeSequential(page, 100, fill, out _));
    }

    [Fact]
    public void RejectsTruncatedPages()
    {
        var data = R2007ReedSolomon.Data;
        Assert.Throws<DwgException>(() => R2007ReedSolomon.System.DecodeInterleaved(new byte[254], 1, out _));
        Assert.Throws<DwgException>(() => data.DecodeInterleaved(new byte[255], 0, out _));
        Assert.Throws<DwgException>(() => data.DecodeSequential(new byte[255], 252, new byte[256], out _));
        Assert.Throws<DwgException>(() => data.DecodeSequential(new byte[255], 0, new byte[256], out _));
        Assert.Throws<DwgException>(() => data.DecodeSequential(new byte[255], int.MaxValue, new byte[256], out _));
    }
}
