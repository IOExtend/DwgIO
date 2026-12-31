using System.Text;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// Synthetic R2018 ATTRIB and ATTDEF records. The field order is the one observed in AutoCAD-saved drawings,
/// where the data of every multiline attribute ends exactly at the start of its string stream.
/// </summary>
public class MultilineAttributeTests
{
    private const ushort Attrib = 0x02;
    private const ushort AttDef = 0x03;

    internal static DwgEntity DecodeAttDef(string value, bool multiline) => multiline
        ? Decode(AttDef, new MTextOptions(), "", value, "TAG", "Prompt")
        : Decode(AttDef, null, value, null, "TAG", "Prompt");

    [Theory]
    [InlineData(Attrib)]
    [InlineData(AttDef)]
    public void MultilineRecord_DecodesTagValueAndPrompt(ushort typeCode)
    {
        var entity = Decode(typeCode, new MTextOptions(), "", "Pump room\\PLevel 2", "ROOM", "Room name?");

        Assert.Equal(typeCode == AttDef ? DwgEntityKind.AttDef : DwgEntityKind.Attrib, entity.Kind);
        Assert.Equal("ROOM", entity.Attrib!.Tag);
        Assert.Equal(typeCode == AttDef ? "Room name?" : null, entity.Attrib.Prompt);
        Assert.Equal(8, entity.Attrib.Flags);
        Assert.Equal("Pump room\\PLevel 2", entity.Text);
        Assert.Equal("Pump room\nLevel 2", entity.PlainText);
        // The placement stays that of the attribute, not of its embedded MTEXT.
        Assert.Equal([12.5, 25.0, 0.0, 2.5, 0.0, 1.0, 0.0, 0.0, 3.0], entity.Geometry!);
        // The embedded object's handles come after the attribute's own.
        Assert.Equal(0x3CUL, entity.LayerHandle);
        Assert.Equal(0x11UL, entity.TextStyleHandle);
    }

    [Theory]
    [InlineData(Attrib)]
    [InlineData(AttDef)]
    public void EmptyMultilineValue_KeepsTagAndPrompt(ushort typeCode)
    {
        var entity = Decode(typeCode, new MTextOptions(), "", "", "ROOM", "Room name?");

        Assert.Equal("", entity.Text);
        Assert.Equal("ROOM", entity.Attrib!.Tag);
        Assert.Equal(typeCode == AttDef ? "Room name?" : null, entity.Attrib.Prompt);
    }

    [Fact]
    public void EmbeddedMTextValue_ReplacesSingleLineCopy()
    {
        var entity = Decode(Attrib, new MTextOptions(), "OLD VALUE", "{\\LNew\\P}value", "NOTE", "");

        Assert.Equal("{\\LNew\\P}value", entity.Text);
        Assert.Equal("New\nvalue", entity.PlainText);
        Assert.Equal("NOTE", entity.Attrib!.Tag);
    }

    public static TheoryData<string> Variants => ["colour", "fill", "window fill", "columns", "annotative", "annotation data"];

    [Theory]
    [MemberData(nameof(Variants))]
    public void OptionalMTextFields_DoNotShiftTheAttributeFields(string variant)
    {
        var options = variant switch
        {
            "colour" => new MTextOptions { TrueColor = 0x112233 },
            "fill" => new MTextOptions { BackgroundFlags = 1 },
            "window fill" => new MTextOptions { BackgroundFlags = 3 },
            "columns" => new MTextOptions { ColumnHeights = [30.5, 12.25] },
            "annotative" => new MTextOptions { IsAnnotative = true },
            _ => new MTextOptions { AnnotationBytes = 3 },
        };
        var entity = Decode(AttDef, options, "", "Value", "TAG", "Prompt");

        Assert.Equal("Value", entity.Text);
        Assert.Equal("TAG", entity.Attrib!.Tag);
        Assert.Equal("Prompt", entity.Attrib.Prompt);
        Assert.Equal(8, entity.Attrib.Flags);
    }

    [Theory]
    [InlineData(Attrib)]
    [InlineData(AttDef)]
    public void TextFrame_StoresTheFillFields(ushort typeCode)
    {
        // Without the fill fields every later field, including the attribute flags, is read from the wrong bits.
        var entity = Decode(typeCode, new MTextOptions { BackgroundFlags = 0x10 }, "", "Value", "TAG", "Prompt");

        AssertFieldsAfterFill(entity, typeCode);
    }

