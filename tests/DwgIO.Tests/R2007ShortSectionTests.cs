using Xunit;
using Page = DwgIO.Tests.R2007FileBuilder.Page;
using Section = DwgIO.Tests.R2007FileBuilder.Section;

namespace DwgIO.Tests;

public sealed class R2007ShortSectionTests
{
    private static readonly byte[] ClassStartSentinel =
        [0x8D, 0xA1, 0xC4, 0xB8, 0xC4, 0xA9, 0xF8, 0xC5, 0xC0, 0xDC, 0xF4, 0x5F, 0xE7, 0xCF, 0xB6, 0x8A];

    private static readonly byte[] HeaderStartSentinel =
        [0xCF, 0x7B, 0x1F, 0x23, 0xFD, 0xDE, 0x38, 0xA9, 0x5F, 0x7C, 0x68, 0xB8, 0x4E, 0x6D, 0x33, 0x5F];

    [Fact]
    public void ShortStoredClassPageIsAParseError()
    {
        byte[] file = FileWithShortSection("AcDb:Classes", ClassStartSentinel);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadClassTable(path));
            Assert.Contains("AcDb:Classes", error.Message, StringComparison.Ordinal);
            Assert.Contains("stored pages cover 16 of 64 declared bytes", error.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ShortStoredHeaderPageIsAParseError()
    {
        byte[] file = FileWithShortSection("AcDb:Header", HeaderStartSentinel);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadStoredHeaderVariables(path));
            Assert.Contains("AcDb:Header", error.Message, StringComparison.Ordinal);
            Assert.Contains("too short (16 bytes)", error.Message, StringComparison.Ordinal);
        });
    }

    // The section declares 64 bytes but its only page stores the 16-byte start sentinel;
    // the container fills the remaining declared bytes with zeroes.
    private static byte[] FileWithShortSection(string name, byte[] stored) =>
        new R2007FileBuilder()
            .Add(new Section(name, 64, R2007FileBuilder.InterleavedEncoding, new Page(0, stored)))
            .Build();
}
