using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Export;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;

namespace DwgIO.Tests;

public class LayersTests
{
    [Theory]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void PublicDrawings_DecodeLayerTableAndResolveEntityLayerHandles(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));

        var layer = Assert.Single(doc.Layers);
        Assert.Equal("0", layer.Name);
        Assert.Equal(0x3CUL, layer.Handle);
        Assert.Equal(7, layer.ColorIndex);
        Assert.True(layer.IsOn);
        Assert.False(layer.IsFrozen);
        Assert.False(layer.IsLocked);
        Assert.True(layer.IsPlottable);
        Assert.True(layer.IsVisible);
        Assert.Equal((short)-3, layer.LineWeight);

        Assert.NotEmpty(doc.Entities);
        foreach (var entity in doc.Entities)
        {
            Assert.Equal(0x3CUL, entity.LayerHandle);
            Assert.Equal("0", entity.LayerName);
            Assert.Equal(7, entity.LayerColorIndex);
        }
    }

    [Fact]
    public void ReadLayers_Disabled_SkipsLayerDecoding()
    {
        var doc = DwgDocument.Open(
            TestFiles.PublicDrawing("primitives-ac1032.dwg"),
            new DwgReaderOptions { ReadLayers = false });

        Assert.Empty(doc.Layers);
        Assert.NotEmpty(doc.Entities);
        Assert.All(doc.Entities, entity =>
        {
            Assert.Null(entity.LayerName);
            Assert.Null(entity.LayerColorIndex);
        });
    }

    [Theory]
    [InlineData(2, 1, 0x3CUL, 0x50UL, 0x3CUL)]   // absolute handle
    [InlineData(2, 0, 0x00UL, 0x50UL, 0x00UL)]   // null handle (counter = 0)
    [InlineData(6, 0, 0x00UL, 0x50UL, 0x51UL)]   // owner + 1
    [InlineData(8, 0, 0x00UL, 0x50UL, 0x4FUL)]   // owner - 1
    [InlineData(10, 1, 0x07UL, 0x50UL, 0x57UL)]  // owner + offset
    [InlineData(12, 1, 0x14UL, 0x50UL, 0x3CUL)]  // owner - offset
    public void DwgHandle_ResolveTarget_HandlesAbsoluteAndRelativeCodes(
        byte code,
        byte counter,
        ulong rawValue,
        ulong ownerHandle,
        ulong expected)
    {
        var handle = new DwgHandle(code, counter, rawValue);
        Assert.Equal(expected, handle.ResolveTarget(ownerHandle));
    }

    [Theory]
    [InlineData(1994)]
    [InlineData(1997)]
    public void LegacyLayer_UsesSignedColorAndBoundsTheTypeSpecificData(int year)
    {
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(LayerParser.LayerTypeCode);
        body.WriteHandle(0, 1, 0x40);
        body.WriteTwoBits(2); // no EED
        int sizeBit = body.BitsUsed;
        body.WriteRawUInt32(0);
        body.WriteTwoBits(2); // no reactors
        body.WritePackedShortRaw(2);
        body.WriteRawByte((byte)'X');
        body.WriteRawByte(0); // trailing NUL
        body.WriteBit(false);
        body.WriteTwoBits(2); // xref index
        body.WriteBit(false);
        body.WriteBits(0, 4); // no flags
        body.WritePackedShortRaw(unchecked((ushort)-12));
        int dataEnd = body.BitsUsed;
        body.PatchRawUInt32(sizeBit, (uint)dataEnd);
        ulong[] references = [2, 0, 0, 0x15];
        foreach (ulong reference in references)
            body.WriteHandle(4, 1, reference);

        byte[] stream = body.ToArray();
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)stream.Length, TypeCode = LayerParser.LayerTypeCode,
            Handle = 0x40, StreamHandle = new DwgHandle(0, 1, 0x40), BitsStart = 0, BitsLength = stream.Length,
        };

        var layer = LayerParser.Parse(info, stream, year, 30);
        Assert.Equal("X", layer.Name);
        Assert.Equal(12, layer.ColorIndex);
        Assert.True(layer.IsOff);
        Assert.Equal(0x15ul, layer.References!.Linetype!.Value.Target);

        body.PatchRawUInt32(sizeBit, (uint)(dataEnd - 1));
        Assert.Throws<DwgException>(() => LayerParser.Parse(info, body.ToArray(), year, 30));
        body.PatchRawUInt32(sizeBit, uint.MaxValue);
        Assert.Throws<DwgException>(() => LayerParser.Parse(info, body.ToArray(), year, 30));
    }

    [Theory]
    [InlineData(1994)]
    [InlineData(1997)]
    public void LegacyLayer_ReportsDamagedLinetypeReferenceButNotAStoredNull(int year)
    {
        // A stored null linetype is valid and is not reported.
        var reports = new List<string>();
        // The linetype is the last handle in this layout, as in LegacyLayer_UsesSignedColorAndBoundsTheTypeSpecificData.
        var stored = ParseLegacyLayer(year, reports, (4, 2), (4, 0), (4, 0), (4, 0));
        Assert.Empty(reports);
        Assert.True(stored.References!.Linetype!.Value.IsNull);
        Assert.False(stored.References.Linetype!.Value.IsInvalid);

        // An unassigned code keeps the name and the other references, and is reported.
        reports.Clear();
        var invalid = ParseLegacyLayer(year, reports, (4, 2), (4, 0), (4, 0), (1, 0x15));
        Assert.Equal("X", invalid.Name);
        Assert.Equal(12, invalid.ColorIndex);
        Assert.True(invalid.References!.Linetype!.Value.IsInvalid);
        var message = Assert.Single(reports);
        Assert.StartsWith("layer 40 @0: linetype reference has unassigned or out-of-range code", message);

        // A linetype reference that is missing from the stream is reported too.
        reports.Clear();
        var missing = ParseLegacyLayer(year, reports, (4, 2), (4, 0), (4, 0));
        Assert.Equal("X", missing.Name);
        Assert.Null(missing.References!.Linetype);
        Assert.StartsWith("layer 40 @0: linetype reference could not be read", Assert.Single(reports));
    }

    // Each reference is written as a one-byte value, as the other handle streams in these tests are.
    private static DwgLayerInfo ParseLegacyLayer(int year, List<string> reports, params (byte Code, ulong Value)[] references)
    {
        byte[] stream = BuildLegacyLayer(references);
        return LayerParser.Parse(LegacyLayerInfo(0, stream.Length), stream, year, 30, reports.Add);
    }

    private static DwgObjectInfo LegacyLayerInfo(int offset, int length) => new()
    {
        StreamOffset = offset, SizeBytes = (uint)length, TypeCode = LayerParser.LayerTypeCode,
        Handle = 0x40, StreamHandle = new DwgHandle(0, 1, 0x40), BitsStart = offset, BitsLength = length,
    };

    private static byte[] BuildLegacyLayer(params (byte Code, ulong Value)[] references)
    {
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(LayerParser.LayerTypeCode);
        body.WriteHandle(0, 1, 0x40);
        body.WriteTwoBits(2); // no EED
        int sizeBit = body.BitsUsed;
        body.WriteRawUInt32(0);
        body.WriteTwoBits(2); // no reactors
        body.WritePackedShortRaw(2);
        body.WriteRawByte((byte)'X');
        body.WriteRawByte(0); // trailing NUL
        body.WriteBit(false);
        body.WriteTwoBits(2); // xref index
        body.WriteBit(false);
        body.WriteBits(0, 4); // no flags
        body.WritePackedShortRaw(unchecked((ushort)-12));
        int dataEnd = body.BitsUsed;
        body.PatchRawUInt32(sizeBit, (uint)dataEnd);
        foreach (var (code, value) in references)
            body.WriteHandle(code, 1, value);

        return body.ToArray();
    }

    [Theory]
    [InlineData(1994)]
    [InlineData(1997)]
    public void ReplacedLayerCopyWithDamagedLinetypeIsNotReported(int year)
    {
        // An incremental save keeps the replaced copy, with the same handle, ahead of the current one.
        // The replaced copy lacks its linetype reference; only the current copy is part of the drawing.
        byte[] replaced = BuildLegacyLayer((4, 2), (4, 0), (4, 0));
        byte[] current = BuildLegacyLayer((4, 2), (4, 0), (4, 0), (4, 0x15));
        byte[] stream = [.. replaced, .. current];
        var objects = new[] { LegacyLayerInfo(0, replaced.Length), LegacyLayerInfo(replaced.Length, current.Length) };
        var map = new DwgHandleMap
        {
            Entries = [new DwgHandleMapEntry(0x40, (ulong)replaced.Length)], // the map lists only the current copy
        };

        var reports = new List<string>();
        var layers = DwgDocument.ReadOptionalLayers(
            objects, new CurrentRecords(objects, map), stream, year, 30, reports.Add);

        Assert.Empty(reports);
        Assert.Equal(2, layers.Count);
        var chosen = Assert.Single(layers, layer => layer.StreamOffset == replaced.Length);
        Assert.Equal(0x15ul, chosen.References!.Linetype!.Value.Target);
    }

    [Theory]
    [InlineData(1994)]
    [InlineData(1997)]
    public void CurrentLayerCopyWithDamagedLinetypeIsReported(int year)
    {
        // The current copy lacks its linetype reference, so its problem is still reported. The replaced copy is intact.
        byte[] replaced = BuildLegacyLayer((4, 2), (4, 0), (4, 0), (4, 0x15));
        byte[] current = BuildLegacyLayer((4, 2), (4, 0), (4, 0));
        byte[] stream = [.. replaced, .. current];
        var objects = new[] { LegacyLayerInfo(0, replaced.Length), LegacyLayerInfo(replaced.Length, current.Length) };
        var map = new DwgHandleMap
        {
            Entries = [new DwgHandleMapEntry(0x40, (ulong)replaced.Length)], // the map lists only the current copy
        };

        var reports = new List<string>();
        var layers = DwgDocument.ReadOptionalLayers(
            objects, new CurrentRecords(objects, map), stream, year, 30, reports.Add);

        Assert.Equal(2, layers.Count);
        var message = Assert.Single(reports);
        Assert.StartsWith($"layer 40 @{replaced.Length}: linetype reference could not be read", message);
    }

    [Fact]
    public void SyntheticR2018AndR2004Layers_DecodeFlagsColorsAndByLayerResolution()
    {
        byte[] stream2018 = BuildSyntheticR2018LayerStream(
            handle: 0x3C,
            name: "Walls",
            flags: 0x0001 | 0x0002 | 0x0008 | (9 << 5), // frozen + off + locked + not plottable + lw=30
            colorMethod: 0xC3000001); // ACI 1 (Red)

        var info2018 = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)stream2018.Length,
            TypeCode = LayerParser.LayerTypeCode,
            Handle = 0x3C,
            StreamHandle = new DwgHandle(0, 1, 0x3C),
            BitsStart = 0,
            BitsLength = stream2018.Length,
        };

        var layer2018 = LayerParser.Parse(info2018, stream2018, year: 2018, codepage: 30);
        Assert.Equal("Walls", layer2018.Name);
        Assert.Equal(1, layer2018.ColorIndex);
        Assert.True(layer2018.IsFrozen);
        Assert.True(layer2018.IsOff);
        Assert.False(layer2018.IsOn);
        Assert.True(layer2018.IsLocked);
        Assert.False(layer2018.IsPlottable);
        Assert.False(layer2018.IsVisible);
        Assert.Equal((short)35, layer2018.LineWeight);

        byte[] stream2004 = BuildSyntheticR2004LayerStream(
            handle: 0x40,
            name: "Glass",
            flags: 0x0010 | (0x1F << 5),
            colorMethod: 0xC2112233); // TrueColor #112233

        var info2004 = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)stream2004.Length,
            TypeCode = LayerParser.LayerTypeCode,
            Handle = 0x40,
            StreamHandle = new DwgHandle(0, 1, 0x40),
            BitsStart = 0,
            BitsLength = stream2004.Length,
        };

        var layer2004 = LayerParser.Parse(info2004, stream2004, year: 2004, codepage: 30);
        Assert.Equal("Glass", layer2004.Name);
        Assert.Equal(0x112233U, layer2004.TrueColorRgb);
        Assert.True(layer2004.IsVisible);
        Assert.True(layer2004.IsPlottable);
        Assert.Equal((short)-3, layer2004.LineWeight);
    }

    [Theory]
    [InlineData(true, (ushort)0, false)]
    [InlineData(true, (ushort)2, true)]
    [InlineData(false, (ushort)1, false)]
    public void SyntheticR2004Layer_ReadsXrefIndexWhateverThe64Flag(bool flag64, ushort xrefIndexPlusOne, bool xrefDependent)
    {
        // ODA 20.4: before R2007 every table record stores "64-flag B, xrefindex+1 BS, Xdep B". The index used to be
        // skipped when the 64-flag was set, which shifted every following field of most R2004 layers.
        byte[] stream = BuildSyntheticR2004LayerStream(
            handle: 0x41,
            name: "Doors @ 1",
            flags: 0x0001 | 0x0008 | (9 << 5), // frozen + locked + lw=35
            colorMethod: 0xC3000050, // ACI 80
            flag64: flag64,
            xrefIndexPlusOne: xrefIndexPlusOne,
            xrefDependent: xrefDependent);

        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)stream.Length,
            TypeCode = LayerParser.LayerTypeCode,
            Handle = 0x41,
            StreamHandle = new DwgHandle(0, 1, 0x41),
            BitsStart = 0,
            BitsLength = stream.Length,
        };

        var layer = LayerParser.Parse(info, stream, year: 2004, codepage: 30);
        Assert.Equal("Doors @ 1", layer.Name);
        Assert.Equal(80, layer.ColorIndex);
        Assert.True(layer.IsFrozen);
        Assert.True(layer.IsLocked);
        Assert.True(layer.IsOn);
        Assert.Equal((short)35, layer.LineWeight);
    }

    [Fact]
    public void Consumers_ResolveByLayerColorsAndLayersInJsonSceneSvgCliAndHtmlViewer()
    {
        var walls = new DwgLayerInfo
        {
            Handle = 0x3C,
            Name = "Walls",
            ColorIndex = 1, // Red
            IsFrozen = false,
            IsOff = false,
        };
        var hiddenLayer = new DwgLayerInfo
        {
            Handle = 0x3D,
            Name = "Defpoints",
            ColorIndex = 8,
            IsFrozen = true,
            IsPlottable = false,
        };
        var line = new DwgEntity
        {
            Handle = 0x48,
            TypeCode = 0x13,
            TypeName = "LINE",
            Kind = DwgEntityKind.Line,
            Geometry = [0, 0, 0, 10, 0, 0],
            ColorIndex = 256, // BYLAYER
            LineTypeScale = 1.0,
            LayerHandle = walls.Handle,
            LayerName = walls.Name,
            LayerColorIndex = walls.ColorIndex,
        };
        var doc = new DwgDocument(
            "layers.dwg",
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
            [line],
            layers: [walls, hiddenLayer]);

        Assert.Equal(1, line.EffectiveColorIndex);

        // Scene resolves BYLAYER to red (255, 0, 0).
        var sceneResult = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "layers" });
        Assert.Equal(new RgbaColor(255, 0, 0), Assert.Single(sceneResult.Document.Instances).Color);

        // SVG resolves BYLAYER to #FF0000.
        using var svgStream = new MemoryStream();
        DwgSvgExporter.Write(doc, svgStream);
        string svg = Encoding.UTF8.GetString(svgStream.ToArray());
        Assert.Contains("stroke=\"#FF0000\"", svg, StringComparison.Ordinal);

        // JSON exports layers and entity layer metadata.
        using var jsonDoc = JsonDocument.Parse(doc.ToJson());
        var layersJson = jsonDoc.RootElement.GetProperty("layers");
        Assert.Equal(2, layersJson.GetArrayLength());
        Assert.Equal("Walls", layersJson[0].GetProperty("name").GetString());
        var entJson = jsonDoc.RootElement.GetProperty("entities")[0];
        Assert.Equal("Walls", entJson.GetProperty("layer").GetString());
        Assert.Equal("3C", entJson.GetProperty("layerHandle").GetString());
        Assert.Equal(1, entJson.GetProperty("effectiveColorIndex").GetInt32());

        // CLI inspect lists layers.
        using var stdout = new StringWriter();
        int exit = Program.InspectDocument(doc, stdout);
        Assert.Equal(DwgExitCodes.Ok, exit);
        string inspectText = stdout.ToString();
        Assert.Contains("Layers: 2", inspectText, StringComparison.Ordinal);
        Assert.Contains("Walls  (aci=1, on)", inspectText, StringComparison.Ordinal);
        Assert.Contains("Defpoints  (aci=8, frozen)", inspectText, StringComparison.Ordinal);

        // Unified IOViewer HTML exports layer name as category and resolved #ff0000 material color.
        using var htmlStream = new MemoryStream();
        DwgIO.Export.DwgViewerExport.ExportToStream(doc, htmlStream, new DwgViewerOptions { Mode = DwgViewerMode.Cad2D }, "m");
        string html = Encoding.UTF8.GetString(htmlStream.ToArray());
        Assert.Contains("id=\"ioviewer-meta\"", html, StringComparison.Ordinal);
        Assert.Contains("\"category\":\"Walls\"", html, StringComparison.Ordinal);
        Assert.Contains("\"color\":[1,0,0]", html, StringComparison.Ordinal);
    }

    private static byte[] BuildSyntheticR2018LayerStream(ulong handle, string name, ushort flags, uint colorMethod)
    {
        var data = new RecordBitWriter();
        data.WriteTwoBits(0); // type 00 -> next byte
        data.WriteRawByte(0x33);
        data.WriteRawByte(0x01); // handle code 0, cnt 1
        data.WriteRawByte((byte)handle);
        data.WriteTwoBits(2); // XDATA end (0)
        data.WriteTwoBits(2); // reactors (0)
        data.WriteBit(true);  // noXdic
        data.WriteBit(false); // hasAcDs

        data.WriteBit(true);  // 64-flag (no xrefindex)
        data.WriteBit(false); // xref dependent
        data.WritePackedShortRaw(flags);
        data.WriteTwoBits(2); // CMC index = 0
        data.WriteTwoBits(0); // CMC rgbAndMethod (32-bit)
        WriteRawUInt32(data, colorMethod);
        data.WriteRawByte(0); // color flags

        int dataBits = data.BitsUsed;
        var strWriter = new RecordBitWriter();
        byte[] nameBytes = Encoding.Unicode.GetBytes(name);
        if (name.Length == 0)
        {
            strWriter.WriteTwoBits(2);
        }
        else
        {
            strWriter.WriteTwoBits(1);
            strWriter.WriteRawByte((byte)name.Length);
            foreach (byte b in nameBytes)
            {
                strWriter.WriteRawByte(b);
            }
        }

        int stringBits = strWriter.BitsUsed;
        foreach (bool bit in GetBits(strWriter.ToArray(), stringBits))
        {
            data.WriteBit(bit);
        }

        data.WriteRawByte((byte)(stringBits & 0xFF));
        data.WriteRawByte((byte)(stringBits >> 8));
        data.WriteBit(true); // hasStrings

        // 16 bits of dummy handle (owner 0x2) at end.
        int totalBeforeHandles = data.BitsUsed;
        data.WriteRawByte(0x41);
        data.WriteRawByte(0x02);
        int handleBits = data.BitsUsed - totalBeforeHandles;
        // Include trailing padding to byte boundary in handleStreamBits.
        int padBits = (8 - (data.BitsUsed % 8)) % 8;
        handleBits += padBits;

        byte[] bodyBytes = data.ToArray();
        byte[] full = new byte[1 + bodyBytes.Length];
        full[0] = (byte)handleBits;
        bodyBytes.CopyTo(full, 1);
        return full;
    }

    private static byte[] BuildSyntheticR2004LayerStream(
        ulong handle,
        string name,
        ushort flags,
        uint colorMethod,
        bool flag64 = true,
        ushort xrefIndexPlusOne = 0,
        bool xrefDependent = false)
    {
        var w = new RecordBitWriter();
        w.WriteTwoBits(1); // packed short, one byte follows
        w.WriteRawByte(0x33); // LAYER
        int objectSizeBit = w.BitsUsed;
        w.WriteRawUInt32(0); // Obj size (RL), patched below
        w.WriteRawByte(0x01);
        w.WriteRawByte((byte)handle);
        w.WriteTwoBits(2); // XDATA end
        w.WriteTwoBits(2); // reactors
        w.WriteBit(true);  // noXdic

        // Inline ASCII string
        w.WriteTwoBits(1);
        w.WriteRawByte((byte)name.Length);
        foreach (byte b in Encoding.ASCII.GetBytes(name))
        {
            w.WriteRawByte(b);
        }

        w.WriteBit(flag64); // 64-flag
        if (xrefIndexPlusOne == 0)
        {
            w.WriteTwoBits(2); // xrefindex+1 = 0 (ODA 20.4: stored before R2007 whatever the 64-flag)
        }
        else
        {
            w.WritePackedShortRaw(xrefIndexPlusOne);
        }

        w.WriteBit(xrefDependent); // xref dependent
        w.WritePackedShortRaw(flags);
        w.WriteTwoBits(2); // CMC index = 0
        w.WriteTwoBits(0);
        WriteRawUInt32(w, colorMethod);
        w.WriteRawByte(0);
        w.PatchRawUInt32(objectSizeBit, (uint)w.BitsUsed);
        return w.ToArray();
    }

    private static void WriteRawUInt32(RecordBitWriter w, uint value)
    {
        w.WriteRawByte((byte)(value & 0xFF));
        w.WriteRawByte((byte)((value >> 8) & 0xFF));
        w.WriteRawByte((byte)((value >> 16) & 0xFF));
        w.WriteRawByte((byte)((value >> 24) & 0xFF));
    }

    private static IEnumerable<bool> GetBits(byte[] bytes, int bitCount)
    {
        for (int i = 0; i < bitCount; i++)
        {
            yield return ((bytes[i >> 3] >> (7 - (i & 7))) & 1) != 0;
        }
    }
}
