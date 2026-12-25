using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Internal.Container;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// AutoCAD 2007 (AC1021) drawings through the public API and the command line: exports, repaired damage and
/// input that cannot be repaired. <see cref="Ac1021FixtureTests"/> checks the decoded values.
/// </summary>
public class Ac1021EndToEndTests
{
    private const string BasicEntities = "ac1021/basic-entities-ac1021.dwg";
    private const string FloorPlan = "ac1021/floor-plan-ac1021.dwg";
    private const string BlocksAndHatches = "ac1021/blocks-hatches-ac1021.dwg";

    public static TheoryData<string> Fixtures => [BasicEntities, FloorPlan, BlocksAndHatches];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task EveryWayToOpenGivesTheSameDocumentWithoutDiagnostics(string fileName)
    {
        string path = TestFiles.PublicDrawing(fileName);
        var strict = new DwgReaderOptions { Strict = true, VerifyChecksums = true };
        var doc = DwgDocument.Open(path, strict);

        Assert.Empty(doc.Diagnostics);
        Assert.Null(doc.ContainerHeader);
        Assert.True(doc.PageCount > doc.Sections.Count);
        Assert.Equal(doc.HandleMap!.Count, doc.Objects.Count);
        string json = doc.ToJson();
        await using var stream = File.OpenRead(path);
        Assert.Equal(json, DwgDocument.Open(stream, path).ToJson());
        Assert.Equal(json, (await DwgDocument.OpenAsync(path)).ToJson());
        Assert.All(doc.Sections.Where(section => section.Name.Length > 0), section =>
        {
            byte[] bytes = doc.ReadSection(section.Name);
            Assert.Equal(section.Size, bytes.Length);
            Assert.Equal(bytes, DwgDocument.ReadRawSection(path, section.Name));
        });
    }

