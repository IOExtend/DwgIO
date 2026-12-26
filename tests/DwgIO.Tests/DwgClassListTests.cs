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

/// <summary>Field values, inconsistent-list diagnostics and name resolution of <c>AcDb:Classes</c>,
/// over synthetic sections in the inline-string (R2004) and string-stream (R2007+) layouts.</summary>
public sealed class DwgClassListTests
{
    private const ushort Entity = 0x1F2;
    private const ushort NonEntity = 0x1F3;

    private sealed record Entry(ushort Number, ushort ProxyFlags, ushort ItemClassId, string AppName, string CppClassName, string DxfName);

    private static readonly Entry[] TwoClasses =
    [
        new(500, 0x0481, NonEntity, "ObjectDBX Classes", "AcDbScale", "SCALE"),
        new(501, 0x0FFF, Entity, "WipeOut", "AcDbWipeout", "WIPEOUT"),
    ];

    [Theory]
    [InlineData("AC1018", 2004)]
    [InlineData("AC1032", 2018)]
    public void OpenAndJsonCarryEveryClassField(string magic, int year)
    {
        Open(Section(year, TwoClasses), magic, doc =>
        {
            Assert.Empty(ClassDiagnostics(doc.Diagnostics));
            Assert.Equal(TwoClasses, doc.Classes.Select(c => new Entry(
                c.ClassNumber, c.ProxyFlags, c.ItemClassId, c.AppName, c.CppClassName, c.DxfName)));
            Assert.Equal([false, true], doc.Classes.Select(c => c.IsEntity));

            using var json = JsonDocument.Parse(doc.ToJson());
            var classes = json.RootElement.GetProperty("classes").EnumerateArray().ToArray();
            Assert.Equal(TwoClasses.Length, classes.Length);
            for (int i = 0; i < classes.Length; i++)
            {
                Assert.Equal(TwoClasses[i].Number, classes[i].GetProperty("classNumber").GetUInt16());
                Assert.Equal(TwoClasses[i].ProxyFlags, classes[i].GetProperty("proxyFlags").GetUInt16());
                Assert.Equal(TwoClasses[i].ItemClassId, classes[i].GetProperty("itemClassId").GetUInt16());
                Assert.Equal(TwoClasses[i].ItemClassId == Entity, classes[i].GetProperty("isEntity").GetBoolean());
                Assert.Equal(TwoClasses[i].AppName, classes[i].GetProperty("appName").GetString());
                Assert.Equal(TwoClasses[i].CppClassName, classes[i].GetProperty("cppClassName").GetString());
                Assert.Equal(TwoClasses[i].DxfName, classes[i].GetProperty("dxfName").GetString());
            }
        });
    }

