using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Internal.Cipher;
using DwgIO.Internal.Container;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>The four history and header sections of #36 as a whole document reads, exports and inspects them.</summary>
public class HistorySectionsDocumentTests
{
    private const string AppInfoHistory = "AcDb:AppInfoHistory";
    private const string RevHistory = "AcDb:RevHistory";
    private const string AuxHeader = "AcDb:AuxHeader";
    private const string Template = "AcDb:Template";

    private static readonly string[] JsonKeys = ["appInfoHistory", "revHistory", "auxHeader", "template"];
    private static readonly string[] InspectPrefixes = ["App history:", "Rev history:", "Aux header:", "Template:"];

    [Fact]
    public void AllSections_AreExposedExportedAndSummarized()
    {
        byte[] history = AppInfoHistoryBytes();
        var document = CreateDocument(
            (AppInfoHistory, history, null),
            (RevHistory, RevHistoryBytes(), null),
            (AuxHeader, AuxHeaderBytes(), null),
            (Template, TemplateBytes(), null));

        Assert.Empty(document.Diagnostics);
        Assert.Equal(history, document.AppInfoHistory.ToArray());
        Assert.Equal(new DwgAppInfoHistoryInfo(1, "26.1.0"), document.AppInfoHistoryInfo);
        Assert.Equal([5u, 7u], document.RevHistory!.Histories);
        Assert.Equal(3u, document.AuxHeader!.Numsaves);
        Assert.Equal(0x2Bul, document.AuxHeader.Handseed);
        Assert.Equal("Plan.dwt", document.Template!.Description);
        Assert.True(document.Template.IsMetric);

        using var json = JsonDocument.Parse(document.ToJson());
        var root = json.RootElement;
        Assert.Equal(history.Length, root.GetProperty("appInfoHistory").GetProperty("size").GetInt32());
        Assert.Equal(1, root.GetProperty("appInfoHistory").GetProperty("entryCount").GetInt32());
        Assert.Equal("26.1.0", root.GetProperty("appInfoHistory").GetProperty("recordedVersion").GetString());
        var rev = root.GetProperty("revHistory");
        Assert.Equal(1u, rev.GetProperty("classVersion").GetUInt32());
        Assert.Equal(2u, rev.GetProperty("classMinor").GetUInt32());
        Assert.Equal([5u, 7u], rev.GetProperty("histories").EnumerateArray().Select(v => v.GetUInt32()));
        var aux = root.GetProperty("auxHeader");
        Assert.Equal(33, aux.GetProperty("dwgVersion").GetInt32());
        Assert.Equal(3u, aux.GetProperty("numsaves").GetUInt32());
        Assert.Equal(0x2Bul, aux.GetProperty("handseed").GetUInt64());
        Assert.Equal("2024-01-01T12:00:00.0000000Z", aux.GetProperty("createdUtc").GetString());
        Assert.Equal("Plan.dwt", root.GetProperty("template").GetProperty("description").GetString());
        Assert.Equal(1, root.GetProperty("template").GetProperty("measurement").GetInt32());

        string inspect = Inspect(document);
        Assert.Contains($"App history: {history.Length} bytes, 1 entries", inspect, StringComparison.Ordinal);
        Assert.Contains("Rev history: layout 1.2  saves=2", inspect, StringComparison.Ordinal);
        Assert.Contains("Aux header: saves=3  created=2024-01-01 12:00 UTC", inspect, StringComparison.Ordinal);
        Assert.Contains("handseed=2B", inspect, StringComparison.Ordinal);
        Assert.Contains("Template: \"Plan.dwt\"  units=metric", inspect, StringComparison.Ordinal);
    }