    [Fact]
    public void HeaderOnlyOpenReadsTheVersionWithoutTheContainer()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(BasicEntities), new DwgReaderOptions { ReadSectionMap = false });

        Assert.Equal("AC1021", doc.Version.Magic);
        Assert.Empty(doc.Sections);
        Assert.Null(doc.PageCount);
    }

    // The strings are text entities of each drawing.
    [Theory]
    [InlineData(BasicEntities, "Entita base T1", "CIRCLE")]
    [InlineData(FloorPlan, null, "SOLID")]
    [InlineData(BlocksAndHatches, "BASIC TEXT 2004", "LWPOLYLINE")]
    public void EveryExportWritesTheDrawing(string fileName, string? text, string dxfType)
    {
        string source = TestFiles.PublicDrawing(fileName);
        var doc = DwgDocument.Open(source);
        WithFolder(folder =>
        {
            using (var json = JsonDocument.Parse(Export("out.json")))
            {
                var root = json.RootElement;
                Assert.Equal("AC1021", root.GetProperty("version").GetProperty("magic").GetString());
                Assert.Equal(doc.Sections.Count, root.GetProperty("sections").GetArrayLength());
                Assert.Equal(doc.Entities.Count, root.GetProperty("entities").GetArrayLength());
                Assert.Equal(doc.SummaryInfo!.LastSavedBy, root.GetProperty("summaryInfo").GetProperty("lastSavedBy").GetString());
            }

            using (var scene = JsonDocument.Parse(Export("scene.json", "scene")))
            {
                var sources = scene.RootElement.GetProperty("Elements").EnumerateArray()
                    .Select(element => element.GetProperty("SourceId").GetString()!.Split('/')[0]).ToHashSet();
                Assert.All(
                    doc.Entities.Where(entity => entity.IsModelSpace && entity.Kind is DwgEntityKind.Line or DwgEntityKind.Circle),
                    entity => Assert.Contains(entity.Handle.ToString("X", CultureInfo.InvariantCulture), sources));
            }

            string dxf = Encoding.UTF8.GetString(Export("out.dxf", "dxf"));
            string svg = Encoding.UTF8.GetString(Export("out.svg", "svg"));
            Assert.Contains(dxfType, dxf, StringComparison.Ordinal);
            Assert.Contains("<svg", svg, StringComparison.Ordinal);
            if (text is not null)
            {
                Assert.Contains(text, dxf, StringComparison.Ordinal);
                Assert.Contains(text, svg, StringComparison.Ordinal);
            }

            Assert.Contains("\nv ", Encoding.UTF8.GetString(Export("out.obj")), StringComparison.Ordinal);
            byte[] glb = Export("out.glb");
            Assert.Equal("glTF"u8.ToArray(), glb[..4]);
            Assert.Equal(glb.Length, BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(8)));
            Assert.Contains("</html>", Encoding.UTF8.GetString(Export("3d.html")), StringComparison.Ordinal);
            Assert.Contains("</html>", Encoding.UTF8.GetString(Export("2d.html", null, "--mode", "2d")), StringComparison.Ordinal);

            // The preview offsets in the file count from its start, so this also checks the page placement.
            byte[] preview = Export("preview.bmp", "preview");
            Assert.Equal("BM"u8.ToArray(), preview[..2]);
            Assert.Equal(preview.Length, BinaryPrimitives.ReadInt32LittleEndian(preview.AsSpan(2)));

            byte[] Export(string name, string? command = null, params string[] options)
            {
                string target = Path.Combine(folder, name);
                Run(DwgExitCodes.Ok, [.. command is null ? Array.Empty<string>() : [command], source, target, .. options]);
                return File.ReadAllBytes(target);
            }
        });
    }

    [Fact]
    public void InspectShowsVersionSectionsMetadataAndObjects()
    {
        string source = TestFiles.PublicDrawing(BasicEntities);

        string report = Run(DwgExitCodes.Ok, "inspect", source).Output;

        Assert.Contains("R2007 (AC1021)", report, StringComparison.Ordinal);
        Assert.Contains("savedBy=tecnigrafo", report, StringComparison.Ordinal);
        Assert.Contains("Objects: ", report, StringComparison.Ordinal);
        Assert.Contains("AcDb:AcDbObjects", report, StringComparison.Ordinal);
        Assert.DoesNotContain("Diagnostics:", report, StringComparison.Ordinal);
        Assert.Contains("Entita base M1", Run(DwgExitCodes.Ok, "entities", source, "--type", "MTEXT").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void RepairableDamageGivesTheSameDrawingAndIsReported()
    {
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(BasicEntities));
        string expected = Open(file).ToJson();
        byte[] damaged = [.. file];
        var pages = Pages(file, "AcDb:AcDbObjects");
        foreach (int offset in new[] { 0x80, MapPage(file), pages[0], pages[^1] })
        {
            damaged[offset] ^= 0x5a;
            damaged[offset + 1] ^= 0xa5;
        }

        var doc = Open(damaged);

        Assert.Equal(expected, doc.ToJson());
        Assert.Contains(doc.Diagnostics, message => message.StartsWith("R2007 file header: repaired 2", StringComparison.Ordinal));
        Assert.Contains(doc.Diagnostics, message => message.StartsWith("R2007 page map: repaired 2", StringComparison.Ordinal));
        Assert.Equal(2, doc.Diagnostics.Count(message => message.StartsWith("AcDb:AcDbObjects: repaired 2", StringComparison.Ordinal)));
        Assert.Throws<DwgException>(() => Open(damaged, new DwgReaderOptions { Strict = true }));
    }

    [Theory]
    [InlineData("AcDb:SummaryInfo")]
    [InlineData("AcDb:Header")]
    [InlineData("AcDb:Classes")]
    [InlineData("AcDb:Handles")]
    [InlineData("AcDb:AcDbObjects")]
    public void SectionBeyondRepairIsReportedAndTheRestIsRead(string section)
    {
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(BasicEntities));
        int start = Pages(file, section)[0];
        file.AsSpan(start, 64).Fill(0xa5);
        for (int i = start; i < start + 255; i += 5)
        {
            file[i] ^= 0x3c;
        }

        var doc = Open(file);

        Assert.Contains(doc.Diagnostics, message => message.StartsWith(section + ":", StringComparison.Ordinal));
        Assert.Equal("AppInfoDataList", doc.AppInfo?.Name);
        Assert.Equal(section == "AcDb:SummaryInfo", doc.SummaryInfo is null);
        Assert.Equal(section == "AcDb:Header", doc.HeaderVariables is null);
        Assert.Equal(section == "AcDb:Classes", doc.Classes.Count == 0);
        Assert.Equal(section == "AcDb:Handles", doc.HandleMap is null);
        Assert.Equal(section == "AcDb:AcDbObjects", doc.Objects.Count == 0);
        Assert.Throws<DwgException>(() => doc.ReadSection(section));
        Assert.Throws<DwgException>(() => Open(file, new DwgReaderOptions { Strict = true }));
    }

    [Fact]
    public void HeaderOrMapBeyondRepairIsAParseError()
    {
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(BasicEntities));
        foreach (int offset in new[] { 0x80, MapPage(file) })
        {
            byte[] damaged = [.. file];
            damaged.AsSpan(offset, 120).Fill(0xa5);

            Assert.Throws<DwgException>(() => Open(damaged));
            SyntheticClassDrawing.WithFile(damaged, path =>
                Assert.StartsWith("error", Run(DwgExitCodes.ParseError, "inspect", path).Error, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void HeaderCrcMismatchIsReportedAndRejectedWhenVerifying()
    {
        byte[] file = new R2007FileBuilder { HeaderCrc = 1 }
            .Add(new("AcDb:Test", 16, R2007FileBuilder.InterleavedEncoding, new R2007FileBuilder.Page(0, new byte[16])))
            .Build();

        Assert.Contains(Open(file).Diagnostics, message => message.StartsWith("R2007 file header:", StringComparison.Ordinal));
        var error = Assert.Throws<DwgException>(() => Open(file, new DwgReaderOptions { VerifyChecksums = true }));
        Assert.Contains("file header failed CRC verification", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(0x80)]
    [InlineData(0x200)]
    [InlineData(0x480)]
    [InlineData(0x1000)]
    [InlineData(-32)]
    [InlineData(-1)]
    public void TruncatedDrawingIsAParseError(int length)
    {
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(BasicEntities));

        Assert.Throws<DwgException>(() => Open(file[..(length < 0 ? file.Length + length : length)]));
    }

    /// <summary>The container fills bytes that no page stores with zeroes. They are not drawing data: a size word
    /// read from them would give an empty class table instead of an error.</summary>
    [Fact]
    public void ClassTableDoesNotUseBytesThatNoPageStores()
    {
        byte[] sentinel = DwgDocument.ReadRawSection(TestFiles.PublicDrawing(BasicEntities), "AcDb:Classes")[..16];
        byte[] file = new R2007FileBuilder()
            .Add(new("AcDb:Classes", 64, R2007FileBuilder.InterleavedEncoding, new R2007FileBuilder.Page(0, sentinel)))
            .Build();

        SyntheticClassDrawing.WithFile(file, path =>
        {
            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadClassTable(path));
            Assert.Contains("cover 16 of 64", error.Message, StringComparison.Ordinal);
        });
        Assert.Contains(Open(file).Diagnostics, message => message.Contains("cover 16 of 64", StringComparison.Ordinal));
    }

    [Fact]
    public void SectionsFarLargerThanTheirPagesAreAParseError()
    {
        var builder = new R2007FileBuilder();
        for (int i = 0; i < 6; i++)
        {
            builder.Add(new($"AcDb:Large{i}", 300 * 1024 * 1024, R2007FileBuilder.InterleavedEncoding));
        }

        Assert.Throws<DwgException>(() => Open(builder.Build()));
    }

    /// <summary>A page that declares the whole section leaves no uncovered bytes, however little it stores,
    /// so only the file length bounds the allocation.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void SectionsFarLargerThanTheFileAreAParseError(int count)
    {
        const ulong size = 300 * 1024 * 1024;
        string[] names =
            ["AcDb:SummaryInfo", "AcDb:AppInfo", "AcDb:Header", "AcDb:Classes", "AcDb:Handles", "AcDb:AcDbObjects"];
        var builder = new R2007FileBuilder();
        foreach (string name in names.Take(count))
        {
            var page = new R2007FileBuilder.Page(0, new byte[16]) { DeclaredSize = size };
            builder.Add(new(name, size, R2007FileBuilder.InterleavedEncoding, page));
        }

        var error = Assert.Throws<DwgException>(() => Open(builder.Build()));
        Assert.Contains("the limit for a file of", error.Message, StringComparison.Ordinal);
    }

    // Open refuses such an AC1021 file, but the catalog is shared with the other releases.
    [Fact]
    public void ASectionSizeBeyondTheSignedRangeIsClamped()
    {
        var entry = new SectionEntry
        {
            Name = "AcDb:Test",
            Size = ulong.MaxValue,
            PageCount = 0,
            MaxPageSize = 0,
            Compression = 1,
            SectionId = 0,
            Encryption = 0,
            Pages = [],
        };

        Assert.Equal(long.MaxValue, DwgDocument.ToSectionInfo(entry).Size);
    }

    /// <summary>The sections are damaged before they are encoded, so the parsers get wrong bytes under valid
    /// codewords and checksums.</summary>
    [Fact]
    public void DamagedSectionContentNeverEscapesAsAnotherException()
    {
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(BasicEntities));
        var doc = Open(file);
        var sections = doc.Sections.Where(section => section.Name.Length > 0)
            .Select(section => (section.Name, Bytes: doc.ReadSection(section.Name))).ToList();
        Assert.Equal(doc.Entities.Count, Open(Build(sections)).Entities.Count);

        var random = new Random(2007);
        for (int run = 0; run < 40; run++)
        {
            var damaged = sections.ConvertAll(section => (section.Name, Bytes: (byte[])[.. section.Bytes]));
            foreach (var (_, bytes) in damaged)
            {
                for (int i = 0; i < 1 + (bytes.Length / 2000); i++)
                {
                    bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                }
            }

            // Every section is optional for the reader: damage inside one shows up as a diagnostic at most.
            var result = Open(Build(damaged));
            Assert.Equal(sections.Count, result.Sections.Count);
            result.ToJson();
        }
    }

    private static DwgDocument Open(byte[] file, DwgReaderOptions? options = null) =>
        DwgDocument.Open(new MemoryStream(file), "drawing.dwg", options);

    private static byte[] Build(List<(string Name, byte[] Bytes)> sections)
    {
        const int pageSize = 0xf800;
        var builder = new R2007FileBuilder();
        foreach (var (name, bytes) in sections)
        {
            var pages = bytes.Chunk(pageSize).Select((chunk, i) => new R2007FileBuilder.Page((ulong)(i * pageSize), chunk));
            builder.Add(new(name, (ulong)bytes.Length, R2007FileBuilder.InterleavedEncoding, [.. pages]));
        }

        return builder.Build();
    }

    /// <summary>File offsets of the pages of a section, in section order.</summary>
    private static List<int> Pages(byte[] file, string section)
    {
        var container = R2007Container.Parse(new MemoryByteSource(file), int.MaxValue, int.MaxValue);
        var entry = container.SectionMap.FindByName(section)!;
        return entry.Pages.OrderBy(page => page.StartOffset)
            .Select(page => (int)container.PageMap.Find((int)page.PageNumber)!.FileOffset).ToList();
    }

    /// <summary>File offset of the page map, from the decoded file header.</summary>
    private static int MapPage(byte[] file)
    {
        byte[] envelope = R2007ReedSolomon.System.DecodeInterleaved(file.AsSpan(0x80, 3 * 255), 3, out _);
        int size = BinaryPrimitives.ReadInt32LittleEndian(envelope.AsSpan(24));
        var header = new byte[0x110];
        if (size < 0)
        {
            envelope.AsSpan(32, header.Length).CopyTo(header);
        }
        else
        {
            R2007LzDecoder.Decode(envelope.AsSpan(32, size), header);
        }

        return 0x480 + (int)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x38));
    }

    private static (string Output, string Error) Run(int exitCode, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int actual = Program.Run(args, output, error);
        Assert.True(actual == exitCode, $"exit code {actual}: {error}");
        return (output.ToString(), error.ToString());
    }

    private static void WithFolder(Action<string> test)
    {
        var folder = Directory.CreateTempSubdirectory("dwg-ac1021-");
        try
        {
            test(folder.FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
