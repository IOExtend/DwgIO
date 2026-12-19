using System.IO.Compression;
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
                bytes[0x480] ^= 1;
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
}