    [Theory]
    [InlineData(Attrib, 0x01u, "Shade", null)]
    [InlineData(Attrib, 0x01u, null, "Palette")]
    [InlineData(Attrib, 0x01u, "Shade", "Palette")]
    [InlineData(AttDef, 0x01u, "Shade", "Palette")]
    [InlineData(AttDef, 0x10u, "Shade", "Palette")]
    public void NamedFillColour_StringsPrecedeTheTag(ushort typeCode, uint backgroundFlags, string? name, string? book)
    {
        // The model does not keep the fill, so the strings show up only as a shift of the tag when they are not read.
        var options = new MTextOptions { BackgroundFlags = backgroundFlags, FillColorName = name, FillColorBook = book };
        var entity = Decode(typeCode, options, "", "Value", "TAG", "Prompt");

        AssertFieldsAfterFill(entity, typeCode);
    }

    private static void AssertFieldsAfterFill(DwgEntity entity, ushort typeCode)
    {
        Assert.Equal("Value", entity.Text);
        Assert.Equal("TAG", entity.Attrib!.Tag);
        Assert.Equal(typeCode == AttDef ? "Prompt" : null, entity.Attrib.Prompt);
        Assert.Equal(8, entity.Attrib.Flags);
    }

    [Theory]
    [InlineData(Attrib)]
    [InlineData(AttDef)]
    public void EmptyEmbeddedMText_FallsBackToTheSingleLineCopy(ushort typeCode)
    {
        var entity = Decode(typeCode, new MTextOptions(), "A\\Pb", "", "TAG", "Prompt");

        Assert.Equal("A\\Pb", entity.Text);
        // The copy is a single-line value, so its backslash sequences are literal text.
        Assert.Equal("A\\Pb", entity.PlainText);
        Assert.Equal("TAG", entity.Attrib!.Tag);
        Assert.Equal(8, entity.Attrib.Flags);
    }

    [Fact]
    public void DamagedColumnCount_IsReportedInsteadOfReadingOn()
    {
        var options = new MTextOptions { ColumnHeights = [30.5], ColumnCount = uint.MaxValue };

        Assert.Throws<DwgException>(() => Decode(AttDef, options, "", "Value", "TAG", "Prompt"));
    }

    [Fact]
    public void TruncatedEmbeddedFillName_DoesNotBecomeTheAttributeTag()
    {
        var options = new MTextOptions { BackgroundFlags = 1, FillColorName = "G" };
        var intact = OpenDrawing(options);
        AssertFieldsAfterFill(Assert.Single(intact.Entities), Attrib);
        Assert.Empty(intact.Diagnostics);

        // Only the name length changes. Six UTF-16 characters would run into the footer and handles.
        var damaged = OpenDrawing(options with { FillColorNameLength = 6 });
        Assert.Empty(damaged.Entities);
        Assert.Contains(damaged.Diagnostics, message =>
            message.Contains("MTEXT background colour name", StringComparison.Ordinal));

        static DwgDocument OpenDrawing(MTextOptions options)
        {
            byte[] record = BuildRecord(Attrib, options, "", "Value", "TAG", "");
            var stream = new RecordBitWriter();
            stream.WriteRecord(w =>
            {
                foreach (byte value in record)
                {
                    w.WriteRawByte(value);
                }
            }, handleSizeBytes: (record[0] & 0x80) == 0 ? 1 : 2);
            return PolylineVertexOrderTests.OpenSyntheticObjectStream(stream);
        }
    }

    [Theory]
    [InlineData(Attrib)]
    [InlineData(AttDef)]
    public void SingleLineRecord_StillDecodes(ushort typeCode)
    {
        // Backslash sequences of a single-line value are literal text.
        var entity = Decode(typeCode, null, "A\\Pb", null, "ROOM", "Room name?");

        Assert.Equal("A\\Pb", entity.Text);
        Assert.Equal("A\\Pb", entity.PlainText);
        Assert.Equal("ROOM", entity.Attrib!.Tag);
        Assert.Equal(typeCode == AttDef ? "Room name?" : null, entity.Attrib.Prompt);
        Assert.Equal(8, entity.Attrib.Flags);
    }

