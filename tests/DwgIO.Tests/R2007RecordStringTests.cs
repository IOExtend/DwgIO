using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// The separate string area of R2007 (AC1021) object records: data, strings, the length of the strings, a presence
/// bit, then the handle references. The object size after the type code says where the references start.
/// </summary>
public class R2007RecordStringTests
{
    private const int Year = 2007;
    private const ushort TextType = 0x01;
    private const int ObjectSizeBit = 18; // after the object type as a raw packed short
    private const int LengthAndFlagBits = 17;

    [Theory]
    [InlineData("")]
    [InlineData("plain")]
    [InlineData("Плита ∅45, 図面 \U0001F4D0")]
    public void TextIsReadAsUtf16WithTheFieldsAndReferencesAroundIt(string text)
    {
        var entity = TextRecord(text).Decode();

        AssertTextFields(entity);
        Assert.Equal(text, entity.Text);
    }

    [Theory]
    [InlineData(2046)] // 32754 bits: the longest text with a single length word
    [InlineData(2047)] // 32770 bits: the shortest text with two
    [InlineData(4096)]
    [InlineData(65535)]
    public void LongTextUsesTheSecondLengthWord(int length)
    {
        string text = string.Concat(Enumerable.Range(0, length).Select(i => (char)('А' + i % 64)));

        var entity = TextRecord(text).Decode();

        AssertTextFields(entity);
        Assert.Equal(text, entity.Text);
    }

    [Fact]
    public void ARecordWithoutAStringAreaHasEmptyText()
    {
        var entity = TextRecord(text: null).Decode();

        AssertTextFields(entity);
        Assert.Equal(string.Empty, entity.Text);
    }

    [Fact]
    public void SeveralStringsAreReadInOrder()
    {
        var builder = new EntityRecordBuilder(Year, TextType);
        builder.Body.WriteBits(0x155, 9);
        var (reader, strings) = builder.AddString("первая").AddString("").AddString("third").Build().OpenBody();

        Assert.Equal("первая", strings.Read(reader, "record", Year));
        Assert.Equal("", strings.Read(reader, "record", Year));
        Assert.Equal("third", strings.Read(reader, "record", Year));
        Assert.Equal(0x155UL, reader.ReadBits(9)); // the strings did not move the data reader
        Assert.Equal(strings.BodyEndBit, reader.PositionBit);
        Assert.Throws<DwgException>(() => strings.Read(reader, "record", Year)); // no fourth string is stored
        Assert.Throws<DwgException>(() => reader.ReadBit()); // the data ends where the strings start
    }

    [Fact]
    public void LayerNameAndReferencesAreRead()
    {
        byte[] payload = TableRecord(LayerParser.LayerTypeCode, ["Стены"], w =>
        {
            w.WriteBit(true); // 64-flag: no xref index follows
            w.WriteBit(false); // not xref dependent
            w.WritePackedShortRaw(0x10); // plottable
            w.WriteTwoBits(2); // colour index 0
            w.WriteTwoBits(0);
            w.WriteRawUInt32(0xC3000005); // ACI 5
            w.WriteRawByte(0); // no colour names
        }, [(4, 0x02), (5, 0), (5, 0x0F), (5, 0x98), (5, 0x16)]);

        var layer = LayerParser.Parse(RecordHandleTests.Info(payload, LayerParser.LayerTypeCode), payload, Year, codepage: 30);

        Assert.Equal("Стены", layer.Name);
        Assert.Equal(5, layer.ColorIndex);
        Assert.True(layer.IsPlottable);
        Assert.Equal(0x98UL, layer.References!.Material!.Value.Target);
        Assert.Equal(0x16UL, layer.References.Linetype!.Value.Target);
    }

