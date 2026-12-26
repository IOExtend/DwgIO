using System.Buffers.Binary;
using DwgIO.Internal.Container;
using Xunit;
using Page = DwgIO.Tests.R2007FileBuilder.Page;
using Section = DwgIO.Tests.R2007FileBuilder.Section;

namespace DwgIO.Tests;

public sealed class R2007ContainerTests
{
    private const long MaxSection = 1 << 20;
    private const long MaxTotal = 1 << 22;
    private const int Interleaved = R2007FileBuilder.InterleavedEncoding;
    private const int Sequential = R2007FileBuilder.SequentialEncoding;

    // Two literals and a match of 248 bytes at distance 2.
    private static readonly byte[] CompressedPairs = [0x20, 0, 0, 2, (byte)'B', (byte)'A', 0x20, 2, 0, 0xf8];
    private static readonly byte[] Pairs = [.. Enumerable.Range(0, 250).Select(i => (byte)(i % 2 == 0 ? 'A' : 'B'))];

    private static byte[] Sample(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)((i * 11) + (i >> 8)))];

    private static R2007FileBuilder StandardFile(R2007FileBuilder? builder = null) => (builder ?? new R2007FileBuilder())
        .Add(new Section("AcDb:Pages", 250 + 100 + 700, Interleaved,
            new Page(350, Sample(700)),
            new Page(0, CompressedPairs, Pairs)))
        .Add(new Section("AcDb:Plain", 600, Sequential, new Page(0, Sample(600))))
        .Add(new Section("", 0, Interleaved));

    private static byte[] StandardPages => [.. Pairs, .. new byte[100], .. Sample(700)];

    private static R2007Container Parse(byte[] file, bool verify = false, List<string>? diagnostics = null) =>
        R2007Container.Parse(new MemoryByteSource(file), MaxSection, MaxTotal, verify, diagnostics is null ? null : diagnostics.Add);

    [Fact]
    public void ReturnsNamedSectionsThroughTheSharedCatalog()
    {
        var builder = StandardFile();
        byte[] file = builder.Build();
        var diagnostics = new List<string>();
        var container = Parse(file, verify: true, diagnostics);

        Assert.Equal(5, container.PageCount);
        Assert.Equal(["AcDb:Pages", "AcDb:Plain", ""], container.SectionMap.Sections.Select(s => s.Name));
        var pages = container.SectionMap.FindByName("AcDb:Pages")!;
        Assert.Equal(1050UL, pages.Size);
        Assert.Equal(2u, pages.PageCount);
        Assert.Equal(0xf800u, pages.MaxPageSize);
        Assert.Equal(2u, pages.Compression);
        Assert.Equal([350UL, 0UL], pages.Pages.Select(p => p.StartOffset));
        Assert.Equal([700u, (uint)CompressedPairs.Length], pages.Pages.Select(p => p.DataSize));
        var plain = container.SectionMap.FindByName("AcDb:Plain")!;
        Assert.Equal(1u, plain.Compression);

        // The writer leaves out pages of zeroes; the gap between the two stored pages is one.
        var layout = new List<SectionPageLayout>();
        Assert.Equal(StandardPages, container.ReadSection(new MemoryByteSource(file), pages, verifyChecksums: true, diagnostics.Add, layout));
        Assert.Equal(
            [new(0, 250, builder.Placement[3].Offset, false), new(350, 700, builder.Placement[2].Offset, false)], layout);

        layout.Clear();
        Assert.Equal(Sample(600), container.ReadSection(new MemoryByteSource(file), plain, verifyChecksums: true, diagnostics.Add, layout));
        Assert.Equal([new(0, 600, builder.Placement[4].Offset, true)], layout);
        Assert.Empty(container.ReadSection(new MemoryByteSource(file), container.SectionMap.Sections[2]));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AppliesTheStoredCrcSeeds()
    {
        byte[] file = StandardFile(new R2007FileBuilder
        {
            DataSeed = 0x123456789abcdef0,
            PageMapSeed = 0x2c7,
            SectionMapSeed = 0x139,
        }).Build();
        var diagnostics = new List<string>();
        var container = Parse(file, verify: true, diagnostics);

        foreach (var (name, expected) in new[] { ("AcDb:Pages", StandardPages), ("AcDb:Plain", Sample(600)) })
        {
            var entry = container.SectionMap.FindByName(name)!;
            Assert.Equal(expected, container.ReadSection(new MemoryByteSource(file), entry, verifyChecksums: true, diagnostics.Add));
        }

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(-1, 8, "file header")]
    [InlineData(0, 8, "page map")]
    [InlineData(1, 8, "section map")]
    [InlineData(2, 2, "AcDb:Pages")]
    [InlineData(3, 2, "AcDb:Pages")]
    [InlineData(4, 2, "AcDb:Plain")]
    public void RepairsAndReportsDamage(int page, int bytes, string place)
    {
        var builder = StandardFile();
        byte[] file = builder.Build();
        int offset = page < 0 ? R2007FileBuilder.HeaderOffset : builder.Placement[page].Offset;
        for (int i = 0; i < bytes; i++)
        {
            file[offset + (i * 24)] ^= 0x55;
        }

        var diagnostics = new List<string>();
        var container = Parse(file, diagnostics: diagnostics);
        Assert.Equal(StandardPages, container.ReadSection(new MemoryByteSource(file), container.SectionMap.FindByName("AcDb:Pages")!, reportDiagnostic: diagnostics.Add));
        Assert.Equal(Sample(600), container.ReadSection(new MemoryByteSource(file), container.SectionMap.FindByName("AcDb:Plain")!, reportDiagnostic: diagnostics.Add));

        string message = Assert.Single(diagnostics);
        Assert.Contains(place, message, StringComparison.Ordinal);
        Assert.Contains($"repaired {bytes} damaged byte(s)", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RejectsDamageBeyondRepair(int page)
    {
        var builder = StandardFile();
        byte[] file = builder.Build();
        int offset = page < 0 ? R2007FileBuilder.HeaderOffset : builder.Placement[page].Offset;
        file.AsSpan(offset, 200).Fill(0xa5);

        Assert.Throws<DwgException>(() =>
        {
            var container = Parse(file);
            container.ReadSection(new MemoryByteSource(file), "AcDb:Pages");
            container.ReadSection(new MemoryByteSource(file), "AcDb:Plain");
        });
    }

    [Theory]
    [InlineData(Interleaved, true)]
    [InlineData(Interleaved, false)]
    [InlineData(Sequential, true)]
    public void ComparesStoredChecksumsOnRequestAndAfterRepair(int encoding, bool wrongCrc)
    {
        var page = new Page(0, Sample(300));
        page = wrongCrc ? page with { Crc = 1 } : page with { Checksum = 1 };
        var builder = new R2007FileBuilder().Add(new Section("AcDb:Test", 300, (ulong)encoding, page));
        byte[] file = builder.Build();
        var container = Parse(file);
        var entry = container.SectionMap.FindByName("AcDb:Test")!;

        Assert.Equal(Sample(300), container.ReadSection(new MemoryByteSource(file), entry));
        Assert.Throws<DwgException>(() => container.ReadSection(new MemoryByteSource(file), entry, verifyChecksums: true));

        file[builder.Placement[2].Offset] ^= 1;
        Assert.Throws<DwgException>(() => container.ReadSection(new MemoryByteSource(file), entry));
    }

    [Theory]
    [InlineData(0x10, "page map")]
    [InlineData(0x80, "page map")]
    [InlineData(0xd0, "section map")]
    [InlineData(0xa8, "section map")]
    public void ReportsMapCrcMismatchAndRejectsItWhenVerifying(int field, string place)
    {
        byte[] file = Edited(field, 1).Build();
        var diagnostics = new List<string>();

        Assert.Equal(StandardPages, Parse(file, diagnostics: diagnostics).ReadSection(new MemoryByteSource(file), "AcDb:Pages"));
        Assert.Contains(place, Assert.Single(diagnostics), StringComparison.Ordinal);
        Assert.Throws<DwgException>(() => Parse(file, verify: true));
    }

    [Theory]
    [InlineData(-1, 0, "file header")]
    [InlineData(0, 0x10, "page map")]
    [InlineData(0, 0x80, "page map")]
    [InlineData(1, 0xd0, "section map")]
    [InlineData(1, 0xa8, "section map")]
    public void RejectsARepairOfTheHeaderOrAMapThatTheCrcDoesNotConfirm(int page, int crcField, string place)
    {
        var builder = page < 0 ? StandardFile(new R2007FileBuilder { HeaderCrc = 1 }) : Edited(crcField, 1);
        byte[] file = builder.Build();
        var diagnostics = new List<string>();
        Parse(file, diagnostics: diagnostics);
        Assert.Contains(place, Assert.Single(diagnostics), StringComparison.Ordinal);

        file[page < 0 ? R2007FileBuilder.HeaderOffset : builder.Placement[page].Offset] ^= 0x55;

        var error = Assert.Throws<DwgException>(() => Parse(file));
        Assert.Contains($"{place} failed CRC verification", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x08, 1UL)] // file size
    [InlineData(0x18, 0UL)] // page map repeat count
    [InlineData(0x18, ulong.MaxValue)]
    [InlineData(0x38, 0x7fffffffffffffff)] // page map offset
    [InlineData(0x38, 0x20UL)]
    [InlineData(0x40, 99UL)] // page map id
    [InlineData(0x40, ulong.MaxValue)]
    [InlineData(0x50, ulong.MaxValue)] // page map stored size
    [InlineData(0x50, 0UL)]
    [InlineData(0x58, ulong.MaxValue)] // page map size
    [InlineData(0x60, 1UL)] // page count
    [InlineData(0xb0, ulong.MaxValue)] // section map stored size
    [InlineData(0xb0, 0UL)]
    [InlineData(0xc0, 99UL)] // section map id
    [InlineData(0xc0, 0x100000002UL)]
    [InlineData(0xc8, ulong.MaxValue)] // section map size
    [InlineData(0xc8, 0x7fffffffUL)]
    [InlineData(0xd8, ulong.MaxValue)] // section map repeat count
    public void RejectsInvalidHeaderFields(int field, ulong value)
    {
        byte[] file = Edited(field, value).Build();

        Assert.Throws<DwgException>(() => Parse(file));
    }

    [Theory]
    [InlineData(ulong.MaxValue, 0UL, 300UL, 300UL)] // section size
    [InlineData(1UL << 40, 0UL, 300UL, 300UL)]
    [InlineData((1UL << 20) + 300, 1UL << 20, 300UL, 300UL)] // valid, but above the section limit
    [InlineData(299UL, 0UL, 300UL, 300UL)]
    [InlineData(300UL, 1UL, 300UL, 300UL)] // page offset
    [InlineData(300UL, ulong.MaxValue, 300UL, 300UL)]
    [InlineData(300UL, 0UL, ulong.MaxValue, 300UL)] // page size
    [InlineData(300UL, 0UL, 300UL, ulong.MaxValue)] // stored page size
    [InlineData(300UL, 0UL, 300UL, 0UL)]
    [InlineData(500000UL, 0UL, 500000UL, 500000UL)] // longer than its storage
    public void RejectsInvalidSectionSizesAndOffsets(ulong size, ulong offset, ulong pageSize, ulong storedSize)
    {
        foreach (int encoding in new[] { Interleaved, Sequential })
        {
            byte[] file = new R2007FileBuilder()
                .Add(new Section("AcDb:Test", size, (ulong)encoding,
                    new Page(offset, Sample(300)) { DeclaredSize = pageSize, DeclaredStoredSize = storedSize }))
                .Build();

            Assert.Throws<DwgException>(() => Parse(file).ReadSection(new MemoryByteSource(file), "AcDb:Test"));
        }
    }

    [Theory]
    [InlineData(0UL, false)]
    [InlineData(1UL, true)]
    public void LimitsTheBytesOfAllSectionsThatNoPageCovers(ulong excess, bool rejected)
    {
        const ulong half = 8 * 1024 * 1024;

        // The second section has a gap before, between and after its pages.
        byte[] file = new R2007FileBuilder()
            .Add(new Section("AcDb:Empty", half, Interleaved))
            .Add(new Section("AcDb:Gaps", half + 500 + excess, Interleaved, new Page(5000, Sample(200)), new Page(1000, Sample(300))))
            .Build();

        if (rejected)
        {
            var error = Assert.Throws<DwgException>(() => Parse(file));
            Assert.Contains("no stored page covers", error.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(2, Parse(file).SectionMap.Sections.Count);
        }
    }

    [Theory]
    [InlineData(0UL, false)]
    [InlineData(1UL, true)]
    public void LimitsTheDeclaredBytesOfAllSectionsByTheFileLength(ulong excess, bool rejected)
    {
        // The fields have a fixed width, so the declared sizes do not change the file length.
        ulong limit = (16 * 1024 * 1024) + (64 * (ulong)Declaring(0, 0).Length);
        byte[] file = Declaring(limit / 2, limit - (limit / 2) + excess);

        if (rejected)
        {
            var error = Assert.Throws<DwgException>(() => Parse(file));
            Assert.Contains("the limit for a file of", error.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(2, Parse(file).SectionMap.Sections.Count);
        }
    }

    [Fact]
    public void RejectsDeclaredSizesWhoseSumOverflows()
    {
        byte[] file = Declaring(1000, ulong.MaxValue - 500);

        var error = Assert.Throws<DwgException>(() => Parse(file));
        Assert.Contains("the limit for a file of", error.Message, StringComparison.Ordinal);
    }

    // Two sections, each covered by one page that declares all of it.
    private static byte[] Declaring(ulong first, ulong second) => new R2007FileBuilder()
        .Add(new Section("AcDb:First", first, Interleaved, new Page(0, Sample(100)) { DeclaredSize = first }))
        .Add(new Section("AcDb:Second", second, Interleaved, new Page(0, Sample(100)) { DeclaredSize = second }))
        .Build();

    [Fact]
    public void LimitsTheNumberOfSections()
    {
        var builder = new R2007FileBuilder();
        for (int i = 0; i < 1024; i++)
        {
            builder.Add(new Section($"S{i}", 0, Interleaved));
        }

        Assert.Equal(1024, Parse(builder.Build()).SectionMap.Sections.Count);

        byte[] file = builder.Add(new Section("Last", 0, Interleaved)).Build();
        var error = Assert.Throws<DwgException>(() => Parse(file));
        Assert.Contains("more than 1024 sections", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsASecondUnnamedSection()
    {
        byte[] file = StandardFile().Add(new Section("", 0, Interleaved)).Build();

        var error = Assert.Throws<DwgException>(() => Parse(file));
        Assert.Contains("unnamed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsOverlappingPagesEncryptionAndUnknownEncoding()
    {
        byte[] file = new R2007FileBuilder()
            .Add(new Section("AcDb:Overlap", 20, Interleaved, new Page(0, Sample(10)), new Page(9, Sample(11))))
            .Add(new Section("AcDb:Encrypted", 10, Interleaved, new Page(0, Sample(10))) { Encryption = 1 })
            .Add(new Section("AcDb:Encoding", 10, 2, new Page(0, Sample(10))))
            .Build();
        var container = Parse(file);

        Assert.Equal(1u, container.SectionMap.FindByName("AcDb:Encrypted")!.Encryption);
        foreach (var entry in container.SectionMap.Sections)
        {
            Assert.Throws<DwgException>(() => container.ReadSection(new MemoryByteSource(file), entry));
        }
    }

    [Fact]
    public void LimitsTheTotalDecompressedSize()
    {
        byte[] file = StandardFile().Build();
        var container = R2007Container.Parse(new MemoryByteSource(file), MaxSection, 2500);

        container.ReadSection(new MemoryByteSource(file), "AcDb:Pages");
        Assert.Throws<DwgException>(() => container.ReadSection(new MemoryByteSource(file), "AcDb:Pages"));
    }

    [Fact]
    public void RejectsATruncatedFileAtAnyLength()
    {
        byte[] file = StandardFile().Build();
        for (int length = 0; length < file.Length; length += 13)
        {
            Assert.Throws<DwgException>(() => Parse(file[..length]));
        }
    }

    [Fact]
    public void RandomDamageGivesTheRightBytesOrAControlledError()
    {
        byte[] original = StandardFile().Build();
        var random = new Random(2007);
        for (int round = 0; round < 2000; round++)
        {
            byte[] file = [.. original];
            for (int i = random.Next(1, 200); i > 0; i--)
            {
                file[random.Next(R2007FileBuilder.HeaderOffset, file.Length)] = (byte)random.Next(256);
            }

            try
            {
                var container = Parse(file);
                Assert.Equal(StandardPages, container.ReadSection(new MemoryByteSource(file), "AcDb:Pages"));
                Assert.Equal(Sample(600), container.ReadSection(new MemoryByteSource(file), "AcDb:Plain"));
            }
            catch (DwgException)
            {
                // The damage is too large to repair.
            }
        }
    }

    [Fact]
    public void PageMapPlacesPagesOneAfterAnotherAndMarksFreePages()
    {
        var map = R2007Container.ReadPageMap(PageMapBytes((0x400, 7), (0x20, -3), (0x100, 2)), 0x480 + 0x520, 3);

        Assert.Equal(3, map.Count);
        Assert.Equal((0x480UL, 0x400u), (map.Find(7)!.FileOffset, map.Find(7)!.Size));
        Assert.Equal(0x8a0UL, map.Find(2)!.FileOffset);
        Assert.True(map.Entries[1].IsGap);
        Assert.Null(map.Find(3));
    }

    [Fact]
    public void PageMapRejectsInvalidRows()
    {
        const int fileSize = 0x1000;
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(PageMapBytes((0x20, 1), (0x20, 1)), fileSize, 2));
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(PageMapBytes((0, 1)), fileSize, 1));
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(PageMapBytes((-1, 1)), fileSize, 1));
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(PageMapBytes((0x400, 1), (0x781, 2)), fileSize, 2));
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(PageMapBytes((0x20, long.MinValue)), fileSize, 1));
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(PageMapBytes((0x20, 1L << 31)), fileSize, 1));
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(PageMapBytes((0x20, 1)), fileSize, 2));
        Assert.Throws<DwgException>(() => R2007Container.ReadPageMap(new byte[15], fileSize, 0));
    }

    private static R2007FileBuilder Edited(int field, ulong value) => new R2007FileBuilder
    {
        EditHeader = header => BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(field), value),
    }
        .Add(new Section("AcDb:Pages", 1050, Interleaved, new Page(350, Sample(700)), new Page(0, CompressedPairs, Pairs)));

    private static byte[] PageMapBytes(params (long Size, long Id)[] rows)
    {
        var bytes = new byte[rows.Length * 16];
        for (int i = 0; i < rows.Length; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 16), rows[i].Size);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan((i * 16) + 8), rows[i].Id);
        }

        return bytes;
    }
}
