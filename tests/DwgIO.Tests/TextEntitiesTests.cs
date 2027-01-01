using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DwgIO.Dxf;
using DwgIO.Export;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using Xunit;

namespace DwgIO.Tests;

public class TextEntitiesTests
{
    [Fact]
    public void DecodeText_R2018AndR2004_ExtractsPositionHeightRotationAndString()
    {
        byte[] stream2018 = BuildSyntheticTextStream(
            r2010Plus: true,
            handle: 0x50,
            insX: 12.5,
            insY: 25.0,
            elevation: 3.0,
            rotationRad: Math.PI / 4,
            height: 2.5,
            widthFactor: 0.85,
            obliqueRad: 0.1,
            textValue: "Level 1 Plan",
            layerHandle: 0x3C);

        var layer = new DwgLayerInfo { Handle = 0x3C, Name = "Annotations", ColorIndex = 3 };
        var layers = new Dictionary<ulong, DwgLayerInfo> { [0x3C] = layer };
        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)stream2018.Length,
            TypeCode = 0x01,
            Handle = 0x50,
            StreamHandle = new DwgHandle(0, 1, 0x50),
            BitsStart = 0,
            BitsLength = stream2018.Length,
        };

        var entity = EntityDecoder.Decode(info, stream2018, year: 2018, layersByHandle: layers);
        Assert.NotNull(entity);
        Assert.Equal(DwgEntityKind.Text, entity!.Kind);
        Assert.Null(entity.MTextLayout);
        Assert.Equal("Level 1 Plan", entity.Text);
        Assert.Equal("Level 1 Plan", entity.PlainText);
        Assert.Equal("Annotations", entity.LayerName);
        Assert.NotNull(entity.Geometry);
        Assert.Equal([12.5, 25.0, 3.0, 2.5, Math.PI / 4, 0.85, 0.1, 0.0, 0.0], entity.Geometry!);
        Assert.Contains("Level 1 Plan", entity.ToString(), StringComparison.Ordinal);

        // Alignment anchor test in R2004 inline mode (DataFlags omits elevation/oblique/rotation, sets HorizAlign=1 -> uses AlignPt).
        byte[] stream2004 = BuildSyntheticAlignedR2004TextStream(
            handle: 0x51,
            insX: 0,
            insY: 0,
            alignX: 40.0,
            alignY: 50.0,
            height: 4.0,
            horizAlign: 1,
            textValue: "Centered");
        var info2004 = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)stream2004.Length,
            TypeCode = 0x01,
            Handle = 0x51,
            StreamHandle = new DwgHandle(0, 1, 0x51),
            BitsStart = 0,
            BitsLength = stream2004.Length,
        };

        var aligned = EntityDecoder.Decode(info2004, stream2004, year: 2004);
        Assert.NotNull(aligned);
        Assert.Equal(DwgEntityKind.Text, aligned!.Kind);
        Assert.Equal("Centered", aligned.Text);
        Assert.Equal(40.0, aligned.Geometry![0]);
        Assert.Equal(50.0, aligned.Geometry![1]);
        Assert.Equal(4.0, aligned.Geometry![3]);
    }

    [Fact]
    public void PublicDrawing_RightAlignedTextPreservesItsAnchorInSvgAndHtml()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("text-aligned-ac1032.dwg"));
        var text = Assert.Single(document.Entities, entity => entity.Kind == DwgEntityKind.Text);
        Assert.Equal("Right aligned", text.PlainText);
        Assert.Equal([20.0, 10.0, 0.0, 2.0, 0.0, 1.0, 0.0, 2.0, 0.0], text.Geometry!);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(document, svg);
        svg.Position = 0;
        var label = Assert.Single(XDocument.Load(svg).Descendants(XName.Get("text", "http://www.w3.org/2000/svg")));
        Assert.Equal("20", (string?)label.Attribute("x"));
        Assert.Equal("-10", (string?)label.Attribute("y"));
        Assert.Equal("2", (string?)label.Attribute("font-size"));
        Assert.Equal("end", (string?)label.Attribute("text-anchor"));

        using var html = new MemoryStream();
        DwgIO.Export.DwgViewerExport.ExportToStream(document, html, new DwgViewerOptions { Mode = DwgViewerMode.Cad2D }, "m");
        string content = Encoding.UTF8.GetString(html.ToArray());
        Assert.Contains("id=\"ioviewer-meta\"", content, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"Right aligned\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicDrawing_TextExtrusionPreservesWorldAnchorsAndSvgProjection()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("text-ocs-ac1032.dwg"));
        var texts = document.Entities.Where(e => e.Kind == DwgEntityKind.Text).ToDictionary(e => e.Text!);
        Assert.Equal(3, texts.Count);
        Assert.Null(texts["default"].TextExtrusion);
        Assert.Equal(new DwgPoint3D(0, 0, -1), texts["reflected"].TextExtrusion);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), texts["inclined"].TextExtrusion);
        Assert.All(texts.Values, e => Assert.Equal(new[] { 2.0, 3, 4, 1, 0, 1, 0, 0, 0 }, e.Geometry!));

        using var json = JsonDocument.Parse(document.ToJson());
        var jsonLabels = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.TryGetProperty("text", out _)).ToDictionary(e => e.GetProperty("text").GetString()!);
        Assert.False(jsonLabels["default"].TryGetProperty("textExtrusion", out _));
        Assert.Equal(-1, jsonLabels["reflected"].GetProperty("textExtrusion").GetProperty("z").GetDouble());
        Assert.Equal(0.6, jsonLabels["inclined"].GetProperty("textExtrusion").GetProperty("y").GetDouble(), 10);
        Assert.Equal(0.8, jsonLabels["inclined"].GetProperty("textExtrusion").GetProperty("z").GetDouble(), 10);

        var scene = DwgSceneReader.Read(document, new DwgSceneOptions { LengthUnit = "m", ModelKey = "text-ocs" });
        var labels = scene.Annotations.ToDictionary(a => a.Text);
        Assert.Equal(3, labels.Count);
        Assert.Equal(new IOScene.Vector3d(2, 3, 4), labels["default"].Position);
        Assert.Equal(new IOScene.Vector3d(-2, 3, -4), labels["reflected"].Position);
        Assert.Equal(-2, labels["inclined"].Position.X, 10);
        Assert.Equal(0, labels["inclined"].Position.Y, 10);
        Assert.Equal(5, labels["inclined"].Position.Z, 10);
        Assert.Equal(Math.PI, Math.Abs(labels["reflected"].RotationRadians), 10);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(document, svg);
        svg.Position = 0;
        var elements = XDocument.Load(svg).Descendants(XName.Get("text", "http://www.w3.org/2000/svg")).ToDictionary(e => e.Value);
        Assert.Equal("2", (string?)elements["default"].Attribute("x"));
        Assert.Equal("-3", (string?)elements["default"].Attribute("y"));
        Assert.Null(elements["default"].Attribute("transform"));
        Assert.Equal("0", (string?)elements["reflected"].Attribute("x"));
        Assert.Equal("0", (string?)elements["reflected"].Attribute("y"));
        Assert.Equal("matrix(-1 0 0 1 -2 -3)", (string?)elements["reflected"].Attribute("transform"));
        Assert.Equal("0", (string?)elements["inclined"].Attribute("x"));
        Assert.Equal("0", (string?)elements["inclined"].Attribute("y"));
        string matrix = (string)elements["inclined"].Attribute("transform")!;
        Assert.StartsWith("matrix(", matrix, StringComparison.Ordinal);
        var values = matrix[7..^1].Split(' ').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(-1, values[0], 10);
        Assert.Equal(0, values[1], 10);
        Assert.Equal(0, values[2], 10);
        Assert.Equal(-0.8, values[3], 10);
        Assert.Equal(-2, values[4], 10);
        Assert.Equal(0, values[5], 10);
    }

    [Fact]
    public void TextExtrusion_SvgPreservesLargeRotatedAnchor()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("text-ocs-ac1032.dwg"));
        var label = Assert.Single(document.Entities, entity => entity.Text == "reflected");
        var geometry = label.Geometry!;
        geometry[0] = 1_000_000;
        geometry[1] = 0;
        geometry[3] = 0.1;
        geometry[4] = Math.PI / 4;

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(document, svg);
        svg.Position = 0;
        var text = Assert.Single(XDocument.Load(svg).Descendants(XName.Get("text", "http://www.w3.org/2000/svg")),
            element => element.Value == "reflected");

        double x = double.Parse(text.Attribute("x")!.Value, CultureInfo.InvariantCulture);
        double y = double.Parse(text.Attribute("y")!.Value, CultureInfo.InvariantCulture);
        string matrix = text.Attribute("transform")!.Value;
        Assert.StartsWith("matrix(", matrix, StringComparison.Ordinal);
        var values = matrix[7..^1].Split(' ').Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(-1_000_000, values[0] * x + values[2] * y + values[4], 6);
        Assert.Equal(0, values[1] * x + values[3] * y + values[5], 6);
    }

    [Theory]
    [InlineData(@"Hole \S3#8; in", "Hole 3/8 in")]
    [InlineData(@"\S3/8; \S+1^-2; #7", "3/8 +1/-2 #7")]
    [InlineData(@"\S\#1#2#3;", "#1/2#3")]
    [InlineData(@"Part \S{1}#2; end", "Part {1}/2 end")]
    [InlineData(@"\S1/{2};", "1/{2}")]
    [InlineData(@"\S1#2\;3; tail", "1/2;3 tail")]
    [InlineData(@"\S3#8", "3#8")]
    [InlineData(@"{\S3#8\P\C1;NEXT}", "3#8\nNEXT")]
    public void MText_PlainTextFlattensStackSeparators(string raw, string plain)
    {
        var text = new DwgEntity { Handle = 1, TypeCode = 0x2C, TypeName = "MTEXT", Kind = DwgEntityKind.MText, Text = raw };
        Assert.Equal(raw, text.Text);
        Assert.Equal(plain, text.PlainText);
    }

    [Fact]
    public void DecodeMText_PublicDrawingPreservesLayoutInJson()
    {
        var drawing = DwgDocument.Open(TestFiles.PublicDrawing("mtext-layout-ac1032.dwg"));
        using var json = JsonDocument.Parse(drawing.ToJson());
        var entries = json.RootElement.GetProperty("entities").EnumerateArray().ToArray();
        var expected = new (string Label, uint Direction, uint Style, double Factor)[]
        {
            ("DEFAULT", 1, 1, 1),
            ("COMPACT", 1, 2, 0.75),
            ("VERTICAL", 3, 2, 1.5),
            ("STYLE", 5, 1, 2.25),
        };
        Assert.Equal(expected.Length, entries.Count(e => e.GetProperty("type").GetString() == "MTEXT"));
        foreach (var row in expected)
        {
            string text = row.Label + @"\PSECOND";
            var entity = Assert.Single(drawing.Entities, e => e.Kind == DwgEntityKind.MText && e.Text == text);
            Assert.Equal(new DwgMTextLayout(row.Direction, row.Style, row.Factor), entity.MTextLayout);
            var entry = Assert.Single(entries, e => e.TryGetProperty("text", out var value) && value.GetString() == text);
            var layout = entry.GetProperty("mtextLayout");
            Assert.Equal(row.Direction, layout.GetProperty("drawingDirection").GetUInt32());
            Assert.Equal(row.Style, layout.GetProperty("lineSpacingStyle").GetUInt32());
            Assert.Equal(row.Factor, layout.GetProperty("lineSpacingFactor").GetDouble());
        }

        Assert.False(Assert.Single(entries, e => e.GetProperty("type").GetString() == "LINE").TryGetProperty("mtextLayout", out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.5)]
    public void DecodeMText_R2018_StripsFormattingAndExportsJsonSvgAndHtml(double xAxisZ)
    {
        const string formatted = @"{\fArial|b0|i0;Room 101\P\C1;Area 42\~m\S1^2; and \S3#4;}";
        byte[] stream = BuildSyntheticMTextStream(
            handle: 0x60,
            x: 10.0,
            y: 20.0,
            z: 0.0,
            xAxisX: 0.0,
            xAxisY: 1.0, // rotated 90 deg CCW
            rectWidth: 30.0,
            textHeight: 2.0,
            attachment: 5,
            textValue: formatted, xAxisZ: xAxisZ);

        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)stream.Length,
            TypeCode = 0x2C,
            Handle = 0x60,
            StreamHandle = new DwgHandle(0, 1, 0x60),
            BitsStart = 0,
            BitsLength = stream.Length,
        };

        var mtext = EntityDecoder.Decode(info, stream, year: 2018);
        Assert.NotNull(mtext);
        Assert.Equal(DwgEntityKind.MText, mtext!.Kind);
        Assert.Equal(formatted, mtext.Text);
        Assert.Equal("Room 101\nArea 42 m1/2 and 3/4", mtext.PlainText);
        Assert.Equal(10.0, mtext.Geometry![0]);
        Assert.Equal(20.0, mtext.Geometry![1]);
        Assert.Equal(2.0, mtext.Geometry![3]);
        Assert.Equal(Math.PI / 2, mtext.Geometry![4], 9);
        Assert.Equal(30.0, mtext.Geometry![5]);
        Assert.Equal(5.0, mtext.Geometry![6]);
        Assert.Equal(new DwgMTextLayout(1, 1, 1), mtext.MTextLayout);

        var doc = new DwgDocument(
            "text.dwg",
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
            [mtext]);

        using var jsonDoc = JsonDocument.Parse(doc.ToJson());
        var entJson = jsonDoc.RootElement.GetProperty("entities")[0];
        Assert.Equal(formatted, entJson.GetProperty("text").GetString());
        Assert.Equal("Room 101\nArea 42 m1/2 and 3/4", entJson.GetProperty("plainText").GetString());

        if (xAxisZ == 0)
        {
            Assert.Null(mtext.MTextXAxis);
            Assert.False(entJson.TryGetProperty("mtextXAxis", out _));
        }
        else
        {
            Assert.Equal(new DwgPoint3D(0, 1, xAxisZ), mtext.MTextXAxis);
            Assert.Equal(xAxisZ, entJson.GetProperty("mtextXAxis").GetProperty("z").GetDouble());
        }

        using var svgStream = new MemoryStream();
        DwgSvgExporter.Write(doc, svgStream);
        string svg = Encoding.UTF8.GetString(svgStream.ToArray());
        Assert.Contains("<text", svg, StringComparison.Ordinal);
        Assert.Contains("rotate(-90 ", svg, StringComparison.Ordinal);
        Assert.Contains("Room 101", svg, StringComparison.Ordinal);
        Assert.Contains("Area 42 m1/2 and 3/4", svg, StringComparison.Ordinal);

        using var htmlStream = new MemoryStream();
        DwgIO.Export.DwgViewerExport.ExportToStream(doc, htmlStream, new DwgViewerOptions { Mode = DwgViewerMode.Cad2D }, "m");
        string html = Encoding.UTF8.GetString(htmlStream.ToArray());
        Assert.Contains("id=\"ioviewer-meta\"", html, StringComparison.Ordinal);
        Assert.Contains("\"annotations\":[", html, StringComparison.Ordinal);
        Assert.Contains("Room 101\\nArea 42 m1/2 and 3/4", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2046)] // The longest text whose string-stream bit count fits in one length word.
    [InlineData(2047)]
    [InlineData(2048)]
    [InlineData(3000)]
    [InlineData(4095)]
    [InlineData(16000)]
    public void DecodeMText_LongStringStreamIsReadAndExportedWhole(int length)
    {
        // Numbered words, so a fragment from anywhere in the text differs from the whole.
        string text = string.Concat(Enumerable.Range(0, length / 6 + 1).Select(i => $"Я{i:D4} "))[..(length - 1)] + "Z";
        byte[] stream = BuildSyntheticMTextStream(
            handle: 0x60, x: 10, y: 20, z: 0, xAxisX: 1, xAxisY: 0,
            rectWidth: 30, textHeight: 2, attachment: 1, textValue: text);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)stream.Length, TypeCode = 0x2C, Handle = 0x60,
            StreamHandle = new DwgHandle(0, 1, 0x60), BitsStart = 0, BitsLength = stream.Length,
        };

        var mtext = EntityDecoder.Decode(info, stream, year: 2018);

        Assert.Equal(text, mtext!.Text);
        var drawing = new DwgDocument(
            "text.dwg",
            new DwgFileHeader
            {
                Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            [mtext],
            layers: [new DwgLayerInfo { Handle = 0x3C, Name = "Notes" }]);
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(drawing, output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Empty(result.UnsupportedByKind);
        string[] lines = Encoding.UTF8.GetString(output.ToArray()).Split("\r\n");
        int start = Array.IndexOf(lines, "MTEXT") + 1;
        Assert.True(start > 0);
        var exported = new StringBuilder();
        for (int i = start; lines[i].Trim() != "0"; i += 2)
        {
            if (lines[i].Trim() is "1" or "3")
            {
                exported.Append(lines[i + 1]);
            }
        }

        Assert.Equal(text, exported.ToString());
    }

    [Fact]
    public void RecordStringStream_RejectsTruncatedExtendedLength()
    {
        var record = new RecordBitWriter();
        record.WriteBits(0, 23);
        record.WriteRawByte(0x00);
        record.WriteRawByte(0x80); // A second length word is announced, but would overlap the data bits.
        record.WriteBit(true);
        byte[] stream = record.ToArray();
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)stream.Length, TypeCode = 0x2C, Handle = 0x60,
            StreamHandle = new DwgHandle(0, 1, 0x60), BitsStart = 0, BitsLength = stream.Length,
        };

        var error = Assert.Throws<DwgException>(() =>
            RecordStringStream.Open(info, stream, 2018, 30, handleStreamBits: 0, minDataBit: 10, "MTEXT"));
        Assert.Contains("extended string stream length is truncated", error.Message, StringComparison.Ordinal);
    }

    internal static byte[] BuildSyntheticTextStream(
        bool r2010Plus,
        ulong handle,
        double insX,
        double insY,
        double elevation,
        double rotationRad,
        double height,
        double widthFactor,
        double obliqueRad,
        string textValue,
        ulong layerHandle,
        ushort horizAlign = 0)
    {
        var data = new RecordBitWriter();
        WriteCommonEntityHeader(data, r2010Plus ? 2018 : 2004, 0x01, handle, isModelSpace: true);

        data.WriteRawByte(horizAlign == 0 ? (byte)0xE2 : (byte)0xA2); // Alignment points are omitted; horizontal justification is optional.
        data.WriteRawDouble(elevation);
        data.WriteRawDouble(insX);
        data.WriteRawDouble(insY);
        data.WriteBit(true); // Extrusion default (0,0,1)
        data.WriteBit(true); // Thickness 0
        data.WriteRawDouble(obliqueRad);
        data.WriteRawDouble(rotationRad);
        data.WriteRawDouble(height);
        data.WriteRawDouble(widthFactor);

        if (!r2010Plus)
        {
            WriteAscii(data, textValue);
            if (horizAlign != 0) WritePackedShort(data, horizAlign);
            return FinalizePreR2010Record(data);
        }

        if (horizAlign != 0) WritePackedShort(data, horizAlign);
        return FinalizeR2018Record(data, textValue, layerHandle);
    }

    private static byte[] BuildSyntheticAlignedR2004TextStream(
        ulong handle,
        double insX,
        double insY,
        double alignX,
        double alignY,
        double height,
        ushort horizAlign,
        string textValue)
    {
        var w = new RecordBitWriter();
        WriteCommonEntityHeader(w, year: 2004, 0x01, handle, isModelSpace: true);

        // DataFlags: omit elevation (0x01), oblique (0x04), rotation (0x08), widthFactor (0x10), gen (0x20), vert (0x80);
        // keep AlignmentPt (bit 0x02 = 0) and HorizAlign (bit 0x40 = 0).
        w.WriteRawByte(0xBD);
        w.WriteRawDouble(insX);
        w.WriteRawDouble(insY);
        w.WriteTwoBits(3); // full double relative to the insertion X
        w.WriteRawDouble(alignX);
        w.WriteTwoBits(3); // full double relative to the insertion Y
        w.WriteRawDouble(alignY);
        w.WriteBit(true); // Extrusion default
        w.WriteBit(true); // Thickness 0
        w.WriteRawDouble(height);
        WriteAscii(w, textValue);
        WritePackedShort(w, horizAlign);
        return FinalizePreR2010Record(w);
    }

    /// <summary>
    /// R2000–R2007: stores the data size in bits (ODA 20.1 "Obj size") after the packed type code and appends an
    /// empty handle stream. The type code of a TEXT record (0x01) is a 10-bit packed short.
    /// </summary>
    private static byte[] FinalizePreR2010Record(RecordBitWriter data)
    {
        const int objectSizeBit = 10;
        data.PatchRawUInt32(objectSizeBit, (uint)data.BitsUsed);
        return data.ToArray();
    }

    [Theory]
    [InlineData(1u, 0xC3000003u, 1.2, 1, 3, null)]
    [InlineData(1u, 0xC21765CBu, 1.35, 1, 7, 0x1765CB)]
    [InlineData(3u, 0xC3000007u, 1.5, 3, 7, null)]
    [InlineData(18u, 0xC3000004u, 1.7, 3, 4, null)]
    [InlineData(16u, 0xC3000004u, 1.7, 0, 0, null)]
    [InlineData(17u, 0xC3000005u, 1.8, 1, 5, null)]
    [InlineData(1u, 0xC8000003u, 1.2, 0, 0, null)]
    [InlineData(1u, 0xC3000003u, double.NaN, 0, 0, null)]
    [InlineData(0u, 0u, 0, 0, 0, null)]
    public void MTextBackgroundPreservesStoredDataAndSupportedDxfFill(uint flags, uint color, double scale,
        int dxfFlags, int aci, int? rgb)
    {
        var bytes = BuildSyntheticMTextStream(0x60, 10, 20, 0, 1, 0, 30, 2, 1, "Mask",
            bgFlags: flags, bgColor: color, bgScale: scale, bgTransparency: 0x020000C2u);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)bytes.Length, TypeCode = 0x2C, Handle = 0x60,
            StreamHandle = new DwgHandle(0, 1, 0x60), BitsStart = 0, BitsLength = bytes.Length,
        };
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, bytes, year: 2018));
        var drawing = DxfDrawingExportTests.Drawing([entity], layers: [new DwgLayerInfo { Handle = 0x3C, Name = "Notes" }]);
        using var json = JsonDocument.Parse(drawing.ToJson());
        var item = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray());
        if (flags != 0)
        {
            var background = Assert.IsType<DwgMTextBackground>(entity.MTextBackground);
            Assert.Equal(flags, background.Flags);
            Assert.Equal(color, background.Color?.PackedColor);
            Assert.Equal(scale, background.Scale);
            var raw = item.GetProperty("mtextBackground");
            Assert.Equal(flags, raw.GetProperty("flags").GetUInt32());
            Assert.Equal(color, raw.GetProperty("packedColor").GetUInt32());
            Assert.Equal(double.IsFinite(scale), raw.TryGetProperty("scale", out _));
        }
        else
        {
            Assert.Null(entity.MTextBackground);
            Assert.False(item.TryGetProperty("mtextBackground", out _));
        }

        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(drawing, output);
            else DwgDxfExporter.Write(drawing, output);
            output.Position = 0;
            var text = Assert.Single(DxfReader.Read(output).Entities, e => e.Type == "MTEXT");
            if (dxfFlags == 0)
            {
                Assert.False(text.Has(90));
                Assert.False(text.Has(421));
                Assert.False(text.Has(441));
            }
            else
            {
                Assert.Equal(dxfFlags, text.Int(90));
                Assert.Equal(0x020000C2, text.Int(441));
                Assert.Equal(scale, text.Double(45));
                Assert.Equal(aci, text.Int(63));
                Assert.Equal(rgb, text.Has(421) ? (int?)text.Int(421) : null);
            }
        }
    }

    [Fact]
    public void MTextDrawingWindowWithoutStoredFieldsKeepsFlagsAndDefaultBorder()
    {
        var bytes = BuildSyntheticMTextStream(0x61, 10, 20, 0, 1, 0, 30, 2, 1, "Mask", bgFlags: 2);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)bytes.Length, TypeCode = 0x2C, Handle = 0x61,
            StreamHandle = new DwgHandle(0, 1, 0x61), BitsStart = 0, BitsLength = bytes.Length,
        };
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, bytes, year: 2018));
        var background = Assert.IsType<DwgMTextBackground>(entity.MTextBackground);
        Assert.Equal(2u, background.Flags);
        Assert.True(double.IsNaN(background.Scale));
        Assert.Null(background.Color);
        Assert.Null(background.Transparency);

        var drawing = DxfDrawingExportTests.Drawing([entity], layers: [new DwgLayerInfo { Handle = 0x3C, Name = "Notes" }]);
        using var json = JsonDocument.Parse(drawing.ToJson());
        var raw = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray()).GetProperty("mtextBackground");
        Assert.Equal(2u, raw.GetProperty("flags").GetUInt32());
        Assert.False(raw.TryGetProperty("scale", out _));
        Assert.False(raw.TryGetProperty("packedColor", out _));

        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(drawing, output);
            else DwgDxfExporter.Write(drawing, output);
            output.Position = 0;
            var text = Assert.Single(DxfReader.Read(output).Entities, e => e.Type == "MTEXT");
            Assert.Equal(3, text.Int(90));
            Assert.Equal(1.5, text.Double(45));
            Assert.False(text.Has(441));
            Assert.Equal(7, text.Int(63));
            Assert.False(text.Has(421));
        }
    }

    [Fact]
    public void MTextBackgroundTailEndingInsideRecordBodyIsReportedAndNotPublished()
    {
        // The body ends one bit before the packed colour 0xC3000003 is complete. Its last bit would be borrowed
        // from the string stream, which holds the intact text "A".
        var bytes = BuildSyntheticMTextStream(0x62, 10, 20, 0, 1, 0, 30, 2, 1, "A",
            bgFlags: 1, bgColor: 0xC3000003u, bgScale: 1.2, truncatedColorBits: 31);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)bytes.Length, TypeCode = 0x2C, Handle = 0x62,
            StreamHandle = new DwgHandle(0, 1, 0x62), BitsStart = 0, BitsLength = bytes.Length,
        };
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, bytes, 2018, out _, out _, report: messages.Add));
        Assert.Equal("A", entity.Text);
        Assert.Null(entity.MTextBackground);
        Assert.Contains(messages, message => message.Contains("MTEXT background fill", StringComparison.Ordinal));

        var drawing = DxfDrawingExportTests.Drawing([entity], layers: [new DwgLayerInfo { Handle = 0x3C, Name = "Notes" }]);
        using var json = JsonDocument.Parse(drawing.ToJson());
        Assert.False(Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray())
            .TryGetProperty("mtextBackground", out _));
        using var output = new MemoryStream();
        DwgDxfExporter.Write(drawing, output);
        output.Position = 0;
        var text = Assert.Single(DxfReader.Read(output).Entities, e => e.Type == "MTEXT");
        Assert.False(text.Has(90));
        Assert.False(text.Has(421));
    }

    [Fact]
    public void MTextBackgroundFlagsEndingInsideRecordBodyAreReportedAndNotBorrowed()
    {
        // The body ends one bit before the byte-form flags 0x02 are complete. Their last bit would be the zero bit
        // at the start of the string stream, which holds the intact text "A".
        var bytes = BuildSyntheticMTextStream(0x63, 10, 20, 0, 1, 0, 30, 2, 1, "A", bgFlags: 2, truncatedFlagBits: 7);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)bytes.Length, TypeCode = 0x2C, Handle = 0x63,
            StreamHandle = new DwgHandle(0, 1, 0x63), BitsStart = 0, BitsLength = bytes.Length,
        };
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, bytes, 2018, out _, out _, report: messages.Add));
        Assert.Equal("A", entity.Text);
        Assert.Null(entity.MTextBackground);
        Assert.Contains(messages, message => message.Contains("MTEXT background flags", StringComparison.Ordinal));

        var drawing = DxfDrawingExportTests.Drawing([entity], layers: [new DwgLayerInfo { Handle = 0x3C, Name = "Notes" }]);
        using var json = JsonDocument.Parse(drawing.ToJson());
        Assert.False(Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray())
            .TryGetProperty("mtextBackground", out _));
        using var output = new MemoryStream();
        DwgDxfExporter.Write(drawing, output);
        output.Position = 0;
        var text = Assert.Single(DxfReader.Read(output).Entities, e => e.Type == "MTEXT");
        Assert.False(text.Has(90));
        Assert.False(text.Has(421));
    }

    [Fact]
    public void MTextBackgroundIntactColourNameIsPublished()
    {
        var bytes = BuildSyntheticMTextStream(0x64, 10, 20, 0, 1, 0, 30, 2, 1, "A", bgFlags: 1, bgColor: 0xC3000003u,
            bgScale: 1.2, bgColorNames: 1, bgTransparency: 0x40,
            extraStrings: w => { WritePackedShort(w, 1); w.WriteRawByte(0x47); w.WriteRawByte(0); });
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)bytes.Length, TypeCode = 0x2C, Handle = 0x64,
            StreamHandle = new DwgHandle(0, 1, 0x64), BitsStart = 0, BitsLength = bytes.Length,
        };
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, bytes, 2018, out _, out _, report: messages.Add));
        var background = Assert.IsType<DwgMTextBackground>(entity.MTextBackground);
        Assert.Equal("G", background.ColorName);
        Assert.Null(background.ColorBook);
        Assert.Equal(0x40u, background.Transparency);
        Assert.Empty(messages);
    }

    [Theory]
    [InlineData(true)]  // the name announces two characters but only "G" is stored before the string-stream footer
    [InlineData(false)] // the name is announced but the string area has no bytes left
    public void MTextBackgroundIncompleteColourNameIsReportedAndOmittedKeepingFill(bool oneCharacterStored)
    {
        var bytes = BuildSyntheticMTextStream(0x65, 10, 20, 0, 1, 0, 30, 2, 1, "A", bgFlags: 1, bgColor: 0xC3000003u,
            bgScale: 1.2, bgColorNames: 1, bgTransparency: 0x40,
            extraStrings: oneCharacterStored ? w => { WritePackedShort(w, 2); w.WriteRawByte(0x47); w.WriteRawByte(0); } : null);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = (uint)bytes.Length, TypeCode = 0x2C, Handle = 0x65,
            StreamHandle = new DwgHandle(0, 1, 0x65), BitsStart = 0, BitsLength = bytes.Length,
        };
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, bytes, 2018, out _, out _, report: messages.Add));
        Assert.Equal("A", entity.Text);
        var background = Assert.IsType<DwgMTextBackground>(entity.MTextBackground);
        Assert.Equal(1u, background.Flags);
        Assert.Equal(0xC3000003u, background.Color?.PackedColor);
        Assert.Null(background.ColorName);
        Assert.Null(background.ColorBook);
        Assert.Equal(0x40u, background.Transparency);
        Assert.Contains(messages, message => message.Contains("MTEXT background colour name", StringComparison.Ordinal));

        var drawing = DxfDrawingExportTests.Drawing([entity], layers: [new DwgLayerInfo { Handle = 0x3C, Name = "Notes" }]);
        using var json = JsonDocument.Parse(drawing.ToJson());
        var raw = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray()).GetProperty("mtextBackground");
        Assert.False(raw.TryGetProperty("colorName", out _));
        Assert.False(raw.TryGetProperty("colorBook", out _));
    }

    // R2004 stores the name "G" and the book "B" inline, ahead of the transparency. An announced length above what
    // is stored makes the string fail.
    [Theory]
    [InlineData(1, 1, 0, true, "G", null, true)]
    [InlineData(2, 0, 1, true, null, "B", true)]
    [InlineData(3, 1, 1, true, "G", "B", true)]
    [InlineData(1, 3, 0, true, null, null, false)]
    [InlineData(1, 2, 0, false, null, null, false)] // the body ends after "G"
    [InlineData(2, 0, 3, true, null, null, false)]
    [InlineData(3, 1, 3, true, "G", null, false)]
    [InlineData(1, 1, 0, true, "G", null, true, 0u)]
    [InlineData(1, 1, 0, true, "G", null, true, 0x80000001u)]
    [InlineData(1, 1, 0, true, "G", null, true, 0x020000C2u)]
    [InlineData(1, 2, 0, true, null, null, false, 0x020000C2u)]
    [InlineData(2, 0, 1, true, null, "B", true, 0x020000C2u)]
    [InlineData(2, 0, 2, true, null, null, false, 0x020000C2u)]
    public void MTextBackgroundInlineNameFailureOmitsTheTransparencyAfterIt(byte colorNames, ushort nameLength,
        ushort bookLength, bool storesTransparency, string? name, string? book, bool readsTransparency,
        uint packedTransparency = 0x40)
    {
        var builder = new EntityRecordBuilder(2004, 0x2C, entityMode: 2);
        var body = builder.Body;
        // Insertion point, extrusion, X axis, reference width and text height.
        foreach (double value in new double[] { 10, 20, 0, 0, 0, 1, 1, 0, 0, 30, 2 })
        {
            WritePackedDouble(body, value);
        }

        WritePackedShort(body, 1); // attachment
        WritePackedShort(body, 1); // drawing direction
        WritePackedDouble(body, 0); // extents height
        WritePackedDouble(body, 0); // extents width
        builder.AddString("A");
        WritePackedShort(body, 1); // line spacing style
        WritePackedDouble(body, 1); // line spacing factor
        body.WriteBit(false);
        body.WriteTwoBits(1);
        body.WriteRawByte(1); // background flags: fill
        WritePackedDouble(body, 1.2);
        WritePackedShort(body, 0); // colour index
        body.WriteTwoBits(0);
        body.WriteRawUInt32(0xC3000003u);
        body.WriteRawByte(colorNames);
        if ((colorNames & 1) != 0)
        {
            WritePackedShort(body, nameLength);
            body.WriteRawByte((byte)'G');
        }

        if ((colorNames & 2) != 0)
        {
            WritePackedShort(body, bookLength);
            body.WriteRawByte((byte)'B');
        }

        if (storesTransparency)
        {
            if (packedTransparency <= byte.MaxValue)
            {
                body.WriteTwoBits(1);
                body.WriteRawByte((byte)packedTransparency);
            }
            else
            {
                body.WriteTwoBits(0);
                body.WriteRawUInt32(packedTransparency);
            }
        }

        var messages = new List<string>();
        var entity = builder.Build().Decode(report: messages.Add);

        Assert.Equal("A", entity.Text);
        var background = Assert.IsType<DwgMTextBackground>(entity.MTextBackground);
        Assert.Equal(0xC3000003u, background.Color?.PackedColor);
        Assert.Equal(name, background.ColorName);
        Assert.Equal(book, background.ColorBook);
        Assert.Equal(readsTransparency ? packedTransparency : (uint?)null, background.Transparency);
        Assert.Equal(readsTransparency ? 0 : 1, messages.Count);

        var drawing = DxfDrawingExportTests.Drawing([entity],
            layers: [new DwgLayerInfo { Handle = EntityRecordBuilder.LayerHandle, Name = "Notes" }]);
        using var json = JsonDocument.Parse(drawing.ToJson());
        var raw = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray()).GetProperty("mtextBackground");
        Assert.Equal(readsTransparency, raw.TryGetProperty("transparency", out _));
        Assert.Equal(name is not null, raw.TryGetProperty("colorName", out _));
        Assert.Equal(book is not null, raw.TryGetProperty("colorBook", out _));

        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(drawing, output);
            else DwgDxfExporter.Write(drawing, output);
            output.Position = 0;
            var text = Assert.Single(DxfReader.Read(output).Entities, e => e.Type == "MTEXT");
            Assert.Equal(1, text.Int(90));
            Assert.Equal(readsTransparency, text.Has(441));
            if (readsTransparency)
                Assert.Equal(packedTransparency, unchecked((uint)text.Int(441)));
        }
    }

    private static byte[] BuildSyntheticMTextStream(
        ulong handle,
        double x,
        double y,
        double z,
        double xAxisX,
        double xAxisY,
        double rectWidth,
        double textHeight,
        ushort attachment,
        string textValue,
        double xAxisZ = 0, uint bgFlags = 0, uint bgColor = 0, double bgScale = 1, int? truncatedColorBits = null,
        int? truncatedFlagBits = null, byte bgColorNames = 0, uint bgTransparency = 0,
        Action<RecordBitWriter>? extraStrings = null)
    {
        var data = new RecordBitWriter();
        WriteCommonEntityHeader(data, 2018, 0x2C, handle, isModelSpace: true);

        WritePackedDouble(data, x);
        WritePackedDouble(data, y);
        WritePackedDouble(data, z);
        WritePackedDouble(data, 0); // Extrusion
        WritePackedDouble(data, 0);
        WritePackedDouble(data, 1);
        WritePackedDouble(data, xAxisX);
        WritePackedDouble(data, xAxisY);
        WritePackedDouble(data, xAxisZ);
        WritePackedDouble(data, rectWidth);
        WritePackedDouble(data, 0); // RectHeight (R2007+)
        WritePackedDouble(data, textHeight);
        WritePackedShort(data, attachment);
        WritePackedShort(data, 1); // DrawingDir
        WritePackedDouble(data, 0); // ExtentsHeight
        WritePackedDouble(data, 0); // ExtentsWidth
        WritePackedShort(data, 1); // LinespacingStyle
        WritePackedDouble(data, 1.0); // LinespacingFactor
        data.WriteBit(false); // Unknown
        if (truncatedFlagBits is { } flagKept)
        {
            // The body ends inside the packed flags; the remaining bits lie in the string stream.
            data.WriteTwoBits(1);
            data.WriteBits((ulong)(bgFlags >> (8 - flagKept)), flagKept);
        }
        else
        {
            WriteBackgroundInt(bgFlags);
        }

        if ((bgFlags & 17) != 0)
        {
            WritePackedDouble(data, bgScale);
            WritePackedShort(data, 0);
            if (truncatedColorBits is { } kept)
            {
                // The body ends inside the packed colour; its remaining bits lie in the string stream.
                data.WriteTwoBits(0);
                data.WriteBits((ulong)(bgColor >> (32 - kept)), kept);
            }
            else
            {
                WriteBackgroundInt(bgColor);
                data.WriteRawByte(bgColorNames);
                WriteBackgroundInt(bgTransparency);
            }
        }

        void WriteBackgroundInt(uint value)
        {
            if (value == 0) data.WriteTwoBits(2);
            else
            {
                data.WriteTwoBits(0);
                data.WriteRawUInt32(value);
            }
        }

        return FinalizeR2018Record(data, textValue, layerHandle: 0x3C, writeExtraStrings: extraStrings);
    }

    private static void WriteCommonEntityHeader(RecordBitWriter w, int year, ushort typeCode, ulong handle, bool isModelSpace)
    {
        if (year >= 2010)
        {
            w.WriteTwoBits(0);
            w.WriteRawByte((byte)typeCode);
        }
        else
        {
            WritePackedShort(w, typeCode);
            if (year >= 2000)
            {
                w.WriteRawUInt32(0); // Obj size (RL), patched by FinalizePreR2010Record
            }
        }

        w.WriteRawByte(0x01); // handle code 0, cnt 1
        w.WriteRawByte((byte)handle);
        w.WriteTwoBits(2); // XDATA end
        w.WriteBit(false); // no graphics preview
        w.WriteTwoBits(isModelSpace ? 2u : 1u); // entity mode
        w.WriteTwoBits(2); // reactor count = 0
        w.WriteBit(true); // no extension dictionary
        if (year >= 2013)
        {
            w.WriteBit(false); // hasAcDs
        }

        w.WriteTwoBits(2); // color index = 0 (BYBLOCK)
        w.WriteTwoBits(1); // linetype scale = 1.0
        w.WriteTwoBits(0); // linetype flags
        w.WriteTwoBits(0); // plotstyle flags
        if (year >= 2007)
        {
            w.WriteTwoBits(0); // material flags
            w.WriteRawByte(0); // shadow flags
        }

        if (year >= 2010)
        {
            w.WriteBit(false);
            w.WriteBit(false);
            w.WriteBit(false);
        }

        w.WriteTwoBits(2); // invisibility = 0
        w.WriteRawByte(0); // lineweight
    }

    private static byte[] FinalizeR2018Record(RecordBitWriter data, string textValue, ulong layerHandle,
        Action<RecordBitWriter>? writeExtraStrings = null)
    {
        var strWriter = new RecordBitWriter();
        byte[] utf16 = Encoding.Unicode.GetBytes(textValue);
        WritePackedShort(strWriter, (ushort)textValue.Length);
        foreach (byte b in utf16)
        {
            strWriter.WriteRawByte(b);
        }

        writeExtraStrings?.Invoke(strWriter);

        int stringBits = strWriter.BitsUsed;
        foreach (bool bit in GetBits(strWriter.ToArray(), stringBits))
        {
            data.WriteBit(bit);
        }

        if (stringBits >= 0x8000)
        {
            int high = stringBits >> 15;
            data.WriteRawByte((byte)(high & 0xFF));
            data.WriteRawByte((byte)(high >> 8));
            stringBits = (stringBits & 0x7FFF) | 0x8000;
        }

        data.WriteRawByte((byte)(stringBits & 0xFF));
        data.WriteRawByte((byte)(stringBits >> 8));
        data.WriteBit(true); // hasStrings

        int totalBeforeHandles = data.BitsUsed;
        data.WriteRawByte(0x51); // Layer handle code 5, cnt 1
        data.WriteRawByte((byte)layerHandle);
        int handleBits = (data.BitsUsed - totalBeforeHandles) + ((8 - (data.BitsUsed % 8)) % 8);

        byte[] bodyBytes = data.ToArray();
        byte[] full = new byte[1 + bodyBytes.Length];
        full[0] = (byte)handleBits;
        bodyBytes.CopyTo(full, 1);
        return full;
    }

    private static void WritePackedShort(RecordBitWriter w, ushort value)
    {
        if (value == 0)
        {
            w.WriteTwoBits(2);
        }
        else if (value <= 255)
        {
            w.WriteTwoBits(1);
            w.WriteRawByte((byte)value);
        }
        else
        {
            w.WritePackedShortRaw(value);
        }
    }

    private static void WritePackedDouble(RecordBitWriter w, double value)
    {
        if (value == 0.0)
        {
            w.WriteTwoBits(2);
        }
        else if (value == 1.0)
        {
            w.WriteTwoBits(1);
        }
        else
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }

    private static void WriteAscii(RecordBitWriter w, string value)
    {
        WritePackedShort(w, (ushort)value.Length);
        foreach (byte b in Encoding.ASCII.GetBytes(value))
        {
            w.WriteRawByte(b);
        }
    }

    private static IEnumerable<bool> GetBits(byte[] bytes, int bitCount)
    {
        for (int i = 0; i < bitCount; i++)
        {
            yield return ((bytes[i >> 3] >> (7 - (i & 7))) & 1) != 0;
        }
    }
}