    private sealed record MTextOptions
    {
        public uint? TrueColor { get; init; }
        public uint BackgroundFlags { get; init; }
        public string? FillColorName { get; init; }
        public string? FillColorBook { get; init; }
        public ushort? FillColorNameLength { get; init; }
        public double[] ColumnHeights { get; init; } = [];
        public uint? ColumnCount { get; init; }
        public bool IsAnnotative { get; init; }
        public byte AnnotationBytes { get; init; }
    }

    private static DwgEntity Decode(ushort typeCode, MTextOptions? mtext, string singleLine, string? multiline, string tag, string prompt)
    {
        byte[] record = BuildRecord(typeCode, mtext, singleLine, multiline, tag, prompt);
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
        return EntityDecoder.Decode(info, record, year: 2018)!;
    }

    private static byte[] BuildRecord(ushort typeCode, MTextOptions? mtext, string singleLine, string? multiline,
        string tag, string prompt)
    {
        var w = new RecordBitWriter();
        w.WriteTwoBits(0);
        w.WriteRawByte((byte)typeCode);
        w.WriteHandle(0, 1, 0x50);
        w.WriteTwoBits(2); // no extended data
        w.WriteBit(false); // no graphics
        WriteCommonData(w, lineTypeAndMaterialFlags: 0, trueColor: null);

        w.WriteRawByte(0x7D); // elevation, oblique, rotation, width factor, generation and horizontal alignment omitted
        w.WriteRawDouble(10);
        w.WriteRawDouble(20);
        w.WriteTwoBits(3); // alignment point, raw
        w.WriteRawDouble(12.5);
        w.WriteTwoBits(3);
        w.WriteRawDouble(25);
        w.WriteBit(true); // default extrusion
        w.WriteBit(true); // no thickness
        w.WriteRawDouble(2.5);
        WriteShort(w, 3); // top
        w.WriteRawByte(0); // class version
        w.WriteRawByte(mtext is null ? (byte)1 : typeCode == AttDef ? (byte)4 : (byte)2);
        if (mtext is not null)
        {
            WriteEmbeddedMText(w, mtext);
        }

        WriteShort(w, 0); // field length
        w.WriteRawByte(8); // preset
        w.WriteBit(true); // lock position
        if (typeCode == AttDef)
        {
            w.WriteRawByte(0); // ATTDEF class version
        }

        string?[] stored = [singleLine, multiline, mtext?.FillColorName, mtext?.FillColorBook, tag,
            typeCode == AttDef ? prompt : null];
        string[] texts = [.. stored.OfType<string>()];
        return Finish(w, texts, mtext is not null, mtext?.FillColorNameLength);
    }

    private static void WriteCommonData(RecordBitWriter w, uint lineTypeAndMaterialFlags, uint? trueColor)
    {
        w.WriteTwoBits(0); // entity mode: owner handle stored
        WriteInt(w, 0); // reactors
        w.WriteBit(true); // no extension dictionary
        w.WriteBit(false); // no AcDs data
        if (trueColor is uint rgb)
        {
            w.WritePackedShortRaw(0x8000);
            WriteInt(w, rgb);
        }
        else
        {
            w.WritePackedShortTag3(); // BYLAYER
        }

        WriteDouble(w, 1); // linetype scale
        w.WriteTwoBits(lineTypeAndMaterialFlags);
        w.WriteTwoBits(lineTypeAndMaterialFlags);
        w.WriteRawByte(0); // shadow flags
        w.WriteTwoBits(0); // plot style flags
        w.WriteBits(0, 3); // visual styles
        WriteShort(w, 0); // visible
        w.WriteRawByte(29); // lineweight BYLAYER
    }