    [Fact]
    public void AbsentSections_AddNothingToTheDocumentOrItsOutput()
    {
        var document = CreateDocument();

        Assert.Empty(document.Diagnostics);
        Assert.True(document.AppInfoHistory.IsEmpty);
        Assert.Null(document.AppInfoHistoryInfo);
        Assert.Null(document.RevHistory);
        Assert.Null(document.AuxHeader);
        Assert.Null(document.Template);

        using var json = JsonDocument.Parse(document.ToJson());
        Assert.All(JsonKeys, key => Assert.False(json.RootElement.TryGetProperty(key, out _), key));
        string inspect = Inspect(document);
        Assert.All(InspectPrefixes, prefix => Assert.DoesNotContain(prefix, inspect, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(AppInfoHistory)]
    [InlineData(RevHistory)]
    [InlineData(AuxHeader)]
    [InlineData(Template)]
    public void EachSectionAlone_LeavesTheOthersOut(string section)
    {
        var document = CreateDocument((section, ValidBytes(section), null));

        Assert.Empty(document.Diagnostics);
        int index = Array.IndexOf([AppInfoHistory, RevHistory, AuxHeader, Template], section);
        using var json = JsonDocument.Parse(document.ToJson());
        string inspect = Inspect(document);
        for (int i = 0; i < JsonKeys.Length; i++)
        {
            Assert.Equal(i == index, json.RootElement.TryGetProperty(JsonKeys[i], out _));
            Assert.Equal(i == index, inspect.Contains(InspectPrefixes[i], StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(AppInfoHistory, "string is truncated")]
    [InlineData(RevHistory, "Metadata section truncated")]
    [InlineData(AuxHeader, "needs 123")]
    [InlineData(Template, "Metadata section truncated")]
    public void TruncatedPayload_RecordsADiagnostic(string section, string expected)
    {
        var document = CreateDocument((section, ValidBytes(section)[..^(section == AuxHeader ? 1 : 2)], null));

        AssertRejected(document, section, expected);
    }

    [Theory]
    [InlineData(RevHistory)]
    [InlineData(AuxHeader)]
    [InlineData(Template)]
    public void ShortStoredPage_IsNotParsedFromTheZeroFilledRemainder(string section)
    {
        byte[] data = ValidBytes(section);

        var document = CreateDocument((section, data, data.Length - 2));

        AssertRejected(document, section, $"cover {data.Length - 2} of {data.Length} declared bytes");
    }

    [Fact]
    public void SectionWithNoStoredPage_IsStillReadAsZeros()
    {
        // A page of zeros is not stored, so the four bytes of an empty English template need none.
        var document = CreateDocument((Template, new byte[4], 0));

        Assert.Equal(string.Empty, document.Template!.Description);
        Assert.False(document.Template.IsMetric);
        Assert.Contains("zero-filled", Assert.Single(document.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(31)]
    public void AppInfoHistoryCutInsideItsSignature_RecordsADiagnostic(int length)
    {
        byte[] data = AppInfoHistoryBytes()[..length];

        var document = CreateDocument((AppInfoHistory, data, null));

        Assert.Equal(data, document.AppInfoHistory.ToArray());
        AssertRejected(document, AppInfoHistory, "signature is truncated");
    }

    [Theory]
    [InlineData(123)]
    [InlineData(128)]
    public void ShortR2018AuxHeader_IsNotReadWithTheOlderOffsets(int length)
    {
        var data = new byte[length];
        data[0] = 0xFF;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(13), uint.MaxValue);

        var document = CreateDocument((AuxHeader, data, null));

        AssertRejected(document, AuxHeader, "needs 129");
    }

    [Fact]
    public void AuxHeaderWithoutTheMarker_RecordsADiagnostic()
    {
        byte[] data = AuxHeaderBytes();
        data[11] = 0;

        var document = CreateDocument((AuxHeader, data, null));

        AssertRejected(document, AuxHeader, "no -1 marker");
    }

    [Fact]
    public void AuxHeaderHandseed_DoesNotAbsorbThePlotStamp()
    {
        byte[] data = AuxHeaderBytes();
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(83), 1); // educational plot stamp

        var document = CreateDocument((AuxHeader, data, null));

        Assert.Equal(0x2Bul, document.AuxHeader!.Handseed);
    }

    [Fact]
    public void TemplateWithAnUndefinedUnitSystem_RecordsADiagnostic()
    {
        byte[] data = TemplateBytes();
        data[^1] = 1; // 0x0101

        var document = CreateDocument((Template, data, null));

        AssertRejected(document, Template, "measurement is 257");
    }

    private static void AssertRejected(DwgDocument document, string section, string expected)
    {
        var diagnostic = Assert.Single(document.Diagnostics);
        Assert.StartsWith(section + ":", diagnostic, StringComparison.Ordinal);
        Assert.Contains(expected, diagnostic, StringComparison.Ordinal);
        Assert.Null(document.AppInfoHistoryInfo);
        Assert.Null(document.RevHistory);
        Assert.Null(document.AuxHeader);
        Assert.Null(document.Template);
    }

    private static string Inspect(DwgDocument document)
    {
        using var output = new StringWriter();
        Assert.Equal(0, Program.InspectDocument(document, output));
        return output.ToString();
    }

    private static byte[] ValidBytes(string section) => section switch
    {
        AppInfoHistory => AppInfoHistoryBytes(),
        RevHistory => RevHistoryBytes(),
        AuxHeader => AuxHeaderBytes(),
        _ => TemplateBytes(),
    };

    private static byte[] AppInfoHistoryBytes()
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(Convert.FromHexString("53DE381DEC4321CA9619E1E2171A2A673BD97FF73CBBCE08A053D8EDD28DC5C7"));
        writer.Write(0u);
        WriteText("AppInfoDataList");
        writer.Write(1u);
        writer.Write(Convert.FromHexString("1BD848F3CC0A3E4DBAB1CF81F7B450B3"));
        WriteText("26.1.0");
        return data.ToArray();

        void WriteText(string text)
        {
            writer.Write((ushort)(text.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(text + "\0"));
        }
    }

    private static byte[] RevHistoryBytes()
    {
        var data = new byte[20];
        uint[] words = [1, 2, 2, 5, 7]; // version pair, count, entries
        for (int i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), words[i]);
        }

        return data;
    }

    private static byte[] AuxHeaderBytes()
    {
        var data = new byte[123];
        data[0] = 0xFF;
        data[1] = 0x77;
        data[2] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3), 33);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(7), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(11), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(63), 2460311); // 2024-01-01, noon
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(67), 43200000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(79), 0x2B);
        return data;
    }

    private static byte[] TemplateBytes()
    {
        const string description = "Plan.dwt";
        var data = new byte[2 + ((description.Length + 1) * 2) + 2];
        BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)(description.Length + 1));
        Encoding.Unicode.GetBytes(description, data.AsSpan(2));
        data[^2] = 1; // metric
        return data;
    }

    // Each section has one uncompressed page; a stored length below the data length leaves the declared size
    // as it is, and a stored length of zero leaves the section without a page.
    private static DwgDocument CreateDocument(params (string Name, byte[] Data, int? Stored)[] sections)
    {
        var file = new List<byte>();
        var pages = new List<PageMapEntry>();
        var entries = new List<SectionEntry>();
        foreach (var (name, data, storedLength) in sections)
        {
            int stored = storedLength ?? data.Length;
            var pageRefs = new List<PageRef>();
            if (stored > 0)
            {
                var page = new byte[0x20 + stored];
                BinaryPrimitives.WriteUInt32LittleEndian(page, DataPageHeader.ExpectedPageType);
                BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(8), (uint)stored);
                DwgCipher.UnmaskPageHeader(page.AsSpan(0, 0x20), (uint)file.Count);
                data.AsSpan(0, stored).CopyTo(page.AsSpan(0x20));
                int number = pages.Count + 1;
                pages.Add(new PageMapEntry { Number = number, Size = (uint)page.Length, FileOffset = (uint)file.Count, IsGap = false });
                pageRefs.Add(new PageRef { PageNumber = (uint)number, DataSize = (uint)stored, StartOffset = 0 });
                file.AddRange(page);
            }

            entries.Add(new SectionEntry
            {
                Name = name,
                Size = (ulong)data.Length,
                PageCount = (uint)pageRefs.Count,
                MaxPageSize = 0x7400,
                Compression = 1,
                SectionId = (uint)(entries.Count + 1),
                Encryption = 0,
                Pages = [.. pageRefs],
            });
        }

        var fileHeader = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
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
            PageMap = new PageMap { Entries = [.. pages] },
            SectionMap = new SectionMap { Sections = [.. entries] },
            MaxDecompressedBytes = 1L << 30,
        };

        return new DwgDocument(
            "synthetic.dwg",
            container,
            fileHeader,
            new DwgReaderOptions { ReadSummaryInfo = false, ReadHeader = false, ReadClasses = false, ReadObjects = false },
            [.. file]);
    }
}
