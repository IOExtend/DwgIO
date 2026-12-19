using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Internal.Cipher;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public sealed class AppInfoHistoryParserTests
{
    [Fact]
    public void RecognizedListReportsVersionAndCountsUnexposedRecords()
    {
        var info = AppInfoHistoryParser.Parse(WriteHistory(addVersion: true));

        Assert.NotNull(info);
        Assert.Equal(2, info.EntryCount);
        Assert.Equal("26.1.0", info.RecordedVersion);
    }

    [Fact]
    public void ListWithoutAVersionStillReportsItsCount()
    {
        var info = AppInfoHistoryParser.Parse(WriteHistory(addVersion: false));

        Assert.NotNull(info);
        Assert.Equal(1, info.EntryCount);
        Assert.Null(info.RecordedVersion);
    }

    [Fact]
    public void RecognizedButTruncatedListFailsWithoutReturningAPartialResult()
    {
        byte[] data = WriteHistory(addVersion: true);

        Assert.Throws<DwgException>(() => AppInfoHistoryParser.Parse(data.AsSpan(0, data.Length - 3)));
    }

    [Fact]
    public void UnknownLayoutIsNotInterpretedAsAnEmptyHistory()
    {
        byte[] data = WriteHistory(addVersion: true);
        data[0] ^= 1;

        Assert.Null(AppInfoHistoryParser.Parse(data));

        var document = CreateDocument(data);
        Assert.Null(document.AppInfoHistoryInfo);
        Assert.Empty(document.Diagnostics);
    }

    [Theory]
    [InlineData(31)] // The stored page ends just before the signature is complete.
    [InlineData(32)]
    public void ShortStoredPageAtSignatureBoundaryRecordsACoverageDiagnostic(int stored)
    {
        byte[] complete = WriteHistory(addVersion: true);
        var document = CreateDocument(complete, stored);

        Assert.Null(document.AppInfoHistoryInfo);
        var diagnostic = Assert.Single(document.Diagnostics);
        Assert.StartsWith("AcDb:AppInfoHistory:", diagnostic, StringComparison.Ordinal);
        Assert.Contains($"cover {stored} of {complete.Length} declared bytes", diagnostic, StringComparison.Ordinal);

        using var parsed = JsonDocument.Parse(document.ToJson());
        var historyNode = parsed.RootElement.GetProperty("appInfoHistory");
        Assert.Equal(complete.Length, historyNode.GetProperty("size").GetInt32());
        Assert.False(historyNode.TryGetProperty("entryCount", out _));
        Assert.False(historyNode.TryGetProperty("recordedVersion", out _));
    }

    [Fact]
    public void TruncatedHistorySectionKeepsRawBytesAndRecordsADiagnostic()
    {
        byte[] complete = WriteHistory(addVersion: true);
        byte[] truncated = complete[..^3];

        var document = CreateDocument(truncated);

        Assert.Equal(truncated, document.AppInfoHistory.ToArray());
        Assert.Null(document.AppInfoHistoryInfo);
        var diagnostic = Assert.Single(document.Diagnostics);
        Assert.StartsWith("AcDb:AppInfoHistory:", diagnostic, StringComparison.Ordinal);
        Assert.Contains("truncated", diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void ShortStoredPageIsNotSummarizedFromTheZeroFilledRemainder()
    {
        byte[] complete = WriteHistory(addVersion: true);
        int stored = complete.Length - 4; // The last version digit and the string terminator are not stored.

        var document = CreateDocument(complete, stored);

        byte[] expectedRaw = new byte[complete.Length];
        complete.AsSpan(0, stored).CopyTo(expectedRaw);
        Assert.Equal(expectedRaw, document.AppInfoHistory.ToArray());
        Assert.Null(document.AppInfoHistoryInfo);
        var diagnostic = Assert.Single(document.Diagnostics);
        Assert.StartsWith("AcDb:AppInfoHistory:", diagnostic, StringComparison.Ordinal);
        Assert.Contains("truncated", diagnostic, StringComparison.Ordinal);
        Assert.Contains($"cover {stored} of {complete.Length} declared bytes", diagnostic, StringComparison.Ordinal);

        using var parsed = JsonDocument.Parse(document.ToJson());
        var historyNode = parsed.RootElement.GetProperty("appInfoHistory");
        Assert.Equal(complete.Length, historyNode.GetProperty("size").GetInt32());
        Assert.False(historyNode.TryGetProperty("entryCount", out _));
        Assert.False(historyNode.TryGetProperty("recordedVersion", out _));
    }

    [Fact]
    public void CompleteListFollowedByUnstoredDeclaredBytesIsNotSummarized()
    {
        byte[] complete = WriteHistory(addVersion: true);
        byte[] declared = [.. complete, 0, 0, 0, 0];

        var document = CreateDocument(declared, complete.Length);

        Assert.Equal(declared, document.AppInfoHistory.ToArray());
        Assert.Null(document.AppInfoHistoryInfo);
        var diagnostic = Assert.Single(document.Diagnostics);
        Assert.StartsWith("AcDb:AppInfoHistory:", diagnostic, StringComparison.Ordinal);
        Assert.Contains($"cover {complete.Length} of {declared.Length} declared bytes", diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void CompleteHistorySectionSummarizesInJsonAndInspectWithoutPropertyText()
    {
        byte[] history = WriteHistory(addVersion: true);

        var document = CreateDocument(history);

        Assert.Equal(history, document.AppInfoHistory.ToArray());
        var info = Assert.IsType<DwgAppInfoHistoryInfo>(document.AppInfoHistoryInfo);
        Assert.Equal(2, info.EntryCount);
        Assert.Equal("26.1.0", info.RecordedVersion);
        Assert.Empty(document.Diagnostics);

        string json = document.ToJson();
        using (var parsed = JsonDocument.Parse(json))
        {
            var historyNode = parsed.RootElement.GetProperty("appInfoHistory");
            Assert.Equal(history.Length, historyNode.GetProperty("size").GetInt32());
            Assert.Equal(2, historyNode.GetProperty("entryCount").GetInt32());
            Assert.Equal("26.1.0", historyNode.GetProperty("recordedVersion").GetString());
        }
        Assert.DoesNotContain("synthetic private text", json, StringComparison.Ordinal);
        Assert.DoesNotContain("prop_set", json, StringComparison.Ordinal);

        using var output = new StringWriter();
        Assert.Equal(0, Program.InspectDocument(document, output));
        string inspect = output.ToString();
        Assert.Contains($"App history: {history.Length} bytes, 2 entries", inspect, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic private text", inspect, StringComparison.Ordinal);
        Assert.DoesNotContain("prop_set", inspect, StringComparison.Ordinal);
    }

    private static DwgDocument CreateDocument(byte[] history, int? storedLength = null)
    {
        // The section keeps its declared size even when its page stores fewer bytes.
        int stored = storedLength ?? history.Length;
        var page = new byte[0x20 + stored];
        BinaryPrimitives.WriteUInt32LittleEndian(page, DataPageHeader.ExpectedPageType);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(8), (uint)stored);
        DwgCipher.UnmaskPageHeader(page.AsSpan(0, 0x20), 0);
        history.AsSpan(0, stored).CopyTo(page.AsSpan(0x20));

        var entry = new SectionEntry
        {
            Name = "AcDb:AppInfoHistory",
            Size = (ulong)history.Length,
            PageCount = 1,
            MaxPageSize = (uint)history.Length,
            Compression = 1,
            SectionId = 1,
            Encryption = 0,
            Pages = [new PageRef { PageNumber = 1, DataSize = (uint)stored, StartOffset = 0 }],
        };

        var fileHeader = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1024"u8.ToArray()),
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
            new DwgReaderOptions { ReadSummaryInfo = false, ReadObjects = false },
            page);
    }

    private static byte[] WriteHistory(bool addVersion)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(Convert.FromHexString("53DE381DEC4321CA9619E1E2171A2A673BD97FF73CBBCE08A053D8EDD28DC5C7"));
        writer.Write(0u);
        WriteText("AppInfoDataList");
        writer.Write(addVersion ? 2u : 1u);
        writer.Write(new byte[16]); // An unexposed record, deliberately placed before the version.
        WriteText("<prop_set>synthetic private text</prop_set>");
        if (addVersion)
        {
            writer.Write(Convert.FromHexString("1BD848F3CC0A3E4DBAB1CF81F7B450B3"));
            WriteText("26.1.0");
        }

        return data.ToArray();

        void WriteText(string text)
        {
            writer.Write((ushort)(text.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(text + "\0"));
        }
    }
}