    [Fact]
    public void LayoutNameAndReferencesAreRead()
    {
        const ulong BlockHandle = 0x1F;
        const ulong ViewportHandle = 0x2A;
        byte[] payload = TableRecord(LayoutParser.LayoutTypeCode, ["", "printer", "A3", "", "Лист 1"],
            w => w.WriteBits(0x155, 9), [(4, 0x1A), (4, BlockHandle), (5, ViewportHandle)]);

        var layout = LayoutParser.Parse(
            RecordHandleTests.Info(payload, LayoutParser.LayoutTypeCode), payload, Year, codepage: 30,
            new Dictionary<ulong, string> { [BlockHandle] = "*Paper_Space" }, new HashSet<ulong> { ViewportHandle });

        Assert.Equal("Лист 1", layout.Name);
        Assert.Equal(BlockHandle, layout.BlockHeaderHandle);
        Assert.Equal(ViewportHandle, layout.OverallViewportHandle);
        Assert.True(layout.HasActiveViewport);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(0xCCUL)] // a reference that does not resolve to a viewport
    public void LayoutWithoutActiveViewportIsRecognized(ulong active)
    {
        const ulong BlockHandle = 0x1F, Sheet = 0x2A, Floating = 0x2B;
        byte[] payload = TableRecord(LayoutParser.LayoutTypeCode, ["", "", "", "", "Sheet"],
            w => w.WriteBits(0x155, 9), [(4, 0x1A), (5, 0), (4, BlockHandle), (4, active), (5, 0), (4, Sheet), (4, Floating)]);

        var layout = LayoutParser.Parse(
            RecordHandleTests.Info(payload, LayoutParser.LayoutTypeCode), payload, Year, codepage: 30,
            new Dictionary<ulong, string> { [BlockHandle] = "*Paper_Space" }, new HashSet<ulong> { Sheet, Floating });

        Assert.False(layout.HasActiveViewport);
        Assert.Equal(Sheet, layout.OverallViewportHandle);
        Assert.Equal([Floating], layout.ViewportHandles);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(60u)] // inside the common data
    [InlineData(uint.MaxValue)]
    public void AnObjectSizeOutsideTheRecordIsRejected(uint objectSize)
    {
        var record = Patch(TextRecord("text"), w => w.PatchRawUInt32(ObjectSizeBit, objectSize));

        Assert.Throws<DwgException>(() => record.Decode());
    }

    [Fact]
    public void AnObjectSizeThatLeavesNoReferencesIsRejected()
    {
        var record = TextRecord("text");
        var damaged = Patch(record, w => w.PatchRawUInt32(ObjectSizeBit, (uint)record.Payload.Length * 8));

        var error = Assert.Throws<DwgException>(() => damaged.Decode());

        Assert.Contains("object size", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)] // no string where one is expected
    [InlineData(0x7FFF)] // starts before the record
    [InlineData(0xFFFF)] // the second length word is made of text
    public void AStringLengthOutsideTheRecordIsRejected(int length)
    {
        var record = Patch(TextRecord("text"), w => PatchStringLength(w, length));

        Assert.Throws<DwgException>(() => record.Decode());
    }

