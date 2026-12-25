using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DwgIO.Cli;
using Xunit;

namespace DwgIO.Tests;

public sealed class R2007RawSectionTests
{
    // Original synthetic envelope: plain system maps, one raw AcDb:Test page, no DWG entities.
    // From 0x480, the 256-byte pages hold payload, section map and page map, respectively.
    // Codewords generated separately by solving the parity equations over GF(256).
    private const string GzipFixture =
        "H4sIAAAAAAACA3N0NjQwMmQYlICRBLUfGBj+MTD8x0C4QAMDAzut3EImYKKGIQYkijMzjCzQQ6VIwWrOqnwG7hsMUqYMNg8Y/P4xlJsxvNFjyLzN"
        + "MFeUoUKA4Vo2g54aQ0k1w4IQBu0fDD+iGUYBQ15+iUJ6an5uaklR5Qjz+q9lU3kZeKAcHhyKRND4LGjlkSNDMoMLQxKDFUMIQypDMUMJlkKLE"
        + "c0OnoHzc4PjndpGJ47XF5f4BeX/7knCcCOMwYTGHybllEH9nxNfRSpcz2zbdLPx+MtPDADaRqP2gAcAAA==";

    [Fact]
    public void Extract_ReadsRawBytesWithoutEnablingNormalOpen()
    {
        WithFixture((source, target) =>
        {
            Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(source));
            var missingClassTable = Assert.Throws<DwgException>(() => DwgDocument.ReadClassTable(source));
            Assert.Contains("AcDb:Classes", missingClassTable.Message, StringComparison.Ordinal);
            Assert.Equal("not geometry"u8.ToArray(), DwgDocument.ReadRawSection(source, "AcDb:Test"));
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.Ok, Program.Run(["extract", source, "AcDb:Test", target], output, error));
            Assert.Empty(error.ToString());
            Assert.Equal("not geometry"u8.ToArray(), File.ReadAllBytes(target));
        });
    }

    [Theory]
    [InlineData("AcDb:Absent", false, "not found")]
    [InlineData("AcDb:Test", true, "parity")]
    public void Extract_DoesNotReplaceOutputWhenSectionReadFails(string section, bool damaged, string reason)
    {
        WithFixture((source, target) =>
        {
            if (damaged)
            {
                var bytes = File.ReadAllBytes(source);
                bytes.AsSpan(0x480, 100).Fill(0xa5); // more than the parity can repair
                File.WriteAllBytes(source, bytes);
            }

            File.WriteAllText(target, "existing");
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.ParseError, Program.Run(["extract", source, section, target], output, error));
            Assert.Contains(reason, error.ToString(), StringComparison.Ordinal);
            Assert.Equal("existing", File.ReadAllText(target));
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(272)]
    public void Extract_ReadsStoredHeaderRegardlessOfSecondaryLengthWord(int length2)
    {
        WithFixture((source, target) =>
        {
            var bytes = File.ReadAllBytes(source);
            RewriteSystemPage(bytes, 0x80, 3, data =>
            {
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(24), -272);
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(28), length2);
            });
            File.WriteAllBytes(source, bytes);

            Assert.Equal("not geometry"u8.ToArray(), DwgDocument.ReadRawSection(source, "AcDb:Test"));
        });
    }

    [Fact]
    public void Extract_RejectsPageMapEntryThatDoesNotCoverTheStoredPage()
    {
        WithFixture((source, target) =>
        {
            var bytes = File.ReadAllBytes(source);
            RewriteSystemPage(bytes, 1664, 1, data => BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32), 224));
            File.WriteAllBytes(source, bytes);

            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadRawSection(source, "AcDb:Test"));
            Assert.Contains("page map", error.Message, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("AcDb:Test", false)]
    [InlineData("AcDb:Test", true)]
    [InlineData("AcDb:TestX", false)]
    [InlineData("AcDb:TestX", true)]
    public void Extract_ReadsSectionNameAfterTerminatorInByteOrCharacterCountLayout(string name, bool characterCount)
    {
        WithFixture((source, target) =>
        {
            var bytes = File.ReadAllBytes(source);
            RewriteSectionName(bytes, name, characterCount);
            File.WriteAllBytes(source, bytes);

            Assert.Equal("not geometry"u8.ToArray(), DwgDocument.ReadRawSection(source, name));
        });
    }

    [Fact]
    public void Extract_RejectsNamedPageMapEntryThatDoesNotCoverTheStoredPage()
    {
        WithFixture((source, target) =>
        {
            var bytes = File.ReadAllBytes(source);
            RewriteHeaderU64(bytes, 0x40, 3);
            RewriteSystemPage(bytes, 0x680, 1, data => BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32), 224));
            File.WriteAllBytes(source, bytes);

            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadRawSection(source, "AcDb:Test"));
            Assert.Contains("page map", error.Message, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public void Extract_RejectsPageMapIdThatDoesNotIdentifyTheStoredPage(long pageMapId)
    {
        WithFixture((source, target) =>
        {
            var bytes = File.ReadAllBytes(source);
            RewriteHeaderU64(bytes, 0x40, (ulong)pageMapId);
            File.WriteAllBytes(source, bytes);

            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadRawSection(source, "AcDb:Test"));
            Assert.Contains("page map", error.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Extract_ReadsWhenPageMapIdMatchesTheStoredPage()
    {
        WithFixture((source, target) =>
        {
            var bytes = File.ReadAllBytes(source);
            RewriteHeaderU64(bytes, 0x40, 3);
            File.WriteAllBytes(source, bytes);

            Assert.Equal("not geometry"u8.ToArray(), DwgDocument.ReadRawSection(source, "AcDb:Test"));
        });
    }

    private static void WithFixture(Action<string, string> test)
    {
        var folder = Directory.CreateTempSubdirectory("dwg-r2007-");
        try
        {
            string source = Path.Combine(folder.FullName, "input.dwg");
            using (var input = new MemoryStream(Convert.FromBase64String(GzipFixture)))
            using (var gzip = new GZipStream(input, CompressionMode.Decompress))
            using (var file = File.Create(source))
            {
                gzip.CopyTo(file);
            }

            test(source, Path.Combine(folder.FullName, "section.bin"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private const int SystemDataBytes = 239;
    private const int SystemParityBytes = 16;
    private const int SystemPolynomial = 0x169;

    private static void RewriteHeaderU64(byte[] file, int offset, ulong value) =>
        RewriteSystemPage(file, 0x80, 3, data =>
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32 + offset), value));

    // Rewrites the section map to a name in the documented character-count layout or the
    // observed byte-count layout, keeping the page reference immediately after the terminator.
    private static void RewriteSectionName(byte[] file, string name, bool characterCount)
    {
        var reference = file.AsSpan(0x580 + 84, 56).ToArray();
        int nameBytes = (name.Length * 2) + 2;
        int mapSize = 64 + nameBytes + 56;
        RewriteSystemPage(file, 0x80, 3, data =>
        {
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32 + 0xb0), (ulong)mapSize);
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32 + 0xc8), (ulong)mapSize);
        });
        RewriteSystemPage(file, 0x580, 1, data =>
        {
            Array.Clear(data, 64, SystemDataBytes - 64);
            Encoding.Unicode.GetBytes(name).CopyTo(data, 64);
            reference.CopyTo(data, 64 + nameBytes);
            ulong length = characterCount ? (ulong)name.Length : (ulong)nameBytes;
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32), length);
        });
    }

    // Rebuilds the interleaved system codewords after changing the unstripped page data.
    private static void RewriteSystemPage(byte[] file, int offset, int lanes, Action<byte[]> mutate)
    {
        var data = new byte[lanes * SystemDataBytes];
        for (int lane = 0; lane < lanes; lane++)
        {
            for (int i = 0; i < SystemDataBytes; i++)
            {
                data[(lane * SystemDataBytes) + i] = file[offset + (i * lanes) + lane];
            }
        }

        mutate(data);

        var parity = new byte[SystemParityBytes];
        for (int lane = 0; lane < lanes; lane++)
        {
            ComputeSystemParity(data.AsSpan(lane * SystemDataBytes, SystemDataBytes), parity);
            for (int i = 0; i < SystemDataBytes; i++)
            {
                file[offset + (i * lanes) + lane] = data[(lane * SystemDataBytes) + i];
            }

            for (int i = 0; i < parity.Length; i++)
            {
                file[offset + ((SystemDataBytes + i) * lanes) + lane] = parity[i];
            }
        }
    }

    // Solves the parity equations of a system codeword over GF(256).
    private static void ComputeSystemParity(ReadOnlySpan<byte> data, Span<byte> parity)
    {
        var equations = new byte[SystemParityBytes][];
        for (int r = 0; r < SystemParityBytes; r++)
        {
            var row = new byte[SystemParityBytes + 1];
            equations[r] = row;
            byte root = Power(2, r + 1);
            byte coefficient = Power(root, SystemDataBytes);
            byte term = 1;
            for (int i = 0; i < data.Length; i++)
            {
                row[SystemParityBytes] ^= Multiply(data[i], term);
                term = Multiply(term, root);
            }

            for (int j = 0; j < SystemParityBytes; j++)
            {
                row[j] = coefficient;
                coefficient = Multiply(coefficient, root);
            }
        }

        for (int column = 0; column < SystemParityBytes; column++)
        {
            int pivot = column;
            while (equations[pivot][column] == 0)
            {
                pivot++;
            }

            if (pivot != column)
            {
                (equations[column], equations[pivot]) = (equations[pivot], equations[column]);
            }

            var current = equations[column];
            byte scale = Power(current[column], 254);
            for (int k = column; k <= SystemParityBytes; k++)
            {
                current[k] = Multiply(current[k], scale);
            }

            for (int r = 0; r < SystemParityBytes; r++)
            {
                if (r == column)
                {
                    continue;
                }

                var target = equations[r];
                byte factor = target[column];
                if (factor == 0)
                {
                    continue;
                }

                for (int k = column; k <= SystemParityBytes; k++)
                {
                    target[k] ^= Multiply(factor, current[k]);
                }
            }
        }

        for (int i = 0; i < SystemParityBytes; i++)
        {
            parity[i] = equations[i][SystemParityBytes];
        }
    }

    private static byte Multiply(byte value, byte factor)
    {
        int result = 0;
        int left = value;
        int right = factor;
        while (right != 0)
        {
            if ((right & 1) != 0)
            {
                result ^= left;
            }

            left <<= 1;
            if ((left & 256) != 0)
            {
                left ^= SystemPolynomial;
            }

            right >>= 1;
        }

        return (byte)result;
    }

    private static byte Power(byte value, int exponent)
    {
        byte result = 1;
        while (exponent > 0)
        {
            if ((exponent & 1) != 0)
            {
                result = Multiply(result, value);
            }

            value = Multiply(value, value);
            exponent >>= 1;
        }

        return result;
    }
}
