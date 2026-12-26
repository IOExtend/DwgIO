using System.Buffers.Binary;
using DwgIO.Internal.Cipher;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>The AcDb:AppInfoHistory, AcDb:RevHistory, AcDb:AuxHeader and AcDb:Template sections (#36).</summary>
public class HistorySectionsTests
{
    // ------------------------------------------------------------------ RevHistory

    [Fact]
    public void RevHistory_ParsesTheSaveList()
    {
        var data = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0), 1);  // class version
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 2);  // class minor
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 2);  // count
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 5);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 7);

        var history = RevHistoryParser.Parse(data);

        Assert.Equal(1u, history.ClassVersion);
        Assert.Equal(2u, history.ClassMinor);
        Assert.Equal([5u, 7u], history.Histories);
    }

    [Fact]
    public void RevHistory_TruncatedCount_Throws()
    {
        // The count word promises 5 entries, the payload holds none.
        var data = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 5);

        Assert.Throws<DwgException>(() => RevHistoryParser.Parse(data));
    }

    // ------------------------------------------------------------------ Template

    [Fact]
    public void Template_BeforeR2007_ParsesAnsiDescriptionAndMeasurement()
    {
        var data = new List<byte>();
        WriteAnsiString16(data, "Шаблон.dwt", 29);
        data.AddRange([0x00, 0x00]); // English

        var template = TemplateParser.Parse([.. data], 2004, 29);

        Assert.Equal("Шаблон.dwt", template.Description);
        Assert.Equal(0, template.Measurement);
        Assert.False(template.IsMetric);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void Template_R2007AndLater_ParsesUnicodeDescriptionAndMeasurement(int year)
    {
        var data = new List<byte>();
        WriteUnicodeStringWithNul(data, "Шаблон–标准.dwt");
        data.AddRange([0x01, 0x00]); // metric

        var template = TemplateParser.Parse([.. data], year, 29);

        Assert.Equal("Шаблон–标准.dwt", template.Description);
        Assert.Equal(1, template.Measurement);
        Assert.True(template.IsMetric);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void Template_R2007AndLater_EmptyDescriptionKeepsMeasurement(int year)
    {
        // A counted empty UTF-16 description (one NUL code unit) followed by metric.
        byte[] data = [0x01, 0x00, 0x00, 0x00, 0x01, 0x00];

        var template = TemplateParser.Parse(data, year, 29);

        Assert.Equal(string.Empty, template.Description);
        Assert.Equal(1, template.Measurement);
        Assert.True(template.IsMetric);
    }

    [Fact]
    public void Template_TruncatedDescription_Throws()
    {
        var data = new List<byte>();
        data.AddRange([0x20, 0x00]); // 32 bytes promised
        data.AddRange([0x61, 0x62]); // "ab"

        Assert.Throws<DwgException>(() => TemplateParser.Parse([.. data], 2004, 29));
    }

    [Fact]
    public void Template_TruncatedUnicodeDescription_Throws()
    {
        var data = new List<byte>();
        data.AddRange([0x04, 0x00]); // 4 code units promised, including the NUL
        data.AddRange([0x41, 0x00, 0x42, 0x00]); // "AB"

        Assert.Throws<DwgException>(() => TemplateParser.Parse([.. data], 2010, 29));
    }

    [Theory]
    [InlineData("AC1018")]
    [InlineData("AC1024")]
    [InlineData("AC1027")]
    [InlineData("AC1032")]
    public void TemplateDocument_DecodesReleaseEncoding(string magic)
    {
        bool unicode = magic != "AC1018";
        const string ansiDescription = "Шаблон.dwt";
        const string unicodeDescription = "Шаблон–标准.dwt";
        var data = new List<byte>();
        if (unicode)
        {
            WriteUnicodeStringWithNul(data, unicodeDescription);
        }
        else
        {
            WriteAnsiString16(data, ansiDescription, 29);
        }

        data.AddRange([0x01, 0x00]); // metric

        var document = CreateTemplateDocument(magic, [.. data]);

        var template = Assert.IsType<DwgTemplate>(document.Template);
        Assert.Equal(unicode ? unicodeDescription : ansiDescription, template.Description);
        Assert.Equal(1, template.Measurement);
        Assert.True(template.IsMetric);
        Assert.Empty(document.Diagnostics);
    }

    // ------------------------------------------------------------------ AuxHeader

    [Fact]
    public void AuxHeader_ParsesTheFixedLayout()
    {
        var data = new byte[123];
        data[0] = 0xFF;
        data[1] = 0x77;
        data[2] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3), 27);  // dwg_version
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(5), 0);   // maint_version
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(7), 3);   // numsaves
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(11), 0xFFFFFFFF); // minus_1
        // TDCREATE at 63: Julian day 2460311, noon.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(63), 2460311);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(67), 43200000);
        // TDUPDATE at 71.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(71), 2460311);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(75), 86400000 - 1);
        // HANDSEED at 79.
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(79), 0x2B);

        var aux = AuxHeaderParser.Parse(data, year: 2013);

        Assert.Equal([0xFF, 0x77, 0x01], aux.Intro);
        Assert.Equal(27, aux.DwgVersion);
        Assert.Equal(0, aux.MaintVersion);
        Assert.Equal(3u, aux.Numsaves);
        Assert.Equal(0x2Bul, aux.Handseed);
        Assert.Equal(2460311u, aux.CreatedRaw.JulianDay);
        Assert.Equal(43200000u, aux.CreatedRaw.Milliseconds);
        var midnight = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(midnight.AddHours(12), aux.CreatedUtc);
        Assert.Equal(midnight.AddDays(1).AddMilliseconds(-1), aux.ModifiedUtc);
    }

    [Fact]
    public void AuxHeader_R2018AutoCADLayout_IsNormalised()
    {
        // In AutoCAD's R2018 variant the -1 marker sits at [13..17) and the maint_version takes 4 bytes.
        var data = new byte[129];
        data[0] = 0xFF;
        data[1] = 0x77;
        data[2] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3), 32);       // dwg_version
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(5), 42);       // maint_version (RL)
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(9), 9);        // numsaves
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(13), 0xFFFFFFFF); // minus_1 (Acad variant)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(17), 7);       // numsaves_1

        var aux = AuxHeaderParser.Parse(data, year: 2018);

        Assert.Equal(9u, aux.Numsaves);
        Assert.Equal(32, aux.DwgVersion);
        Assert.Equal(42, aux.MaintVersion);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(2018)]
    public void AuxHeader_Truncated_Throws(int year)
    {
        Assert.Throws<DwgException>(() => AuxHeaderParser.Parse(new byte[50], year));
    }

    [Fact]
    public void AuxHeader_LaterReleaseWithoutAMarker_Throws()
    {
        var exception = Assert.Throws<DwgException>(() => AuxHeaderParser.Parse(new byte[123], year: 2018));
        Assert.Contains("no -1 marker", exception.Message, StringComparison.Ordinal);
    }

    private static void WriteAnsiString16(List<byte> data, string text, int codepage = 29)
    {
        var bytes = MetadataByteCursor.GetEncoding(codepage).GetBytes(text);
        int length = bytes.Length + 1;
        data.Add((byte)length);
        data.Add((byte)(length >> 8));
        data.AddRange(bytes);
        data.Add(0);
    }

    private static void WriteUnicodeStringWithNul(List<byte> data, string text)
    {
        int count = text.Length + 1; // includes the terminating NUL
        data.Add((byte)count);
        data.Add((byte)(count >> 8));
        foreach (char c in text)
        {
            data.Add((byte)c);
            data.Add((byte)(c >> 8));
        }

        data.AddRange([0x00, 0x00]);
    }

    private static DwgDocument CreateTemplateDocument(string magic, byte[] template)
    {
        var page = new byte[0x20 + template.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(page, DataPageHeader.ExpectedPageType);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(8), (uint)template.Length);
        DwgCipher.UnmaskPageHeader(page.AsSpan(0, 0x20), 0);
        template.CopyTo(page.AsSpan(0x20));

        var entry = new SectionEntry
        {
            Name = "AcDb:Template",
            Size = (ulong)template.Length,
            PageCount = 1,
            MaxPageSize = (uint)template.Length,
            Compression = 1,
            SectionId = 1,
            Encryption = 0,
            Pages = [new PageRef { PageNumber = 1, DataSize = (uint)template.Length, StartOffset = 0 }],
        };

        var fileHeader = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic(System.Text.Encoding.ASCII.GetBytes(magic)),
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 29,
        };

        var container = new R2004Container
        {
            Header = new DwgContainerHeader
            {
                FileHeader = fileHeader,
                SecurityFlags = 0,
                SummaryInfoOffset = 0,
                VbaProjectOffset = 0,
                FileId = "AcFssFcAJMB",
                LastPageNumber = 0,
                LastPageEndOffset = 0,
                BackupHeaderOffset = 0,
                GapCount = 0,
                PageCount = 0,
                PageMapPageNumber = 0,
                PageMapOffset = 0,
                SectionMapPageNumber = 0,
                PageTableLength = 0,
                GapTableLength = 0,
                StoredCrc32 = 0,
                HeaderCrcValid = true,
            },
            PageMap = new PageMap
            {
                Entries = [new PageMapEntry { Number = 1, Size = (uint)page.Length, FileOffset = 0, IsGap = false }],
            },
            SectionMap = new SectionMap { Sections = [entry] },
            MaxDecompressedBytes = 1L << 30,
        };

        return new DwgDocument(
            "synthetic.dwg",
            container,
            fileHeader,
            new DwgReaderOptions { ReadSummaryInfo = false, ReadHeader = false, ReadObjects = false },
            page);
    }
}