    private static void WriteEmbeddedMText(RecordBitWriter w, MTextOptions options)
    {
        WriteCommonData(w, lineTypeAndMaterialFlags: 3, options.TrueColor);
        foreach (double value in new[] { 12.5, 25, 0, 0, 0, 1, 1, 0, 0, 0, 0, 2.5 })
        {
            WriteDouble(w, value); // insertion, normal, X axis, rectangle width and height, text height
        }

        WriteShort(w, 1); // attachment
        WriteShort(w, 5); // drawing direction
        WriteDouble(w, 7.25); // extents height
        WriteDouble(w, 31.5); // extents width
        WriteShort(w, 1); // line spacing style
        WriteDouble(w, 1); // line spacing factor
        w.WriteBit(false);
        WriteInt(w, options.BackgroundFlags);
        if (options.BackgroundFlags != 0)
        {
            WriteDouble(w, 1.5);
            WriteShort(w, 0);
            WriteInt(w, 0xC2112233);
            // Bit 1 = colour name, bit 2 = colour book; the names are in the string stream.
            w.WriteRawByte((byte)((options.FillColorName is null ? 0 : 1) | (options.FillColorBook is null ? 0 : 2)));
            WriteInt(w, 0x02000019); // transparency
        }

        w.WriteBit(!options.IsAnnotative);
        if (!options.IsAnnotative)
        {
            WriteShort(w, 4); // class version
            w.WriteBit(true); // default flag
            WriteInt(w, 1); // attachment
            foreach (double value in new[] { 1, 0, 0, 12.5, 25, 0, 0, 0, 31.5, 7.25 })
            {
                WriteDouble(w, value); // X axis, insertion, rectangle width and height, extents width and height
            }

            WriteShort(w, (ushort)(options.ColumnHeights.Length > 0 ? 2 : 0));
            if (options.ColumnHeights.Length > 0)
            {
                WriteInt(w, options.ColumnCount ?? (uint)options.ColumnHeights.Length);
                WriteDouble(w, 40); // column width
                WriteDouble(w, 5); // gutter
                w.WriteBit(false); // no automatic height
                w.WriteBit(false); // flow not reversed
                foreach (double height in options.ColumnHeights)
                {
                    WriteDouble(w, height);
                }
            }
        }

        WriteShort(w, options.AnnotationBytes);
        if (options.AnnotationBytes > 0)
        {
            for (int i = 0; i < options.AnnotationBytes; i++)
            {
                w.WriteRawByte(0xFF);
            }

            WriteShort(w, 0);
        }
    }

    private static byte[] Finish(RecordBitWriter w, string[] texts, bool isMultiline, ushort? fillColorNameLength)
    {
        int stringStart = w.BitsUsed;
        for (int i = 0; i < texts.Length; i++)
        {
            string text = texts[i];
            // The fill colour name, when present, follows the single-line and multiline values.
            WriteShort(w, i == 2 && fillColorNameLength is ushort length ? length : (ushort)text.Length);
            foreach (byte b in Encoding.Unicode.GetBytes(text))
            {
                w.WriteRawByte(b);
            }
        }

        int stringBits = w.BitsUsed - stringStart;
        w.WriteRawByte((byte)stringBits);
        w.WriteRawByte((byte)(stringBits >> 8));
        w.WriteBit(true); // has strings

        int handleStart = w.BitsUsed;
        w.WriteHandle(4, 1, 0x36); // owner
        w.WriteHandle(5, 1, 0x3C); // layer
        w.WriteHandle(5, 1, 0x11); // text style
        if (isMultiline)
        {
            w.WriteHandle(4, 0); // embedded MTEXT: owner, layer, linetype, material, style, application
            foreach (ulong handle in new ulong[] { 0x10, 0x15, 0x96, 0x11 })
            {
                w.WriteHandle(5, 1, handle);
            }

            w.WriteHandle(5, 0);
        }

        while (w.BitsUsed % 8 != 0)
        {
            w.WriteBit(false);
        }

        int handleBits = w.BitsUsed - handleStart;
        return handleBits < 128
            ? [(byte)handleBits, .. w.ToArray()]
            : [(byte)(handleBits & 0x7F | 0x80), (byte)(handleBits >> 7), .. w.ToArray()];
    }

    private static void WriteShort(RecordBitWriter w, ushort value)
    {
        if (value == 0)
        {
            w.WriteTwoBits(2);
        }
        else
        {
            w.WritePackedShortRaw(value);
        }
    }

    private static void WriteInt(RecordBitWriter w, uint value)
    {
        if (value == 0)
        {
            w.WriteTwoBits(2);
        }
        else
        {
            w.WriteTwoBits(0);
            w.WriteRawUInt32(value);
        }
    }

    private static void WriteDouble(RecordBitWriter w, double value)
    {
        if (value is 0 or 1)
        {
            w.WriteTwoBits(value == 0 ? 2u : 1u);
        }
        else
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }
}
