using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>TEXT, MTEXT, ATTRIB and ATTDEF across the API, both JSON listings and inspect (#24).</summary>
public class AnnotationTextTests
{
    private const ushort TextCode = 0x01;
    private const ushort AttribCode = 0x02;
    private const ushort AttDefCode = 0x03;
    private const ushort MTextCode = 0x2C;

    // No committed drawing stores annotation text in an 8-bit codepage, so these records are built here.
    [Theory]
    [InlineData(TextCode, (ushort)29, 1251, "Площадь")]
    [InlineData(MTextCode, (ushort)29, 1251, "Площадь")]
    [InlineData(AttribCode, (ushort)29, 1251, "Площадь")]
    [InlineData(AttDefCode, (ushort)29, 1251, "Площадь")]
    [InlineData(TextCode, (ushort)38, 932, "図面テスト")]
    [InlineData(MTextCode, (ushort)38, 932, "図面テスト")]
    [InlineData(AttribCode, (ushort)38, 932, "図面テスト")]
    [InlineData(AttDefCode, (ushort)38, 932, "図面テスト")]
    public void R2004Record_DecodesStringsWithTheDrawingCodepage(ushort typeCode, ushort dwgCodepage, int windowsCodepage, string value)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] record = BuildR2004Record(typeCode, Encoding.GetEncoding(windowsCodepage), value);

        var entity = Decode(typeCode, record, 2004, dwgCodepage);

        AssertDecoded(entity, typeCode, value);
    }

    [Theory]
    [InlineData(TextCode)]
    [InlineData(MTextCode)]
    [InlineData(AttribCode)]
    [InlineData(AttDefCode)]
    public void R2018Record_DecodesUtf16Strings(ushort typeCode)
    {
        const string value = "Ось Ω 図 \U0001F600";
        byte[] record = BuildR2018Record(typeCode, value);

        var entity = Decode(typeCode, record, 2018, dwgCodepage: 30);

        AssertDecoded(entity, typeCode, value);
        Assert.Equal(0x11UL, entity.TextStyleHandle);
    }

    [Theory]
    [InlineData(@"A\NB; C", "A\nB; C")]
    [InlineData(@"10\Xmm; typ", "10\nmm; typ")]
    [InlineData("a^Ib^Jc^Md^ e", "a\tb\ncd^e")]
    [InlineData("x^2 and y^", "x^2 and y^")]
    [InlineData(@"\S+0.1^ -0.2;", "+0.1/-0.2")]
    [InlineData(@"\M+18140 kept; here", @"\M+18140 kept; here")]
    public void MText_PlainTextConvertsBreaksCaretCodesAndStacks(string raw, string plain)
    {
        var entity = new DwgEntity { Handle = 1, TypeCode = MTextCode, TypeName = "MTEXT", Kind = DwgEntityKind.MText, Text = raw };

        Assert.Equal(plain, entity.PlainText);
    }

    [Fact]
    public void JustifiedText_ExposesStoredInsertionAndAlignmentPoints()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("text-aligned-ac1032.dwg"));
        var text = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Text);

        Assert.Equal(new DwgPoint3D(1, 2, 0), text.TextInsertionPoint);
        Assert.Equal(new DwgPoint3D(20, 10, 0), text.TextAlignmentPoint);

        using var listing = new StringWriter();
        Program.EntitiesDocument(document, json: true, filter: ["TEXT"], listing);
        using var native = JsonDocument.Parse(document.ToJson());
        using var listed = JsonDocument.Parse(listing.ToString());
        foreach (var json in new[] { Entry(native.RootElement.GetProperty("entities"), text), Entry(listed.RootElement, text) })
        {
            Assert.Equal("Right aligned", json.GetProperty("text").GetString());
            AssertPoint(json.GetProperty("textInsertionPoint"), 1, 2, 0);
            AssertPoint(json.GetProperty("textAlignmentPoint"), 20, 10, 0);
        }
    }

    [Fact]
    public void LeftAlignedText_HasNoAlignmentPointAndOmitsBothJsonMembers()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("editing-defaults-ac1032.dwg"));
        var text = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Text);

        Assert.Equal(new DwgPoint3D(10, 20, 0), text.TextInsertionPoint);
        Assert.Null(text.TextAlignmentPoint);

        using var native = JsonDocument.Parse(document.ToJson());
        var json = Entry(native.RootElement.GetProperty("entities"), text);
        Assert.False(json.TryGetProperty("textInsertionPoint", out _));
        Assert.False(json.TryGetProperty("textAlignmentPoint", out _));
    }

    [Theory]
    [InlineData(AttribCode)]
    [InlineData(AttDefCode)]
    public void JustifiedAttribute_KeepsItsStoredInsertionPoint(ushort typeCode)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] record = BuildR2004Record(typeCode, Encoding.ASCII, "CENTRED", horizontalAlignment: 1);

        var entity = Decode(typeCode, record, 2004, dwgCodepage: 30);

        Assert.Equal(new DwgPoint3D(3, 4, 5), entity.TextInsertionPoint);
        Assert.Equal(new DwgPoint3D(8, 9, 5), entity.TextAlignmentPoint);
        Assert.Equal([8.0, 9.0, 5.0], entity.Geometry![..3]);
    }

    [Theory]
    [InlineData("mtext-dxf-subset-ac1032.dwg", "MTEXT", "Привет мир\nВторая строка", 1, 20, 3, 2, 0.927295)]
    [InlineData("mtext-literal-escapes-ac1032.dwg", "MTEXT", "{Кириллица}", 100, 10, 0, 2, 0)]
    [InlineData("insert-owned-attribs-ac1032.dwg", "ATTRIB", "VISIBLE_LABEL", 20, 0, 0, 1, 0)]
    [InlineData("minsert-attributes-ac1032.dwg", "ATTRIB", "ARRAY_LABEL", 8, 19, 30, 2, 0.523599)]
    [InlineData("display-flags-ac1024.dwg", "TEXT", "Display settings", 5, 6, 0, 1.5, 0.436332)]
    public void PublicDrawing_WritesPositionHeightRotationAndValue(
        string fileName, string type, string value, double x, double y, double z, double height, double rotation)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        var entity = Assert.Single(document.Entities, e => e.TypeName == type && e.PlainText == value);
        Assert.Equal([x, y, z, height], entity.Geometry![..4]);
        Assert.Equal(rotation, entity.Geometry![4], 6);

        using var listing = new StringWriter();
        Program.EntitiesDocument(document, json: true, filter: [type], listing);
        using var native = JsonDocument.Parse(document.ToJson());
        using var listed = JsonDocument.Parse(listing.ToString());
        foreach (var json in new[] { Entry(native.RootElement.GetProperty("entities"), entity), Entry(listed.RootElement, entity) })
        {
            var geometry = json.GetProperty("geometry").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            Assert.Equal([x, y, z, height], geometry[..4]);
            Assert.Equal(rotation, geometry[4], 6);
            Assert.Equal(entity.Text, json.GetProperty("text").GetString());
            Assert.Equal(value, (json.TryGetProperty("plainText", out var plain) ? plain : json.GetProperty("text")).GetString());
            if (type == "ATTRIB")
            {
                Assert.Equal(entity.Attrib!.Tag, json.GetProperty("attrib").GetProperty("tag").GetString());
            }
        }
    }

    [Theory]
    [MemberData(nameof(DwgFixtureTests.Releases), MemberType = typeof(DwgFixtureTests))]
    [Trait("Category", "Fixtures")]
    public void EveryAnnotationRecord_DecodesWithoutDiagnostics(string release) => DwgFixtureTests.CheckAll(release, path =>
    {
        var document = DwgDocument.Open(path);
        var records = document.Objects.Where(o => o.TypeCode is TextCode or AttribCode or AttDefCode or MTextCode).ToArray();
        if (records.Length == 0)
        {
            return false;
        }

        var entities = document.Entities.ToDictionary(e => e.Handle);
        foreach (var record in records)
        {
            var entity = entities[record.Handle];
            Assert.Equal(KindOf(record.TypeCode), entity.Kind);
            Assert.NotNull(entity.Text);
            Assert.NotNull(entity.PlainText);
            Assert.True(entity.Geometry is { Length: >= 5 } g && g.All(double.IsFinite) && g[3] > 0, $"{record.TypeName} geometry");
            Assert.DoesNotContain(document.Diagnostics,
                d => d.StartsWith($"entity {record.Handle:X}", StringComparison.Ordinal));
        }

        return true;
    }, "TEXT, MTEXT, ATTRIB or ATTDEF records");

    [Fact]
    public void Inspect_ShowsOneLinePerSampledAnnotation()
    {
        var entities = Enumerable.Range(1, 6)
            .Select(i => new DwgEntity { Handle = (ulong)i, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, Geometry = [0, 0, 0, i, 0, 0] })
            .Append(Annotation(0x10, TextCode, "TEXT", DwgEntityKind.Text, "plain label"))
            .Append(Annotation(0x11, MTextCode, "MTEXT", DwgEntityKind.MText, @"first\Psecond^Ithird"))
            .Append(Annotation(0x12, AttribCode, "ATTRIB", DwgEntityKind.Attrib, "attribute value"))
            .Append(Annotation(0x13, AttDefCode, "ATTDEF", DwgEntityKind.AttDef, new string('d', 500)))
            .ToArray();
        var document = new DwgDocument("synthetic.dwg", new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, entities);

        using var output = new StringWriter();
        Program.InspectDocument(document, output);

        string[] lines = output.ToString().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        int start = Array.IndexOf(lines, "Text samples:");
        Assert.True(start >= 0);
        Assert.Equal("  TEXT 10: (1.000,2.000,0.000) h=2.500 \"plain label\"", lines[start + 1]);
        Assert.Equal("  MTEXT 11: (1.000,2.000,0.000) h=2.500 \"first\\nsecond\\tthird\"", lines[start + 2]);
        Assert.Equal("  ATTRIB 12: (1.000,2.000,0.000) h=2.500 \"attribute value\"", lines[start + 3]);
        Assert.StartsWith("  ATTDEF 13: ", lines[start + 4], StringComparison.Ordinal);
        Assert.True(lines[start + 4].Length < 200);
    }

    private static DwgEntity Annotation(ulong handle, ushort typeCode, string typeName, DwgEntityKind kind, string text) => new()
    {
        Handle = handle,
        TypeCode = typeCode,
        TypeName = typeName,
        Kind = kind,
        Geometry = [1, 2, 0, 2.5, 0, 1, 0],
        Text = text,
    };

    private static DwgEntityKind KindOf(ushort typeCode) => typeCode switch
    {
        TextCode => DwgEntityKind.Text,
        AttribCode => DwgEntityKind.Attrib,
        AttDefCode => DwgEntityKind.AttDef,
        _ => DwgEntityKind.MText,
    };

    private static JsonElement Entry(JsonElement entities, DwgEntity entity) => Assert.Single(entities.EnumerateArray(),
        e => e.GetProperty("handle").GetString() == entity.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));

    private static void AssertPoint(JsonElement point, double x, double y, double z)
    {
        Assert.Equal(x, point.GetProperty("x").GetDouble());
        Assert.Equal(y, point.GetProperty("y").GetDouble());
        Assert.Equal(z, point.GetProperty("z").GetDouble());
    }

    private static DwgEntity Decode(ushort typeCode, byte[] record, int year, ushort dwgCodepage)
    {
        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)record.Length,
            TypeCode = typeCode,
            Handle = 0x50,
            StreamHandle = new DwgHandle(0, 1, 0x50),
            BitsStart = 0,
            BitsLength = record.Length,
        };

        return Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, record, year, codepage: dwgCodepage));
    }

    // Every builder stores anchor (3, 4, 5), height 2 and rotation 0.5.
    private static void AssertDecoded(DwgEntity entity, ushort typeCode, string value)
    {
        Assert.Equal(KindOf(typeCode), entity.Kind);
        Assert.Equal(value, entity.Text);
        Assert.Equal(value, entity.PlainText);
        Assert.Equal([3.0, 4.0, 5.0, 2.0], entity.Geometry![..4]);
        Assert.Equal(0.5, entity.Geometry![4], 9);
        if (typeCode is AttribCode or AttDefCode)
        {
            Assert.Equal(value + " tag", entity.Attrib!.Tag);
            Assert.Equal(typeCode == AttDefCode ? value + " prompt" : null, entity.Attrib.Prompt);
            Assert.Equal(1, entity.Attrib.Flags);
        }
    }

    private static byte[] BuildR2004Record(ushort typeCode, Encoding encoding, string value, ushort horizontalAlignment = 0)
    {
        var w = new RecordBitWriter();
        WriteShort(w, typeCode);
        w.WriteRawUInt32(0); // Object size in bits, patched below.
        WriteCommonData(w, 2004);
        if (typeCode == MTextCode)
        {
            WriteMTextPlacement(w, 2004);
            WriteString(value);
            WriteShort(w, 1); // Line spacing style
            WriteDouble(w, 1);
            w.WriteBit(false);
            w.WriteTwoBits(2); // No background
        }
        else
        {
            WriteTextPlacement(w, horizontalAlignment);
            WriteString(value);
            if (horizontalAlignment != 0)
            {
                WriteShort(w, horizontalAlignment);
            }

            if (typeCode != TextCode)
            {
                WriteString(value + " tag");
                WriteShort(w, 0); // Field length
                w.WriteRawByte(1); // Flags
                if (typeCode == AttDefCode)
                {
                    WriteString(value + " prompt");
                }
            }
        }

        // The type code takes 10 bits; the size field follows it.
        w.PatchRawUInt32(10, (uint)w.BitsUsed);
        return w.ToArray();

        void WriteString(string text)
        {
            byte[] bytes = encoding.GetBytes(text);
            WriteShort(w, (ushort)bytes.Length);
            foreach (byte b in bytes)
            {
                w.WriteRawByte(b);
            }
        }
    }

    private static byte[] BuildR2018Record(ushort typeCode, string value)
    {
        var data = new RecordBitWriter();
        var strings = new RecordBitWriter();
        data.WriteTwoBits(0);
        data.WriteRawByte((byte)typeCode);
        WriteCommonData(data, 2018);
        if (typeCode == MTextCode)
        {
            WriteMTextPlacement(data, 2018);
            WriteString(value);
            WriteShort(data, 1);
            WriteDouble(data, 1);
            data.WriteBit(false);
            data.WriteTwoBits(2);
        }
        else
        {
            WriteTextPlacement(data, horizontalAlignment: 0);
            WriteString(value);
            if (typeCode != TextCode)
            {
                data.WriteRawByte(0); // Class version
                data.WriteRawByte(1); // Single-line attribute
                WriteString(value + " tag");
                WriteShort(data, 0);
                data.WriteRawByte(1);
                data.WriteBit(false); // Lock position
                if (typeCode == AttDefCode)
                {
                    WriteString(value + " prompt");
                }
            }
        }

        int stringBits = strings.BitsUsed;
        byte[] stringBytes = strings.ToArray();
        for (int i = 0; i < stringBits; i++)
        {
            data.WriteBit((stringBytes[i >> 3] & (0x80 >> (i & 7))) != 0);
        }

        data.WriteRawByte((byte)stringBits);
        data.WriteRawByte((byte)(stringBits >> 8));
        data.WriteBit(true); // String stream present

        int beforeHandles = data.BitsUsed;
        data.WriteHandle(5, 1, 0x3C); // Layer
        data.WriteHandle(5, 1, 0x11); // Text style
        int handleBits = data.BitsUsed - beforeHandles + ((8 - data.BitsUsed % 8) % 8);
        return [(byte)handleBits, .. data.ToArray()];

        void WriteString(string text)
        {
            WriteShort(strings, (ushort)text.Length);
            foreach (byte b in Encoding.Unicode.GetBytes(text))
            {
                strings.WriteRawByte(b);
            }
        }
    }

    private static void WriteCommonData(RecordBitWriter w, int year)
    {
        w.WriteHandle(0, 1, 0x50);
        w.WriteTwoBits(2); // No extended data
        w.WriteBit(false); // No graphics
        w.WriteTwoBits(2); // Model space
        w.WriteTwoBits(2); // No reactors
        w.WriteBit(true); // No extension dictionary
        if (year >= 2013)
        {
            w.WriteBit(false);
        }

        w.WriteTwoBits(2); // Colour
        w.WriteTwoBits(1); // Linetype scale
        w.WriteTwoBits(0); // Linetype flags
        w.WriteTwoBits(0); // Plot style flags
        if (year >= 2007)
        {
            w.WriteTwoBits(0); // Material flags
            w.WriteRawByte(0); // Shadow flags
        }

        if (year >= 2010)
        {
            w.WriteBit(false);
            w.WriteBit(false);
            w.WriteBit(false);
        }

        w.WriteTwoBits(2); // Visible
        w.WriteRawByte(0); // Lineweight
    }

    private static void WriteTextPlacement(RecordBitWriter w, ushort horizontalAlignment)
    {
        // 0x04 oblique, 0x10 width factor, 0x20 generation and 0x80 vertical alignment are omitted;
        // 0x02 and 0x40 also omit the alignment point and horizontal alignment when not justified.
        bool justified = horizontalAlignment != 0;
        w.WriteRawByte((byte)(justified ? 0xB4 : 0xF6));
        w.WriteRawDouble(5); // Elevation
        w.WriteRawDouble(3);
        w.WriteRawDouble(4);
        if (justified)
        {
            w.WriteTwoBits(3);
            w.WriteRawDouble(8);
            w.WriteTwoBits(3);
            w.WriteRawDouble(9);
        }

        w.WriteBit(true); // Default extrusion
        w.WriteBit(true); // No thickness
        w.WriteRawDouble(0.5); // Rotation
        w.WriteRawDouble(2); // Height
    }

    private static void WriteMTextPlacement(RecordBitWriter w, int year)
    {
        foreach (double value in new[] { 3, 4, 5, 0, 0, 1, Math.Cos(0.5), Math.Sin(0.5), 0, 30 })
        {
            WriteDouble(w, value); // Insertion point, extrusion, X axis and reference width
        }

        if (year >= 2007)
        {
            WriteDouble(w, 0); // Reference height
        }

        WriteDouble(w, 2); // Text height
        WriteShort(w, 1); // Attachment
        WriteShort(w, 1); // Drawing direction
        WriteDouble(w, 0);
        WriteDouble(w, 0);
    }

    private static void WriteShort(RecordBitWriter w, ushort value)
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

    private static void WriteDouble(RecordBitWriter w, double value)
    {
        switch (value)
        {
            case 0.0:
                w.WriteTwoBits(2);
                break;
            case 1.0:
                w.WriteTwoBits(1);
                break;
            default:
                w.WriteTwoBits(0);
                w.WriteRawDouble(value);
                break;
        }
    }
}
