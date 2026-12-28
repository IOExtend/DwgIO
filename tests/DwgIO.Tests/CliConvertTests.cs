using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>The convert command: whole drawing to ASCII DXF, with a skip report (#31).</summary>
public class CliConvertTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dwgio-convert-" + Guid.NewGuid().ToString("N"));

    public CliConvertTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static DwgDocument SampleDrawing(params DwgEntity[] entities) => SampleDrawing([], entities);

    private static DwgDocument SampleDrawing(string[] diagnostics, params DwgEntity[] entities) =>
        new(
            "synthetic.dwg",
            new DwgFileHeader
            {
                Version = new DwgVersionInfo
                {
                    Magic = "AC1032",
                    Release = "R2018",
                    Family = DwgContainerFamily.R2004Family,
                    Year = 2018,
                },
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            entities,
            objects: [.. entities.Select(e => new DwgObjectInfo
            {
                StreamOffset = 0, SizeBytes = 1, BitsStart = 0, BitsLength = 0, TypeCode = e.TypeCode, Handle = e.Handle,
                StreamHandle = new(0, 2, e.Handle),
            })],
            diagnostics: diagnostics);

    private static DwgEntity Line(ulong handle, double x = 0) => new()
    {
        Handle = handle,
        TypeCode = 0x13,
        TypeName = "LINE",
        Kind = DwgEntityKind.Line,
        Geometry = [x, 0, 0, 1, 1, 1],
        ColorIndex = 256,
    };

    private static DwgEntity Unknown(ulong handle, string typeName) => new()
    {
        Handle = handle,
        TypeCode = 0x26,
        TypeName = typeName,
        Kind = DwgEntityKind.Unknown,
        ColorIndex = 256,
    };

    [Fact]
    public void Convert_WritesAsciiDxfFromSampleDrawing()
    {
        string source = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        string target = Path.Combine(_directory, "primitives.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.Run(["convert", source, target], output, error);

        Assert.Equal(DwgExitCodes.Ok, exit);
        // The drawing has two empty metadata sections, which do not matter for the export.
        Assert.Equal(DwgDocument.Open(source).Diagnostics.Select(d => $"warning: {d}"), Lines(error));
        Assert.Contains("DXF: wrote ", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("entities, skipped 0", output.ToString(), StringComparison.Ordinal);
        byte[] bytes = File.ReadAllBytes(target);
        Assert.NotEqual(0xEF, bytes[0]); // no byte order mark
        string dxf = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("0\r\nSECTION\r\n2\r\nHEADER\r\n", dxf, StringComparison.Ordinal);
        Assert.Contains("$ACADVER\r\n1\r\nAC1021\r\n", dxf, StringComparison.Ordinal);
        Assert.Contains("\r\nSECTION\r\n2\r\nENTITIES\r\n", dxf, StringComparison.Ordinal);
    }

    [Fact]
    public void Convert_NavisworksFlagChangesOnlySupplementaryCharacterEncoding()
    {
        string source = TestFiles.PublicDrawing("mtext-long-ac1032.dwg");
        string normal = Path.Combine(_directory, "normal.dxf"), compatible = Path.Combine(_directory, "compatible.dxf");
        Assert.Equal(DwgExitCodes.Ok, Program.Run(["convert", source, normal], TextWriter.Null, TextWriter.Null));
        Assert.Equal(DwgExitCodes.Ok, Program.Run(["convert", source, compatible, "--navisworks-compatible"], TextWriter.Null, TextWriter.Null));

        string[] normalLabels = Labels(normal), compatibleLabels = Labels(compatible);
        Assert.Contains(new string('Ж', 249) + "🙂ZZZZZ", normalLabels);
        Assert.Contains(new string('Ж', 249) + "\\U+D83D\\U+DE42ZZZZZ", compatibleLabels);
        Assert.Equal(normalLabels, compatibleLabels.Select(s => s.Replace("\\U+D83D\\U+DE42", "🙂", StringComparison.Ordinal)));

        static string[] Labels(string path)
        {
            using var stream = File.OpenRead(path);
            return [.. DxfReader.Read(stream).Entities.Where(e => e.Type == "MTEXT")
                .Select(e => string.Concat(e.Values(3)) + e.Value(1))];
        }
    }

    [Theory]
    [InlineData("dxf", 0x5148, "Notes", -3)]
    [InlineData("dxf", 0x5100, "0", 7)]
    [InlineData("dxf", 0x7148, null, 0)]
    [InlineData("dxf", 0x5F48, null, 0)]
    [InlineData("dxf", 0x5199, null, 0)]
    [InlineData("convert", 0x5148, "Notes", -3)]
    [InlineData("convert", 0x5100, "0", 7)]
    [InlineData("convert", 0x7148, null, 0)]
    [InlineData("convert", 0x5F48, null, 0)]
    [InlineData("convert", 0x5199, null, 0)]
    [InlineData("dxf", 0x5148, null, 0, true)]
    [InlineData("dxf", 0x5100, "0", 7, true)]
    [InlineData("convert", 0x5148, null, 0, true)]
    [InlineData("convert", 0x5100, "0", 7, true)]
    public void LegacyTextDxf_UsesTheStoredLayerOrSkipsUnreadableReferences(
        string command, int layerReference, string? expectedLayer, int layerColor, bool damageLayers = false)
    {
        string source = Path.Combine(_directory, "legacy.dwg");
        string target = Path.Combine(_directory, "legacy.dxf");
        File.WriteAllBytes(source, R14TextWithOffLayer(layerReference, damageLayers));

        var drawing = DwgDocument.Open(source, new DwgReaderOptions { VerifyChecksums = true });
        if (damageLayers)
        {
            Assert.Empty(drawing.Layers);
        }
        else
        {
            Assert.True(Assert.Single(drawing.Layers, layer => layer.Name == "Notes").IsOff);
        }
        var text = Assert.Single(drawing.Entities, e => e.Kind == DwgEntityKind.Text);
        Assert.Equal(0x49ul, text.Handle);
        Assert.Equal(layerReference switch { 0x5148 => 0x48ul, 0x5199 => 0x99ul, _ => null }, text.LayerHandle);
        Assert.Equal(layerReference == 0x5F48 ? null : (ulong?)0x2D, text.TextStyleHandle);

        using var jsonOutput = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run([source, "-"], jsonOutput, TextWriter.Null));
        using var json = JsonDocument.Parse(jsonOutput.ToString());
        var label = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray(),
            e => e.GetProperty("handle").GetString() == "49");
        Assert.Equal("Legacy label", label.GetProperty("text").GetString());
        Assert.Equal(8.5, label.GetProperty("geometry")[0].GetDouble());
        Assert.Equal(layerReference is 0x5148 or 0x5199, label.TryGetProperty("layerHandle", out _));

        using var errors = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run([command, source, target], TextWriter.Null, errors));
        using var stream = File.OpenRead(target);
        var dxf = DxfReader.Read(stream);
        var labels = dxf.Entities.Concat(dxf.Blocks.Values.SelectMany(b => b.Entities))
            .Where(e => e.Type == "TEXT" && e.Value(1) == "Legacy label");
        string[] layerWarnings = Lines(errors).Where(l => l.Contains("The layer reference", StringComparison.Ordinal)).ToArray();
        if (expectedLayer is null)
        {
            // Without a layer table the reader cannot judge a readable target; only the export rejects it.
            if (damageLayers)
            {
                Assert.Empty(layerWarnings);
            }
            else
            {
                string warning = Assert.Single(layerWarnings);
                Assert.Contains("49", warning, StringComparison.Ordinal);
                Assert.Contains(layerReference switch { 0x7148 => "is invalid", 0x5199 => "does not resolve", _ => "was not read completely" },
                    warning, StringComparison.Ordinal);
            }
            Assert.Empty(labels);
            string reason = layerReference is 0x5148 or 0x5199 ? "MissingReference" : "DecodingFailed";
            Assert.Contains(command == "dxf" ? "skipped 1 entities with invalid geometry or invalid/unresolved layers"
                : $"skipped 1 TEXT entities ({reason})", errors.ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(layerWarnings);
            Assert.Equal(expectedLayer, Assert.Single(labels).Layer);
            Assert.Equal(layerColor, Assert.Single(dxf.Records("LAYER"), l => l.Name == expectedLayer).Int(62));
        }
    }

    private static byte[] R14TextWithOffLayer(int layerReference, bool damageLayers)
    {
        const ulong LayerHandle = 0x48, TextHandle = 0x49;
        string fixture = TestFiles.PublicDrawing("text-ac1014.dwg");
        var original = DwgDocument.Open(fixture, new DwgReaderOptions { VerifyChecksums = true });
        int year = original.Version.Year;
        byte[] file = File.ReadAllBytes(fixture);
        byte[] objects = original.ReadSection("AcDb:AcDbObjects");
        var diskMap = DwgHandleMap.Parse(original.ReadSection("AcDb:Handles"));

        var layerInfo = Assert.Single(original.Objects, o => o.Handle == LayerHandle);
        var layer = ObjectRecord.Open(layerInfo, objects, year, original.FileHeader.Codepage);
        Assert.Equal("Notes", layer.ReadString());
        _ = ObjectRecordPreamble.ReadTableEntryXrefFields(layer.Data, year);
        Patch(layerInfo, layer.Data.PositionBit + 1, 1, 1); // second R14 layer flag is OFF

        if (damageLayers)
        {
            // A name longer than the record leaves every LAYER undecodable, so the drawing has no layer table.
            foreach (var info in original.Objects.Where(o => o.TypeCode == LayerParser.LayerTypeCode))
            {
                int nameBit = ObjectRecord.Open(info, objects, year, original.FileHeader.Codepage).Data.PositionBit;
                Patch(info, nameBit, 10, 0x1FF); // one-byte length form, 255 characters
            }
        }

        var text = Assert.Single(original.Objects, o => o.Handle == TextHandle);
        var bits = new BitReaderMsb(objects.AsSpan(text.BitsStart, text.BitsLength).ToArray());
        _ = ObjectRecordPreamble.ReadUpToHandle(bits, year, text.BitsLength * 8);
        var common = EntityDecoder.ReadCommonEntityData(bits, year, TextHandle);
        Assert.Equal(2u, common.EntityMode); // model space, no owner reference
        Assert.Equal(0u, common.ReactorCount);
        bits.SeekBit(checked((int)common.ObjectSizeBits!.Value));
        _ = bits.ReadHandle(); // extension dictionary comes before the layer
        int layerBit = bits.PositionBit;
        Assert.Equal((byte)0x51, bits.ReadRawByte());
        Assert.Equal((byte)LayerHandle, bits.ReadRawByte());
        // Keep both bytes so the following fields stay in place, including for the stored zero target.
        Patch(text, layerBit, 16, layerReference);
        return file;

        void Patch(DwgObjectInfo info, int bit, int width, int value)
        {
            int start = checked((int)diskMap.Find(info.Handle)!.Offset);
            int payload = start + info.BitsStart - checked((int)info.StreamOffset);
            for (int i = 0; i < width; i++)
            {
                int offset = bit + i;
                int mask = 1 << (7 - offset % 8);
                int index = payload + offset / 8;
                file[index] = (byte)((file[index] & ~mask) | (((value >> (width - i - 1)) & 1) == 0 ? 0 : mask));
            }
            int crc = payload + info.BitsLength;
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(crc), DwgCrc.Crc16(0xC0C1, file.AsSpan(start, crc - start)));
        }
    }

    [Fact]
    public void ConvertDocument_ReportsSkippedEntitiesByTypeAndReasonAndStillSucceeds()
    {
        var document = SampleDrawing(
            Line(0x100),
            Unknown(0x101, "3DSOLID"),
            Unknown(0x102, "3DSOLID"),
            Line(0x103, double.NaN));
        string target = Path.Combine(_directory, "skipped.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.ConvertDocument(document, target, output, error);

        Assert.Equal(DwgExitCodes.Ok, exit);
        Assert.True(File.Exists(target));
        Assert.Contains("skipped 3", output.ToString(), StringComparison.Ordinal);
        string warnings = error.ToString();
        Assert.Contains("warning: skipped 2 3DSOLID entities (NotDecoded).", warnings, StringComparison.Ordinal);
        Assert.Contains("warning: skipped 1 LINE entities (InvalidData).", warnings, StringComparison.Ordinal);
    }

    [Fact]
    public void Convert_UnreadableObjectDataFailsAndKeepsTheTarget()
    {
        string source = DamagedDrawing(offset: 0x1500, count: 16);
        string target = Path.Combine(_directory, "out.dxf");
        File.WriteAllText(target, "previous export");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.Run(["convert", source, target], output, error);

        Assert.Equal(DwgExitCodes.ParseError, exit);
        Assert.Empty(output.ToString());
        Assert.Contains(Lines(error), l => l.StartsWith("warning: AcDb:AcDbObjects: ", StringComparison.Ordinal));
        Assert.StartsWith("error: no objects could be read from ", Lines(error)[^1], StringComparison.Ordinal);
        Assert.Equal("previous export", File.ReadAllText(target));
        Assert.Equal(2, Directory.EnumerateFiles(_directory).Count()); // the damaged drawing and the target
    }

    [Fact]
    public void ConvertDocument_EmptyObjectInventoryFailsEvenWithoutDiagnostics()
    {
        string target = Path.Combine(_directory, "out.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(DwgExitCodes.ParseError, Program.ConvertDocument(SampleDrawing(), target, output, error));
        Assert.StartsWith("error: no objects could be read from ", Assert.Single(Lines(error)), StringComparison.Ordinal);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void ConvertDocument_PartialLossWritesTheFileAndReportsEveryDiagnostic()
    {
        string[] diagnostics = [.. Enumerable.Range(1, 12).Select(i => $"entity {i:X}: damaged")];
        string target = Path.Combine(_directory, "partial.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.ConvertDocument(SampleDrawing(diagnostics, Line(0x100)), target, output, error);

        Assert.Equal(DwgExitCodes.Ok, exit);
        Assert.True(File.Exists(target));
        Assert.Contains("wrote 1 entities", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(diagnostics.Select(d => $"warning: {d}"), Lines(error));
    }

    [Fact]
    public void ConvertDocument_WarnsWhenNothingIsWritten()
    {
        string target = Path.Combine(_directory, "empty.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.ConvertDocument(SampleDrawing(Unknown(0x100, "3DSOLID")), target, output, error);

        Assert.Equal(DwgExitCodes.Ok, exit);
        Assert.True(File.Exists(target));
        Assert.Equal(["warning: the DXF file has no entities.", "warning: skipped 1 3DSOLID entities (NotDecoded)."], Lines(error));
    }

    private static string[] Lines(StringWriter writer) =>
        writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A copy of a public drawing with a run of its bytes overwritten.</summary>
    private string DamagedDrawing(int offset, int count)
    {
        byte[] bytes = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        bytes.AsSpan(offset, count).Fill(0xFF);
        string path = Path.Combine(_directory, "damaged.dwg");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Convert_MissingInputFailsWithClearMessage()
    {
        string source = Path.Combine(_directory, "missing.dwg");
        string target = Path.Combine(_directory, "out.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.Run(["convert", source, target], output, error);

        Assert.Equal(DwgExitCodes.FileNotFound, exit);
        Assert.Contains("error:", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("missing.dwg", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void Convert_CorruptInputFailsWithClearMessage()
    {
        string source = Path.Combine(_directory, "damaged.dwg");
        File.WriteAllText(source, "not a DWG file");
        string target = Path.Combine(_directory, "out.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.Run(["convert", source, target], output, error);

        Assert.Equal(DwgExitCodes.ParseError, exit);
        Assert.Contains("error:", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void Convert_UnwritableOutputFailsWithClearMessageAndLeavesNoTemporaryFile()
    {
        string source = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        string target = Path.Combine(_directory, "missing-directory", "out.dxf");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.Run(["convert", source, target], output, error);

        Assert.Equal(DwgExitCodes.ParseError, exit);
        Assert.Contains($"error: cannot write '{target}'", error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Theory]
    [InlineData("convert")]
    [InlineData("convert", "drawing.dwg")]
    [InlineData("convert", "drawing.dwg", "drawing.txt")]
    [InlineData("convert", "--bogus", "drawing.dxf")]
    [InlineData("convert", "drawing.dwg", "drawing.dxf", "--bogus")]
    public void Convert_InvalidArgumentsReturnUsage(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = Program.Run(args, output, error);

        Assert.Equal(DwgExitCodes.Usage, exit);
        Assert.Contains("error: use dwgio convert <file.dwg> <out.dxf> [--navisworks-compatible].", error.ToString(), StringComparison.Ordinal);
    }
}