    [Fact]
    public void StringsThatOverlapTheDataAreRejected()
    {
        // The area starts at the vertical alignment (2), which then reads as the length of a two-character text.
        var record = TextRecord("text");
        int stringBits = DataEndBit(record.Payload) - LengthAndFlagBits - record.BodyEndBit;
        var damaged = Patch(record, w => PatchStringLength(w, stringBits + 18));

        var (reader, strings) = damaged.OpenBody();
        Assert.Equal(2, strings.Read(reader, "record", Year).Length);
        Assert.Throws<DwgException>(() => damaged.Decode());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void AStringThatStartsInsideTheLastDataFieldIsRejected(int extraBits)
    {
        // The height is the last field before the string, so a grown length starts the string inside it.
        var record = MinimalTextRecord("text");
        Assert.Equal("text", record.Decode().Text);

        int stringBits = DataEndBit(record.Payload) - LengthAndFlagBits - record.BodyEndBit;
        var damaged = Patch(record, w => PatchStringLength(w, stringBits + extraBits));

        var error = Assert.Throws<DwgException>(() => damaged.Decode());
        Assert.Contains("runs past its end", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATextLongerThanTheStringAreaIsRejected()
    {
        // One more character fits the record, but it would be made of the length, the flag and the references.
        var record = TextRecord("text");
        var damaged = Patch(record, w => w.PatchBits(record.BodyEndBit + 2, 5, 8));

        Assert.Throws<DwgException>(() => damaged.Decode());
    }

    [Fact]
    public void ADamagedObjectSizeDoesNotAffectAnEntityWithoutStrings()
    {
        var record = Patch(new EntityRecordBuilder(Year, 0x05).Build(), w => w.PatchRawUInt32(ObjectSizeBit, uint.MaxValue));

        var entity = record.Decode();

        Assert.Equal(DwgEntityKind.EndBlk, entity.Kind);
        Assert.Null(entity.LayerHandle);
    }

    private static void AssertTextFields(DwgEntity entity)
    {
        Assert.Equal(DwgEntityKind.Text, entity.Kind);
        Assert.Equal([1.5, 2.5, 0, 3.5, 0, 1, 0, 0, 2], entity.Geometry!); // the vertical alignment follows the text
        Assert.Equal(EntityRecordBuilder.OwnerHandle, entity.OwnerHandle);
        Assert.Equal(EntityRecordBuilder.LayerHandle, entity.LayerHandle);
        Assert.True(entity.CommonHandles!.IsComplete);
    }

    private static EntityRecord TextRecord(string? text)
    {
        var builder = new EntityRecordBuilder(Year, TextType);
        var w = builder.Body;
        w.WriteRawByte(0x7D); // stored: alignment point and vertical alignment
        w.WriteRawDouble(1.5);
        w.WriteRawDouble(2.5);
        w.WriteTwoBits(0); // alignment point = insertion point
        w.WriteTwoBits(0);
        w.WriteBit(true); // default extrusion
        w.WriteBit(true); // no thickness
        w.WriteRawDouble(3.5); // height
        if (text is not null)
        {
            builder.AddString(text);
        }

        w.WritePackedShortRaw(2); // vertical alignment
        return builder.Build();
    }

    private static EntityRecord MinimalTextRecord(string text)
    {
        // Flags 0xFF leave the insertion point, extrusion, thickness, height and the text itself.
        var builder = new EntityRecordBuilder(Year, TextType);
        var w = builder.Body;
        w.WriteRawByte(0xFF);
        w.WriteRawDouble(1.5);
        w.WriteRawDouble(2.5);
        w.WriteBit(true); // default extrusion
        w.WriteBit(true); // no thickness
        w.WriteRawDouble(3.5); // height, the last data field before the text
        builder.AddString(text);
        return builder.Build();
    }

    private static byte[] TableRecord(
        ushort typeCode, string[] strings, Action<RecordBitWriter> writeData, (byte Code, ulong Value)[] references) =>
        RecordHandleTests.BuildRecord(Year, (byte)typeCode, w =>
        {
            w.WriteTwoBits(2); // no reactors
            w.WriteBit(true); // no extension dictionary
            writeData(w);
            int start = w.BitsUsed;
            foreach (string value in strings)
            {
                w.WritePackedShortRaw((ushort)value.Length);
                foreach (char c in value)
                {
                    w.WriteRawByte((byte)c);
                    w.WriteRawByte((byte)(c >> 8));
                }
            }

            int length = w.BitsUsed - start;
            w.WriteRawByte((byte)length);
            w.WriteRawByte((byte)(length >> 8));
            w.WriteBit(true);
        }, references);

    private static EntityRecord Patch(EntityRecord record, Action<RecordBitWriter> patch)
    {
        var w = new RecordBitWriter();
        foreach (byte b in record.Payload)
        {
            w.WriteRawByte(b);
        }

        patch(w);
        return record with { Payload = w.ToArray() };
    }

    private static void PatchStringLength(RecordBitWriter w, int length)
    {
        int dataEndBit = DataEndBit(w.ToArray());
        w.PatchBits(dataEndBit - LengthAndFlagBits, (ulong)((length & 0xFF) << 8 | length >> 8), 16);
    }

    private static int DataEndBit(byte[] payload)
    {
        var reader = new BitReaderMsb(payload);
        reader.SeekBit(ObjectSizeBit);
        return (int)reader.ReadRawUInt32();
    }
}
