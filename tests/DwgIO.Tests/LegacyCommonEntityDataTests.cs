using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// The common entity data of AC1012 (R13), AC1014 (R14) and AC1015 (R2000). The records are written field by field
/// in the layout of the release, so these tests need no container.
/// </summary>
public class LegacyCommonEntityDataTests
{
    private const int R13 = 1995;
    private const int R14 = 1997;
    private const int R2000 = 2000;
    private const byte SeqEnd = 0x06;
    private const byte MLine = 0x2F; // has no decoder for its own fields
    private const ulong EntityHandle = 0x50;
    private const ulong FirstOwnReference = 0x3F;

    public static TheoryData<int> Years => new() { R13, R14, R2000 };

    public static TheoryData<int, bool, uint> LinksAndLinetypes
    {
        get
        {
            var data = new TheoryData<int, bool, uint>();
            foreach (bool hasLinks in (bool[])[false, true])
            {
                foreach (int year in (int[])[R13, R14])
                {
                    data.Add(year, hasLinks, 0);
                    data.Add(year, hasLinks, 3);
                }

                for (uint linetype = 0; linetype <= 3; linetype++)
                {
                    data.Add(R2000, hasLinks, linetype);
                }
            }

            return data;
        }
    }

    [Theory]
    [InlineData("AC1012", R13)]
    [InlineData("AC1014", R14)]
    [InlineData("AC1015", R2000)]
    public void TheTestedYearsAreThoseOfTheVersions(string magic, int year) =>
        Assert.Equal(year, DwgVersionInfo.FromMagic(System.Text.Encoding.ASCII.GetBytes(magic)).Year);

    [Theory]
    [MemberData(nameof(LinksAndLinetypes))]
    public void ReadsTheFieldsOfTheRelease(int year, bool hasLinks, uint linetype)
    {
        var record = Write(new Layout(year) { HasLinks = hasLinks, Linetype = linetype });
        var reader = new BitReaderMsb(record.Payload);
        ObjectRecordPreamble.ReadUpToHandle(reader, year, record.Payload.Length * 8);

        var common = EntityDecoder.ReadCommonEntityData(reader, year, EntityHandle);

        Assert.Equal(record.CommonEndBit, reader.PositionBit);
        Assert.Equal(
            new EntityDecoder.CommonEntityData(
                EntityMode: 0,
                ReactorCount: 2,
                NoXDictionary: false,
                ColorIndex: 5,
                HasBookColor: false,
                TrueColorRgb: null,
                LineTypeScale: 2.5,
                LineTypeFlags: linetype,
                PlotStyleFlags: year == R2000 ? 3u : 0u,
                MaterialFlags: 0,
                HasFullVisualStyle: false,
                HasFaceVisualStyle: false,
                HasEdgeVisualStyle: false,
                IsInvisible: true,
                LineWeight: year == R2000 ? (short)35 : null,
                Links: !hasLinks ? EntityLinkPlacement.None
                    : year == R2000 ? EntityLinkPlacement.BeforeLayer : EntityLinkPlacement.AfterLinetype,
                ObjectSizeBits: year == R2000 ? null : (uint)record.DataEndBit),
            common);
    }