    [Theory]
    [InlineData(2004, 500)] // repeated
    [InlineData(2004, 502)] // above the declared maximum
    [InlineData(2018, 500)]
    [InlineData(2018, 499)] // below the first class number
    public void InconsistentClassNumbersAreReportedAndTheEntriesKept(int year, int secondNumber)
    {
        Entry[] entries = [TwoClasses[0], TwoClasses[1] with { Number = (ushort)secondNumber }];
        var diagnostics = new List<string>();

        var classes = Parse(Section(year, entries, maxClassNumber: 501), year, diagnostics);

        Assert.Equal(2, classes.Count);
        string diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith("AcDb:Classes: 1 of 2 class entries", diagnostic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AC1018", 2004)]
    [InlineData("AC1032", 2018)]
    public void UnderstatedClassCountIsReportedAndOpenKeepsTheDeclaredEntries(string magic, int year)
    {
        Open(Section(year, TwoClasses, maxClassNumber: 500), magic, doc =>
        {
            Assert.Equal("SCALE", Assert.Single(doc.Classes).DxfName);
            string diagnostic = Assert.Single(ClassDiagnostics(doc.Diagnostics));
            Assert.Contains("(declared count 1)", diagnostic, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("AC1018", 2004, 65535)]
    [InlineData("AC1032", 2018, 65535)]
    [InlineData("AC1018", 2004, 498)]
    [InlineData("AC1032", 2018, 1)]
    public void ImpossibleClassCountIsADiagnosticWithoutClasses(string magic, int year, int maxClassNumber)
    {
        Open(Section(year, TwoClasses, (ushort)maxClassNumber), magic, doc =>
        {
            Assert.Empty(doc.Classes);
            Assert.Single(ClassDiagnostics(doc.Diagnostics));
        });
    }

    // ReadClassTable and `dwgio classes` reject what Open only reports: they no longer return an empty list for these.
    [Theory]
    [InlineData("AC1018", 2004, 498)]
    [InlineData("AC1032", 2018, 1)]
    public void ImpossibleClassCountIsAParseErrorOfReadClassTableAndTheClassesCommand(string magic, int year, int maxClassNumber)
    {
        byte[] section = Section(year, TwoClasses, (ushort)maxClassNumber);
        SyntheticClassDrawing.WithFile(
            SyntheticClassDrawing.R2004File(section, section.Length, magic),
            path =>
            {
                Assert.Throws<DwgException>(() => DwgDocument.ReadClassTable(path));

                using var output = new StringWriter();
                using var error = new StringWriter();
                Assert.Equal(DwgExitCodes.ParseError, Program.Run(["classes", path], output, error));
                Assert.Empty(output.ToString());
            });
    }

    [Theory]
    [InlineData(2004, 0)]
    [InlineData(2004, 499)]
    [InlineData(2018, 0)]
    [InlineData(2018, 499)]
    public void MaximumClassNumberWithoutClassesIsAnEmptyList(int year, int maxClassNumber)
    {
        var diagnostics = new List<string>();

        Assert.Empty(Parse(Section(year, [], (ushort)maxClassNumber), year, diagnostics));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ClassListWithoutItsStringStreamIsReported()
    {
        var diagnostics = new List<string>();

        var classes = Parse(Section(2018, TwoClasses, writeStrings: false), 2018, diagnostics);

        Assert.Equal(2, classes.Count);
        Assert.Contains("no string stream", Assert.Single(diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2018)]
    public void DamagedSectionsNeverEscapeAsUnexpectedExceptions(int year)
    {
        byte[] section = Section(year, TwoClasses);
        int header = year >= 2018 ? 24 : 20;

        for (int length = 0; length <= section.Length - header; length++)
        {
            // Shorten the payload and its size word together, so the class decoder sees the cut.
            byte[] cut = section[..(header + length)];
            if (cut.Length >= 20)
            {
                BinaryPrimitives.WriteInt32LittleEndian(cut.AsSpan(16), length);
            }

            AssertParsesOrRejects(cut, year);
        }

        for (int offset = 16; offset < section.Length; offset++)
        {
            foreach (byte value in new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFF })
            {
                byte[] damaged = [.. section];
                damaged[offset] = value;
                AssertParsesOrRejects(damaged, year);
            }
        }
    }

    [Fact]
    public void InspectNamesClassCodedObjectsAndFallsBackForAnUnknownNumber()
    {
        var classes = Parse(Section(2018, TwoClasses), 2018, []);
        var stream = new RecordBitWriter();
        stream.WriteRawUInt32(0x0DCA); // object stream marker
        foreach (ushort typeCode in new ushort[] { 501, 501, 999 })
        {
            stream.WriteRecord(record =>
            {
                record.WriteRawByte(0x00); // handle-stream size VarUInt
                record.WriteTwoBits(2); // object type as two little-endian bytes
                record.WriteRawByte((byte)typeCode);
                record.WriteRawByte((byte)(typeCode >> 8));
                record.WriteHandle(code: 0, count: 1, value: 1);
            });
        }

        var objects = ObjectStreamWalker.Walk(stream.ToArray(), r2010Plus: true,
            classesByCode: classes.ToDictionary(c => c.ClassNumber));
        var document = new DwgDocument("synthetic.dwg", Header("AC1032", 2018), [], objects: objects);

        using var output = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.InspectDocument(document, output));

        Assert.Contains("  WIPEOUT: 2", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("  Class_999: 1", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void EntityDecodeDiagnosticsNameClassCodedEntitiesByTheirClassAndFixedCodesByTheirType()
    {
        var stream = new RecordBitWriter();
        stream.WriteRawUInt32(0x0DCA); // object stream marker
        WriteTruncatedEntity(stream, 501, handle: 1); // WIPEOUT class, an entity
        WriteTruncatedEntity(stream, 0x13, handle: 2); // LINE, a fixed entity code

        var document = OpenSyntheticObjectStream(stream.ToArray(), Section(2018, TwoClasses));

        Assert.Empty(document.Entities);
        Assert.Equal(2, document.Diagnostics.Count);
        Assert.Contains(document.Diagnostics,
            diagnostic => diagnostic.Contains("(WIPEOUT, type 0x1F5)", StringComparison.Ordinal));
        string fixedCode = Assert.Single(document.Diagnostics,
            diagnostic => diagnostic.Contains("(LINE, type 0x13)", StringComparison.Ordinal));
        Assert.DoesNotContain("WIPEOUT", fixedCode, StringComparison.Ordinal);
    }

    private static void WriteTruncatedEntity(RecordBitWriter stream, ushort typeCode, ulong handle)
    {
        stream.WriteRecord(record =>
        {
            record.WriteRawByte(0x00); // R2010+ handle-stream size (no handles)
            record.WriteTwoBits(2); // object type as two little-endian bytes
            record.WriteRawByte((byte)typeCode);
            record.WriteRawByte((byte)(typeCode >> 8));
            record.WriteHandle(code: 0, count: 1, value: handle);
        });
    }

    private static DwgDocument OpenSyntheticObjectStream(byte[] objectStream, byte[] classSection)
    {
        var fileHeader = Header("AC1032", 2018);
        byte[] classPage = DataPage(classSection, fileOffset: 0);
        byte[] objectPage = DataPage(objectStream, fileOffset: classPage.Length);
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
                Entries =
                [
                    new PageMapEntry { Number = 1, Size = (uint)classPage.Length, FileOffset = 0, IsGap = false },
                    new PageMapEntry { Number = 2, Size = (uint)objectPage.Length, FileOffset = (ulong)classPage.Length, IsGap = false },
                ],
            },
            SectionMap = new SectionMap
            {
                Sections =
                [
                    SectionEntryForPage("AcDb:Classes", pageNumber: 1, sectionId: 1, classSection.Length),
                    SectionEntryForPage("AcDb:AcDbObjects", pageNumber: 2, sectionId: 2, objectStream.Length),
                ],
            },
            MaxDecompressedBytes = 1L << 30,
        };

        return new DwgDocument(
            "synthetic.dwg",
            container,
            fileHeader,
            new DwgReaderOptions
            {
                ReadSummaryInfo = false,
                ReadMetadata = false,
                ReadHeader = false,
                ReadClasses = true,
                ReadObjects = true,
                ReadEntities = true,
            },
            [.. classPage, .. objectPage]);
    }

    private static byte[] DataPage(byte[] payload, int fileOffset)
    {
        var page = new byte[0x20 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(page, DataPageHeader.ExpectedPageType);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(8), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(12), (uint)page.Length);
        payload.CopyTo(page.AsSpan(0x20));
        DwgCipher.UnmaskPageHeader(page.AsSpan(0, 0x20), (uint)fileOffset);
        return page;
    }

    private static SectionEntry SectionEntryForPage(string name, uint pageNumber, uint sectionId, int length) => new()
    {
        Name = name,
        Size = (ulong)length,
        PageCount = 1,
        MaxPageSize = (uint)length,
        Compression = 1,
        SectionId = sectionId,
        Encryption = 0,
        Pages = [new PageRef { PageNumber = pageNumber, DataSize = (uint)length, StartOffset = 0 }],
    };

    private static DwgFileHeader Header(string magic, int year) => new()
    {
        Version = new DwgVersionInfo
        {
            Magic = magic,
            Release = $"R{year}",
            Family = DwgContainerFamily.R2004Family,
            Year = year,
        },
        MaintenanceVersion = 0,
        PreviewOffset = 0,
        Codepage = 30,
    };

    [Theory]
    [InlineData(10)]
    [InlineData(1500)] // the string stream needs its second length word
    public void R2007NamesComeFromTheStringStream(int nameLength)
    {
        Entry[] entries =
        [
            new(500, 0x0481, NonEntity, new string('п', nameLength), "AcDbМасштаб", "SCALE"),
            new(501, 0x0FFF, Entity, "図面", "AcDbWipeout", "WIPEOUT"),
        ];
        var diagnostics = new List<string>();

        var classes = Parse(Section(2007, entries), 2007, diagnostics);

        Assert.Empty(diagnostics);
        Assert.Equal(
            entries.Select(e => (e.Number, e.ProxyFlags, e.ItemClassId, e.AppName, e.CppClassName, e.DxfName)),
            classes.Select(c => (c.ClassNumber, c.ProxyFlags, c.ItemClassId, c.AppName, c.CppClassName, c.DxfName)));
    }

    [Fact]
    public void R2007ClassListWithoutStringsKeepsTheNumbers()
    {
        var classes = Parse(Section(2007, TwoClasses, writeStrings: false), 2007, []);

        Assert.Equal([500, 501], classes.Select(c => (int)c.ClassNumber));
        Assert.All(classes, c => Assert.Equal(string.Empty, c.AppName + c.CppClassName + c.DxfName));
    }

    [Theory]
    [InlineData(0x7FFF)] // starts before the data
    [InlineData(0xFFFF)] // the second length word is made of text
    [InlineData(8)] // too short for the names
    public void R2007DamagedStringLengthIsRejected(int length)
    {
        byte[] section = Section(2007, TwoClasses);
        var bits = new RecordBitWriter();
        foreach (byte b in section.AsSpan(20))
        {
            bits.WriteRawByte(b);
        }

        int sizeInBits = BinaryPrimitives.ReadInt32LittleEndian(section.AsSpan(20));
        bits.PatchBits(sizeInBits - 17, (ulong)((length & 0xFF) << 8 | length >> 8), 16);
        bits.ToArray().CopyTo(section, 20);

        Assert.Throws<DwgException>(() => Parse(section, 2007, []));
    }

    private static void AssertParsesOrRejects(byte[] section, int year)
    {
        try
        {
            _ = Parse(section, year, []);
        }
        catch (DwgException)
        {
        }
    }

    private static IReadOnlyList<DwgClassInfo> Parse(byte[] section, int year, List<string> diagnostics) =>
        ClassesParser.Parse(section, year, 30, section.Length, 0, diagnostics.Add);

    private static IEnumerable<string> ClassDiagnostics(IEnumerable<string> diagnostics) =>
        diagnostics.Where(d => d.StartsWith("AcDb:Classes", StringComparison.Ordinal));

    private static void Open(byte[] section, string magic, Action<DwgDocument> check) =>
        SyntheticClassDrawing.WithFile(
            SyntheticClassDrawing.R2004File(section, section.Length, magic),
            path => check(DwgDocument.Open(path)));

    /// <summary>R2004 stores each entry's strings inline; R2007 and later collect them in a string stream
    /// that ends with its bit length and a presence bit.</summary>
    private static byte[] Section(
        int year, Entry[] entries, int? maxClassNumber = null, bool writeStrings = true)
    {
        bool separate = year >= 2007;
        var data = new RecordBitWriter();
        if (separate)
        {
            data.WriteZeros(4); // total data bits, filled below
        }

        data.WritePackedShortRaw((ushort)(maxClassNumber ?? 499 + entries.Length));
        data.WriteRawByte(0);
        data.WriteRawByte(0);
        data.WriteBit(true);
        foreach (var entry in entries)
        {
            data.WritePackedShortRaw(entry.Number);
            data.WritePackedShortRaw(entry.ProxyFlags);
            if (!separate)
            {
                WriteNames(data, entry, unicode: false);
            }

            data.WriteBit(false); // zombie
            data.WritePackedShortRaw(entry.ItemClassId);
            for (int field = 0; field < 5; field++)
            {
                data.WriteTwoBits(2); // packed integer zero
            }
        }

        if (separate)
        {
            if (writeStrings)
            {
                int start = data.BitsUsed;
                foreach (var entry in entries)
                {
                    WriteNames(data, entry, unicode: true);
                }

                int stringBits = data.BitsUsed - start;
                if (stringBits >= 0x8000)
                {
                    data.WriteRawByte((byte)(stringBits >> 15));
                    data.WriteRawByte((byte)(stringBits >> 23));
                    stringBits = (stringBits & 0x7FFF) | 0x8000;
                }

                data.WriteRawByte((byte)stringBits);
                data.WriteRawByte((byte)(stringBits >> 8));
            }

            data.WriteBit(writeStrings);
        }

        byte[] payload = data.ToArray();
        if (separate)
        {
            BinaryPrimitives.WriteInt32LittleEndian(payload, data.BitsUsed);
        }

        int header = year >= 2018 ? 24 : 20;
        byte[] section = new byte[header + payload.Length];
        Convert.FromHexString("8DA1C4B8C4A9F8C5C0DCF45FE7CFB68A").CopyTo(section, 0);
        BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(16), payload.Length);
        payload.CopyTo(section, header);
        return section;
    }

    private static void WriteNames(RecordBitWriter data, Entry entry, bool unicode)
    {
        foreach (string value in new[] { entry.AppName, entry.CppClassName, entry.DxfName })
        {
            data.WritePackedShortRaw((ushort)value.Length);
            foreach (byte b in (unicode ? Encoding.Unicode : Encoding.ASCII).GetBytes(value))
            {
                data.WriteRawByte(b);
            }
        }
    }
}
