using DwgIO.Cli;
using DwgIO.Dxf;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using System.Xml.Linq;
using System.Text.Json;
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

    public static TheoryData<int, string> LegacyReferenceKindSlots
    {
        get
        {
            var data = new TheoryData<int, string>();
            foreach (int year in (int[])[R13, R14])
            {
                foreach (string slot in (string[])["owner", "reactor", "dictionary", "layer"])
                    data.Add(year, slot);
            }

            return data;
        }
    }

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
    [InlineData(R13, 0x1F)]
    [InlineData(R13, 0x20)]
    [InlineData(R14, 0x1F)]
    [InlineData(R14, 0x20)]
    public void LegacySolidAndTrace_ReadExplicitThicknessAndExtrusion(int year, byte type)
    {
        var layout = new Layout(year) { TypeCode = type, Linetype = 0, WriteBody = writer =>
        {
            WritePackedValues(writer, [-0.5, 3.25]);
            foreach (double value in new[] { 1.25, -2.5, 1.25, 4.5, 6.5, -2.5, 6.5, 4.5 })
                writer.WriteRawDouble(value);
            WritePackedValues(writer, [0, 1, 0]);
        } };
        var record = Write(layout);
        var info = RecordHandleTests.Info(record.Payload, type);
        var entity = Decode(record, out bool ownerFailed);

        Assert.False(ownerFailed);
        Assert.Equal(DwgEntityKind.Solid, entity.Kind);
        Assert.Equal([1.25, -2.5, 3.25, 1.25, 4.5, 3.25, 6.5, -2.5, 3.25, 6.5, 4.5, 3.25], entity.Geometry!);
        Assert.Equal(-0.5, entity.SolidThickness);
        Assert.Equal(new DwgPoint3D(0, 1, 0), entity.SolidExtrusion);
        Assert.Equal(0x22ul, entity.LayerHandle);
        Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, record.Payload, year));

        var truncated = Write(layout with { ObjectSizeBits = (uint)(record.DataEndBit - 1) });
        Assert.Throws<DwgException>(() => Decode(truncated, out _));
        var overstated = Write(layout with { ObjectSizeBits = (uint)(record.DataEndBit + 8) });
        var unverified = Decode(overstated, out bool unverifiedOwner);
        Assert.Equal(entity.Geometry, unverified.Geometry);
        Assert.True(unverifiedOwner);
        Assert.True(unverified.LayerUnread);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
            RecordHandleTests.Info(overstated.Payload, type), overstated.Payload, year));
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
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, overstated.Payload, year));
    }

    [Theory]
    [InlineData(R13, 0x11, DwgEntityKind.Arc)]
    [InlineData(R14, 0x11, DwgEntityKind.Arc)]
    [InlineData(R13, 0x12, DwgEntityKind.Circle)]
    [InlineData(R14, 0x12, DwgEntityKind.Circle)]
    [InlineData(R13, 0x1B, DwgEntityKind.Point)]
    [InlineData(R14, 0x1B, DwgEntityKind.Point)]
    public void LegacyCircularGeometryAndPoint_ReadExplicitPackedFields(int year, byte type, DwgEntityKind kind)
    {
        var record = Write(new Layout(year) { TypeCode = type, Linetype = 0, WriteBody = writer =>
        {
            double[] values = type switch
            {
                0x11 => [2.25, -3.5, 4, 1.75, -0.125, 0, 1, 0, 0.25, 2.75],
                0x12 => [2.25, -3.5, 4, 1.75, -0.125, 0, 1, 0],
                _ => [2.25, -3.5, 4, -0.125, 0, 1, 0, 0.5]
            };
            foreach (double value in values)
            {
                if (value == 0) writer.WriteTwoBits(2);
                else if (value == 1) writer.WriteTwoBits(1);
                else { writer.WriteTwoBits(0); writer.WriteRawDouble(value); }
            }
        } });
        var entity = Decode(record, out bool ownerFailed);
        Assert.False(ownerFailed);
        Assert.Equal(kind, entity.Kind);
        double[] expected = type switch
        {
            0x11 => [2.25, -3.5, 4, 1.75, 0.25, 2.75],
            0x12 => [2.25, -3.5, 4, 1.75],
            _ => [2.25, -3.5, 4]
        };
        Assert.Equal(expected, entity.Geometry!);
        Assert.Equal(0x20ul, entity.OwnerHandle);
        Assert.Equal(0x22ul, entity.LayerHandle);
        Assert.Equal(-0.125, type == 0x1B ? entity.LinePointThickness : entity.CircularThickness);
        Assert.Equal(new DwgPoint3D(0, 1, 0), type == 0x1B ? entity.LinePointExtrusion : entity.CircularExtrusion);
        if (type == 0x1B) Assert.Equal(0.5, entity.PointRotation);
        var shortRecord = Write(record.Layout with { ObjectSizeBits = (uint)(record.DataEndBit - 1) });
        Assert.Throws<DwgException>(() => Decode(shortRecord, out _));
        var longRecord = Write(record.Layout with { ObjectSizeBits = (uint)(record.DataEndBit + 8) });
        var messages = new List<string>();
        var info = RecordHandleTests.Info(longRecord.Payload, longRecord.Layout.TypeCode);
        var partial = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, longRecord.Payload, year, out _, out ownerFailed, report: messages.Add));
        Assert.Equal(expected, partial.Geometry!);
        Assert.True(ownerFailed);
        Assert.Null(partial.OwnerHandle);
        Assert.Contains(messages, message => message.Contains("body ends at bit", StringComparison.Ordinal));
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, longRecord.Payload, year));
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
            "invalid layer" => layout with { LayerCode = 7 },
            "invalid style" => layout with { OwnReference = (7, FirstOwnReference) },
            "missing layer" => layout with { EndsBeforeLayer = true },
            "missing style" => layout with { OwnReference = null },
            "stored nulls" => layout with { LayerCounter = 0, LayerTarget = 0, OwnReference = (5, 0) },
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
        Assert.Equal(scenario is "invalid layer" or "missing layer", text.LayerUnread);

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

    [Fact]
    public void PublicR14Circle_MatchesIndependentReader()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(DwgFixtureTests.R14Drawing),
            new DwgReaderOptions { VerifyChecksums = true });
        var entity = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Circle);
        Assert.Equal(0x4Dul, entity.Handle);
        Assert.Equal([0, 0, 0, 2], entity.Geometry!);
        Assert.Equal(0, entity.CircularThickness);
        Assert.Null(entity.CircularExtrusion);
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyLine_SizeBeyondTheRecordIsUndecodable(int year)
    {
        var exact = WriteLegacyLine(year);
        var beyond = WriteLegacyLine(year, (uint)(exact.Payload.Length * 8 + 1));
        var info = RecordHandleTests.Info(beyond.Payload, beyond.Layout.TypeCode);

        // With no body boundary, the payload cannot bound the fixed fields: the record is rejected, not read as geometry.
        Assert.Throws<DwgException>(() => EntityDecoder.Decode(info, beyond.Payload, year, out _, out _));
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, beyond.Payload, year));
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyArc_TruncatedAndIntactBodiesWithTheSameOversizedSizeAreBothUndecodable(int year)
    {
        var intact = WriteLegacyArc(year, truncated: false);
        uint oversized = (uint)(intact.Payload.Length * 8 + 1);

        // The truncated body has no end angle, so its fixed fields end where the handle stream starts.
        foreach (bool truncated in new[] { false, true })
        {
            var record = WriteLegacyArc(year, truncated, oversized);
            var info = RecordHandleTests.Info(record.Payload, record.Layout.TypeCode);
            Assert.Throws<DwgException>(() => EntityDecoder.Decode(info, record.Payload, year, out _, out _));
        }

        // Control: the intact body with its exact size keeps its geometry and its layer.
        var control = Decode(intact, out _);
        Assert.Equal(DwgEntityKind.Arc, control.Kind);
        Assert.Equal([2.25, -3.5, 4, 1.75, 0.25, 2.75], control.Geometry!);
        Assert.False(control.LayerUnread);
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyCircle_LayerReferenceNotReadOrInvalidIsUnreadAndNotWrittenOnLayerZero(int year)
    {
        var layers = new[] { new DwgLayerInfo { Handle = 0x22, Name = "Off" } };
        var valid = Decode(WriteLegacyCircle(year, layerCode: 5), out _);
        var invalid = Decode(WriteLegacyCircle(year, layerCode: 7), out _);
        var storedNull = Decode(WriteLegacyCircle(year, layerCode: 5, layerTarget: 0, layerCounter: 0), out _);

        Assert.Equal(0x22ul, valid.LayerHandle);
        Assert.False(valid.LayerUnread);

        // An unassigned reference code does not name a layer: the geometry is kept, the layer is unread.
        Assert.Equal([2.25, -3.5, 4, 1.75], invalid.Geometry!);
        Assert.Null(invalid.LayerHandle);
        Assert.True(invalid.LayerUnread);

        // A stored null is the default layer, not an unread reference.
        Assert.Null(storedNull.LayerHandle);
        Assert.False(storedNull.LayerUnread);

        // A handle stream that ends before the layer reference leaves the layer unread too.
        var ended = WriteLegacyCircle(year, layerCode: 5, endsBeforeLayer: true);
        var messages = new List<string>();
        var notReached = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            RecordHandleTests.Info(ended.Payload, ended.Layout.TypeCode), ended.Payload, year, out _, out _,
            report: messages.Add));
        var common = Assert.IsType<EntityHandles>(notReached.CommonHandles);
        Assert.NotNull(common.ExtensionDictionary);
        Assert.Null(common.Layer);
        Assert.Equal([2.25, -3.5, 4, 1.75], notReached.Geometry!);
        Assert.Null(notReached.LayerHandle);
        Assert.True(notReached.LayerUnread);
        Assert.Contains(messages, message => message.Contains("layer reference was not read", StringComparison.Ordinal));

        var validDrawing = DxfDrawingExportTests.Drawing([valid], layers: layers);
        var nullDrawing = DxfDrawingExportTests.Drawing([storedNull], layers: layers);

        // Write path: the control and the stored null are written; an unread reference is omitted as invalid.
        var controlCount = DwgDxfExporter.Write(validDrawing, Stream.Null);
        Assert.Equal((1, 0), (controlCount.Written, controlCount.Invalid));
        var nullCount = DwgDxfExporter.Write(nullDrawing, Stream.Null);
        Assert.Equal((1, 0), (nullCount.Written, nullCount.Invalid));

        // Drawing path: the same counts, and an unread copy is listed as skipped with its reason.
        using (var stream = new MemoryStream())
        {
            Assert.Equal(1, DwgDxfExporter.WriteDrawing(validDrawing, stream).Written);
        }
        using (var stream = new MemoryStream())
        {
            Assert.Equal(1, DwgDxfExporter.WriteDrawing(nullDrawing, stream).Written);
        }
        foreach (var unread in new[] { invalid, notReached })
        {
            var drawing = DxfDrawingExportTests.Drawing([unread], layers: layers);
            var count = DwgDxfExporter.Write(drawing, Stream.Null);
            Assert.Equal((0, 1), (count.Written, count.Invalid));

            using var stream = new MemoryStream();
            var result = DwgDxfExporter.WriteDrawing(drawing, stream);
            Assert.Equal(0, result.Written);
            var skipped = Assert.Single(result.Skipped);
            Assert.Equal((unread.Handle, DwgDxfSkipReason.DecodingFailed), (skipped.Handle, skipped.Reason));
        }
    }

    [Theory]
    [InlineData(R13, 0x22, "Off")]
    [InlineData(R13, 0x23, null)]
    [InlineData(R13, 0, "0")]
    [InlineData(R14, 0x22, "Off")]
    [InlineData(R14, 0x23, null)]
    [InlineData(R14, 0, "0")]
    public void LegacyCircle_DxfSkipsOnlyUnresolvedLayerTargets(int year, int target, string? expectedLayer)
    {
        using var input = new MemoryStream(BuildLegacyCircleDrawing(year, (ulong)target));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        Assert.Equal("Off", Assert.Single(drawing.Layers).Name);
        var circle = Assert.Single(drawing.Entities);
        Assert.Equal(DwgEntityKind.Circle, circle.Kind);
        Assert.False(circle.LayerUnread);
        Assert.Equal(target == 0 ? (ulong?)null : (ulong)target, circle.LayerHandle);

        using var partial = new MemoryStream();
        var partialResult = DwgDxfExporter.Write(drawing, partial);
        Assert.Equal(expectedLayer is null ? (0, 1) : (1, 0), (partialResult.Written, partialResult.Invalid));
        CheckOutput(partial);

        using var whole = new MemoryStream();
        var wholeResult = DwgDxfExporter.WriteDrawing(drawing, whole);
        if (expectedLayer is null)
        {
            Assert.Equal(0, wholeResult.Written);
            var skipped = Assert.Single(wholeResult.Skipped);
            Assert.Equal((circle.Handle, DwgDxfSkipReason.MissingReference), (skipped.Handle, skipped.Reason));
        }
        else
        {
            Assert.Equal(1, wholeResult.Written);
            Assert.Empty(wholeResult.Skipped);
        }
        CheckOutput(whole);

        void CheckOutput(MemoryStream output)
        {
            output.Position = 0;
            var dxf = DxfReader.Read(output);
            var offLayer = Assert.Single(dxf.Records("LAYER"), record => record.Name == "Off");
            Assert.Equal(-12, offLayer.Int(62));
            if (expectedLayer is null)
            {
                Assert.Empty(dxf.Entities);
                return;
            }
            var written = Assert.Single(dxf.ModelSpace);
            Assert.Equal("CIRCLE", written.Type);
            Assert.Equal(expectedLayer, written.Layer);
            Assert.Equal(1.75, written.Double(40));
        }
    }

    [Theory]
    [InlineData(R13, 0x1F, 0x22, "Off")]
    [InlineData(R13, 0x1F, 0x23, null)]
    [InlineData(R13, 0x1F, 0, "0")]
    [InlineData(R13, 0x20, 0x22, "Off")]
    [InlineData(R13, 0x20, 0x23, null)]
    [InlineData(R13, 0x20, 0, "0")]
    [InlineData(R14, 0x1F, 0x22, "Off")]
    [InlineData(R14, 0x1F, 0x23, null)]
    [InlineData(R14, 0x1F, 0, "0")]
    [InlineData(R14, 0x20, 0x22, "Off")]
    [InlineData(R14, 0x20, 0x23, null)]
    [InlineData(R14, 0x20, 0, "0")]
    public void LegacySolidOrTrace_DxfSkipsOnlyUnresolvedLayerTargets(int year, byte type, int target, string? expectedLayer)
    {
        using var input = new MemoryStream(BuildLegacySolidDrawing(year, type, (ulong)target));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        Assert.Equal("Off", Assert.Single(drawing.Layers).Name);
        var solid = Assert.Single(drawing.Entities);
        Assert.Equal(DwgEntityKind.Solid, solid.Kind);
        Assert.Equal(type == 0x20 ? "TRACE" : "SOLID", solid.TypeName);
        Assert.False(solid.LayerUnread);
        Assert.Equal(target == 0 ? (ulong?)null : (ulong)target, solid.LayerHandle);

        using var partial = new MemoryStream();
        var partialResult = DwgDxfExporter.Write(drawing, partial);
        Assert.Equal(expectedLayer is null ? (0, 1) : (1, 0), (partialResult.Written, partialResult.Invalid));
        CheckOutput(partial);

        using var whole = new MemoryStream();
        var wholeResult = DwgDxfExporter.WriteDrawing(drawing, whole);
        if (expectedLayer is null)
        {
            Assert.Equal(0, wholeResult.Written);
            var skipped = Assert.Single(wholeResult.Skipped);
            Assert.Equal((solid.Handle, DwgDxfSkipReason.MissingReference), (skipped.Handle, skipped.Reason));
        }
        else
        {
            Assert.Equal(1, wholeResult.Written);
            Assert.Empty(wholeResult.Skipped);
        }
        CheckOutput(whole);

        void CheckOutput(MemoryStream output)
        {
            output.Position = 0;
            var dxf = DxfReader.Read(output);
            var offLayer = Assert.Single(dxf.Records("LAYER"), record => record.Name == "Off");
            Assert.Equal(-12, offLayer.Int(62));
            if (expectedLayer is null)
            {
                Assert.Empty(dxf.Entities);
                return;
            }
            var written = Assert.Single(dxf.ModelSpace);
            Assert.Equal(type == 0x20 ? "TRACE" : "SOLID", written.Type);
            Assert.Equal(expectedLayer, written.Layer);
            Assert.Equal(1.25, written.Double(10));
            Assert.Equal(-2.5, written.Double(20));
            Assert.Equal(3.25, written.Double(30));
        }
    }

    [Theory]
    [InlineData(R13, 0x1F)]
    [InlineData(R13, 0x20)]
    [InlineData(R14, 0x1F)]
    [InlineData(R14, 0x20)]
    public void LegacySolid_StaleBodySizeTruncationLeavesLayerUnknown(int year, byte type)
    {
        var layers = new[] { new DwgLayerInfo { Handle = 0x22, Name = "Off" } };
        var offLayout = LegacySolidLayout(year, type, layerTarget: 0x22, layerCounter: 1);
        var intactRecord = Write(offLayout);
        var intact = Decode(intactRecord, out bool intactOwnerFailed);
        Assert.False(intactOwnerFailed);
        Assert.Equal(DwgEntityKind.Solid, intact.Kind);
        Assert.Equal(-0.123456, intact.SolidThickness);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), intact.SolidExtrusion);
        Assert.False(intact.LayerUnread);
        Assert.Equal(0x22ul, intact.LayerHandle);

        var nullLayerRecord = Write(offLayout with { LayerTarget = 0, LayerCounter = 0 });
        var nullLayer = Decode(nullLayerRecord, out _);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), nullLayer.SolidExtrusion);
        Assert.False(nullLayer.LayerUnread);
        Assert.Null(nullLayer.LayerHandle);

        // Removing the last byte of the raw extrusion Z leaves the stored body size pointing one byte into
        // the handle stream, so the first handle completes Z and the common references shift by one byte.
        var damagedRecord = Write(offLayout with
        {
            ObjectSizeBits = (uint)intactRecord.DataEndBit,
            WriteBody = writer => WriteLegacySolidBody(writer, truncateNormalZ: true),
        });
        var messages = new List<string>();
        var damaged = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            RecordHandleTests.Info(damagedRecord.Payload, type), damagedRecord.Payload, year,
            out _, out _, report: messages.Add));
        Assert.True(damaged.LayerUnread);
        Assert.Null(damaged.LayerHandle);
        Assert.Contains(messages, message => message.Contains("layer", StringComparison.OrdinalIgnoreCase));

        var intactDrawing = DxfDrawingExportTests.Drawing([intact], layers: layers);
        Assert.Equal((1, 0), Written(DwgDxfExporter.Write(intactDrawing, Stream.Null)));
        using (var stream = new MemoryStream())
        {
            Assert.Equal(1, DwgDxfExporter.WriteDrawing(intactDrawing, stream).Written);
        }
        var nullLayerDrawing = DxfDrawingExportTests.Drawing([nullLayer], layers: layers);
        Assert.Equal((1, 0), Written(DwgDxfExporter.Write(nullLayerDrawing, Stream.Null)));
        using (var stream = new MemoryStream())
        {
            Assert.Equal(1, DwgDxfExporter.WriteDrawing(nullLayerDrawing, stream).Written);
        }

        var damagedDrawing = DxfDrawingExportTests.Drawing([damaged], layers: layers);
        Assert.Equal((0, 1), Written(DwgDxfExporter.Write(damagedDrawing, Stream.Null)));
        using (var stream = new MemoryStream())
        {
            var result = DwgDxfExporter.WriteDrawing(damagedDrawing, stream);
            Assert.Equal(0, result.Written);
            var skipped = Assert.Single(result.Skipped);
            Assert.Equal((damaged.Handle, DwgDxfSkipReason.DecodingFailed), (skipped.Handle, skipped.Reason));
        }

        using var input = new MemoryStream(BuildLegacyDrawing(year, damagedRecord));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var opened = Assert.Single(drawing.Entities);
        Assert.True(opened.LayerUnread);
        Assert.Contains(drawing.Diagnostics, message => message.Contains("layer", StringComparison.OrdinalIgnoreCase));

        static (int Written, int Invalid) Written(DwgDxfExportResult result) => (result.Written, result.Invalid);
    }

    private static Layout LegacySolidLayout(int year, byte typeCode, ulong layerTarget, byte layerCounter) => new(year)
    {
        TypeCode = typeCode,
        Linetype = 0,
        EntityMode = 2,
        ReactorCount = 0,
        Dictionary = 0,
        HasLinks = true,
        NullLinks = true,
        LayerTarget = layerTarget,
        LayerCounter = layerCounter,
        OwnReference = null,
        WriteBody = writer => WriteLegacySolidBody(writer, truncateNormalZ: false),
    };

    private static void WriteLegacySolidBody(RecordBitWriter writer, bool truncateNormalZ)
    {
        WritePackedValues(writer, [-0.123456, 3.25]);
        foreach (double value in new[] { 1.25, -2.5, 1.25, 4.5, 6.5, -2.5, 6.5, 4.5 })
            writer.WriteRawDouble(value);
        WritePackedValues(writer, [0, 0.6]);
        writer.WriteTwoBits(0);
        byte[] z = BitConverter.GetBytes(0.8);
        for (int i = 0; i < (truncateNormalZ ? z.Length - 1 : z.Length); i++)
            writer.WriteRawByte(z[i]);
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyFace_ReadsPackedCornersAndExplicitInvisibleEdges(int year)
    {
        double[] corners = [1.25, -2.5, 3.25, 4.5, 0, 1, 5.25, 6.5, -7.5, 5.25, 6.5, -7.5];
        var layout = new Layout(year)
        {
            TypeCode = 0x1C, OwnReference = null, EntityMode = 0, HasLinks = true,
            WriteBody = w =>
            {
                WritePackedValues(w, corners);
                w.WritePackedShortRaw(5);
            },
        };
        var record = Write(layout);
        var info = RecordHandleTests.Info(record.Payload, layout.TypeCode);
        var entity = Decode(record, out bool ownerFailed);

        Assert.False(ownerFailed);
        Assert.Equal(corners, entity.Geometry);
        Assert.Equal(5, entity.FaceInvisibleEdges);
        Assert.Equal(0x22ul, entity.LayerHandle);
        Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, record.Payload, year));

        var truncated = Write(layout with { ObjectSizeBits = (uint)(record.DataEndBit - 1) });
        Assert.Throws<DwgException>(() => Decode(truncated, out _));
        var overstated = Write(layout with { ObjectSizeBits = (uint)(record.DataEndBit + 8) });
        var unverified = Decode(overstated, out _);
        Assert.Equal(corners, unverified.Geometry);
        Assert.True(unverified.LayerUnread);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
            RecordHandleTests.Info(overstated.Payload, layout.TypeCode), overstated.Payload, year));

        // Exact geometry, readable layer but truncated common handle sequence.
        var shortHandles = record.Payload[..^1];
        var shortInfo = RecordHandleTests.Info(shortHandles, layout.TypeCode);
        var errors = new List<string>();
        var incomplete = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            shortInfo, shortHandles, year, out _, out bool ownerUnknown, report: errors.Add));
        Assert.True(ownerUnknown);
        Assert.True(incomplete.LayerUnread);
        Assert.Null(incomplete.LayerHandle);
        Assert.Null(incomplete.OwnerHandle);
        Assert.Contains(errors, message => message.Contains("common handle references were not read completely", StringComparison.Ordinal));
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(shortInfo, shortHandles, year));
    }

    [Theory]
    [InlineData(R13, 0x22, "Off")]
    [InlineData(R13, 0x23, null)]
    [InlineData(R13, 0, "0")]
    [InlineData(R14, 0x22, "Off")]
    [InlineData(R14, 0x23, null)]
    [InlineData(R14, 0, "0")]
    public void LegacyFace_DxfSkipsOnlyUnresolvedLayerTargets(int year, int target, string? expectedLayer)
    {
        double[] corners = [1.25, 2.5, 3.25, 4.5, 2.5, 3.25, 4.5, 6.5, 3.25, 1.25, 6.5, 3.25];
        var record = Write(new Layout(year)
        {
            TypeCode = 0x1C, Linetype = 0, OwnReference = null, EntityMode = 2,
            LayerTarget = (ulong)target, LayerCounter = (byte)(target == 0 ? 0 : 1),
            WriteBody = w =>
            {
                WritePackedValues(w, corners);
                w.WritePackedShortRaw(5);
            },
        });
        using var input = new MemoryStream(BuildLegacyDrawing(year, record));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var face = Assert.Single(drawing.Entities);
        Assert.Equal(corners, face.Geometry);
        Assert.False(face.LayerUnread);

        using var partial = new MemoryStream();
        var partialResult = DwgDxfExporter.Write(drawing, partial);
        Assert.Equal(expectedLayer is null ? (0, 1) : (1, 0), (partialResult.Written, partialResult.Invalid));
        CheckOutput(partial);
        using var whole = new MemoryStream();
        var wholeResult = DwgDxfExporter.WriteDrawing(drawing, whole);
        if (expectedLayer is null)
        {
            Assert.Equal(0, wholeResult.Written);
            Assert.Equal(DwgDxfSkipReason.MissingReference, Assert.Single(wholeResult.Skipped).Reason);
        }
        else
        {
            Assert.Equal(1, wholeResult.Written);
            Assert.Empty(wholeResult.Skipped);
        }
        CheckOutput(whole);

        void CheckOutput(MemoryStream output)
        {
            output.Position = 0;
            var dxf = DxfReader.Read(output);
            Assert.Equal(-12, Assert.Single(dxf.Records("LAYER"), r => r.Name == "Off").Int(62));
            if (expectedLayer is null)
            {
                Assert.Empty(dxf.Entities);
                return;
            }

            var written = Assert.Single(dxf.ModelSpace);
            Assert.Equal("3DFACE", written.Type);
            Assert.Equal(expectedLayer, written.Layer);
            Assert.Equal(5, written.Int(70));
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal(corners[3 * i], written.Double(10 + i));
                Assert.Equal(corners[3 * i + 1], written.Double(20 + i));
                Assert.Equal(corners[3 * i + 2], written.Double(30 + i));
            }
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyFace_IncompleteCommonHandlesAreNotWritten(int year)
    {
        var record = Write(new Layout(year)
        {
            TypeCode = 0x1C, EntityMode = 2, HasLinks = true, OwnReference = null,
            WriteBody = w =>
            {
                WritePackedValues(w, [1.25, 2.5, 3.25, 4.5, 2.5, 3.25,
                    4.5, 6.5, 3.25, 1.25, 6.5, 3.25]);
                w.WritePackedShortRaw(5);
            },
        });
        var damaged = record with { Payload = record.Payload[..^1] };
        using var input = new MemoryStream(BuildLegacyDrawing(year, damaged));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var face = Assert.Single(drawing.Entities);
        Assert.Equal(DwgEntityKind.Face3d, face.Kind);
        Assert.True(face.LayerUnread);
        Assert.Null(face.LayerHandle);
        Assert.Contains(drawing.Diagnostics, message => message.Contains("common handle references were not read completely", StringComparison.Ordinal));

        var partial = DwgDxfExporter.Write(drawing, Stream.Null);
        Assert.Equal((0, 1), (partial.Written, partial.Invalid));
        var whole = DwgDxfExporter.WriteDrawing(drawing, Stream.Null);
        Assert.Equal(0, whole.Written);
        Assert.Equal(DwgDxfSkipReason.DecodingFailed, Assert.Single(whole.Skipped).Reason);
    }

    [Theory]
    [InlineData(R13, true)]
    [InlineData(R13, false)]
    [InlineData(R14, true)]
    [InlineData(R14, false)]
    public void LegacyFace_InvalidOrUnexpectedCommonReferenceDoesNotBecomeDefaultLayer(int year, bool invalidDictionary)
    {
        var layout = new Layout(year)
        {
            TypeCode = 0x1C, EntityMode = 2, Linetype = 0, ReactorCount = 0,
            Dictionary = 0, DictionaryCode = (byte)(invalidDictionary ? 7 : 3),
            LayerTarget = 0, LayerCounter = 0,
            OwnReference = invalidDictionary ? null : (5, 0x22),
            WriteBody = w =>
            {
                WritePackedValues(w, [1.25, 2.5, 3.25, 4.5, 2.5, 3.25,
                    4.5, 6.5, 3.25, 1.25, 6.5, 3.25]);
                w.WritePackedShortRaw(5);
            },
        };

        var invalid = Write(layout);
        var info = RecordHandleTests.Info(invalid.Payload, layout.TypeCode);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, invalid.Payload, year));
        var ownerRecord = Write(layout with { EntityMode = 0 });
        var ownerInfo = RecordHandleTests.Info(ownerRecord.Payload, layout.TypeCode);
        var decodedOwner = Decode(ownerRecord, out bool ownerUnknown);
        Assert.True(ownerUnknown);
        Assert.Null(decodedOwner.OwnerHandle);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(ownerInfo, ownerRecord.Payload, year));

        using var input = new MemoryStream(BuildLegacyDrawing(year, invalid));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var face = Assert.Single(drawing.Entities);
        Assert.True(face.LayerUnread);
        Assert.Null(face.LayerHandle);
        Assert.Contains(drawing.Diagnostics, message => message.Contains("3DFACE common handle references", StringComparison.Ordinal));
        var partial = DwgDxfExporter.Write(drawing, Stream.Null);
        Assert.Equal((0, 1), (partial.Written, partial.Invalid));
        var whole = DwgDxfExporter.WriteDrawing(drawing, Stream.Null);
        Assert.Equal(0, whole.Written);
        Assert.Equal(DwgDxfSkipReason.DecodingFailed, Assert.Single(whole.Skipped).Reason);

        var validNull = Write(layout with { DictionaryCode = 3, OwnReference = null });
        var validInfo = RecordHandleTests.Info(validNull.Payload, layout.TypeCode);
        Assert.Equal((2u, (ulong?)null), EntityDecoder.ReadOwner(validInfo, validNull.Payload, year));
        Assert.False(Decode(validNull, out _).LayerUnread);
    }

    [Theory]
    [MemberData(nameof(LegacyReferenceKindSlots))]
    public void LegacyFace_UnexpectedCommonReferenceKindLeavesOwnerAndLayerUnknown(int year, string slot)
    {
        double[] corners = [1.25, 2.5, 3.25, 4.5, 2.5, 3.25, 4.5, 6.5, 3.25, 1.25, 6.5, 3.25];
        Layout Build(bool wrong) => new(year)
        {
            TypeCode = 0x1C, EntityMode = 0, Linetype = 0, Invisible = false,
            ReactorCount = (uint)(slot == "reactor" ? 1 : 0),
            ReactorCode = (byte)(wrong && slot == "reactor" ? 5 : 4),
            OwnerCode = (byte)(wrong && slot == "owner" ? 5 : 4),
            Dictionary = 0x32,
            DictionaryCode = (byte)(wrong && slot == "dictionary" ? 5 : 3),
            LayerTarget = 0x22, LayerCounter = 1,
            LayerCode = (byte)(wrong && slot == "layer" ? 4 : 5),
            OwnReference = null,
            WriteBody = w =>
            {
                WritePackedValues(w, corners);
                w.WritePackedShortRaw(5);
            },
        };
        var validRecord = Write(Build(false));
        var valid = Decode(validRecord, out bool validOwnerFailed);
        Assert.False(validOwnerFailed);
        Assert.False(valid.LayerUnread);
        Assert.Equal(0x20ul, valid.OwnerHandle);
        Assert.Equal(0x22ul, valid.LayerHandle);
        Assert.Equal(corners, valid.Geometry);
        Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(
            RecordHandleTests.Info(validRecord.Payload, 0x1C), validRecord.Payload, year));

        var record = Write(Build(true));
        var info = RecordHandleTests.Info(record.Payload, 0x1C);
        var entity = Decode(record, out bool ownerFailed);
        Assert.True(ownerFailed);
        Assert.True(entity.LayerUnread);
        Assert.Null(entity.OwnerHandle);
        Assert.Null(entity.LayerHandle);
        Assert.Equal(corners, entity.Geometry);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, record.Payload, year));
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyFace_TruncatedCornerCannotBorrowEdgeMaskFromDictionary(int year)
    {
        var layout = new Layout(year)
        {
            TypeCode = 0x1C, EntityMode = 2, Linetype = 0, ReactorCount = 0,
            Dictionary = 0x31, LayerTarget = 0x40, OwnReference = null, Invisible = false,
            WriteBody = w => WriteFace(w, false),
        };
        var intact = Write(layout);
        var damaged = Write(layout with
        {
            ObjectSizeBits = (uint)intact.DataEndBit,
            WriteBody = w => WriteFace(w, true),
        });
        var info = RecordHandleTests.Info(damaged.Payload, layout.TypeCode);
        var unverified = Open(damaged);
        Assert.Empty(unverified.Entities);
        Assert.Contains(unverified.Diagnostics, message => message.Contains("3DFACE", StringComparison.Ordinal));
        Assert.Throws<DwgException>(() => Decode(damaged, out _));
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, damaged.Payload, year));
        Assert.Equal(0, DwgDxfExporter.Write(unverified, Stream.Null).Written);
        Assert.Equal(0, DwgDxfExporter.WriteDrawing(unverified, Stream.Null).Written);

        CheckControl(intact, 0x40, "Off");
        CheckControl(Write(layout with { LayerTarget = 0, LayerCounter = 0 }), null, "0");

        DwgDocument Open(Record record)
        {
            using var input = new MemoryStream(BuildLegacyDrawing(year, record, 0x40));
            return DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
        }

        void CheckControl(Record record, ulong? layer, string name)
        {
            var drawing = Open(record);
            var face = Assert.Single(drawing.Entities);
            Assert.Equal(layer, face.LayerHandle);
            Assert.Equal(3.25, face.Geometry![11]);
            Assert.Equal(5, face.FaceInvisibleEdges);
            Assert.False(face.LayerUnread);
            Assert.Equal((2u, (ulong?)null), EntityDecoder.ReadOwner(
                RecordHandleTests.Info(record.Payload, layout.TypeCode), record.Payload, year));
            using var partial = new MemoryStream();
            Assert.Equal(1, DwgDxfExporter.Write(drawing, partial).Written);
            using var whole = new MemoryStream();
            Assert.Equal(1, DwgDxfExporter.WriteDrawing(drawing, whole).Written);
            foreach (var output in new[] { partial, whole })
            {
                output.Position = 0;
                var written = Assert.Single(DxfReader.Read(output).ModelSpace);
                Assert.Equal(name, written.Layer);
                Assert.Equal(3.25, written.Double(33));
                Assert.Equal(5, written.Int(70));
            }
        }

        static void WriteFace(RecordBitWriter w, bool truncated)
        {
            WritePackedValues(w, [1.25, 2.5, 3.25, 4.5, 2.5, 3.25, 4.5, 6.5, 3.25, 1.25, 6.5]);
            w.WriteTwoBits(0);
            byte[] z = BitConverter.GetBytes(3.25);
            for (int i = 0; i < (truncated ? 7 : 8); i++) w.WriteRawByte(z[i]);
            w.WriteTwoBits(1);
            w.WriteRawByte(5);
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyFace_UnverifiedLayerDoesNotBecomeVisibleInSvgOrHtml(int year)
    {
        var layout = new Layout(year)
        {
            TypeCode = 0x1C, EntityMode = 2, Linetype = 0, ReactorCount = 0,
            Dictionary = 0, HasLinks = true, NullLinks = true, OwnReference = null, Invisible = false,
            WriteBody = w =>
            {
                WritePackedValues(w, [1.25, 2.5, 3.25, 4.5, 2.5, 3.25,
                    4.5, 6.5, 3.25, 1.25, 6.5, 3.25]);
                w.WritePackedShortRaw(5);
            },
        };

        Check(Write(layout with { ExtraLegacyLinetype = true }), true, false, null);
        Check(Write(layout), false, false, 0x22);
        Check(Write(layout with { LayerTarget = 0x71, LayerCounter = 1 }), false, false, 0x71);
        Check(Write(layout with { LayerTarget = 0, LayerCounter = 0 }), false, true, null);

        var unassigned = Write(layout with { EntityMode = 0, ExtraLegacyLinetype = true });
        Check(unassigned, true, false, null);
        Check(unassigned, true, false, null, unrelatedBlock: true);

        void Check(Record record, bool unread, bool visible, ulong? layerHandle, bool unrelatedBlock = false)
        {
            using var input = new MemoryStream(BuildLegacyDrawing(year, record, addObjects: unrelatedBlock
                ? builder => AddLegacyBlockRecord(builder, year, 0x60, "Unrelated", 0x62, 0, 0, 0x63, default)
                : null));
            var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
            var face = Assert.Single(drawing.Entities, e => e.Kind == DwgEntityKind.Face3d);
            Assert.Equal(unrelatedBlock ? 1 : 0, drawing.Blocks.Count);
            Assert.Equal(record.Layout.EntityMode == 0 ? DwgSpace.Unknown : DwgSpace.Model, face.Space);
            Assert.Equal(unread, face.LayerUnread);
            Assert.Equal(layerHandle, face.LayerHandle);
            Assert.Equal(layerHandle == 0x22, face.Layer is not null);
            Assert.Equal(3.25, face.Geometry![11]);
            Assert.False(face.IsInvisible);
            using var svg = new MemoryStream();
            var warnings = new List<string>();
            DwgSvgExporter.Write(drawing, svg, new DwgSvgOptions { ReportDiagnostic = warnings.Add });
            svg.Position = 0;
            XNamespace ns = "http://www.w3.org/2000/svg";
            Assert.Equal(visible, XDocument.Load(svg).Descendants(ns + "path").Any());
            if (face.IsModelSpace && (unread || layerHandle == 0x71))
                Assert.Contains(warnings, message => message.Contains("layer", StringComparison.Ordinal));

            // Data exports may deliberately include geometry on hidden or unverified layers. A visibility-filtered
            // scene and either HTML mode must not interpret an unknown layer as the stored default layer.
            var options = new DwgSceneOptions { ModelKey = "legacy face", HideInvisibleLayers = false };
            var data = DwgSceneReader.Read(drawing, options);
            Assert.Equal(face.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture),
                Assert.Single(data.Document.Elements).SourceId);
            Assert.Single(data.Document.Instances);
            Assert.Contains(Assert.Single(data.Document.Geometries).Vertices,
                v => (v.X, v.Y, v.Z) == (1.25, 2.5, 3.25));

            if (face.Space == DwgSpace.Unknown)
            {
                options.IncludePaperSpace = false;
                Assert.Empty(DwgSceneReader.Read(drawing, options).Document.Elements);
                options.IncludePaperSpace = true;
            }

            options.HideInvisibleLayers = true;
            var filtered = DwgSceneReader.Read(drawing, options);
            Assert.Equal(visible ? 1 : 0, filtered.Document.Elements.Count);
            Assert.Equal(visible ? 1 : 0, filtered.Document.Instances.Count);

            var folder = Directory.CreateTempSubdirectory("dwgio-legacy-face-");
            try
            {
                string source = Path.Combine(folder.FullName, "face.dwg");
                File.WriteAllBytes(source, input.ToArray());
                foreach (string mode in new[] { "2d", "3d" })
                {
                    string html = Path.Combine(folder.FullName, mode + ".html");
                    using var error = new StringWriter();
                    Assert.True(Program.Run([source, html, "--mode", mode], TextWriter.Null, error) == DwgExitCodes.Ok,
                        error.ToString());
                    string content = File.ReadAllText(html);
                    const string marker = "id=\"ioviewer-meta\"";
                    int start = content.IndexOf('>', content.IndexOf(marker, StringComparison.Ordinal)) + 1;
                    int end = content.IndexOf("</script>", start, StringComparison.Ordinal);
                    using var payload = JsonDocument.Parse(content[start..end]);
                    Assert.Equal(visible ? 1 : 0, payload.RootElement.GetProperty("elements").GetArrayLength());
                    Assert.Equal(visible ? 1 : 0, payload.RootElement.GetProperty("instances").GetProperty("count").GetInt32());
                }
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyPolyline_ReadsExplicitThicknessElevationNormalAndSequence(int year)
    {
        var record = Write(LegacyPolylineLayout(year));
        var header = Decode(record, out bool ownerUnknown);
        Assert.False(ownerUnknown);
        Assert.Equal([1d, 3.25], header.Geometry!);
        Assert.Equal(new DwgPoint2D(.25, .75), header.PolylineDefaultWidths);
        Assert.Equal(-2.5, header.PolylineThickness);
        Assert.Equal(new DwgPoint3D(0, .6, .8), header.PolylineExtrusion);
        Assert.Equal(129u, header.Polyline2dFlags);
        Assert.Equal(0u, header.Polyline2dCurveType);
        Assert.Equal(0x20ul, header.OwnerHandle);
        Assert.Equal(0x22ul, header.LayerHandle);
        Assert.Equal(new StoredSequence(0x40, 0x44), header.StoredSequence);
        Assert.Equal(0x45ul, header.SeqEndHandle);
        var info = RecordHandleTests.Info(record.Payload, 0x0F);
        Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, record.Payload, year));
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyPolyline_RequiresExactBodyAndCompleteSequenceReferences(int year)
    {
        var layout = LegacyPolylineLayout(year);
        var valid = Write(layout);
        foreach (var shortBody in new[] { Write(layout with { ObjectSizeBits = (uint)(valid.DataEndBit - 1) }),
            Write(layout with { ObjectSizeBits = 0xFFFF }) })
        {
            Assert.Throws<DwgException>(() => Decode(shortBody, out _));
            Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
                RecordHandleTests.Info(shortBody.Payload, 0x0F), shortBody.Payload, year));
        }
        var invalidHeaders = new[]
        {
            Write(layout with { ObjectSizeBits = (uint)(valid.DataEndBit + 8) }),
            Write(layout with { DictionaryCode = 7 }),
        };
        foreach (var invalid in invalidHeaders)
        {
            var header = Decode(invalid, out bool ownerUnknown);
            Assert.Equal([1d, 3.25], header.Geometry!);
            Assert.True(ownerUnknown);
            Assert.True(header.LayerUnread);
            Assert.Null(header.OwnerHandle);
            Assert.Null(header.LayerHandle);
            Assert.Null(header.StoredSequence);
            Assert.Null(header.SeqEndHandle);
            Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
                RecordHandleTests.Info(invalid.Payload, 0x0F), invalid.Payload, year));
        }

        // Complete valid common references keep the owner and layer; an unexpected tail only withholds
        // the stored vertex sequence and SEQEND.
        var unverifiedSequences = new[]
        {
            Write(layout with { ExtraLegacyLinetype = true }),
            Write(layout with { OwnReferences = [(4, 0x40), (4, 0x44)] }),
            Write(layout with { OwnReferences = [(4, 0x40), (4, 0x44), (7, 0x45)] }),
            Write(layout with { OwnReferences = [(4, 0x40), (4, 0x44), (3, 0)] }),
        };
        foreach (var record in unverifiedSequences)
        {
            var header = Decode(record, out bool ownerUnknown);
            Assert.Equal([1d, 3.25], header.Geometry!);
            Assert.False(ownerUnknown);
            Assert.False(header.LayerUnread);
            Assert.Equal(0x20ul, header.OwnerHandle);
            Assert.Equal(0x22ul, header.LayerHandle);
            Assert.Null(header.StoredSequence);
            Assert.Null(header.SeqEndHandle);
            Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(
                RecordHandleTests.Info(record.Payload, 0x0F), record.Payload, year));
        }

        var empty = Write(layout with { OwnReferences = [(4, 0), (4, 0), (3, 0x45)], LayerTarget = 0, LayerCounter = 0 });
        var emptyHeader = Decode(empty, out bool emptyOwnerUnknown);
        Assert.False(emptyOwnerUnknown);
        Assert.False(emptyHeader.LayerUnread);
        Assert.Null(emptyHeader.LayerHandle);
        Assert.Equal(new StoredSequence(null, null), emptyHeader.StoredSequence);
        Assert.Equal(0x45ul, emptyHeader.SeqEndHandle);
    }

    [Theory]
    [MemberData(nameof(LegacyReferenceKindSlots))]
    public void LegacyPolyline_UnexpectedCommonReferenceKindLeavesOwnerAndLayerUnknown(int year, string slot)
    {
        Layout Build(bool wrong) => LegacyPolylineLayout(year) with
        {
            EntityMode = 0,
            OwnerCode = (byte)(wrong && slot == "owner" ? 5 : 4),
            ReactorCount = (uint)(slot == "reactor" ? 1 : 0),
            ReactorCode = (byte)(wrong && slot == "reactor" ? 5 : 4),
            Dictionary = 0x32,
            DictionaryCode = (byte)(wrong && slot == "dictionary" ? 5 : 3),
            LayerCode = (byte)(wrong && slot == "layer" ? 4 : 5),
        };
        var validRecord = Write(Build(false));
        var valid = Decode(validRecord, out bool validOwnerFailed);
        Assert.False(validOwnerFailed);
        Assert.False(valid.LayerUnread);
        Assert.Equal(0x20ul, valid.OwnerHandle);
        Assert.Equal(0x22ul, valid.LayerHandle);
        Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(
            RecordHandleTests.Info(validRecord.Payload, 0x0F), validRecord.Payload, year));

        var record = Write(Build(true));
        var info = RecordHandleTests.Info(record.Payload, 0x0F);
        var entity = Decode(record, out bool ownerFailed);
        Assert.True(ownerFailed);
        Assert.True(entity.LayerUnread);
        Assert.Null(entity.OwnerHandle);
        Assert.Null(entity.LayerHandle);
        Assert.Equal([1d, 3.25], entity.Geometry!);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, record.Payload, year));
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    // With stored links the extra pointer takes the slot of the previous entity.
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyPolyline_VisibleWithExtraLinetypePointerReachesConvertAndSvg(int year, bool links)
    {
        var headerLayout = new Layout(year)
        {
            TypeCode = 0x0F, EntityMode = 2, ReactorCount = 0, Dictionary = 0, OwnReference = null,
            Invisible = false, ExtraLegacyLinetype = true, HasLinks = links, NullLinks = links,
            OwnReferences = [(4, 0x51), (4, 0x53), (3, 0x54)],
            WriteBody = w =>
            {
                w.WritePackedShortRaw(1); // closed, continuous linetype
                w.WritePackedShortRaw(0); // no curve fitting
                WritePackedValues(w, [0, 0, 0, 0, 0, 0, 1]);
            },
        };
        Record Vertex(ulong handle, double x, double y) => Write(new Layout(year)
        {
            RecordHandle = handle, OwnerTarget = EntityHandle, EntityMode = 0, TypeCode = 0x0A,
            ReactorCount = 0, Dictionary = 0, OwnReference = null,
            WriteBody = w =>
            {
                w.WriteRawByte(0);
                WritePackedValues(w, [x, y, 0, 0, 0, 0, 0]);
            },
        });
        Record[] children = [Vertex(0x51, 0, 0), Vertex(0x52, 10, 0), Vertex(0x53, 10, 5),
            Write(new Layout(year)
            {
                RecordHandle = 0x54, OwnerTarget = EntityHandle, TypeCode = SeqEnd, EntityMode = 0,
                ReactorCount = 0, Dictionary = 0, OwnReference = null,
            })];
        byte[] bytes = BuildLegacyDrawing(year, Write(headerLayout), 0x22, 12, "Visible", children);
        using var input = new MemoryStream(bytes);
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var polyline = Assert.Single(drawing.Entities, e => e.TypeCode == 0x0F);
        Assert.False(polyline.LayerUnread);
        Assert.Equal(0x22ul, polyline.LayerHandle);
        Assert.Equal("Visible", polyline.LayerName);
        Assert.Null(polyline.Polyline2dChildHandles);
        Assert.Equal([1d, 0, 0, 0, 0, 10, 0, 0, 10, 5, 0], polyline.Geometry!);
        Assert.Contains(drawing.Diagnostics, message => message.Contains("using record order", StringComparison.Ordinal));

        using var svg = new MemoryStream();
        var warnings = new List<string>();
        DwgSvgExporter.Write(drawing, svg, new DwgSvgOptions { ReportDiagnostic = warnings.Add });
        svg.Position = 0;
        XNamespace ns = "http://www.w3.org/2000/svg";
        var path = Assert.Single(XDocument.Load(svg).Descendants(ns + "path"));
        Assert.Equal("M 0 0 L 10 0 L 10 -5 L 0 0 Z", (string?)path.Attribute("d"));
        Assert.DoesNotContain(warnings, message => message.Contains("layer", StringComparison.OrdinalIgnoreCase));

        var folder = Directory.CreateTempSubdirectory("dwgio-legacy-polyline-");
        try
        {
            string source = Path.Combine(folder.FullName, "polyline.dwg");
            File.WriteAllBytes(source, bytes);
            string target = Path.Combine(folder.FullName, "polyline.dxf");
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.Ok, Program.Run(["convert", source, target], TextWriter.Null, error));
            using var dxf = File.OpenRead(target);
            var written = Assert.Single(DxfReader.Read(dxf).ModelSpace, e => e.Type == "POLYLINE");
            Assert.Equal("Visible", written.Layer);
            Assert.Equal(1, written.Int(70) & 1);
            Assert.Equal(new[] { (0d, 0d, 0d), (10d, 0d, 0d), (10d, 5d, 0d) },
                written.Children.Select(vertex => (vertex.Double(10), vertex.Double(20), vertex.Double(30))));
            Assert.NotNull(written.SequenceEnd);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyPolyline_PreviewsAndDxfDistinguishUnknownFromStoredNullLayer(int year)
    {
        var layout = LegacyPolylineLayout(year) with
        {
            EntityMode = 2, Invisible = false, OwnReferences = [(4, 0x51), (4, 0x53), (3, 0x54)],
        };
        Record Vertex(ulong handle, double x, double y) => Write(new Layout(year)
        {
            RecordHandle = handle, OwnerTarget = EntityHandle, EntityMode = 0, TypeCode = 0x0A,
            ReactorCount = 0, Dictionary = 0, OwnReference = null,
            WriteBody = w =>
            {
                w.WriteRawByte(0);
                WritePackedValues(w, [x, y, 0, 0, 0, 0, 0]);
            },
        });
        Record[] children = [Vertex(0x51, 1, 2), Vertex(0x52, 4, 2), Vertex(0x53, 4, 6),
            Write(new Layout(year)
            {
                RecordHandle = 0x54, OwnerTarget = EntityHandle, TypeCode = SeqEnd, EntityMode = 0,
                ReactorCount = 0, Dictionary = 0, OwnReference = null,
            })];
        Check(layout, visible: false, partialWritten: true, wholeWritten: true, unread: false, verifiedSequence: true, layerHandle: 0x22);
        Check(layout with { LayerTarget = 0, LayerCounter = 0 }, visible: true, partialWritten: true, wholeWritten: true, unread: false, verifiedSequence: true, layerHandle: null);
        Check(layout with { LayerTarget = 0x71 }, visible: false, partialWritten: false, wholeWritten: false, unread: false, verifiedSequence: true, layerHandle: 0x71);
        Check(layout with { ExtraLegacyLinetype = true }, visible: false, partialWritten: false, wholeWritten: true, unread: false, verifiedSequence: false, layerHandle: 0x22);

        void Check(Layout headerLayout, bool visible, bool partialWritten, bool wholeWritten, bool unread, bool verifiedSequence, ulong? layerHandle)
        {
            using var input = new MemoryStream(BuildLegacyDrawing(year, Write(headerLayout), 0x22, children: children));
            var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
            var polyline = Assert.Single(drawing.Entities, e => e.TypeCode == 0x0F);
            Assert.Equal([1d, 3.25, 1, 2, 0, 4, 2, 0, 4, 6, 0], polyline.Geometry!);
            Assert.Equal(unread, polyline.LayerUnread);
            Assert.Equal(layerHandle, polyline.LayerHandle);
            Assert.Equal(verifiedSequence, polyline.Polyline2dChildHandles is not null);
            using var partial = new MemoryStream();
            DwgDxfExporter.Write(drawing, partial);
            partial.Position = 0;
            Assert.Equal(partialWritten, DxfReader.Read(partial).ModelSpace.Any(e => e.Type == "POLYLINE"));
            using var whole = new MemoryStream();
            DwgDxfExporter.WriteDrawing(drawing, whole);
            whole.Position = 0;
            Assert.Equal(wholeWritten, DxfReader.Read(whole).ModelSpace.Any(e => e.Type == "POLYLINE"));
            using var svg = new MemoryStream();
            DwgSvgExporter.Write(drawing, svg, new DwgSvgOptions());
            svg.Position = 0;
            XNamespace ns = "http://www.w3.org/2000/svg";
            Assert.Equal(visible, XDocument.Load(svg).Descendants(ns + "path").Any());
            var options = new DwgSceneOptions { ModelKey = "legacy polyline", HideInvisibleLayers = false };
            var data = DwgSceneReader.Read(drawing, options);
            Assert.Single(data.Document.Instances);
            options.HideInvisibleLayers = true;
            Assert.Equal(visible ? 1 : 0, DwgSceneReader.Read(drawing, options).Document.Instances.Count);
            var folder = Directory.CreateTempSubdirectory("dwgio-legacy-polyline-");
            try
            {
                string source = Path.Combine(folder.FullName, "polyline.dwg");
                File.WriteAllBytes(source, input.ToArray());
                foreach (string mode in new[] { "2d", "3d" })
                {
                    string html = Path.Combine(folder.FullName, mode + ".html");
                    using var error = new StringWriter();
                    Assert.True(Program.Run([source, html, "--mode", mode], TextWriter.Null, error) == DwgExitCodes.Ok,
                        error.ToString());
                    string content = File.ReadAllText(html);
                    const string marker = "id=\"ioviewer-meta\"";
                    int start = content.IndexOf('>', content.IndexOf(marker, StringComparison.Ordinal)) + 1;
                    int end = content.IndexOf("</script>", start, StringComparison.Ordinal);
                    using var payload = JsonDocument.Parse(content[start..end]);
                    Assert.Equal(visible ? 1 : 0, payload.RootElement.GetProperty("elements").GetArrayLength());
                    Assert.Equal(visible, payload.RootElement.TryGetProperty("lines", out var lines)
                        && lines.GetProperty("count").GetInt32() > 0);
                }
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(R13, false, false)]
    [InlineData(R14, false, false)]
    [InlineData(R13, false, true)]
    [InlineData(R14, false, true)]
    [InlineData(R13, true, false)]
    [InlineData(R14, true, false)]
    [InlineData(R13, true, true)]
    [InlineData(R14, true, true)]
    public void LegacyPolyline_ExplicitLayerRetainsPreviousDictionaryAcceptance(int year, bool nullLayer, bool foreign)
    {
        var layout = LegacyPolylineLayout(year) with
        {
            RecordHandle = 0x40, EntityMode = 2, Dictionary = 0x31, Invisible = false,
            LayerTarget = nullLayer ? 0ul : 0x22ul, LayerCounter = (byte)(nullLayer ? 0 : 1),
            OwnReferences = [(4, 0x51), (4, 0x53), (3, 0x54)],
        };
        Record Vertex(ulong handle, double x, double y) => Write(new Layout(year)
        {
            RecordHandle = handle, OwnerTarget = 0x40, EntityMode = 0, TypeCode = 0x0A,
            ReactorCount = 0, Dictionary = 0, OwnReference = null,
            WriteBody = w =>
            {
                w.WriteRawByte(0);
                WritePackedValues(w, [x, y, 0, 0, 0, 0, 0]);
            },
        });
        Record[] children = [Vertex(0x51, 1, 2), Vertex(0x52, 4, 2), Vertex(0x53, 4, 6),
            Write(new Layout(year)
            {
                RecordHandle = 0x54, OwnerTarget = 0x40, TypeCode = SeqEnd, EntityMode = 0,
                ReactorCount = 0, Dictionary = 0, OwnReference = null,
            })];
        byte[] bytes = BuildLegacyDrawing(year, Write(layout), 0x22, 12, "Visible", children, builder =>
            builder.AddObjectRecord(0x31, SymbolTableParser.DictionaryTypeCode, body =>
            {
                body.WriteTwoBits(2);
                body.WritePackedShortRaw(0);
                body.WriteRawByte(0);
            }, foreign ? 0x22ul : 0x40ul, 0));
        using var input = new MemoryStream(bytes);
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var polyline = Assert.Single(drawing.Entities, e => e.TypeCode == 0x0F);
        bool rejected = nullLayer && foreign;
        Assert.Equal(rejected, polyline.LayerUnread);
        Assert.Equal(nullLayer ? null : (ulong?)0x22, polyline.LayerHandle);
        var info = Assert.Single(drawing.Objects, o => o.Handle == 0x40);
        var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
        byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
        if (rejected) Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
        else Assert.Equal((2u, (ulong?)null), EntityDecoder.ReadOwner(info, stream, year, inventory));

        using var partial = new MemoryStream();
        DwgDxfExporter.Write(drawing, partial);
        partial.Position = 0;
        Check(partial);
        using var whole = new MemoryStream();
        DwgDxfExporter.WriteDrawing(drawing, whole);
        whole.Position = 0;
        Check(whole);

        void Check(Stream dxf)
        {
            var polylines = DxfReader.Read(dxf).ModelSpace.Where(e => e.Type == "POLYLINE");
            if (rejected) Assert.Empty(polylines);
            else
            {
                var written = Assert.Single(polylines);
                Assert.Equal(nullLayer ? "0" : "Visible", written.Layer);
                Assert.Equal(new[] { (1d, 2d), (4d, 2d), (4d, 6d) },
                    written.Children.Select(vertex => (vertex.Double(10), vertex.Double(20))));
                Assert.NotNull(written.SequenceEnd);
            }
        }
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R13, true)]
    [InlineData(R14, false)]
    [InlineData(R14, true)]
    public void LegacyPolyline_StaleBodySizeTruncationLeavesLayerUnknown(int year, bool foreignDictionary)
    {
        var offLayout = new Layout(year)
        {
            TypeCode = 0x0F, EntityMode = 2, ReactorCount = 0, Dictionary = 0, Invisible = false,
            HasLinks = true, NullLinks = true, OwnReference = null,
            LayerTarget = 0x22, LayerCounter = 1,
            OwnReferences = [(4, 0x51), (4, 0x53), (3, 0x54)],
            WriteBody = w => WriteLegacyPolylineBody(w, truncateNormalZ: false),
        };
        Record Vertex(ulong handle, double x, double y, ulong owner) => Write(new Layout(year)
        {
            RecordHandle = handle, OwnerTarget = owner, EntityMode = 0, TypeCode = 0x0A,
            ReactorCount = 0, Dictionary = 0, OwnReference = null,
            WriteBody = w =>
            {
                w.WriteRawByte(0);
                WritePackedValues(w, [x, y, 0, 0, 0, 0, 0]);
            },
        });
        Record[] Children(ulong owner, ulong first) => [Vertex(first, 1, 2, owner), Vertex(first + 1, 4, 2, owner),
            Vertex(first + 2, 4, 6, owner),
            Write(new Layout(year)
            {
                RecordHandle = first + 3, OwnerTarget = owner, TypeCode = SeqEnd, EntityMode = 0,
                ReactorCount = 0, Dictionary = 0, OwnReference = null,
            })];

        var intactRecord = Write(offLayout);
        var intact = Decode(intactRecord, out bool intactOwnerFailed);
        Assert.False(intactOwnerFailed);
        Assert.Equal([1d, 3.25], intact.Geometry!);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), intact.PolylineExtrusion);
        Assert.False(intact.LayerUnread);
        Assert.Equal(0x22ul, intact.LayerHandle);
        Assert.Equal(new StoredSequence(0x51, 0x53), intact.StoredSequence);
        Assert.Equal(0x54ul, intact.SeqEndHandle);

        var nullLayerRecord = Write(offLayout with { LayerTarget = 0, LayerCounter = 0 });
        var nullLayer = Decode(nullLayerRecord, out _);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), nullLayer.PolylineExtrusion);
        Assert.False(nullLayer.LayerUnread);
        Assert.Null(nullLayer.LayerHandle);

        // Removing the last byte of the packed extrusion Z while leaving the stored body size unchanged makes
        // the extrusion consume the null dictionary byte, so the real layer reference lands in the dictionary
        // slot and the first null link in the layer slot.
        var damagedRecord = Write(offLayout with
        {
            ObjectSizeBits = (uint)intactRecord.DataEndBit,
            WriteBody = w => WriteLegacyPolylineBody(w, truncateNormalZ: true),
        });
        var damagedInfo = RecordHandleTests.Info(damagedRecord.Payload, 0x0F);
        var messages = new List<string>();
        var damaged = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            damagedInfo, damagedRecord.Payload, year, out _, out bool damagedOwnerFailed, report: messages.Add));
        Assert.True(damagedOwnerFailed);
        Assert.True(damaged.LayerUnread);
        Assert.Null(damaged.LayerHandle);
        Assert.Null(damaged.OwnerHandle);
        Assert.NotEqual(new DwgPoint3D(0, 0.6, 0.8), damaged.PolylineExtrusion);
        Assert.Contains(messages, message => message.Contains("common handle references", StringComparison.Ordinal));
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(damagedInfo, damagedRecord.Payload, year));

        var shortBody = Write(offLayout with { WriteBody = w => WriteLegacyPolylineBody(w, truncateNormalZ: true) });
        Assert.Throws<DwgException>(() => Decode(shortBody, out _));
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
            RecordHandleTests.Info(shortBody.Payload, 0x0F), shortBody.Payload, year));

        Check(intactRecord, unread: false, visible: false, layerHandle: 0x22);
        Check(nullLayerRecord, unread: false, visible: true, layerHandle: null);
        Check(damagedRecord, unread: true, visible: false, layerHandle: null);

        // With no links, the same byte loss turns 31 31 51 50 into 31 51 50 at the stored boundary.
        // The reference kinds and sequence tail still look valid, but 0x51 is a VERTEX_2D, not a dictionary.
        var shiftedLayout = offLayout with { RecordHandle = 0x40, HasLinks = false, Dictionary = 0x31, LayerTarget = 0x50 };
        var intactDictionaryRecord = Write(shiftedLayout);
        Check(intactDictionaryRecord, unread: false, visible: false, layerHandle: 0x50, offLayer: 0x50);
        Check(Write(shiftedLayout with { LayerTarget = 0, LayerCounter = 0 }),
            unread: false, visible: true, layerHandle: null, offLayer: 0x50,
            addObjects: builder => AddDictionary(builder, 0x31, 0x40));
        Check(Write(shiftedLayout with
        {
            ObjectSizeBits = (uint)intactDictionaryRecord.DataEndBit,
            WriteBody = w => WriteLegacyPolylineBody(w, truncateNormalZ: true),
        }), unread: true, visible: false, layerHandle: null, offLayer: 0x50);

        // Move the vertices away from the shifted target. A missing target or a dictionary owned by the
        // off layer still cannot establish that the resulting layer-0 reference was really stored.
        var dictionaryLayout = shiftedLayout with { OwnReferences = [(4, 0x61), (4, 0x63), (3, 0x64)] };
        var damagedDictionaryRecord = Write(dictionaryLayout with
        {
            ObjectSizeBits = (uint)intactDictionaryRecord.DataEndBit,
            WriteBody = w => WriteLegacyPolylineBody(w, truncateNormalZ: true),
        });
        Check(damagedDictionaryRecord, unread: true, visible: false, layerHandle: null, offLayer: 0x50,
            firstVertex: 0x61, addObjects: builder =>
            {
                AddDictionary(builder, 0x31, 0x40);
                if (foreignDictionary) AddDictionary(builder, 0x51, 0x50);
            });

        static void AddDictionary(FlatDrawingBuilder builder, ulong handle, ulong owner) =>
            builder.AddObjectRecord(handle, SymbolTableParser.DictionaryTypeCode, body =>
            {
                body.WriteTwoBits(2); // no entries
                body.WritePackedShortRaw(0); // cloning flag
                body.WriteRawByte(0); // soft ownership of entries
            }, owner, 0);

        void Check(Record record, bool unread, bool visible, ulong? layerHandle, ulong offLayer = 0x22,
            ulong firstVertex = 0x51, Action<FlatDrawingBuilder>? addObjects = null)
        {
            using var input = new MemoryStream(BuildLegacyDrawing(year, record, offLayer,
                children: Children(record.Layout.RecordHandle, firstVertex), addObjects: addObjects));
            var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
            var polyline = Assert.Single(drawing.Entities, e => e.TypeCode == 0x0F);
            if (firstVertex == 0x61)
                Assert.Equal(foreignDictionary, drawing.Objects.Any(o => o.Handle == 0x51 && SymbolTableParser.IsDictionary(o)));
            Assert.Equal(unread, polyline.LayerUnread);
            Assert.Equal(layerHandle, polyline.LayerHandle);
            Assert.Equal([1d, 3.25, 1, 2, 0, 4, 2, 0, 4, 6, 0], polyline.Geometry!);
            if (unread)
                Assert.Contains(drawing.Diagnostics, message => message.Contains("common handle references", StringComparison.Ordinal));
            using var svg = new MemoryStream();
            var warnings = new List<string>();
            DwgSvgExporter.Write(drawing, svg, new DwgSvgOptions { ReportDiagnostic = warnings.Add });
            svg.Position = 0;
            XNamespace ns = "http://www.w3.org/2000/svg";
            Assert.Equal(visible, XDocument.Load(svg).Descendants(ns + "path").Any());
            if (unread)
                Assert.Contains(warnings, message => message.Contains("layer", StringComparison.OrdinalIgnoreCase));

            using var partial = new MemoryStream();
            DwgDxfExporter.Write(drawing, partial);
            partial.Position = 0;
            AssertLayer(partial);
            using var whole = new MemoryStream();
            var wholeResult = DwgDxfExporter.WriteDrawing(drawing, whole);
            whole.Position = 0;
            AssertLayer(whole);
            if (unread)
            {
                Assert.Equal(0, wholeResult.Written);
                Assert.Contains(wholeResult.Skipped, skipped => skipped.Handle == record.Layout.RecordHandle
                    && skipped.Reason == DwgDxfSkipReason.DecodingFailed);
            }
            else
            {
                Assert.Equal(1, wholeResult.Written);
                Assert.Empty(wholeResult.Skipped);
            }

            void AssertLayer(Stream dxf)
            {
                var polylines = DxfReader.Read(dxf).ModelSpace.Where(e => e.Type == "POLYLINE");
                if (unread)
                    Assert.Empty(polylines);
                else
                    Assert.Equal(layerHandle is null ? "0" : "Off", Assert.Single(polylines).Layer);
            }
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyPolyline_RejectedHeaderDoesNotAppendVerticesToPreviousPolyline(int year)
    {
        var layout = LegacyPolylineLayout(year) with
        {
            EntityMode = 2, Invisible = false, LayerTarget = 0, LayerCounter = 0, OwnReferences = [],
        };
        var first = Write(layout);
        var second = Write(layout with { RecordHandle = 0x60, ObjectSizeBits = (uint)(first.DataEndBit - 1) });
        Record Vertex(ulong handle, double x, double y) => Write(new Layout(year)
        {
            RecordHandle = handle, EntityMode = 2, TypeCode = 0x0A,
            ReactorCount = 0, Dictionary = 0, OwnReference = null,
            WriteBody = w =>
            {
                w.WriteRawByte(0);
                WritePackedValues(w, [x, y, 0, 0, 0, 0, 0]);
            },
        });
        using var input = new MemoryStream(BuildLegacyDrawing(year, first,
            children: [Vertex(0x51, 1, 1), Vertex(0x52, 2, 1), second, Vertex(0x61, 20, 30), Vertex(0x62, 40, 50)]));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var polyline = Assert.Single(drawing.Entities, e => e.TypeCode == 0x0F);
        Assert.Equal(EntityHandle, polyline.Handle);
        Assert.Equal([1d, 3.25, 1, 1, 0, 2, 1, 0], polyline.Geometry!);
        Assert.Contains(drawing.Diagnostics, message => message.Contains("60", StringComparison.Ordinal)
            && message.Contains("POLYLINE", StringComparison.Ordinal));

        using var dxf = new MemoryStream();
        DwgDxfExporter.WriteDrawing(drawing, dxf);
        dxf.Position = 0;
        var written = Assert.Single(DxfReader.Read(dxf).ModelSpace, e => e.Type == "POLYLINE");
        Assert.Equal(new[] { (1d, 1d), (2d, 1d) },
            written.Children.Select(vertex => (vertex.Double(10), vertex.Double(20))));
    }

    private static Layout LegacyPolylineLayout(int year) => new(year)
    {
        TypeCode = 0x0F, EntityMode = 0, ReactorCount = 0, Dictionary = 0, OwnReference = null,
        OwnReferences = [(4, 0x40), (4, 0x44), (3, 0x45)],
        WriteBody = w => WriteLegacyPolylineBody(w, truncateNormalZ: false),
    };

    private static void WriteLegacyPolylineBody(RecordBitWriter writer, bool truncateNormalZ)
    {
        writer.WritePackedShortRaw(129); // closed and continuous linetype
        writer.WritePackedShortRaw(0); // no curve fitting
        WritePackedValues(writer, [0.25, 0.75, -2.5, 3.25, 0, 0.6]);
        writer.WriteTwoBits(0);
        byte[] z = BitConverter.GetBytes(0.8);
        for (int i = 0; i < (truncateNormalZ ? z.Length - 1 : z.Length); i++)
            writer.WriteRawByte(z[i]);
    }

    private static byte[] BuildLegacyCircleDrawing(int year, ulong layerTarget) =>
        BuildLegacyDrawing(year, WriteLegacyCircle(year, layerCode: 5, layerTarget: layerTarget));

    private static byte[] BuildLegacySolidDrawing(int year, byte typeCode, ulong layerTarget) =>
        BuildLegacyDrawing(year, WriteLegacySolid(year, typeCode, layerTarget: layerTarget));

    private static byte[] BuildLegacyDrawing(int year, Record entity, ulong layerHandle = 0x22,
        short layerColor = -12, string layerName = "Off", Record[]? children = null,
        Action<FlatDrawingBuilder>? addObjects = null)
    {
        var builder = new FlatDrawingBuilder(year == R13 ? "AC1012" : "AC1014", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        AddLegacyLayer(builder, layerHandle, layerColor, layerName);
        AddEntity(entity);
        foreach (var child in children ?? [])
            AddEntity(child);
        addObjects?.Invoke(builder);

        void AddEntity(Record entry)
        {
            byte[] payload = entry.Payload;
            byte[] record = [(byte)payload.Length, 0, .. payload];
            builder.Map.Add((entry.Layout.RecordHandle, builder.Position));
            builder.AddBytes(record);
            builder.AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, record)));
        }
        builder.AddMap();
        return builder.Build();
    }

    private static void AddLegacyLayer(FlatDrawingBuilder builder, ulong layerHandle, short layerColor, string layerName) =>
        builder.AddObjectRecord(layerHandle, LayerParser.LayerTypeCode, layer =>
        {
            layer.WritePackedShortRaw((ushort)layerName.Length);
            foreach (char c in layerName)
                layer.WriteRawByte((byte)c);
            layer.WriteBit(false); // 64-flag
            layer.WriteTwoBits(2); // xref index
            layer.WriteBit(false); // xref dependent
            layer.WriteBits(0, 4); // layer flags
            layer.WritePackedShortRaw(unchecked((ushort)layerColor)); // signed colour: negative is layer off
        }, 0, 0, 0, 0);

    private static Record WriteLegacyArc(int year, bool truncated, uint? objectSizeBits = null) => Write(new Layout(year)
    {
        TypeCode = 0x11,
        Linetype = 0,
        ObjectSizeBits = objectSizeBits,
        WriteBody = writer => WritePackedValues(writer,
            truncated ? [2.25, -3.5, 4, 1.75, -0.125, 0, 1, 0, 0.25] : [2.25, -3.5, 4, 1.75, -0.125, 0, 1, 0, 0.25, 2.75]),
    });

    private static Record WriteLegacyCircle(int year, byte layerCode, ulong layerTarget = 0x22, byte layerCounter = 1,
        bool endsBeforeLayer = false) => Write(new Layout(year)
    {
        TypeCode = 0x12,
        Linetype = 0,
        EntityMode = 2,
        LayerCode = layerCode,
        LayerTarget = layerTarget,
        LayerCounter = layerCounter,
        EndsBeforeLayer = endsBeforeLayer,
        WriteBody = writer => WritePackedValues(writer, [2.25, -3.5, 4, 1.75, -0.125, 0, 1, 0]),
    });

    private static Record WriteLegacySolid(int year, byte typeCode, ulong layerTarget = 0x22) => Write(new Layout(year)
    {
        TypeCode = typeCode,
        Linetype = 0,
        EntityMode = 2,
        LayerTarget = layerTarget,
        WriteBody = writer =>
        {
            WritePackedValues(writer, [-0.5, 3.25]);
            foreach (double value in new[] { 1.25, -2.5, 1.25, 4.5, 6.5, -2.5, 6.5, 4.5 })
                writer.WriteRawDouble(value);
            WritePackedValues(writer, [0, 0, 1]);
        },
    });

    [Theory]
    [InlineData(R13, false, false)]
    [InlineData(R14, false, true)]
    [InlineData(R13, true, true)]
    [InlineData(R14, true, false)]
    public void LegacyInsert_ReadsPlacementArrayAndReferences(int year, bool array, bool attributes)
    {
        var layout = LegacyInsertLayout(year, array, attributes);
        var record = Write(layout);
        var entity = Decode(record, out bool ownerFailed);
        Assert.False(ownerFailed);
        Assert.False(entity.LayerUnread);
        Assert.Equal(0x20ul, entity.OwnerHandle);
        Assert.Equal(0x22ul, entity.LayerHandle);
        Assert.Equal(0x60ul, entity.BlockHeaderHandle);
        var data = Assert.IsType<DwgInsertData>(entity.Insert);
        Assert.Equal(new DwgPoint3D(1.25, -2.5, 3.125), data.InsertionPoint);
        Assert.Equal(new DwgPoint3D(-2, 3.5, .75), data.Scale);
        Assert.Equal(.4, data.Rotation);
        Assert.Equal(new DwgPoint3D(0, .6, .8), data.Extrusion);
        Assert.Equal(attributes, data.HasAttributes);
        Assert.Equal(array ? 3 : 1, data.ColumnCount);
        Assert.Equal(array ? 2 : 1, data.RowCount);
        Assert.Equal(array ? 4.25 : 0, data.ColumnSpacing);
        Assert.Equal(array ? -1.5 : 0, data.RowSpacing);
        if (attributes)
        {
            Assert.Equal(new StoredSequence(0x61, 0x62), entity.StoredSequence);
            Assert.Equal(0x63ul, entity.SeqEndHandle);
        }
        else
        {
            Assert.Null(entity.StoredSequence);
            Assert.Null(entity.SeqEndHandle);
        }
        Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(
            RecordHandleTests.Info(record.Payload, layout.TypeCode), record.Payload, year));
    }

    [Theory]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    public void LegacyInsertResolvesNamedBlockAndExpandsItsGeometry(int year, bool modelBlock)
    {
        var insert = Write(LegacyInsertLayout(year, false, false) with
        {
            RecordHandle = 0x40, EntityMode = 2, Dictionary = 0, ReactorCount = 0, Invisible = false,
            WriteBody = w =>
            {
                WritePackedValues(w, [10, 20, 30, 2, 1, 1, 0, 0, 0, 1]);
                w.WriteBit(false);
            },
        });
        var line = Write(new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x61, OwnerTarget = 0x60, Dictionary = 0, ReactorCount = 0,
            Invisible = false, WriteBody = w => WritePackedValues(w, [1, 1, 1, 2, 1, 1, 0, 0, 0, 1]),
            OwnReference = null,
        });
        using var input = new MemoryStream(BuildLegacyDrawing(year, insert, layerColor: 7, layerName: "Visible",
            children: [line], addObjects: builder =>
            {
                if (modelBlock)
                    AddLegacyBlockRecord(builder, year, 0x20, "*Model_Space", 0x24, 0x40, 0x40, 0x25, default);
                AddLegacyBlockRecord(builder, year, 0x60, "Fixture", 0x62, 0x61, 0x61, 0x63, new(1, 1, 1));
            }));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var block = Assert.Single(drawing.Blocks, b => b.Name == "Fixture");
        Assert.Equal(new DwgPoint3D(1, 1, 1), block.BasePoint);
        Assert.Equal([0x61ul], block.OwnedEntityHandles);
        var placed = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
        Assert.Equal("Fixture", placed.ReferencedBlockName);
        Assert.Equal(modelBlock ? 0x20ul : (ulong?)null, placed.SpaceOwnerHandle);
        Assert.Equal(DwgSpace.BlockDefinition, Assert.Single(drawing.Entities, e => e.Handle == 0x61).Space);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "legacy block", LengthUnit = "m" });
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal(2, geometry.Vertices.Count);
        Assert.Equal((10d, 20d, 30d), (geometry.Vertices[0].X, geometry.Vertices[0].Y, geometry.Vertices[0].Z));
        Assert.Equal((12d, 20d, 30d), (geometry.Vertices[1].X, geometry.Vertices[1].Y, geometry.Vertices[1].Z));
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyBlockHeaderWithContradictoryTailKeepsOnlyExplicitlyOwnedMembers(int year, bool surplus)
    {
        using var input = new MemoryStream(BuildLegacyContradictoryBlockDrawing(year, surplus));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var record = Assert.Single(drawing.BlockTable.Records);
        Assert.Equal("Fixture", record.Info.Name);
        Assert.False(record.IsComplete);
        Assert.Null(record.FirstEntity);
        Assert.Null(record.LastEntity);
        Assert.Equal([0x64ul], record.Info.OwnedEntityHandles);
        Assert.Null(Assert.Single(drawing.Entities, e => e.Handle == 0x61).OwnerHandle);
        Assert.Contains(drawing.Diagnostics, m => m.Contains("block 60", StringComparison.Ordinal));
    }

    private static byte[] BuildLegacyContradictoryBlockDrawing(int year, bool surplus)
    {
        var line = new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x61, OwnerTarget = 0, Dictionary = 0, ReactorCount = 0,
            WriteBody = w => WritePackedValues(w, [1, 1, 1, 2, 1, 1, 0, 0, 0, 1]),
        };
        var owned = Write(line with { RecordHandle = 0x64, OwnerTarget = 0x60 });
        return BuildLegacyDrawing(year, Write(line), children: [owned], addObjects: builder =>
            AddLegacyBlockRecord(builder, year, 0x60, "Fixture", 0x62, 0x61, 0x61, 0x63, new(1, 1, 1),
                corruptKind: !surplus, surplus: surplus));
    }

    [Theory]
    [InlineData(R13, true, true)]
    [InlineData(R14, true, true)]
    [InlineData(R13, true, false)]
    [InlineData(R14, true, false)]
    [InlineData(R13, false, false)]
    [InlineData(R14, false, false)]
    public void LegacyScenePreservesSpaceGeometryWithoutLayouts(int year, bool modelBlock, bool paperBlock)
    {
        using var input = new MemoryStream(BuildLegacySpaceDrawing(year, modelBlock, paperBlock));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        Assert.Empty(drawing.Layouts);
        Assert.Equal(modelBlock, drawing.Blocks.Any(b => b.Space == DwgSpace.Model));
        Assert.Equal(paperBlock, drawing.Blocks.Any(b => b.Space == DwgSpace.Paper));

        var scene = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "legacy spaces", LengthUnit = "mm" });
        Assert.Empty(scene.Sheets);
        Assert.Equal(["40", "50"], scene.Document.Elements.Select(e => e.SourceId).Order());
        Assert.Equal([(1d, 2d), (3d, 4d)], scene.Document.Geometries
            .Select(g => (g.Vertices[0].X, g.Vertices[1].X)).Order());

        var model = DwgSceneReader.Read(drawing,
            new DwgSceneOptions { ModelKey = "legacy spaces", LengthUnit = "mm", IncludePaperSpace = false });
        Assert.Equal("40", Assert.Single(model.Document.Elements).SourceId);
        Assert.Equal(2d, Assert.Single(model.Document.Geometries).Vertices[1].X);
    }

    [Theory]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    public void LegacySceneRecoversUnassignedFacesWithOrWithoutAModelBlock(int year, bool modelBlock)
    {
        var line = Write(new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x40, EntityMode = 2, Dictionary = 0, ReactorCount = 0,
            Invisible = false, WriteBody = w => WritePackedValues(w, [100, 0, 0, 200, 0, 0, 0, 0, 0, 1]),
        });
        var face = new Layout(year)
        {
            TypeCode = 0x1C, RecordHandle = 0x61, OwnerTarget = 0, Dictionary = 0, ReactorCount = 0,
            Invisible = false, EndsBeforeLayer = true,
            WriteBody = w =>
            {
                WritePackedValues(w, [1, 1, 1, 2, 1, 1, 2, 2, 1, 1, 2, 1]);
                w.WritePackedShortRaw(0);
            },
        };
        using var input = new MemoryStream(BuildLegacyDrawing(year, line, layerColor: 7, layerName: "Visible",
            children: [Write(face), Write(face with { RecordHandle = 0x62, Invisible = true })], addObjects: builder =>
            {
                if (modelBlock)
                    AddLegacyBlockRecord(builder, year, 0x20, "*Model_Space", 0x24, 0x40, 0x40, 0x25, default);
                AddLegacyBlockRecord(builder, year, 0x70, "Unrelated", 0x72, 0, 0, 0x73, default);
            }));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var unassigned = Assert.Single(drawing.Entities, e => e.Handle == 0x61);
        Assert.True(unassigned.LayerUnread);
        Assert.Equal(DwgSpace.Unknown, unassigned.Space);
        Assert.Null(unassigned.OwnerHandle);
        Assert.DoesNotContain(drawing.Blocks, b => b.OwnedEntityHandles.Contains(0x61ul));

        var options = new DwgSceneOptions { ModelKey = "legacy faces", LengthUnit = "m", IncludePaperSpace = true };
        var scene = DwgSceneReader.Read(drawing, options);
        Assert.Equal(["40", "61", "62"], scene.Document.Elements.Select(e => e.SourceId).Order());

        options.HideInvisibleEntities = true;
        scene = DwgSceneReader.Read(drawing, options);
        Assert.Equal(["40", "61"], scene.Document.Elements.Select(e => e.SourceId).Order());
        var vertices = Assert.Single(scene.Document.Geometries, g => g.Vertices.Count == 4).Vertices;
        Assert.Equal([(1d, 1d, 1d), (1d, 2d, 1d), (2d, 1d, 1d), (2d, 2d, 1d)],
            vertices.Select(v => (v.X, v.Y, v.Z)).Order());

        options.HideInvisibleLayers = true;
        Assert.Equal("40", Assert.Single(DwgSceneReader.Read(drawing, options).Document.Elements).SourceId);
        options.HideInvisibleLayers = false;
        options.IncludePaperSpace = false;
        Assert.Equal("40", Assert.Single(DwgSceneReader.Read(drawing, options).Document.Elements).SourceId);
    }

    [Theory]
    [InlineData(R13, 0u)]
    [InlineData(R14, 0u)]
    [InlineData(R13, 2u)]
    [InlineData(R14, 2u)]
    public void LegacyModelSpaceExportsUseVerifiedMembershipWithoutChangingRawMode(int year, uint mode)
    {
        using var input = new MemoryStream(BuildLegacySpaceDrawing(year, modelBlock: true, paperBlock: true, modelMode: mode));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var line = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
        Assert.Equal(mode == 2, line.IsModelSpace);
        Assert.Equal(DwgSpace.Model, line.Space);
        Assert.Equal(0x20ul, line.OwnerHandle);
        var scene = DwgSceneReader.Read(drawing,
            new DwgSceneOptions { ModelKey = "legacy model", LengthUnit = "m", IncludePaperSpace = false });
        Assert.Equal("40", Assert.Single(scene.Document.Elements).SourceId);
        Assert.Equal(1000d, Assert.Single(scene.Document.Geometries).Vertices[0].X);

        using var partial = new MemoryStream();
        var report = DwgDxfExporter.Write(drawing, partial);
        Assert.Equal(1, report.Written);
        Assert.Equal(6, report.OutsideModelSpace); // Two non-model lines and their four block delimiters.
        Assert.Equal(0, report.Invalid);
        partial.Position = 0;
        using var whole = new MemoryStream();
        DwgDxfExporter.WriteDrawing(drawing, whole);
        whole.Position = 0;
        foreach (var dxf in new[] { DxfReader.Read(partial), DxfReader.Read(whole) })
        {
            var written = Assert.Single(dxf.ModelSpace, e => e.Type == "LINE");
            Assert.Equal((1000d, 2000d), (written.Point(10).X, written.Point(11).X));
            Assert.Equal("Visible", written.Layer);
        }

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(drawing, svg, new DwgSvgOptions());
        svg.Position = 0;
        var segment = Assert.Single(XDocument.Load(svg).Descendants(XName.Get("line", "http://www.w3.org/2000/svg")));
        Assert.Equal((1000d, 2000d), ((double)segment.Attribute("x1")!, (double)segment.Attribute("x2")!));
    }

    private static byte[] BuildLegacySpaceDrawing(int year, bool modelBlock, bool paperBlock, uint modelMode = 2)
    {
        var model = new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x40, EntityMode = modelMode, OwnerTarget = 0, Dictionary = 0, ReactorCount = 0,
            Invisible = false, WriteBody = w => WritePackedValues(w, [1000, 0, 0, 2000, 0, 0, 0, 0, 0, 1]),
        };
        var paper = model with
        {
            RecordHandle = 0x50, EntityMode = 1,
            WriteBody = w => WritePackedValues(w, [3000, 0, 0, 4000, 0, 0, 0, 0, 0, 1]),
        };
        var member = model with { RecordHandle = 0x61, EntityMode = 0, OwnerTarget = 0x60 };
        return BuildLegacyDrawing(year, Write(model), layerColor: 7, layerName: "Visible",
            children: [Write(paper), Write(member)], addObjects: builder =>
            {
                if (modelBlock)
                    AddLegacyBlockRecord(builder, year, 0x20, "*Model_Space", 0x24, 0x40, 0x40, 0x25, default);
                if (paperBlock)
                    AddLegacyBlockRecord(builder, year, 0x70, "*Paper_Space", 0x72, 0x50, 0x50, 0x73, default);
                AddLegacyBlockRecord(builder, year, 0x60, "Fixture", 0x62, 0x61, 0x61, 0x63, default);
            });
    }

    [Theory]
    [InlineData(R13, "missing")]
    [InlineData(R14, "missing")]
    [InlineData(R13, "off")]
    [InlineData(R14, "off")]
    [InlineData(R13, "null")]
    [InlineData(R14, "null")]
    public void LegacyInsert_UnresolvedLayerIsNotExpandedOrExportedOnAGuessedLayer(int year, string layer)
    {
        ulong layerTarget = layer switch { "missing" => 0x5122UL, "off" => 0x22UL, _ => 0UL };
        byte layerCounter = layer switch { "missing" => (byte)2, "off" => (byte)1, _ => (byte)0 };
        var insert = Write(LegacyInsertLayout(year, false, false) with
        {
            RecordHandle = 0x40, EntityMode = 2, Dictionary = 0, ReactorCount = 0, Invisible = false,
            LayerTarget = layerTarget, LayerCounter = layerCounter,
            WriteBody = w =>
            {
                WritePackedValues(w, [10, 20, 30, 2, 1, 1, 0, 0, 0, 1]);
                w.WriteBit(false);
            },
        });
        var line = Write(new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x61, OwnerTarget = 0x60, Dictionary = 0, ReactorCount = 0,
            Invisible = false, LayerTarget = 0x10, LayerCounter = 1, OwnReference = null,
            WriteBody = w => WritePackedValues(w, [1, 1, 1, 2, 1, 1, 0, 0, 0, 1]),
        });
        using var input = new MemoryStream(BuildLegacyDrawing(year, insert, layerColor: -12, layerName: "Off",
            children: [line], addObjects: builder =>
            {
                AddLegacyLayer(builder, 0x10, 7, "0");
                AddLegacyBlockRecord(builder, year, 0x20, "*Model_Space", 0x24, 0x40, 0x40, 0x25, new(0, 0, 0));
                AddLegacyBlockRecord(builder, year, 0x60, "Fixture", 0x62, 0x61, 0x61, 0x63, new(1, 1, 1));
            }));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var placed = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
        Assert.Equal(layer == "null" ? null : layerTarget, placed.LayerHandle);
        Assert.False(placed.LayerUnread);
        Assert.Equal((10d, 20d, 30d), (placed.Insert!.InsertionPoint.X, placed.Insert.InsertionPoint.Y, placed.Insert.InsertionPoint.Z));
        Assert.Equal(new DwgPoint3D(2, 1, 1), placed.Insert.Scale);
        Assert.Equal(layer == "off" ? "Off" : null, placed.LayerName);

        var unfiltered = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "legacy insert", LengthUnit = "m" });
        Assert.Single(unfiltered.Document.Geometries);
        var filtered = DwgSceneReader.Read(drawing,
            new DwgSceneOptions { ModelKey = "legacy insert", LengthUnit = "m", HideInvisibleLayers = true });
        Assert.Equal(layer == "null" ? 1 : 0, filtered.Document.Geometries.Count);

        using var whole = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(drawing, whole);
        if (layer == "missing")
        {
            Assert.Contains(result.Skipped,
                s => s.Handle == 0x40 && s.TypeName == "INSERT" && s.Reason == DwgDxfSkipReason.MissingReference);
        }
        else
        {
            Assert.DoesNotContain(result.Skipped, s => s.Handle == 0x40);
            whole.Position = 0;
            var dxf = DxfReader.Read(whole);
            var written = Assert.Single(dxf.ModelSpace, e => e.Type == "INSERT");
            Assert.Equal(layer == "null" ? "0" : "Off", written.Layer);
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyBlockSequenceResolvesAUniqueNullOwnerForLinking(int year)
    {
        var insert = Write(LegacyInsertLayout(year, false, false) with
        {
            RecordHandle = 0x40, EntityMode = 2, Dictionary = 0, ReactorCount = 0, Invisible = false,
            WriteBody = w =>
            {
                WritePackedValues(w, [10, 20, 30, 2, 1, 1, 0, 0, 0, 1]);
                w.WriteBit(false);
            },
        });
        var line = Write(new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x61, OwnerTarget = 0, Dictionary = 0, ReactorCount = 0,
            Invisible = false, OwnReference = null,
            WriteBody = w => WritePackedValues(w, [1, 1, 1, 2, 1, 1, 0, 0, 0, 1]),
        });
        using var input = new MemoryStream(BuildLegacyDrawing(year, insert, layerColor: 7, layerName: "Visible",
            children: [line], addObjects: builder =>
            {
                AddLegacyBlockRecord(builder, year, 0x20, "*Model_Space", 0x24, 0x40, 0x40, 0x25, new(0, 0, 0));
                AddLegacyBlockRecord(builder, year, 0x60, "Fixture", 0x62, 0x61, 0x61, 0x63, new(1, 1, 1));
            }));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var block = Assert.Single(drawing.Blocks, b => b.Name == "Fixture");
        Assert.True(Assert.Single(drawing.BlockTable.Records, r => r.Info.Handle == 0x60).IsComplete);
        Assert.Equal([0x61ul], block.OwnedEntityHandles);
        var resolved = Assert.Single(drawing.Entities, e => e.Handle == 0x61);
        Assert.True(resolved.CommonHandles!.Owner!.Value.IsNull);
        Assert.Equal(0x60ul, resolved.OwnerHandle);
        Assert.Equal(DwgSpace.BlockDefinition, resolved.Space);

        var scene = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "legacy block", LengthUnit = "m" });
        var geometry = Assert.Single(scene.Document.Geometries);
        Assert.Equal((10d, 20d, 30d), (geometry.Vertices[0].X, geometry.Vertices[0].Y, geometry.Vertices[0].Z));
        Assert.Equal((12d, 20d, 30d), (geometry.Vertices[1].X, geometry.Vertices[1].Y, geometry.Vertices[1].Z));

        using var output = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(drawing, output);
        Assert.DoesNotContain(result.Skipped, s => s.Handle == 0x61);
        output.Position = 0;
        var dxf = DxfReader.Read(output);
        Assert.Single(dxf.Blocks["Fixture"].Entities, e => e.Type == "LINE");
    }

    [Theory]
    [InlineData(R13, "valid")]
    [InlineData(R14, "valid")]
    [InlineData(R13, "foreign")]
    [InlineData(R14, "foreign")]
    [InlineData(R13, "shifted")]
    [InlineData(R14, "shifted")]
    [InlineData(R13, "owner kind")]
    [InlineData(R14, "owner kind")]
    [InlineData(R13, "missing layer")]
    [InlineData(R14, "missing layer")]
    public void LegacyBlockRequiresAVerifiedEndBlkButKeepsExplicitlyOwnedGeometry(int year, string endState)
    {
        var insert = Write(LegacyInsertLayout(year, false, false) with
        {
            RecordHandle = 0x40, EntityMode = 2, Dictionary = 0, ReactorCount = 0, Invisible = false,
            WriteBody = w =>
            {
                WritePackedValues(w, [10, 20, 30, 2, 1, 1, 0, 0, 0, 1]);
                w.WriteBit(false);
            },
        });
        var ownerless = Write(new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x61, OwnerTarget = 0, Dictionary = 0, ReactorCount = 0,
            Invisible = false, OwnReference = null,
            WriteBody = w => WritePackedValues(w, [1, 1, 1, 2, 1, 1, 0, 0, 0, 1]),
        });
        var owned = Write(new Layout(year)
        {
            TypeCode = 0x13, RecordHandle = 0x64, OwnerTarget = 0x60, Dictionary = 0, ReactorCount = 0,
            Invisible = false, OwnReference = null,
            WriteBody = w => WritePackedValues(w, [3, 1, 1, 4, 1, 1, 0, 0, 0, 1]),
        });
        var endLayout = new Layout(year)
        {
            TypeCode = 0x05, RecordHandle = 0x73, OwnerTarget = endState is "foreign" or "shifted" ? 0x70UL : 0x60UL,
            OwnerCode = endState == "owner kind" ? (byte)5 : (byte)4,
            EndsBeforeLayer = endState == "missing layer", Dictionary = 0,
            ReactorCount = 1, FirstReactorTarget = 0x60, OwnReference = null,
        };
        var end = Write(endLayout);
        if (endState == "shifted") end = Write(endLayout with { ObjectSizeBits = (uint)(end.DataEndBit + 16) });
        using var input = new MemoryStream(BuildLegacyDrawing(year, insert, layerColor: 7, layerName: "Visible",
            children: [ownerless, owned, end], addObjects: builder =>
            {
                AddLegacyBlockRecord(builder, year, 0x20, "*Model_Space", 0x24, 0x40, 0x40, 0x25, new(0, 0, 0));
                AddLegacyBlockRecord(builder, year, 0x70, "*Paper_Space", 0x72, 0, 0, 0x73, new(0, 0, 0),
                    addEndDelimiter: false);
                AddLegacyBlockRecord(builder, year, 0x60, "Fixture", 0x62, 0x61, 0x61, 0x73, new(1, 1, 1),
                    addEndDelimiter: false);
            }));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var fixture = Assert.Single(drawing.BlockTable.Records, r => r.Info.Handle == 0x60);
        bool valid = endState == "valid";
        Assert.Equal(valid, fixture.IsComplete);
        Assert.Equal(!valid, fixture.SequenceRejected);
        Assert.Equal(valid ? [0x61ul] : [0x64ul], fixture.Info.OwnedEntityHandles);
        Assert.Equal(!valid, drawing.Diagnostics.Any(d => d.StartsWith("block 60", StringComparison.Ordinal)));
        var unowned = Assert.Single(drawing.Entities, e => e.Handle == 0x61);
        Assert.Equal(valid ? 0x60ul : (ulong?)null, unowned.OwnerHandle);
        Assert.Equal(valid ? DwgSpace.BlockDefinition : DwgSpace.Unknown, unowned.Space);
        var explicitOwner = Assert.Single(drawing.Entities, e => e.Handle == 0x64);
        Assert.Equal(0x60ul, explicitOwner.OwnerHandle);
        Assert.Equal(DwgSpace.BlockDefinition, explicitOwner.Space);

        var scene = DwgSceneReader.Read(drawing,
            new DwgSceneOptions { ModelKey = "legacy block", LengthUnit = "m", IncludePaperSpace = false });
        Assert.Equal(valid ? [(10d, 12d), (14d, 16d)] : [(14d, 16d)],
            scene.Document.Geometries.Select(g => (g.Vertices[0].X, g.Vertices[1].X)).Order());

        using var output = new MemoryStream();
        DwgDxfExporter.WriteDrawing(drawing, output);
        output.Position = 0;
        var dxf = DxfReader.Read(output);
        Assert.Equal(valid ? [1d, 3d] : [3d],
            dxf.Blocks["Fixture"].Entities.Where(e => e.Type == "LINE").Select(e => e.Point(10).X).Order());
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyBlockSequenceRequiresAVerifiedStoredNullOwner(int year)
    {
        var insert = Write(LegacyInsertLayout(year, false, false) with
        {
            RecordHandle = 0x40, EntityMode = 2, Dictionary = 0, ReactorCount = 0, Invisible = false,
        });
        var faceLayout = new Layout(year)
        {
            TypeCode = 0x1C, RecordHandle = 0x61, Dictionary = 0, ReactorCount = 0,
            Invisible = false, OwnReference = null, HasLinks = true, NullLinks = true,
            WriteBody = w =>
            {
                WritePackedValues(w, [1, 1, 1, 2, 1, 1, 2, 2, 1, 1, 2, 1]);
                w.WritePackedShortRaw(0);
            },
        };

        Check(0x70, extraLinetype: false, expectedOwner: 0x70);
        Check(0, extraLinetype: false, expectedOwner: 0x60);
        Check(0x70, extraLinetype: true, expectedOwner: null);
        Check(0, extraLinetype: true, expectedOwner: null);

        void Check(ulong storedOwner, bool extraLinetype, ulong? expectedOwner)
        {
            var faceRecord = Write(faceLayout with { OwnerTarget = storedOwner, ExtraLegacyLinetype = extraLinetype });
            using var input = new MemoryStream(BuildLegacyDrawing(year, insert, layerColor: 7, layerName: "Visible",
                children: [faceRecord], addObjects: builder =>
                {
                    AddLegacyBlockRecord(builder, year, 0x20, "*Model_Space", 0x24, 0x40, 0x40, 0x25, default);
                    AddLegacyBlockRecord(builder, year, 0x60, "Fixture", 0x62, 0x61, 0x61, 0x63, default);
                    AddLegacyBlockRecord(builder, year, 0x70, "Other", 0x72, 0, 0, 0x73, default);
                }));
            var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
            var block = Assert.Single(drawing.Blocks, b => b.Handle == 0x60);
            var face = Assert.Single(drawing.Entities, e => e.Handle == 0x61);
            Assert.Equal(12, face.Geometry!.Length);
            Assert.Equal(extraLinetype, face.LayerUnread);
            Assert.Equal(expectedOwner, face.OwnerHandle);
            Assert.Equal(expectedOwner.HasValue ? DwgSpace.BlockDefinition : DwgSpace.Unknown, face.Space);
            bool belongs = expectedOwner == 0x60;
            Assert.Equal(belongs ? [0x61ul] : Array.Empty<ulong>(), block.OwnedEntityHandles);

            var scene = DwgSceneReader.Read(drawing,
                new DwgSceneOptions { ModelKey = "legacy face", LengthUnit = "m", IncludePaperSpace = false });
            Assert.Equal(belongs ? 1 : 0, scene.Document.Geometries.Count);

            using var output = new MemoryStream();
            DwgDxfExporter.WriteDrawing(drawing, output);
            output.Position = 0;
            var dxf = DxfReader.Read(output);
            Assert.Equal(belongs ? 1 : 0, dxf.Blocks["Fixture"].Entities.Count(e => e.Type == "3DFACE"));
        }
    }

    private static void AddLegacyBlockRecord(FlatDrawingBuilder builder, int year, ulong handle, string name,
        ulong begin, ulong first, ulong last, ulong end, DwgPoint3D basePoint, bool corruptKind = false, bool surplus = false,
        bool addBlockDelimiter = true, bool addEndDelimiter = true)
    {
        var w = new RecordBitWriter();
        w.WritePackedShortRaw(0x31);
        w.WriteHandle(0, 1, handle);
        w.WriteTwoBits(2); // no extended data
        int sizeBit = w.BitsUsed;
        w.WriteRawUInt32(0);
        w.WriteTwoBits(2); // no reactors
        w.WritePackedShortRaw((ushort)name.Length);
        foreach (char c in name) w.WriteRawByte((byte)c);
        w.WriteBit(false);
        w.WriteTwoBits(2);
        w.WriteBits(0, 5); // xref-dependent flag and four block flags
        WritePackedValues(w, [basePoint.X, basePoint.Y, basePoint.Z]);
        w.WriteTwoBits(2); // empty xref path, no later-version fields
        w.PatchRawUInt32(sizeBit, (uint)w.BitsUsed);
        w.WriteHandle(4, 1, 1);
        w.WriteHandle(3, 0);
        w.WriteHandle(5, 0);
        w.WriteHandle(3, 1, begin);
        w.WriteHandle((byte)(corruptKind ? 5 : 4), 1, first);
        w.WriteHandle(4, 1, last);
        w.WriteHandle(3, 1, end);
        if (surplus) w.WriteHandle(4, 1, 0x10);
        byte[] payload = w.ToArray();
        byte[] framed = [(byte)payload.Length, 0, .. payload];
        builder.Map.Add((handle, builder.Position));
        builder.AddBytes(framed);
        builder.AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, framed)));

        if (addBlockDelimiter) AddDelimiter(0x04, begin, handle, name);
        if (addEndDelimiter) AddDelimiter(0x05, end, handle, null);

        void AddDelimiter(ushort typeCode, ulong delimiterHandle, ulong owner, string? delimiterName)
        {
            var record = Write(new Layout(year)
            {
                TypeCode = (byte)typeCode, RecordHandle = delimiterHandle, OwnerTarget = owner, Dictionary = 0,
                ReactorCount = 0, OwnReference = null,
                WriteBody = delimiterName is null ? null : delimiter =>
                {
                    delimiter.WritePackedShortRaw((ushort)delimiterName.Length);
                    foreach (char c in delimiterName) delimiter.WriteRawByte((byte)c);
                },
            });
            byte[] delimiterPayload = record.Payload;
            byte[] delimiterFramed = [(byte)delimiterPayload.Length, 0, .. delimiterPayload];
            builder.Map.Add((delimiterHandle, builder.Position));
            builder.AddBytes(delimiterFramed);
            builder.AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, delimiterFramed)));
        }
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, true)]
    public void LegacyInsert_UnitScaleAndStoredNullLayer(int year, bool array)
    {
        var record = Write(LegacyInsertLayout(year, array, false, unitScale: true) with
        {
            LayerTarget = 0,
            LayerCounter = 0,
            EntityMode = 2,
            Dictionary = 0,
        });
        var entity = Decode(record, out bool ownerFailed);
        Assert.False(ownerFailed);
        Assert.False(entity.LayerUnread);
        Assert.Null(entity.LayerHandle);
        Assert.Null(entity.OwnerHandle);
        Assert.Equal(new DwgPoint3D(1, 1, 1), entity.Insert!.Scale);
        Assert.Equal(0x60ul, entity.BlockHeaderHandle);
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyInsert_BodyAndCommonReferencesMustBeVerified(int year, bool array)
    {
        var layout = LegacyInsertLayout(year, array, true);
        var valid = Write(layout);
        foreach (var record in new[]
        {
            Write(layout with { ObjectSizeBits = (uint)(valid.DataEndBit - 1) }),
            Write(layout with { ObjectSizeBits = 0xFFFF }),
        })
        {
            Assert.Throws<DwgException>(() => Decode(record, out _));
            Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
                RecordHandleTests.Info(record.Payload, layout.TypeCode), record.Payload, year));
        }
        foreach (var record in new[]
        {
            Write(layout with { ObjectSizeBits = (uint)(valid.DataEndBit + 8) }),
            Write(layout with { OwnerCode = 5 }),
            Write(layout with { ReactorCode = 5 }),
            Write(layout with { DictionaryCode = 5 }),
            Write(layout with { LayerCode = 4 }),
            Write(layout with { EndsBeforeLayer = true }),
        })
        {
            var entity = Decode(record, out bool ownerFailed);
            Assert.Equal(new DwgPoint3D(-2, 3.5, .75), entity.Insert!.Scale);
            Assert.True(ownerFailed);
            Assert.True(entity.LayerUnread);
            Assert.Null(entity.OwnerHandle);
            Assert.Null(entity.LayerHandle);
            Assert.Null(entity.BlockHeaderHandle);
            Assert.Null(entity.StoredSequence);
            Assert.Null(entity.SeqEndHandle);
            Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
                RecordHandleTests.Info(record.Payload, layout.TypeCode), record.Payload, year));
        }
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyInsert_UnexpectedTailWithholdsOnlyTypeSpecificReferences(int year, bool array)
    {
        var layout = LegacyInsertLayout(year, array, true);
        foreach (var record in new[]
        {
            Write(layout with { ExtraLegacyLinetype = true }),
            Write(layout with { ExtraLegacyLinetype = true, HasLinks = true, NullLinks = true }),
            Write(layout with { OwnReference = (4, 0x60) }),
            Write(layout with { OwnReferences = [(4, 0x61), (4, 0x62)] }),
            Write(layout with { OwnReferences = [(5, 0x61), (4, 0x62), (3, 0x63)] }),
            Write(layout with { OwnReferences = [(4, 0x61), (4, 0x62), (4, 0x63)] }),
        })
        {
            var messages = new List<string>();
            var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
                RecordHandleTests.Info(record.Payload, layout.TypeCode), record.Payload, year,
                out _, out bool ownerFailed, report: messages.Add));
            Assert.Contains(messages, message => message.Contains("block and attribute references", StringComparison.Ordinal));
            Assert.False(ownerFailed);
            Assert.False(entity.LayerUnread);
            Assert.Equal(0x20ul, entity.OwnerHandle);
            Assert.Equal(0x22ul, entity.LayerHandle);
            Assert.Null(entity.BlockHeaderHandle);
            Assert.Null(entity.StoredSequence);
            Assert.Null(entity.SeqEndHandle);
            Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(
                RecordHandleTests.Info(record.Payload, layout.TypeCode), record.Payload, year));
        }
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyInsert_NullLayerRequiresVerifiedTail(int year, bool array)
    {
        var layout = LegacyInsertLayout(year, array, false) with
        {
            Dictionary = 0,
            LayerTarget = 0,
            LayerCounter = 0,
        };
        var valid = Write(layout);
        var known = Decode(valid, out bool validOwnerFailed);
        Assert.False(validOwnerFailed);
        Assert.False(known.LayerUnread);
        Assert.Null(known.LayerHandle);
        Assert.Equal(0x60ul, known.BlockHeaderHandle);
        var info = RecordHandleTests.Info(valid.Payload, layout.TypeCode);
        var block = RecordHandleTests.Info(valid.Payload, 0x31) with { Handle = 0x60 };
        var completeInventory = new CurrentRecords([info, block], null);
        var knownWithInventory = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, valid.Payload, year,
            out _, out bool knownOwnerFailed, current: completeInventory));
        Assert.False(knownOwnerFailed);
        Assert.False(knownWithInventory.LayerUnread);
        Assert.Equal(0x60ul, knownWithInventory.BlockHeaderHandle);
        Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, valid.Payload, year, completeInventory));

        var missingBlockInventory = new CurrentRecords([info], null);
        var unresolved = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, valid.Payload, year,
            out _, out bool unresolvedOwnerFailed, current: missingBlockInventory));
        Assert.True(unresolvedOwnerFailed);
        Assert.True(unresolved.LayerUnread);
        Assert.Null(unresolved.BlockHeaderHandle);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, valid.Payload, year, missingBlockInventory));

        var extra = Write(layout with { ExtraLegacyLinetype = true });
        var entity = Decode(extra, out bool ownerFailed);
        Assert.True(ownerFailed);
        Assert.True(entity.LayerUnread);
        Assert.Null(entity.OwnerHandle);
        Assert.Null(entity.LayerHandle);
        Assert.Null(entity.BlockHeaderHandle);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
            RecordHandleTests.Info(extra.Payload, layout.TypeCode), extra.Payload, year));
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyInsert_ContradictoryBlockTargetIsNotPublished(int year)
    {
        var layout = LegacyInsertLayout(year, false, false) with { Dictionary = 0 };
        var record = Write(layout);
        var info = RecordHandleTests.Info(record.Payload, layout.TypeCode);
        // A complete hard pointer to a known LINE cannot identify a block record.
        var wrong = RecordHandleTests.Info(record.Payload, 0x13) with { Handle = 0x60 };
        var inventory = new CurrentRecords([info, wrong], null);
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, record.Payload, year,
            out _, out bool ownerFailed, current: inventory));
        Assert.False(ownerFailed);
        Assert.False(entity.LayerUnread);
        Assert.Equal(0x22ul, entity.LayerHandle);
        Assert.Null(entity.BlockHeaderHandle);
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyInsert_DictionaryTargetContradictsCommonReferences(int year)
    {
        var layout = LegacyInsertLayout(year, false, false);
        var record = Write(layout);
        var info = RecordHandleTests.Info(record.Payload, layout.TypeCode);
        var wrong = RecordHandleTests.Info(record.Payload, 0x13) with { Handle = layout.Dictionary };
        var inventory = new CurrentRecords([info, wrong], null);
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, record.Payload, year,
            out _, out bool ownerFailed, current: inventory));
        Assert.True(ownerFailed);
        Assert.True(entity.LayerUnread);
        Assert.Null(entity.OwnerHandle);
        Assert.Null(entity.LayerHandle);
        Assert.Null(entity.BlockHeaderHandle);
        Assert.Equal(new DwgPoint3D(-2, 3.5, .75), entity.Insert!.Scale);
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, record.Payload, year, inventory));
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyInsert_VerifiesDictionaryOwnerEvenWithNonNullLayer(int year, bool foreign)
    {
        var layout = LegacyInsertLayout(year, true, false) with { Dictionary = 0x31 };
        var record = Write(layout);
        using var input = new MemoryStream(BuildLegacyDrawing(year, record, addObjects: builder =>
        {
            builder.AddObjectRecord(0x31, SymbolTableParser.DictionaryTypeCode, body =>
            {
                body.WriteTwoBits(2);
                body.WritePackedShortRaw(0);
                body.WriteRawByte(0);
            }, foreign ? 0x22 : layout.RecordHandle, 0);
            builder.AddRecord(0x60, 0x31);
        }));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        var entity = Assert.Single(drawing.Entities, e => e.TypeCode == 0x08);
        Assert.Equal(foreign, entity.LayerUnread);
        Assert.Equal(foreign ? null : (ulong?)0x22, entity.LayerHandle);
        Assert.Equal(foreign ? null : (ulong?)0x60, entity.BlockHeaderHandle);
        Assert.Equal(-1.5, entity.Insert!.RowSpacing);
        var info = Assert.Single(drawing.Objects, o => o.Handle == layout.RecordHandle);
        var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
        byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
        if (foreign)
        {
            Assert.Contains(drawing.Diagnostics, message => message.Contains("common handle references", StringComparison.Ordinal));
            Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
        }
        else Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, stream, year, inventory));
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyMInsert_ShiftedDictionaryCannotEstablishDifferentLayer(int year, bool foreignDictionary)
    {
        var layout = LegacyInsertLayout(year, true, false) with
        {
            RecordHandle = 0x40, EntityMode = 2, ReactorCount = 0, Dictionary = 0x31,
            LayerCounter = 2, LayerTarget = 0x5122,
        };
        var intact = Write(layout);
        var shortened = layout with
        {
            WriteBody = w =>
            {
                WritePackedValues(w, [1.25, -2.5, 3.125, -2, 3.5, .75, .4, 0, .6, .8]);
                w.WriteBit(false);
                w.WritePackedShortRaw(3);
                w.WritePackedShortRaw(2);
                WritePackedValues(w, [4.25]);
                w.WriteTwoBits(0);
                foreach (byte b in BitConverter.GetBytes(-1.5).Take(7)) w.WriteRawByte(b);
            },
        };
        foreach (var (record, damaged) in new[] { (intact, false), (Write(shortened with
        {
            ObjectSizeBits = (uint)intact.DataEndBit,
        }), true) })
        {
            using var input = new MemoryStream(BuildLegacyDrawing(year, record, 0x5122, addObjects: builder =>
            {
                AddDictionary(builder, 0x31, 0x40);
                if (foreignDictionary) AddDictionary(builder, 0x52, 0x22);
                AddLegacyLayer(builder, 0x22, 7, "On");
                builder.AddRecord(0x60, 0x31);
            }));
            var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
            var entity = Assert.Single(drawing.Entities, e => e.TypeCode == 0x08);
            Assert.Equal(damaged, entity.LayerUnread);
            Assert.Equal(damaged ? null : (ulong?)0x5122, entity.LayerHandle);
            Assert.Equal(damaged ? null : "Off", entity.LayerName);
            Assert.Equal(damaged ? null : (ulong?)0x60, entity.BlockHeaderHandle);
            var info = Assert.Single(drawing.Objects, o => o.Handle == 0x40);
            var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
            byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
            if (damaged)
            {
                Assert.Contains(drawing.Diagnostics, message => message.Contains("common handle references", StringComparison.Ordinal));
                Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
            }
            else
            {
                Assert.Equal(-1.5, entity.Insert!.RowSpacing);
                Assert.Equal((2u, (ulong?)null), EntityDecoder.ReadOwner(info, stream, year, inventory));
            }
        }
        var corrected = Write(shortened);
        Assert.Throws<DwgException>(() => Decode(corrected, out _));
        Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(
            RecordHandleTests.Info(corrected.Payload, layout.TypeCode), corrected.Payload, year));

        static void AddDictionary(FlatDrawingBuilder builder, ulong handle, ulong owner) =>
            builder.AddObjectRecord(handle, SymbolTableParser.DictionaryTypeCode, body =>
            {
                body.WriteTwoBits(2);
                body.WritePackedShortRaw(0);
                body.WriteRawByte(0);
            }, owner, 0);
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyMInsert_NullDictionaryCannotHideVerifiedBacklink(int year)
    {
        var layout = LegacyInsertLayout(year, true, false) with
        {
            RecordHandle = 0x40, EntityMode = 2, ReactorCount = 0, Dictionary = 0x3052,
            LayerTarget = 0x22,
        };
        var intact = Write(layout);
        var damaged = Write(layout with
        {
            ObjectSizeBits = (uint)intact.DataEndBit,
            WriteBody = w =>
            {
                WritePackedValues(w, [1.25, -2.5, 3.125, -2, 3.5, .75, .4, 0, .6, .8]);
                w.WriteBit(false);
                w.WritePackedShortRaw(3);
                w.WritePackedShortRaw(2);
                WritePackedValues(w, [4.25]);
                w.WriteTwoBits(0);
                foreach (byte b in BitConverter.GetBytes(-1.5).Take(7)) w.WriteRawByte(b);
            },
        });
        var genuineNull = Write(layout with { Dictionary = 0, LayerCounter = 2, LayerTarget = 0x5122 });
        foreach (var (record, hasBacklink, invalid, expectedLayer) in new[]
        {
            (intact, true, false, 0x22ul),
            (damaged, true, true, 0ul),
            (genuineNull, false, false, 0x5122ul),
        })
        {
            using var input = new MemoryStream(BuildLegacyDrawing(year, record, 0x22, addObjects: builder =>
            {
                builder.AddObjectRecord(0x3052, SymbolTableParser.DictionaryTypeCode, body =>
                {
                    body.WriteTwoBits(2);
                    body.WritePackedShortRaw(0);
                    body.WriteRawByte(0);
                }, hasBacklink ? 0x40ul : 0x22, 0);
                AddLegacyLayer(builder, 0x5122, 7, "On");
                builder.AddRecord(0x60, 0x31);
            }));
            var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
            var entity = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
            Assert.Equal(invalid, entity.LayerUnread);
            Assert.Equal(invalid ? null : (ulong?)expectedLayer, entity.LayerHandle);
            Assert.Equal(invalid ? null : (ulong?)0x60, entity.BlockHeaderHandle);
            var info = Assert.Single(drawing.Objects, o => o.Handle == 0x40);
            var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
            byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
            if (invalid)
            {
                Assert.Contains(drawing.Diagnostics, message => message.Contains("common handle references", StringComparison.Ordinal));
                Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
            }
            else
            {
                Assert.Equal(-1.5, entity.Insert!.RowSpacing);
                Assert.Equal((2u, (ulong?)null), EntityDecoder.ReadOwner(info, stream, year, inventory));
            }
        }
    }

    [Theory]
    [InlineData(R13, 0, true)]
    [InlineData(R14, 0, true)]
    [InlineData(R13, 1, false)]
    [InlineData(R14, 1, false)]
    [InlineData(R13, 2, false)]
    [InlineData(R14, 2, false)]
    public void LegacyInsert_SeqEndMustStoreOwnerInModeZero(int year, uint endMode, bool valid)
    {
        foreach (bool nullLayer in new[] { false, true })
        {
            var layout = LegacyInsertLayout(year, false, true) with
            {
                RecordHandle = 0x40, Dictionary = 0, LayerTarget = nullLayer ? 0ul : 0x22ul,
                LayerCounter = (byte)(nullLayer ? 0 : 1),
                OwnReferences = [(4, 0x61), (4, 0x61), (3, 0x63)],
            };
            var end = Write(new Layout(year)
            {
                TypeCode = 0x06, RecordHandle = 0x63, EntityMode = endMode,
                OwnerTarget = 0, Dictionary = 0, ReactorCount = 0, OwnReference = null,
            });
            using var input = new MemoryStream(BuildLegacyDrawing(year, Write(layout),
                children: [LegacyAttribute(year, 0x61, 0), end], addObjects: builder => builder.AddRecord(0x60, 0x31)));
            var drawing = DwgDocument.Open(input, options: new DwgReaderOptions
            {
                ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
            });
            var insert = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
            Assert.Equal(nullLayer && !valid, insert.LayerUnread);
            Assert.Equal(valid, insert.HasCompleteAttributeList);
            Assert.Equal(valid ? 1 : 0, insert.Attributes.Count);
            Assert.Equal(valid ? (ulong?)0x40 : null, Assert.Single(drawing.Entities, e => e.Handle == 0x61).OwnerHandle);
            var info = Assert.Single(drawing.Objects, o => o.Handle == 0x40);
            var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
            byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
            if (nullLayer && !valid) Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
            else Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, stream, year, inventory));
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyInsert_MissingBlockTargetIsNotPublished(int year)
    {
        var layout = LegacyInsertLayout(year, true, false) with { Dictionary = 0, OwnReference = (5, 0x61) };
        var record = Write(layout);
        var info = RecordHandleTests.Info(record.Payload, layout.TypeCode);
        var messages = new List<string>();
        var block = RecordHandleTests.Info(record.Payload, 0x31) with { Handle = 0x60 };
        var inventory = new CurrentRecords([info, block], null);
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, record.Payload, year,
            out _, out bool ownerFailed, report: messages.Add, current: inventory));
        Assert.False(ownerFailed);
        Assert.False(entity.LayerUnread);
        Assert.Equal(0x22ul, entity.LayerHandle);
        Assert.Null(entity.BlockHeaderHandle);
        Assert.Equal(-1.5, entity.Insert!.RowSpacing);
        Assert.Contains(messages, message => message.Contains("block reference 61 does not resolve", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, message => message.Contains("block and attribute references", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(R13, 0x02, 0x06, true)]
    [InlineData(R14, 0x02, 0x06, true)]
    [InlineData(R13, 0x2A, 0x06, false)]
    [InlineData(R14, 0x2A, 0x06, false)]
    [InlineData(R13, 0x02, 0x2A, false)]
    [InlineData(R14, 0x02, 0x2A, false)]
    public void LegacyInsert_NullLayerRequiresCompatibleAttributeTypes(int year, ushort endpointType, ushort endType, bool valid)
    {
        var layout = LegacyInsertLayout(year, true, true) with
        {
            RecordHandle = 0x40, Dictionary = 0, LayerTarget = 0, LayerCounter = 0,
            OwnReferences = [(4, 0x61), (4, 0x61), (3, 0x63)],
        };
        var record = Write(layout);
        Record[] children =
        [
            LegacyAttribute(year, 0x61, 0x40),
            LegacySequenceEnd(year, 0x63, 0x40),
        ];
        if (endpointType != 0x02)
            children[0] = Write(new Layout(year) { TypeCode = (byte)endpointType, RecordHandle = 0x61, Dictionary = 0 });
        if (endType != 0x06)
            children[1] = Write(new Layout(year) { TypeCode = (byte)endType, RecordHandle = 0x63, Dictionary = 0 });
        using var input = new MemoryStream(BuildLegacyDrawing(year, record, children: children,
            addObjects: builder => builder.AddRecord(0x60, 0x31)));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true });
        var entity = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
        Assert.Equal(!valid, entity.LayerUnread);
        Assert.Equal(valid ? (ulong?)0x60 : null, entity.BlockHeaderHandle);
        var info = Assert.Single(drawing.Objects, o => o.Handle == 0x40);
        var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
        byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
        if (valid) Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, stream, year, inventory));
        else Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyInsert_MissingBlockDoesNotDetachAnIntactAttribute(int year, bool blockPresent)
    {
        var layout = LegacyInsertLayout(year, false, true) with
        {
            RecordHandle = 0x40, Dictionary = 0, OwnReferences = [(4, 0x61), (4, 0x61), (3, 0x63)],
        };
        using var input = new MemoryStream(BuildLegacyDrawing(year, Write(layout),
            children: [LegacyAttribute(year, 0x61, 0), LegacySequenceEnd(year, 0x63, 0x40)],
            addObjects: builder => { if (blockPresent) builder.AddRecord(0x60, 0x31); }));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true });
        var insert = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
        Assert.False(insert.LayerUnread);
        Assert.Equal(blockPresent ? (ulong?)0x60 : null, insert.BlockHeaderHandle);
        var attribute = Assert.Single(insert.Attributes);
        Assert.Equal(0x40ul, attribute.OwnerHandle);
        Assert.Equal("LABEL", attribute.Attrib!.Tag);
        Assert.True(insert.HasCompleteAttributeList);
        Assert.Equal(!blockPresent, drawing.Diagnostics.Any(message =>
            message.Contains("block reference 60 does not resolve", StringComparison.Ordinal)));
        Assert.DoesNotContain(drawing.Diagnostics,
            message => message.Contains("block and attribute references", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(R13, 0)]
    [InlineData(R14, 0)]
    [InlineData(R13, 1)]
    [InlineData(R14, 1)]
    [InlineData(R13, 2)]
    [InlineData(R14, 2)]
    [InlineData(R13, 3)]
    [InlineData(R14, 3)]
    [InlineData(R13, 4)]
    [InlineData(R14, 4)]
    public void LegacyInsert_NullLayerRequiresAnIntactAttributeChain(int year, int damage)
    {
        // 0: intact; 1/2: null first or last endpoint; 3: foreign SEQEND; 4: foreign ATTRIB.
        var layout = LegacyInsertLayout(year, false, true) with
        {
            RecordHandle = 0x40, Dictionary = 0, LayerTarget = 0, LayerCounter = 0,
            OwnReferences = [(4, damage == 1 ? 0ul : 0x61), (4, damage == 2 ? 0ul : 0x61), (3, 0x63)],
        };
        using var input = new MemoryStream(BuildLegacyDrawing(year, Write(layout),
            children: [LegacyAttribute(year, 0x61, damage == 4 ? 0x70ul : 0), LegacySequenceEnd(year, 0x63, damage == 3 ? 0x70ul : 0x40)],
            addObjects: builder => builder.AddRecord(0x60, 0x31)));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true });
        var entity = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
        Assert.Equal(damage != 0, entity.LayerUnread);
        Assert.Equal(damage == 0 ? (ulong?)0x60 : null, entity.BlockHeaderHandle);
        if (damage == 0)
            Assert.Equal("LABEL", Assert.Single(entity.Attributes).Attrib!.Tag);
        else
            Assert.Contains(drawing.Diagnostics, m => m.Contains("common handle references", StringComparison.Ordinal));
        var info = Assert.Single(drawing.Objects, o => o.Handle == 0x40);
        var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
        byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
        if (damage == 0) Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, stream, year, inventory));
        else Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
    }

    [Theory]
    [InlineData(R13, false)]
    [InlineData(R14, false)]
    [InlineData(R13, true)]
    [InlineData(R14, true)]
    public void LegacyInsert_NullLayerCannotBeVerifiedByACompetingAttributeClaim(int year, bool competing)
    {
        var layout = LegacyInsertLayout(year, false, true) with
        {
            RecordHandle = 0x40, Dictionary = 0, LayerTarget = 0, LayerCounter = 0,
            OwnReferences = [(4, 0x61), (4, 0x62), (3, 0x63)],
        };
        var children = new List<Record>
        {
            LegacyAttribute(year, 0x61, 0), LegacyAttribute(year, 0x62, 0), LegacySequenceEnd(year, 0x63, 0),
        };
        if (competing)
            children.Add(Write(layout with { RecordHandle = 0x41, LayerCounter = 1, LayerTarget = 0x22 }));
        using var input = new MemoryStream(BuildLegacyDrawing(year, Write(layout), children: children.ToArray(),
            addObjects: builder => builder.AddRecord(0x60, 0x31)));
        var drawing = DwgDocument.Open(input, options: new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true });
        var entity = Assert.Single(drawing.Entities, e => e.Handle == 0x40);
        Assert.Equal(competing, entity.LayerUnread);
        Assert.Equal(competing ? null : (ulong?)0x60, entity.BlockHeaderHandle);
        Assert.Equal(competing ? null : (ulong?)0x20, entity.OwnerHandle);
        Assert.Equal(competing ? 0 : 2, entity.Attributes.Count);
        if (competing)
        {
            var other = Assert.Single(drawing.Entities, e => e.Handle == 0x41);
            Assert.False(other.LayerUnread);
            Assert.Empty(other.Attributes);
        }
        var info = Assert.Single(drawing.Objects, o => o.Handle == 0x40);
        var inventory = new CurrentRecords(drawing.Objects, drawing.HandleMap);
        byte[] stream = drawing.ReadSection("AcDb:AcDbObjects");
        if (competing) Assert.Throws<DwgException>(() => EntityDecoder.ReadOwner(info, stream, year, inventory));
        else Assert.Equal((0u, (ulong?)0x20), EntityDecoder.ReadOwner(info, stream, year, inventory));
    }

    private static Record LegacyAttribute(int year, ulong handle, ulong owner) => Write(new Layout(year)
    {
        TypeCode = 0x02, RecordHandle = handle, OwnerTarget = owner, Dictionary = 0,
        ReactorCount = 0, WriteBody = w => WriteTextBody(w, 0x02),
    });

    private static Record LegacySequenceEnd(int year, ulong handle, ulong owner) => Write(new Layout(year)
    {
        TypeCode = 0x06, RecordHandle = handle, OwnerTarget = owner, Dictionary = 0, ReactorCount = 0, OwnReference = null,
    });

    private static Layout LegacyInsertLayout(int year, bool array, bool attributes, bool unitScale = false) => new(year)
    {
        TypeCode = array ? (byte)0x08 : (byte)0x07,
        OwnReference = (5, 0x60),
        OwnReferences = attributes ? [(4, 0x61), (4, 0x62), (3, 0x63)] : [],
        WriteBody = w =>
        {
            WritePackedValues(w, [1.25, -2.5, 3.125]);
            WritePackedValues(w, unitScale ? [1, 1, 1] : [-2, 3.5, .75]);
            WritePackedValues(w, [.4, 0, .6, .8]);
            w.WriteBit(attributes);
            if (array)
            {
                w.WritePackedShortRaw(3);
                w.WritePackedShortRaw(2);
                WritePackedValues(w, [4.25, -1.5]);
            }
        },
    };

    private static void WritePackedValues(RecordBitWriter writer, double[] values)
    {
        foreach (double value in values)
        {
            if (value == 0) writer.WriteTwoBits(2);
            else if (value == 1) writer.WriteTwoBits(1);
            else { writer.WriteTwoBits(0); writer.WriteRawDouble(value); }
        }
    }

    [Theory]
    [InlineData(R13)]
    [InlineData(R14)]
    public void LegacyLine_UnreadLayerIsNotWrittenOnADefaultLayer(int year)
    {
        var layers = new[] { new DwgLayerInfo { Handle = 0x22, Name = "Off" } };
        var exact = WriteLegacyLine(year, entityMode: 2);
        var overstated = WriteLegacyLine(year, (uint)(exact.DataEndBit + 8), entityMode: 2);
        var control = Decode(exact, out _);
        var unread = Decode(overstated, out _);
        Assert.True(control.IsModelSpace);
        Assert.False(control.LayerUnread);
        Assert.True(unread.LayerUnread);
        Assert.Null(unread.LayerHandle);

        // The control is written on its layer; the overstated copy keeps its geometry in the model but is not
        // written on layer 0, which would be a visible layer the drawing never assigned.
        var controlDrawing = DxfDrawingExportTests.Drawing([control], layers: layers);
        Assert.Equal(1, DwgDxfExporter.Write(controlDrawing, Stream.Null).Written);
        Assert.Equal(1, DwgDxfExporter.WriteDrawing(controlDrawing, Stream.Null).Written);

        var unreadDrawing = DxfDrawingExportTests.Drawing([unread], layers: layers);
        Assert.Equal(0, DwgDxfExporter.Write(unreadDrawing, Stream.Null).Written);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(unreadDrawing, stream);
        Assert.Equal(0, result.Written);
        Assert.Contains(result.Skipped, skipped => skipped.Handle == unread.Handle
            && skipped.Reason == DwgDxfSkipReason.DecodingFailed);
    }

    private static Record WriteLegacyLine(int year, uint? objectSizeBits = null, uint entityMode = 0) => Write(new Layout(year)
    {
        TypeCode = 0x13,
        Linetype = 0,
        ObjectSizeBits = objectSizeBits,
        EntityMode = entityMode,
        WriteBody = writer =>
        {
            double[] values = [3.25, -2.5, 0, 7.75, 1, -4.5, -0.75, 0, 1, 0];
            foreach (double value in values)
            {
                if (value == 0) writer.WriteTwoBits(2);
                else if (value == 1) writer.WriteTwoBits(1);
                else { writer.WriteTwoBits(0); writer.WriteRawDouble(value); }
            }
        },
    });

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

        w.WriteHandle(0, 1, layout.RecordHandle);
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

        w.WriteTwoBits(layout.EntityMode); // entity mode: 0 stores an owner reference, 2 is model space
        if (layout.ReactorCount == 0)
        {
            w.WriteTwoBits(2); // packed int 0
        }
        else
        {
            w.WriteTwoBits(1); // packed int one byte
            w.WriteRawByte((byte)layout.ReactorCount);
        }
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
        w.WriteRawByte((byte)(layout.Invisible ? 1 : 0));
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
        if (layout.EntityMode == 0)
        {
            w.WriteHandle(layout.OwnerCode, 1, layout.OwnerTarget); // owner: stored only for entity mode 0
        }

        for (int i = 0; i < layout.ReactorCount; i++)
        {
            w.WriteHandle(layout.ReactorCode, 1, layout.FirstReactorTarget + (ulong)i); // reactors
        }
        w.WriteHandle(layout.DictionaryCode, (byte)(layout.Dictionary == 0 ? 0 : layout.Dictionary <= byte.MaxValue ? 1 : 2), layout.Dictionary);
        if (isR2000)
        {
            WriteLinks();
        }

        if (!layout.EndsBeforeLayer)
        {
            w.WriteHandle(layout.LayerCode, layout.LayerCounter, layout.LayerTarget); // layer
            if (layout.Linetype == 3 || (!isR2000 && layout.ExtraLegacyLinetype))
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
            foreach (var extra in layout.OwnReferences)
                w.WriteHandle(extra.Code, (byte)(extra.Target == 0 ? 0 : 1), extra.Target);
        }

        w.PatchRawUInt32(objectSizeBit, layout.ObjectSizeBits ?? (uint)dataEndBit);
        return new Record(layout, w.ToArray(), commonEndBit, dataEndBit);

        void WriteLinks()
        {
            if (!layout.HasLinks)
            {
                return;
            }

            if (layout.NullLinks)
            {
                w.WriteHandle(4, 0);
                w.WriteHandle(4, 0);
            }
            else
            {
                w.WriteHandle(8, 0); // previous: the handle before this one
                w.WriteHandle(4, 1, 0x5A); // next
            }
        }
    }

    private sealed record Layout(int Year)
    {
        public byte TypeCode { get; init; } = SeqEnd;

        public ulong RecordHandle { get; init; } = EntityHandle;

        public ulong OwnerTarget { get; init; } = 0x20;
        public byte OwnerCode { get; init; } = 4;
        public byte ReactorCode { get; init; } = 4;
        public ulong FirstReactorTarget { get; init; } = 0x30;

        public bool HasLinks { get; init; }

        /// <summary>Writes both links as stored null references instead of the relative previous and a target.</summary>
        public bool NullLinks { get; init; }

        public bool Invisible { get; init; } = true;
        public bool ExtraLegacyLinetype { get; init; }

        /// <summary>Stored reactor count; the default writes two reactor references.</summary>
        public uint ReactorCount { get; init; } = 2;

        /// <summary>The R2000 flags; R13 and R14 store only whether they are 0 (BYLAYER).</summary>
        public uint Linetype { get; init; }

        public ushort Color { get; init; } = 5;

        public ulong Dictionary { get; init; } = 0x32;

        public byte DictionaryCode { get; init; } = 3;
        public (byte Code, ulong Target)? OwnReference { get; init; } = (5, FirstOwnReference);

        public (byte Code, ulong Target)[] OwnReferences { get; init; } = [];

        public int BodyBits { get; init; }
        public Action<RecordBitWriter>? WriteBody { get; init; }

        /// <summary>Stored object size; null for the correct one.</summary>
        public uint? ObjectSizeBits { get; init; }

        /// <summary>Entity mode: 0 stores an owner reference, 2 is model space and stores none.</summary>
        public uint EntityMode { get; init; }

        /// <summary>Layer reference code: 5 is a hard pointer, 7 is unassigned.</summary>
        public byte LayerCode { get; init; } = 5;

        public ulong LayerTarget { get; init; } = 0x22;

        /// <summary>Byte count of the layer target; 0 stores a null reference.</summary>
        public byte LayerCounter { get; init; } = 1;

        /// <summary>Ends the handle stream before the layer reference; no later reference is written either.</summary>
        public bool EndsBeforeLayer { get; init; }
    }

    private sealed record Record(Layout Layout, byte[] Payload, int CommonEndBit, int DataEndBit);
}