    [Theory]
    [MemberData(nameof(LinksAndLinetypes))]
    public void ReadsTheReferencesInTheOrderOfTheRelease(int year, bool hasLinks, uint linetype)
    {
        var entity = Decode(Write(new Layout(year) { HasLinks = hasLinks, Linetype = linetype }), out bool ownerReadFailed);

        var common = Assert.IsType<EntityHandles>(entity.CommonHandles);
        Assert.True(common.IsComplete);
        Assert.False(ownerReadFailed);
        Assert.Equal(0x20UL, entity.OwnerHandle);
        Assert.Equal([0x30UL, 0x31UL], common.Reactors.Select(r => r.Target));
        Assert.Equal(new HandleReference(3, 0x32, HandleReferenceKind.HardOwner), common.ExtensionDictionary);
        Assert.Equal(0x22UL, entity.LayerHandle);
        Assert.Equal(linetype == 3 ? 0x33UL : null, common.Linetype?.Target);
        Assert.Equal(hasLinks ? new HandleReference(8, 0x4F, HandleReferenceKind.SoftPointer) : null, common.PreviousEntity);
        Assert.Equal(hasLinks ? new HandleReference(4, 0x5A, HandleReferenceKind.SoftPointer) : null, common.NextEntity);
        Assert.Equal(year == R2000 ? 0x34UL : null, common.PlotStyle?.Target);
        Assert.Null(common.BookColor);
        Assert.Null(common.Material);
        Assert.Equal(5, entity.ColorIndex);
        Assert.Equal(2.5, entity.LineTypeScale);
        Assert.True(entity.IsInvisible);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void LeavesTheReferencesOfTheEntityTypeForTheNextRead(int year)
    {
        var record = Write(new Layout(year) { HasLinks = true, Linetype = 3 });
        var reader = new BitReaderMsb(record.Payload);
        reader.SeekBit(record.DataEndBit);
        var handles = new HandleStreamReader(reader, EntityHandle);

        var common = EntityHandles.Read(handles, new EntityHandleFlags
        {
            ReactorCount = 2,
            HasExtensionDictionary = true,
            Links = year == R2000 ? EntityLinkPlacement.BeforeLayer : EntityLinkPlacement.AfterLinetype,
            Linetype = EntityPropertySource.Handle,
            PlotStyle = year == R2000 ? EntityPropertySource.Handle : EntityPropertySource.ByLayer,
        });

        Assert.True(common.IsComplete);
        Assert.Equal(FirstOwnReference, handles.Read().Target);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnEntityWithoutADictionaryStillStoresTheReference(int year)
    {
        var entity = Decode(Write(new Layout(year) { Dictionary = 0 }), out _);

        Assert.True(Assert.IsType<EntityHandles>(entity.CommonHandles).ExtensionDictionary!.Value.IsNull);
        Assert.Equal(0x22UL, entity.LayerHandle);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void TheColourIsAPlainIndexWithoutFlags(int year)
    {
        // From R2004 on these bits announce a true colour, a colour book reference and a transparency.
        var entity = Decode(Write(new Layout(year) { Color = 0xE005 }), out _);

        Assert.Equal(5, entity.ColorIndex);
        Assert.Null(entity.TrueColorRgb);
        Assert.Null(entity.ColorBookHandle);
        Assert.Equal(2.5, entity.LineTypeScale);
        Assert.Equal(0x22UL, entity.LayerHandle);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void FindsTheReferencesBehindFieldsThatAreNotDecoded(int year)
    {
        var entity = Decode(Write(new Layout(year) { TypeCode = MLine, BodyBits = 77 }), out _);

        Assert.Equal(DwgEntityKind.Unknown, entity.Kind);
        Assert.Equal(0x20UL, entity.OwnerHandle);
        Assert.Equal(0x22UL, entity.LayerHandle);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnObjectSizeBeyondTheRecordLeavesTheOwnerUnknown(int year)
    {
        var entity = Decode(Write(new Layout(year) { ObjectSizeBits = 0xFFFF }), out bool ownerReadFailed);

        Assert.True(ownerReadFailed);
        Assert.Null(entity.OwnerHandle);
        Assert.Null(entity.LayerHandle);
        Assert.Equal(5, entity.ColorIndex);
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyLine_ReadsPackedPointsThicknessAndNormal(int year)
    {
        var record = Write(new Layout(year) { TypeCode = 0x13, Linetype = 0, WriteBody = writer =>
        {
            double[] values = [3.25, -2.5, 0, 7.75, 1, -4.5, -0.75, 0, 1, 0];
            foreach (double value in values)
            {
                if (value == 0) writer.WriteTwoBits(2);
                else if (value == 1) writer.WriteTwoBits(1);
                else { writer.WriteTwoBits(0); writer.WriteRawDouble(value); }
            }
        } });
        var entity = Decode(record, out bool ownerFailed);
        Assert.False(ownerFailed);
        Assert.Equal(DwgEntityKind.Line, entity.Kind);
        Assert.Equal([3.25, -2.5, 0, 7.75, 1, -4.5], entity.Geometry!);
        Assert.Equal(-0.75, entity.LinePointThickness);
        Assert.Equal(new DwgPoint3D(0, 1, 0), entity.LinePointExtrusion);
        Assert.Equal(0x22ul, entity.LayerHandle);
        var truncated = Write(record.Layout with { ObjectSizeBits = (uint)(record.DataEndBit - 1) });
        Assert.Throws<DwgException>(() => Decode(truncated, out _));
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyLine_OverstatedSizeKeepsGeometryAndDoesNotReadItsReferences(int year)
    {
        var record = Write(new Layout(year) { TypeCode = 0x13, Linetype = 0, WriteBody = writer =>
        {
            double[] values = [3.25, -2.5, 0, 7.75, 1, -4.5, -0.75, 0, 1, 0];
            foreach (double value in values)
            {
                if (value == 0) writer.WriteTwoBits(2);
                else if (value == 1) writer.WriteTwoBits(1);
                else { writer.WriteTwoBits(0); writer.WriteRawDouble(value); }
            }
        } });
        var overstated = Write(record.Layout with { ObjectSizeBits = (uint)(record.DataEndBit + 8) });
        var info = RecordHandleTests.Info(overstated.Payload, overstated.Layout.TypeCode);
        var messages = new List<string>();

        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            info, overstated.Payload, year, out _, out bool ownerReadFailed, report: messages.Add));

        Assert.Equal([3.25, -2.5, 0, 7.75, 1, -4.5], entity.Geometry!);
        Assert.True(ownerReadFailed);
        Assert.Null(entity.OwnerHandle);
        Assert.Null(entity.LayerHandle);
        Assert.Contains(messages, message => message.Contains("LINE body ends at bit"));
    }

    [Theory]
    [Trait("Category", "Fixtures")]
    [InlineData(DwgFixtureTests.R13Drawing, 63, 0x2Dul, 3, 8, 0, 5, 8, 0)]
    [InlineData(DwgFixtureTests.R14Drawing, 1, 0x4Eul, 1, 2, 3, 4, 6, 8)]
    public void PublicLegacyLines_MatchIndependentCoordinates(string file, int count, ulong handle,
        double x1, double y1, double z1, double x2, double y2, double z2)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(file), new DwgReaderOptions { VerifyChecksums = true });
        var lines = doc.Entities.Where(e => e.Kind == DwgEntityKind.Line).ToArray();
        Assert.Equal(count, lines.Length);
        var line = Assert.Single(lines, e => e.Handle == handle);
        Assert.Equal([x1, y1, z1, x2, y2, z2], line.Geometry!);
        Assert.Equal(0, line.LinePointThickness);
        Assert.Null(line.LinePointExtrusion);
        Assert.Equal(handle == 0x2D ? 0x20ul : 0x48ul, line.LayerHandle);
        Assert.Equal(handle == 0x2D ? "GRAPH" : "Walls", line.Layer?.Name);
        Assert.Equal(256, line.ColorIndex);
        Assert.Equal(1.0, line.LineTypeScale);
        Assert.Equal(DwgLinetypeSource.ByLayer, line.LinetypeSource);
        Assert.False(line.IsInvisible);
        Assert.True(line.IsModelSpace);
    }

    [Theory]
    [InlineData(R13, 1)]
    [InlineData(R14, 1)]
    [InlineData(R13, 2)]
    [InlineData(R14, 3)]
    public void LegacyText_ReadsExplicitPlacementAndStopsBeforeReferences(int year, byte typeCode)
    {
        var layout = new Layout(year) { TypeCode = typeCode, WriteBody = w => WriteTextBody(w, typeCode) };
        var record = Write(layout);
        var entity = Decode(record, out bool ownerFailed);
        Assert.False(ownerFailed);
        Assert.Equal("Legacy label", entity.Text);
        Assert.Equal([8.5, -6.25, 3.25, 1.5, 0.4, 0.75, 0.2, 1, 3], entity.Geometry!);
        Assert.Equal(new DwgPoint3D(0, 1, 0), entity.TextExtrusion);
        Assert.Equal(new DwgTextPlacement(new(1.25, 2.5, 3.25), new(8.5, -6.25, 3.25), -0.5, 2), entity.TextPlacement);
        Assert.Equal(0x22ul, entity.LayerHandle);
        Assert.Equal(FirstOwnReference, entity.TextStyleHandle);
        if (typeCode != 1)
        {
            var attribute = Assert.IsType<DwgAttribData>(entity.Attrib);
            Assert.Equal("LABEL", attribute.Tag);
            Assert.Equal(4, attribute.Flags);
            Assert.Equal(typeCode == 3 ? "Label prompt" : null, attribute.Prompt);
        }
        Assert.Throws<DwgException>(() => Decode(Write(layout with { ObjectSizeBits = (uint)(record.DataEndBit - 1) }), out _));
        Assert.Throws<DwgException>(() => Decode(Write(layout with { ObjectSizeBits = (uint)(record.DataEndBit + 1) }), out _));
    }

    [Theory]
    [InlineData(R13, 1, "invalid layer")]
    [InlineData(R14, 2, "invalid layer")]
    [InlineData(R13, 3, "invalid style")]
    [InlineData(R14, 1, "invalid style")]
    [InlineData(R13, 2, "missing layer")]
    [InlineData(R14, 3, "missing style")]
    [InlineData(R13, 1, "stored nulls")]
    [InlineData(R14, 3, "stored nulls")]
    public void LegacyText_DistinguishesInvalidAndUnreadReferencesFromStoredNulls(int year, byte typeCode, string scenario)
    {
        var layout = new Layout(year) { TypeCode = typeCode, WriteBody = w => WriteTextBody(w, typeCode) };
        layout = scenario switch
        {
            "invalid layer" => layout with { LayerReference = (7, 0x22) },
            "invalid style" => layout with { OwnReference = (7, FirstOwnReference) },
            "missing layer" => layout with { LayerReference = null, OwnReference = null },
            "missing style" => layout with { OwnReference = null },
            "stored nulls" => layout with { LayerReference = (5, 0), OwnReference = (5, 0) },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        byte[] payload = Write(layout).Payload;
        byte[] frame = [(byte)payload.Length, 0, .. payload];
        var builder = new FlatDrawingBuilder(year == R13 ? "AC1012" : "AC1014", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.Map.Add((EntityHandle, builder.Position));
        builder.AddBytes(frame);
        builder.AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, frame)));
        builder.AddMap();
        byte[] file = builder.Build();
        var options = new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true };
        var doc = Open();
        var text = Assert.Single(doc.Entities);
        Assert.Equal("Legacy label", text.Text);
        Assert.Equal(scenario is "invalid style" or "missing style" ? 0x22ul : (ulong?)null, text.LayerHandle);
        Assert.Equal(scenario == "invalid layer" ? FirstOwnReference : (ulong?)null, text.TextStyleHandle);

        Assert.StartsWith("R13-R14 entity decoding is incomplete:", doc.Diagnostics[^1], StringComparison.Ordinal);
        options.Strict = true;
        string strictMessage = Assert.Throws<DwgException>(() => Open()).Message;
        if (scenario == "stored nulls")
        {
            Assert.Single(doc.Diagnostics);
            Assert.Contains("R13-R14 entity decoding is incomplete:", strictMessage, StringComparison.Ordinal);
        }
        else
        {
            string[] references = scenario switch
            {
                "missing layer" => ["layer reference", "text-style reference"],
                "invalid layer" => ["layer reference"],
                _ => ["text-style reference"],
            };
            Assert.Equal(references.Length + 1, doc.Diagnostics.Count);
            Assert.Contains(references[0], strictMessage, StringComparison.Ordinal);
            for (int i = 0; i < references.Length; i++)
            {
                string message = doc.Diagnostics[i];
                Assert.Contains($"{EntityHandle:X}", message, StringComparison.Ordinal);
                Assert.Contains(references[i], message, StringComparison.Ordinal);
            }
        }

        DwgDocument Open() => DwgDocument.Open(new MemoryStream(file), "synthetic.dwg", options);
    }

    private static void WriteTextBody(RecordBitWriter writer, byte typeCode)
    {
        Packed(3.25); // elevation
        foreach (double coordinate in new[] { 1.25, 2.5, 8.5, -6.25 })
            writer.WriteRawDouble(coordinate);
        foreach (double value in new[] { 0.0, 1, 0, -0.5, 0.2, 0.4, 1.5, 0.75 })
            Packed(value);
        String("Legacy label");
        writer.WritePackedShortRaw(2); // generation
        writer.WritePackedShortRaw(1); // center
        writer.WritePackedShortRaw(3); // top
        if (typeCode != 1)
        {
            String("LABEL");
            writer.WritePackedShortRaw(6); // field length
            writer.WriteRawByte(4); // flags
            if (typeCode == 3) String("Label prompt");
        }

        void Packed(double value)
        {
            writer.WriteTwoBits(0);
            writer.WriteRawDouble(value);
        }

        void String(string value)
        {
            writer.WritePackedShortRaw((ushort)value.Length);
            foreach (char character in value) writer.WriteRawByte((byte)character);
        }
    }

    private static DwgEntity Decode(Record record, out bool ownerReadFailed)
    {
        var info = RecordHandleTests.Info(record.Payload, record.Layout.TypeCode);
        return Assert.IsType<DwgEntity>(
            EntityDecoder.Decode(info, record.Payload, record.Layout.Year, out _, out ownerReadFailed));
    }

    private static Record Write(Layout layout)
    {
        bool isR2000 = layout.Year == R2000;
        var w = new RecordBitWriter();
        int objectSizeBit = 0;
        w.WriteTwoBits(1); // object type: 8-bit form
        w.WriteRawByte(layout.TypeCode);
        if (isR2000)
        {
            objectSizeBit = w.BitsUsed;
            w.WriteRawUInt32(0);
        }

        w.WriteHandle(0, 1, EntityHandle);
        w.WriteTwoBits(1); // extended data: one byte for application 0x09
        w.WriteRawByte(1);
        w.WriteHandle(5, 1, 0x09);
        w.WriteRawByte(0xFF);
        w.WriteTwoBits(2); // end of extended data
        w.WriteBit(true); // graphics of three bytes
        w.WriteRawUInt32(3);
        w.WriteBits(0xFFFFFF, 24);
        if (!isR2000)
        {
            objectSizeBit = w.BitsUsed;
            w.WriteRawUInt32(0);
        }

        w.WriteTwoBits(0); // entity mode: an owner reference is stored
        w.WriteTwoBits(1); // two reactors
        w.WriteRawByte(2);
        if (!isR2000)
        {
            w.WriteBit(layout.Linetype == 0); // linetype BYLAYER
        }

        w.WriteBit(!layout.HasLinks);
        w.WritePackedShortRaw(layout.Color);
        w.WriteTwoBits(0); // linetype scale
        w.WriteRawDouble(2.5);
        if (isR2000)
        {
            w.WriteTwoBits(layout.Linetype);
            w.WriteTwoBits(3); // a plot style reference is stored
        }

        w.WriteTwoBits(1); // invisible
        w.WriteRawByte(1);
        if (isR2000)
        {
            w.WriteRawByte(9); // lineweight index of 0.35 mm
        }

        int commonEndBit = w.BitsUsed;
        layout.WriteBody?.Invoke(w);
        for (int i = 0; i < layout.BodyBits; i++)
        {
            w.WriteBit(true);
        }

        int dataEndBit = w.BitsUsed;
        w.WriteHandle(4, 1, 0x20); // owner
        w.WriteHandle(4, 1, 0x30); // reactors
        w.WriteHandle(4, 1, 0x31);
        w.WriteHandle(3, (byte)(layout.Dictionary == 0 ? 0 : 1), layout.Dictionary);
        if (isR2000)
        {
            WriteLinks();
        }

        if (layout.LayerReference is { } layer)
        {
            w.WriteHandle(layer.Code, (byte)(layer.Target == 0 ? 0 : 1), layer.Target);
        }
        if (layout.Linetype == 3)
        {
            w.WriteHandle(5, 1, 0x33);
        }

        if (isR2000)
        {
            w.WriteHandle(5, 1, 0x34); // plot style
        }
        else
        {
            WriteLinks();
        }

        if (layout.OwnReference is { } own)
        {
            w.WriteHandle(own.Code, (byte)(own.Target == 0 ? 0 : 1), own.Target);
        }
        w.PatchRawUInt32(objectSizeBit, layout.ObjectSizeBits ?? (uint)dataEndBit);
        return new Record(layout, w.ToArray(), commonEndBit, dataEndBit);

        void WriteLinks()
        {
            if (layout.HasLinks)
            {
                w.WriteHandle(8, 0); // previous: the handle before this one
                w.WriteHandle(4, 1, 0x5A); // next
            }
        }
    }

    private sealed record Layout(int Year)
    {
        public byte TypeCode { get; init; } = SeqEnd;

        public bool HasLinks { get; init; }

        /// <summary>The R2000 flags; R13 and R14 store only whether they are 0 (BYLAYER).</summary>
        public uint Linetype { get; init; }

        public ushort Color { get; init; } = 5;

        public ulong Dictionary { get; init; } = 0x32;
        public (byte Code, ulong Target)? LayerReference { get; init; } = (5, 0x22);
        public (byte Code, ulong Target)? OwnReference { get; init; } = (5, FirstOwnReference);

        public int BodyBits { get; init; }
        public Action<RecordBitWriter>? WriteBody { get; init; }

        /// <summary>Stored object size; null for the correct one.</summary>
        public uint? ObjectSizeBits { get; init; }
    }

    private sealed record Record(Layout Layout, byte[] Payload, int CommonEndBit, int DataEndBit);
}
