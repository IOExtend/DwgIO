using System.Text;
using System.Text.Json;
using DwgIO.Export;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;
using Vector3d = IOScene.Vector3d;

namespace DwgIO.Tests;

public class ClassesAndEntitiesTests : IDisposable
{
    private const string ClassFixtureAppName = "ObjectDBX interoperability classes";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dwgio-cls-" + Guid.NewGuid().ToString("N"));

    public ClassesAndEntitiesTests()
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

    [Theory]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void PublicDrawings_ParseClassesAndResolveObjectNames(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));

        Assert.Equal(6, doc.Classes.Count);
        Assert.Equal("SCALE", doc.Classes[0].DxfName);
        Assert.Equal("AcDbScale", doc.Classes[0].CppClassName);
        Assert.Equal("ObjectDBX Classes", doc.Classes[0].AppName);
        Assert.Equal(500, doc.Classes[0].ClassNumber);
        Assert.False(doc.Classes[0].IsEntity);

        Assert.Contains(doc.Classes, c => c.ClassNumber == 503 && c.DxfName == "DICTIONARYVAR");
        Assert.Contains(doc.Classes, c => c.ClassNumber == 504 && c.DxfName == "MATERIAL");
        Assert.Contains(doc.Classes, c => c.ClassNumber == 505 && c.DxfName == "LAYOUT");

        // Objects with codes >= 500 resolve through the class table.
        Assert.Contains(doc.Objects, o => o.TypeCode == 500 && o.TypeName == "SCALE");
        Assert.DoesNotContain(doc.Objects, o => o.TypeName.StartsWith("Class_", StringComparison.Ordinal));

        using var jsonDoc = JsonDocument.Parse(doc.ToJson());
        Assert.Equal(6, jsonDoc.RootElement.GetProperty("classes").GetArrayLength());
        Assert.True(jsonDoc.RootElement.GetProperty("objects").GetProperty("byTypeName").TryGetProperty("SCALE", out _));
    }

    [Fact]
    public void ClassesParser_RejectsMissingSentinelAndTruncatedPayload()
    {
        Assert.Throws<DwgException>(() => ClassesParser.Parse(new byte[10], 2018, 30));
        Assert.Throws<DwgException>(() => ClassesParser.Parse(new byte[32], 2018, 30));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(45)]
    public void ClassesParser_ReadsShortAndExtendedStringStreams(int count)
    {
        var classes = ClassesParser.Parse(BuildSeparateClassStrings(count), 2018, 30);
        Assert.Equal(count, classes.Count);
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(500 + i, classes[i].ClassNumber);
            Assert.Equal(ClassFixtureAppName, classes[i].AppName);
            Assert.Equal($"AcDbInteroperabilityClass{i:D2}", classes[i].CppClassName);
            Assert.Equal($"INTEROPERABILITY_CLASS_{i:D2}", classes[i].DxfName);
        }
    }

    [Theory]
    [InlineData(6)]
    [InlineData(45)]
    public void ClassesParser_RejectsTruncatedNameBeforeStringStreamFooter(int count)
    {
        var section = BuildSeparateClassStrings(count, truncateLastName: true);
        var error = Assert.Throws<DwgException>(() => ClassesParser.Parse(section, 2018, 30));
        Assert.Contains("AcDb:Classes UTF-16 string", error.Message, StringComparison.Ordinal);
    }

    private static byte[] BuildSeparateClassStrings(int count, bool truncateLastName = false)
    {
        var data = new RecordBitWriter();
        data.WriteZeros(4); // total data bits, filled below
        data.WritePackedShortRaw((ushort)(499 + count));
        data.WriteRawByte(0);
        data.WriteRawByte(0);
        data.WriteBit(true);
        for (int i = 0; i < count; i++)
        {
            data.WritePackedShortRaw((ushort)(500 + i));
            data.WritePackedShortRaw(0);
            data.WriteBit(false);
            data.WritePackedShortRaw(0x1F3);
            for (int field = 0; field < 5; field++)
            {
                data.WriteTwoBits(2); // packed integer zero
            }
        }

        int stringStart = data.BitsUsed;
        void WriteString(string value, bool truncate = false)
        {
            data.WritePackedShortRaw((ushort)value.Length);
            if (truncate)
            {
                value = value[..^1];
            }

            foreach (byte b in Encoding.Unicode.GetBytes(value))
            {
                data.WriteRawByte(b);
            }
        }

        for (int i = 0; i < count; i++)
        {
            WriteString(ClassFixtureAppName);
            WriteString($"AcDbInteroperabilityClass{i:D2}");
            WriteString($"INTEROPERABILITY_CLASS_{i:D2}", truncateLastName && i == count - 1);
        }

        int stringBits = data.BitsUsed - stringStart;
        Assert.Equal(count == 45, stringBits >= 0x8000);
        if (stringBits >= 0x8000)
        {
            int high = stringBits >> 15;
            data.WriteRawByte((byte)high);
            data.WriteRawByte((byte)(high >> 8));
        }

        int low = (stringBits & 0x7FFF) | (stringBits >= 0x8000 ? 0x8000 : 0);
        data.WriteRawByte((byte)low);
        data.WriteRawByte((byte)(low >> 8));
        data.WriteBit(true);

        byte[] payload = data.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(payload, data.BitsUsed);
        byte[] section = new byte[24 + payload.Length];
        Convert.FromHexString("8DA1C4B8C4A9F8C5C0DCF45FE7CFB68A").CopyTo(section, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(16), payload.Length);
        payload.CopyTo(section, 24);

        return section;
    }

    [Fact]
    public void EntityDecoder_DecodesTrueColorAndLwPolylineWithBulge()
    {
        var stream = BuildStream(0x4D, w =>
        {
            w.WriteTwoBits(0);     // flags: full 16-bit LE
            w.WriteRawByte(0x18);  // 0x218 = closed (0x200) | bulges (0x10) | elevation (0x08)
            w.WriteRawByte(0x02);
            WritePackedDouble(w, 2.5); // elevation
            WritePackedInt(w, 3);      // 3 vertices
            WritePackedInt(w, 1);      // 1 bulge
            w.WriteRawDouble(0.0);
            w.WriteRawDouble(0.0);
            WriteNewDouble(w, 10.0);
            WriteNewDouble(w, 0.0);
            WriteNewDouble(w, 10.0);
            WriteNewDouble(w, 10.0);
            WritePackedDouble(w, 1.0); // semicircle bulge on segment 0 -> 1
        }, colorValue: 0x8007); // 0x80 true-color flag

        var objects = ObjectStreamWalker.Walk(stream, r2010Plus: true);
        var info = Assert.Single(objects);
        var entity = EntityDecoder.Decode(info, stream, 2018);

        Assert.NotNull(entity);
        Assert.Equal(DwgEntityKind.Polyline, entity.Kind);
        Assert.Equal(0x00123456u, entity.TrueColorRgb);
        Assert.NotNull(entity.Geometry);
        Assert.Equal(11, entity.Geometry.Length);
        Assert.Equal(1.0, entity.Geometry[0]); // closed
        Assert.Equal(2.5, entity.Geometry[1]); // elevation
        Assert.Equal(0.0, entity.Geometry[2]);
        Assert.Equal(0.0, entity.Geometry[3]);
        Assert.Equal(1.0, entity.Geometry[4]); // bulge 0
        Assert.Equal(10.0, entity.Geometry[5]);
        Assert.Equal(0.0, entity.Geometry[6]);
        Assert.Equal(10.0, entity.Geometry[8]);
        Assert.Equal(10.0, entity.Geometry[9]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EntityDecoder_AndDxfExportPreserveLwPolylineWidthAndThickness(bool variableWidth, bool continuousLinetype)
    {
        var stream = BuildStream(0x4D, w =>
        {
            // Closed, elevation, thickness, bulges, plus either constant width or vertex IDs and widths.
            w.WritePackedShortRaw((ushort)(0x21A | (variableWidth ? 0x420 : 4) | (continuousLinetype ? 0x100 : 0)));
            if (!variableWidth)
                WritePackedDouble(w, 0.25);
            WritePackedDouble(w, 5);
            WritePackedDouble(w, -0.3);
            WritePackedInt(w, 3);
            WritePackedInt(w, 3);
            if (variableWidth)
            {
                WritePackedInt(w, 3); // vertex IDs
                WritePackedInt(w, 3); // width pairs
            }

            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WritePackedDouble(w, 0.5);
            WritePackedDouble(w, 0);
            WritePackedDouble(w, -0.25);
            if (variableWidth)
            {
                foreach (uint id in new uint[] { uint.MaxValue, 0x80000000, int.MaxValue })
                    WritePackedInt(w, id);
                foreach (double width in new double[] { 0, 0.4, 0.6, 0, 0.7, 0.9 })
                    WritePackedDouble(w, width);
            }
            w.WriteBit(false); // no strings
        }, writeHandleStream: w => w.WriteHandle(5, 2));
        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018));
        Assert.Equal(new double[] { 1, 5, 1, 2, 0.5, 4, 2, 0, 4, 3, -0.25 }, entity.Geometry);
        var appearance = Assert.IsType<DwgLwPolylineAppearance>(entity.LwPolylineAppearance);
        Assert.Equal(-0.3, appearance.Thickness);
        Assert.Equal(variableWidth ? 0 : 0.25, appearance.ConstantWidth);
        if (variableWidth)
            Assert.Equal(new DwgPoint2D[] { new(0, 0.4), new(0.6, 0), new(0.7, 0.9) }, appearance.VertexWidths);
        else
            Assert.Null(appearance.VertexWidths);

        var doc = new DwgDocument("synthetic.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Year = 2018, Family = DwgContainerFamily.R2004Family },
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, [entity]);
        using var jsonOutput = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, jsonOutput, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(jsonOutput.ToArray());
        var row = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray());
        Assert.Equal(variableWidth, row.TryGetProperty("lwPolylineVertexIds", out var ids));
        if (variableWidth)
            Assert.Equal(new int[] { -1, int.MinValue, int.MaxValue }, ids.EnumerateArray().Select(id => id.GetInt32()));
        Assert.Equal(continuousLinetype, entity.LwPolylineLinetypeGeneration);
        Assert.Equal(continuousLinetype, row.TryGetProperty("lwPolylineLinetypeGeneration", out var continuous));
        if (continuousLinetype)
            Assert.True(continuous.GetBoolean());
        Assert.Equal(-0.3, entity.PolylineThickness);
        Assert.Equal(variableWidth ? 0 : 0.25, entity.PolylineConstantWidth);
        Assert.Equal(appearance.VertexWidths, entity.PolylineVertexWidths);
        Assert.Equal(-0.3, row.GetProperty("polylineThickness").GetDouble());
        if (variableWidth)
        {
            Assert.False(row.TryGetProperty("polylineConstantWidth", out _));
            var widths = row.GetProperty("polylineVertexWidths").EnumerateArray()
                .Select(pair => new DwgPoint2D(pair.GetProperty("start").GetDouble(), pair.GetProperty("end").GetDouble())).ToArray();
            Assert.Equal(new DwgPoint2D[] { new(0, 0.4), new(0.6, 0), new(0.7, 0.9) }, widths);
        }
        else
        {
            Assert.Equal(0.25, row.GetProperty("polylineConstantWidth").GetDouble());
            Assert.False(row.TryGetProperty("polylineVertexWidths", out _));
        }

        using var output = new MemoryStream();
        var result = DwgIO.Dxf.DwgDxfExporter.Write(doc, output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        string text = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains($"90\r\n3\r\n70\r\n{(continuousLinetype ? 129 : 1)}\r\n", text, StringComparison.Ordinal);
        Assert.Contains("39\r\n-0.3\r\n", text, StringComparison.Ordinal);
        if (variableWidth)
        {
            Assert.DoesNotContain("43\r\n0.25\r\n", text, StringComparison.Ordinal);
            Assert.Contains("10\r\n1\r\n20\r\n2\r\n40\r\n0\r\n41\r\n0.4\r\n42\r\n0.5\r\n", text, StringComparison.Ordinal);
            Assert.Contains("10\r\n4\r\n20\r\n2\r\n40\r\n0.6\r\n41\r\n0\r\n", text, StringComparison.Ordinal);
            Assert.Contains("10\r\n4\r\n20\r\n3\r\n40\r\n0.7\r\n41\r\n0.9\r\n42\r\n-0.25\r\n", text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("43\r\n0.25\r\n", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LwPolyline_RealFlagsPreserveClosureAndContinuousLinetype()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("lw-plinegen-ac1032.dwg"));
        var polylines = doc.Entities.Where(e => e.TypeCode == 0x4D).OrderBy(e => e.Handle).ToArray();
        Assert.Equal(4, polylines.Length);
        bool[] expectedLinetypeFlags = [false, false, true, true];
        Assert.Equal(expectedLinetypeFlags, polylines.Select(e => e.LwPolylineLinetypeGeneration));
        Assert.Equal(new double[] { 0, 1, 0, 1 }, polylines.Select(e => e.Geometry![0]));
        Assert.All(polylines, e => Assert.Equal(11, e.Geometry!.Length));

        using var output = new MemoryStream();
        var result = DwgIO.Dxf.DwgDxfExporter.Write(doc, output);
        Assert.Equal(4, result.Written);
        string text = Encoding.UTF8.GetString(output.ToArray());
        foreach (int flags in new[] { 0, 1, 128, 129 })
            Assert.Contains($"90\r\n3\r\n70\r\n{flags}\r\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 3, 1)] // Truncated width pairs with no handle stream.
    [InlineData(true, 3, 1)]  // Truncated width pairs borrowing handle bits.
    [InlineData(false, 1, 0)] // Truncated vertex IDs with no handle stream.
    [InlineData(true, 1, 0)]  // Truncated vertex IDs borrowing handle bits.
    public void EntityDecoder_LwPolylineTruncatedWidthArrayKeepsCenterline(
        bool trailingHandleBits, int storedVertexIds, int storedWidthPairs)
    {
        uint[] vertexIds = [8, 7, 9];
        double[] pairWidths = [0.5, 0.75];
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw((ushort)(0x21A | 0x420));
            WritePackedDouble(w, 5);      // elevation
            WritePackedDouble(w, -0.3);   // thickness
            WritePackedInt(w, 3);         // point count
            WritePackedInt(w, 3);         // bulge count
            WritePackedInt(w, 3);         // vertex IDs
            WritePackedInt(w, 3);         // width pairs
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WritePackedDouble(w, 0.5);
            WritePackedDouble(w, 0);
            WritePackedDouble(w, -0.25);
            foreach (uint id in vertexIds.Take(storedVertexIds))
                WritePackedInt(w, id);
            foreach (double width in pairWidths.Take(storedWidthPairs * 2))
                WritePackedDouble(w, width);
            w.WriteBit(false); // no strings
        }, writeHandleStream: trailingHandleBits
            ? w => { for (int i = 0; i < 4; i++) w.WriteRawByte(0x55); }
            : null);

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018));
        Assert.Equal(new double[] { 1, 5, 1, 2, 0.5, 4, 2, 0, 4, 3, -0.25 }, entity.Geometry);
        var appearance = Assert.IsType<DwgLwPolylineAppearance>(entity.LwPolylineAppearance);
        Assert.Equal(-0.3, appearance.Thickness);
        Assert.Equal(0, appearance.ConstantWidth);
        Assert.Null(appearance.VertexWidths);
        Assert.Null(entity.LwPolylineVertexIds);
    }

    [Theory]
    [InlineData(2, true, 199, 170, 2, 4, true)]    // Intact record.
    [InlineData(0, true, 199, 170, 2, 4, false)]   // Lowered bulge count: the widths start at a reserved tag.
    [InlineData(0, true, 7, 170, 2, 4, false)]     // Lowered bulge count: the widths run past the body.
    [InlineData(2, false, 170, 199, 2, 4, false)]  // Raised bulge count: the bulges take identifier bits.
    [InlineData(2, true, 199, 170, 2, 3, false)]   // Truncated width pairs.
    [InlineData(0, true, 199, 170, 1, 4, false)]   // Lowered bulge count and widths that are not read at all.
    public void EntityDecoder_LwPolylinePublishesIdsOnlyWithAVerifiedWidthTail(int bulgeCount, bool bulgesStored,
        byte firstId, byte secondId, int widthCount, int storedWidths, bool published)
    {
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw(0x430); // bulge count, vertex identifiers and widths present
            WritePackedInt(w, 2);         // point count
            WritePackedInt(w, (uint)bulgeCount);
            WritePackedInt(w, 2);         // vertex identifier count
            WritePackedInt(w, (uint)widthCount);
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            if (bulgesStored)
            {
                WritePackedDouble(w, 0);
                WritePackedDouble(w, 0);
            }

            foreach (byte id in new[] { firstId, secondId })
            {
                w.WriteTwoBits(1); // byte form
                w.WriteRawByte(id);
            }

            foreach (double width in new double[] { 0, 1, 1, 0 }.Take(storedWidths))
                WritePackedDouble(w, width);
            w.WriteBit(false); // no strings
        }, writeHandleStream: w => w.WriteHandle(5, 2));

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018, out _, out _, report: messages.Add));

        var geometry = entity.Geometry!;
        Assert.Equal((1.0, 2.0, 4.0, 3.0), (geometry[2], geometry[3], geometry[5], geometry[6]));
        if (published)
        {
            Assert.Equal([firstId, secondId], entity.LwPolylineVertexIds!);
            Assert.Equal(new DwgPoint2D[] { new(0, 1), new(1, 0) }, entity.PolylineVertexWidths);
            Assert.Empty(messages);
        }
        else
        {
            Assert.Null(entity.LwPolylineVertexIds);
            Assert.Null(entity.PolylineVertexWidths);
            Assert.Contains(messages, message => message.Contains("vertex identifiers", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void EntityDecoder_LwPolylineWidthEndCheckDoesNotCopyTheRecordAgain()
    {
        const int stringBytes = 1 << 18;
        const int stringBits = stringBytes * 8;
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw(0x20); // widths present, no vertex identifiers
            WritePackedInt(w, 2);        // point count
            WritePackedInt(w, 2);        // width pairs
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            foreach (double width in new double[] { 0, 1, 1, 0 })
                WritePackedDouble(w, width);

            // A large string area with two length words makes the record big and the decoded arrays small.
            for (int i = 0; i < stringBytes; i++)
                w.WriteRawByte(0);
            w.WriteRawByte(stringBits >> 15 & 0xFF);
            w.WriteRawByte(stringBits >> 23 & 0xFF);
            w.WriteRawByte(stringBits & 0xFF);
            w.WriteRawByte((stringBits >> 8 & 0x7F) | 0x80);
            w.WriteBit(true);
        }, writeHandleStream: w => w.WriteHandle(5, 2));

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var messages = new List<string>();
        _ = EntityDecoder.Decode(info, stream, 2018); // one-time allocations stay out of the measurement
        long before = GC.GetAllocatedBytesForCurrentThread();
        var entity = EntityDecoder.Decode(info, stream, 2018, out _, out _, report: messages.Add);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(new DwgPoint2D[] { new(0, 1), new(1, 0) }, entity!.PolylineVertexWidths);
        Assert.Empty(messages);
        // The decoder copies the record once. A second copy would double this.
        Assert.InRange(allocated, info.BitsLength, info.BitsLength * 3L / 2);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void LwPolyline_DoesNotInventIdsFromMarkerHandlesOrReservedTag(bool partial, bool handles, bool reserved)
    {
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw((ushort)(reserved ? 0x420 : 0x400));
            WritePackedInt(w, 2);
            WritePackedInt(w, 2);
            if (reserved) WritePackedInt(w, 2);
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WritePackedInt(w, 7);
            if (partial) w.WriteBit(true);
            else if (reserved)
            {
                w.WriteTwoBits(3);
                foreach (double width in new double[] { 1, 2, 3, 4 })
                    WritePackedDouble(w, width);
            }
            else w.WriteTwoBits(2);
            w.WriteBit(false);
        }, writeHandleStream: handles || reserved ? w => w.WriteHandle(5, 2) : null);
        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018, out _, out _, report: messages.Add));
        Assert.Null(entity.LwPolylineVertexIds);
        Assert.Contains(messages, message => message.Contains("vertex identifiers", StringComparison.Ordinal));
        Assert.Equal(new double[] { 0, 0, 1, 2, 0, 4, 3, 0 }, entity.Geometry);
        if (reserved)
            Assert.Equal(new DwgPoint2D[] { new(1, 2), new(3, 4) }, entity.PolylineVertexWidths);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    public void EntityDecoder_LwPolylineOnlyMapsCompleteIdentifiers(int count, bool widths)
    {
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw((ushort)(0x400 | (widths ? 0x20 : 0)));
            WritePackedInt(w, 2);
            WritePackedInt(w, (uint)count);
            if (widths) WritePackedInt(w, 2);
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            foreach (uint id in new uint[] { 9001, 0, 7 }.Take(count))
                WritePackedInt(w, id);
            if (widths)
                foreach (double width in new double[] { 1, 2, 3, 4 })
                    WritePackedDouble(w, width);
            w.WriteBit(false); // no strings
        }, writeHandleStream: w => w.WriteHandle(5, 2));
        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018));
        if (widths)
        {
            Assert.Null(entity.LwPolylineVertexIds);
            Assert.Equal(new DwgPoint2D[] { new(1, 2), new(3, 4) }, entity.PolylineVertexWidths);
        }
        else
        {
            Assert.Equal([9001, 0], entity.LwPolylineVertexIds!);
            Assert.Null(entity.PolylineVertexWidths);
        }
    }

    [Theory]
    [InlineData(2, true)]  // Stored bulge count matches the two vertices: identifiers and widths are published.
    [InlineData(0, false)] // The same bytes with the bulge count reduced to 0 end before the typed body end.
    public void EntityDecoder_LwPolylineWidthTailMustEndAtTypedBodyEnd(int bulgeCount, bool complete)
    {
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw(0x430); // bulge count, vertex identifiers and widths present
            WritePackedInt(w, 2);         // point count
            WritePackedInt(w, (uint)bulgeCount);
            WritePackedInt(w, 2);         // vertex identifier count
            WritePackedInt(w, 2);         // width pairs
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WritePackedDouble(w, 0);      // bulge of vertex 0
            WritePackedDouble(w, 0);      // bulge of vertex 1
            WritePackedInt(w, 85);        // identifier of vertex 0
            WritePackedInt(w, 170);       // identifier of vertex 1
            WritePackedDouble(w, 0);      // start width of vertex 0
            WritePackedDouble(w, 2);      // end width of vertex 0
            WritePackedDouble(w, 3);      // start width of vertex 1
            WritePackedDouble(w, 4);      // end width of vertex 1
            w.WriteBit(false);            // no strings
        }, writeHandleStream: w => w.WriteHandle(5, 2));

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018, out _, out _, report: messages.Add));
        Assert.Equal(new double[] { 0, 0, 1, 2, 0, 4, 3, 0 }, entity.Geometry);
        if (complete)
        {
            Assert.Equal([85, 170], entity.LwPolylineVertexIds!);
            Assert.Equal(new DwgPoint2D[] { new(0, 2), new(3, 4) }, entity.PolylineVertexWidths);
            Assert.Empty(messages);
        }
        else
        {
            Assert.Null(entity.LwPolylineVertexIds);
            Assert.Null(entity.PolylineVertexWidths);
            Assert.Contains(messages, message => message.Contains("unread bits", StringComparison.Ordinal)
                || message.Contains("past the body end", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // Reserved tag 11 in the packed bulge count.
    public void EntityDecoder_LwPolylineReservedBulgeCountKeepsPositionsAndDropsIds(bool reservedBulgeCount)
    {
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw(0x410); // bulge count and vertex identifiers present, no widths
            WritePackedInt(w, 2);         // point count
            if (reservedBulgeCount) w.WriteTwoBits(3);
            else WritePackedInt(w, 2);    // bulge count
            WritePackedInt(w, 2);         // vertex identifier count
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WritePackedDouble(w, 0);      // bulge of vertex 0
            WritePackedDouble(w, 0);      // bulge of vertex 1
            WritePackedInt(w, uint.MaxValue); // identifier -1
            WritePackedInt(w, 7);             // identifier 7
            w.WriteBit(false);                // no strings
        }, writeHandleStream: w => w.WriteHandle(5, 2));

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018, out _, out _, report: messages.Add));
        Assert.Equal(new double[] { 0, 0, 1, 2, 0, 4, 3, 0 }, entity.Geometry);
        if (reservedBulgeCount)
        {
            Assert.Null(entity.LwPolylineVertexIds);
            Assert.Contains(messages, message => message.Contains("reserved encoding", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal([-1, 7], entity.LwPolylineVertexIds!);
        }
    }

    [Fact]
    public void EntityDecoder_LwPolylineWithoutWidthTailDropsIdsBeforeUnreadBits()
    {
        // Two vertices declare two identifiers, but a third packed identifier precedes the strings marker.
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw(0x400);
            WritePackedInt(w, 2); // point count
            WritePackedInt(w, 2); // vertex identifier count
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WritePackedInt(w, 9001);
            WritePackedInt(w, 0);
            WritePackedInt(w, 7);
            w.WriteBit(false); // no strings
        }, writeHandleStream: w => w.WriteHandle(5, 2));

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var messages = new List<string>();
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018, out _, out _, report: messages.Add));
        Assert.Null(entity.LwPolylineVertexIds);
        Assert.Contains(messages, message => message.Contains("vertex identifiers", StringComparison.Ordinal));
        Assert.Equal(new double[] { 0, 0, 1, 2, 0, 4, 3, 0 }, entity.Geometry);
    }

    [Fact]
    public void EntityDecoder_LwPolylineIncompleteWidthArrayDropsConstantWidthAndKeepsCenterline()
    {
        var stream = BuildStream(0x4D, w =>
        {
            // Constant width and a width count that differs from the point count.
            w.WritePackedShortRaw((ushort)(0x21A | 0x24));
            WritePackedDouble(w, 0.25); // constant width
            WritePackedDouble(w, 5);    // elevation
            WritePackedDouble(w, -0.3); // thickness
            WritePackedInt(w, 3);       // point count
            WritePackedInt(w, 3);       // bulge count
            WritePackedInt(w, 2);       // width count
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WritePackedDouble(w, 0.5);
            WritePackedDouble(w, 0);
            WritePackedDouble(w, -0.25);
        });

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018));
        Assert.Equal(new double[] { 1, 5, 1, 2, 0.5, 4, 2, 0, 4, 3, -0.25 }, entity.Geometry);
        var appearance = Assert.IsType<DwgLwPolylineAppearance>(entity.LwPolylineAppearance);
        Assert.Equal(-0.3, appearance.Thickness);
        Assert.Equal(0, appearance.ConstantWidth);
        Assert.Null(appearance.VertexWidths);

        var doc = new DwgDocument("synthetic.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Year = 2018, Family = DwgContainerFamily.R2004Family },
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, [entity]);
        using var output = new MemoryStream();
        var result = DwgIO.Dxf.DwgDxfExporter.Write(doc, output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        string text = Encoding.UTF8.GetString(output.ToArray());
        int entitiesStart = text.IndexOf("\r\nENTITIES\r\n", StringComparison.Ordinal);
        int entitiesEnd = text.IndexOf("\r\nENDSEC\r\n", entitiesStart, StringComparison.Ordinal);
        string entities = text[entitiesStart..entitiesEnd];
        Assert.Contains("39\r\n-0.3\r\n", entities, StringComparison.Ordinal);
        Assert.DoesNotContain("43\r\n", entities, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n40\r\n", entities, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n41\r\n", entities, StringComparison.Ordinal);
    }

    [Fact]
    public void EntityDecoder_DecodesEllipseSolidFace3dAndRay()
    {
        byte[] ellipseStream = BuildStream(0x23, w =>
        {
            WritePackedDouble(w, 1.0); WritePackedDouble(w, 2.0); WritePackedDouble(w, 0.0); // center
            WritePackedDouble(w, 5.0); WritePackedDouble(w, 0.0); WritePackedDouble(w, 0.0); // major axis
            WritePackedDouble(w, 0.0); WritePackedDouble(w, 1.0); WritePackedDouble(w, 0.0); // normal
            WritePackedDouble(w, 0.5);                                                       // ratio
            WritePackedDouble(w, 0.0);
            WritePackedDouble(w, Math.PI);
        });
        var ellipse = EntityDecoder.Decode(Assert.Single(ObjectStreamWalker.Walk(ellipseStream, true)), ellipseStream, 2018)!;
        Assert.Equal(DwgEntityKind.Ellipse, ellipse.Kind);
        Assert.Equal([1.0, 2.0, 0.0, 5.0, 0.0, 0.0, 0.5, 0.0, Math.PI, 0.0, 1.0, 0.0], ellipse.Geometry!);

        byte[] solidStream = BuildStream(0x1F, w =>
        {
            w.WriteBit(true);          // thickness 0
            WritePackedDouble(w, 3.0); // elevation
            w.WriteRawDouble(0.0); w.WriteRawDouble(0.0);
            w.WriteRawDouble(4.0); w.WriteRawDouble(0.0);
            w.WriteRawDouble(0.0); w.WriteRawDouble(2.0);
            w.WriteRawDouble(4.0); w.WriteRawDouble(2.0);
            w.WriteBit(true);          // default extrusion
        });
        var solid = EntityDecoder.Decode(Assert.Single(ObjectStreamWalker.Walk(solidStream, true)), solidStream, 2018)!;
        Assert.Equal(DwgEntityKind.Solid, solid.Kind);
        Assert.Equal(12, solid.Geometry!.Length);
        Assert.Equal(3.0, solid.Geometry[2]);

        byte[] faceStream = BuildStream(0x1C, w =>
        {
            w.WriteBit(true); // hasNoFlags
            w.WriteBit(true); // first Z is omitted
            w.WriteRawDouble(0.0); w.WriteRawDouble(0.0);
            WriteNewDouble(w, 1.0); WriteNewDouble(w, 0.0); WriteNewDouble(w, 0.0);
            WriteNewDouble(w, 1.0); WriteNewDouble(w, 1.0); WriteNewDouble(w, 0.0);
            WriteNewDouble(w, 0.0); WriteNewDouble(w, 1.0); WriteNewDouble(w, 0.0);
        });
        var face = EntityDecoder.Decode(Assert.Single(ObjectStreamWalker.Walk(faceStream, true)), faceStream, 2018)!;
        Assert.Equal(DwgEntityKind.Face3d, face.Kind);
        Assert.Equal([0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0], face.Geometry!);

        byte[] rayStream = BuildStream(0x28, w =>
        {
            WritePackedDouble(w, 2.0); WritePackedDouble(w, 3.0); WritePackedDouble(w, 0.0);
            WritePackedDouble(w, 1.0); WritePackedDouble(w, 0.0); WritePackedDouble(w, 0.0);
        });
        var ray = EntityDecoder.Decode(Assert.Single(ObjectStreamWalker.Walk(rayStream, true)), rayStream, 2018)!;
        Assert.Equal(DwgEntityKind.Ray, ray.Kind);
        Assert.Equal([2.0, 3.0, 0.0, 1.0, 0.0, 0.0], ray.Geometry!);
    }

    [Fact]
    public void Spline_DecoderRetainsRationalControlDefinitionAlongsidePreview()
    {
        double weight = Math.Sqrt(0.5);
        byte[] stream = BuildStream(0x24, w =>
        {
            WritePackedInt(w, 1); // Control-point scenario.
            WritePackedInt(w, 0); // R2013 spline flags.
            WritePackedInt(w, 0); // Knot parameterization.
            WritePackedInt(w, 2);
            w.WriteBit(true); // Rational.
            w.WriteBit(false); // Open.
            w.WriteBit(false); // Nonperiodic.
            WritePackedDouble(w, 1e-7);
            WritePackedDouble(w, 2e-7);
            WritePackedInt(w, 6);
            WritePackedInt(w, 3);
            w.WriteBit(true); // Stored weights.
            foreach (double knot in new[] { 0d, 0, 0, 1, 1, 1 }) WritePackedDouble(w, knot);
            foreach (double component in new[] { 13d, 20, 8, 1, 13, 23, 8, weight, 10, 23, 8, 1 })
                WritePackedDouble(w, component);
        });
        var entity = EntityDecoder.Decode(Assert.Single(ObjectStreamWalker.Walk(stream, true)), stream, 2018)!;
        var definition = Assert.IsType<DwgSplineData>(entity.Spline);
        Assert.Equal(2, definition.Degree);
        Assert.True(definition.IsRational);
        Assert.False(definition.IsClosed);
        Assert.False(definition.IsPeriodic);
        Assert.Equal(1e-7, definition.KnotTolerance);
        Assert.Equal(2e-7, definition.ControlTolerance);
        Assert.Equal([0d, 0, 0, 1, 1, 1], definition.Knots);
        Assert.Equal([new(13, 20, 8), new(13, 23, 8), new DwgPoint3D(10, 23, 8)], definition.ControlPoints);
        Assert.Equal([1, weight, 1], definition.Weights!);
        var preview = Assert.IsType<double[]>(entity.Geometry);
        Assert.Equal([13d, 20, 8], preview[1..4]);
        Assert.Equal([10d, 23, 8], preview[^3..]);
    }

    [Fact]
    public void Spline_WithDenseRepeatedKnots_RetainsSamplesInsideSpans()
    {
        // Each quadratic span has endpoints at Y = 0 and its midpoint at Y = 1.
        const int spanCount = 1024;
        var knots = new List<double> { 0, 0, 0 };
        var controls = new List<(double X, double Y, double Z, double W)> { (0, 0, 0, 1) };
        for (int i = 0; i < spanCount; i++)
        {
            controls.Add((i + 0.5, 2, 0, 1));
            controls.Add((i + 1, 0, 0, 1));
            if (i < spanCount - 1)
            {
                double knot = (i + 0.5) / spanCount;
                knots.Add(knot);
                knots.Add(knot);
            }
        }

        knots.AddRange([1, 1, 1]);

        var points = SplineEvaluator.Evaluate(2, knots, controls, closed: false);

        Assert.Equal(1025, points.Count);
        Assert.Equal((0d, 0d, 0d), points[0]);
        Assert.Equal((1024d, 0d, 0d), points[^1]);
        Assert.Contains((1.5, 1d, 0d), points);
    }

    [Fact]
    public void Spline_WithAnInteriorCorner_ReachesTheCornerWithoutACut()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("spline-corner-ac1032.dwg"));
        var spline = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Spline);
        var coordinates = Assert.IsType<double[]>(spline.Geometry);
        Assert.Equal(0, coordinates[0]);
        var points = coordinates.Skip(1).Chunk(3).Select(p => new Vector3d(p[0], p[1], p[2])).ToArray();
        Assert.Equal(new Vector3d(0, 0, 0), points[0]);
        Assert.Equal(new Vector3d(2, 2, 0), points[^1]);
        Assert.Contains(new Vector3d(2, 0, 0), points);
        foreach (var point in points)
            Assert.True(Math.Abs(point.Y) < 1e-12 || Math.Abs(point.X - 2) < 1e-12);

        var scene = DwgSceneReader.Read(document,
            new DwgSceneOptions { ModelKey = "spline-corner", LengthUnit = "m" }).Document;
        var element = Assert.Single(scene.Elements, e => e.SourceId == spline.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
        var instance = Assert.Single(scene.Instances, i => i.ElementId == element.Id);
        var geometry = Assert.Single(scene.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.Equal(points, geometry.Vertices);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Face3d_WithZeroFirstZ_PreservesAllCorners(int index)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("face3d-zero-z-ac1032.dwg"));
        var faces = document.Entities.Where(e => e.Kind == DwgEntityKind.Face3d).OrderBy(e => e.Handle).ToArray();
        Assert.Equal(2, faces.Length);
        var face = faces[index];
        double[] expected = index == 0 ? [30, 0, 0, 33, 0, 0, 33, 4, 0, 30, 4, 0] : [10, 2, 0, 13, 2, 2, 13, 6, 2, 10, 6, 0];
        Assert.Equal(expected, face.Geometry!);

        var scene = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "face3d-zero-z" }).Document;
        var element = Assert.Single(scene.Elements, e => e.SourceId == face.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
        var instance = Assert.Single(scene.Instances, i => i.ElementId == element.Id);
        var geometry = Assert.Single(scene.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(4, geometry.Vertices.Count);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        for (int i = 0; i < 4; i++)
            Assert.Equal(new Vector3d(expected[i * 3], expected[i * 3 + 1], expected[i * 3 + 2]), geometry.Vertices[i]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EntityDecoder_GradientColorStopsDoNotShiftHatchBoundary(bool gradient)
    {
        byte[] stream = BuildStream(0x4E, w =>
        {
            WritePackedInt(w, gradient ? 1u : 0u);
            WritePackedInt(w, 0); // reserved
            WritePackedDouble(w, 0.75); // angle
            WritePackedDouble(w, 0.25); // shift
            WritePackedInt(w, 1); // single-color gradient
            WritePackedDouble(w, 0.5); // tint
            WritePackedInt(w, gradient ? 2u : 0u);
            if (gradient)
            {
                // ODA 20.4.75: each stop is BD position, BS index, BL RGB, RC color byte.
                WritePackedDouble(w, 0);
                w.WritePackedShortRaw(5);
                WritePackedInt(w, 0xC20000FF);
                w.WriteRawByte(1);
                WritePackedDouble(w, 1);
                w.WritePackedShortRaw(0);
                WritePackedInt(w, 0xC2FFFF00);
                w.WriteRawByte(0);
            }

            WritePackedDouble(w, 3); // elevation
            WritePackedDouble(w, 0);
            WritePackedDouble(w, 0);
            WritePackedDouble(w, 1); // extrusion
            w.WriteBit(true); // solid fill
            w.WriteBit(false); // associative
            WritePackedInt(w, 1); // one boundary
            WritePackedInt(w, 2); // polyline path
            w.WriteBit(false); // no bulges
            w.WriteBit(true); // closed
            WritePackedInt(w, 4);
            foreach (var (x, y) in new[] { (1d, 2d), (5d, 2d), (5d, 4d), (1d, 4d) })
            {
                w.WriteRawDouble(x);
                w.WriteRawDouble(y);
            }
            WritePackedInt(w, 0); // no boundary handles
            w.WritePackedShortRaw(1); // style
            w.WritePackedShortRaw(1); // pattern type

            // Add the two UTF-16 strings in the R2010+ string stream, followed by
            // its bit length and a final has-strings bit. Pad before the stream.
            string[] names = [gradient ? "LINEAR" : "", "SOLID"];
            int stringBits = names.Sum(name => 18 + name.Length * 16);
            while ((w.BitsUsed + stringBits + 17) % 8 != 0)
                w.WriteBit(false);
            foreach (string name in names)
            {
                w.WritePackedShortRaw((ushort)name.Length);
                foreach (char c in name)
                {
                    w.WriteRawByte((byte)c);
                    w.WriteRawByte((byte)(c >> 8));
                }
            }
            w.WriteRawByte((byte)stringBits);
            w.WriteRawByte((byte)(stringBits >> 8));
            w.WriteBit(true);
        });

        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018));
        var hatch = Assert.IsType<DwgHatchData>(entity.Hatch);
        Assert.Equal("SOLID", hatch.PatternName);
        Assert.True(hatch.IsSolidFill);
        Assert.Equal(gradient, hatch.IsGradient);
        if (gradient)
        {
            var settings = Assert.IsType<DwgHatchGradient>(hatch.Gradient);
            Assert.Equal("LINEAR", settings.Name);
            Assert.Equal(0.75, settings.AngleRadians);
            Assert.Equal(0.25, settings.Shift);
            Assert.True(settings.IsSingleColor);
            Assert.Equal(0.5, settings.Tint);
            Assert.Equal(new DwgHatchGradientStop[] { new(0, 5, 0xC20000FF, 1), new(1, 0, 0xC2FFFF00, 0) }, settings.Stops);
        }
        else
        {
            Assert.Null(hatch.Gradient);
        }
        Assert.Equal(3, hatch.Elevation);
        Assert.Equal(new DwgPoint3D(0, 0, 1), hatch.Extrusion);
        Assert.Equal(1, hatch.Style);
        var loop = Assert.Single(hatch.Loops);
        Assert.True(loop.IsClosed);
        Assert.Equal(new DwgPoint2D[] { new(1, 2), new(5, 2), new(5, 4), new(1, 4) }, loop.Points);
    }

    [Theory]
    [InlineData(0.0, -1.0, 0.0, "M -1 -2 L -4 -2 L -4 -3 L -1 -3 Z")]
    [InlineData(0.6, 0.8, 1.0, null)]
    public void Svg_ProjectsHatchAndItsDecodedLwPolylineBoundaryTogether(
        double normalY, double normalZ, double bulge, string? expectedPath)
    {
        var stream = BuildStream(0x4D, w =>
        {
            w.WritePackedShortRaw(0x219); // closed, bulges, elevation, extrusion
            WritePackedDouble(w, 5);
            WritePackedDouble(w, 0);
            WritePackedDouble(w, normalY);
            WritePackedDouble(w, normalZ);
            WritePackedInt(w, 4);
            WritePackedInt(w, 1);
            w.WriteRawDouble(1);
            w.WriteRawDouble(2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 2);
            WriteNewDouble(w, 4);
            WriteNewDouble(w, 3);
            WriteNewDouble(w, 1);
            WriteNewDouble(w, 3);
            WritePackedDouble(w, bulge);
        });
        var info = Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true));
        var boundary = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, stream, 2018));
        var points = new List<DwgPoint2D> { new(1, 2) };
        if (bulge != 0)
        {
            // Semicircle below the chord, sampled at the same 10-degree interval as a DWG hatch.
            for (int step = 1; step < 18; step++)
            {
                double angle = Math.PI * step / 18;
                points.Add(new(2.5 - 1.5 * Math.Cos(angle), 2 - 1.5 * Math.Sin(angle)));
            }
        }

        points.AddRange([new(4, 2), new(4, 3), new(1, 3)]);
        var hatch = new DwgEntity
        {
            Handle = 2,
            TypeCode = 0x4E,
            TypeName = "HATCH",
            Kind = DwgEntityKind.Hatch,
            Hatch = new DwgHatchData
            {
                IsSolidFill = true,
                IsAssociative = true,
                Elevation = 5,
                Extrusion = new(0, normalY, normalZ),
                Loops = [new DwgHatchLoop { Flags = 2, Points = points }],
            },
        };
        var doc = new DwgDocument("synthetic.dwg", new DwgFileHeader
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
        }, [hatch, boundary]);

        // The same decoded boundary must also coincide with the hatch in the 3D scene.
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "ocs" }).Document;
        var boundaryElement = Assert.Single(scene.Elements, element => element.Category == "LWPOLYLINE");
        var instance = Assert.Single(scene.Instances, instance => instance.ElementId == boundaryElement.Id);
        var geometry = Assert.Single(scene.Geometries, geometry => geometry.Id == instance.GeometryId);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        // For these normals OCS X = -world X and OCS Y = (0, -normalZ, normalY).
        // Derive the expected axes directly rather than calling the production OCS helper.
        double axisY = -normalZ;
        double axisZ = normalY;
        Vector3d Lift(double x, double y) => new(-x, axisY * y + normalY * 5, axisZ * y + normalZ * 5);
        foreach (var corner in new[] { Lift(1, 2), Lift(4, 2), Lift(4, 3), Lift(1, 3) })
            Assert.Contains(geometry.Vertices, vertex => (vertex - corner).Length < 1e-9);
        Assert.All(geometry.Vertices, vertex =>
            Assert.Equal(5.0, vertex.Y * normalY + vertex.Z * normalZ, 9));
        if (bulge != 0)
            Assert.Contains(geometry.Vertices, vertex => (vertex - Lift(2.5, 0.5)).Length < 1e-9);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var paths = System.Xml.Linq.XDocument.Load(svg).Descendants("{http://www.w3.org/2000/svg}path").ToArray();
        Assert.Equal(2, paths.Length);
        string hatchPath = (string)paths[0].Attribute("d")!;
        string boundaryPath = (string)paths[1].Attribute("d")!;
        if (expectedPath is not null)
        {
            Assert.Equal(expectedPath, hatchPath);
            Assert.Equal(hatchPath, boundaryPath);
        }
        else
        {
            // The hatch is still tessellated; the outline now follows the same circle with true SVG arcs.
            Assert.Contains("L -2.5 -2.6", hatchPath, StringComparison.Ordinal);
            Assert.Equal("matrix(1 0 0 1 -1 -1.4)", (string?)paths[1].Attribute("transform"));
            Assert.StartsWith("M 0 -0 A ", boundaryPath, StringComparison.Ordinal);
            Assert.EndsWith("-3 -0 L -3 0.8 L 0 0.8 Z", boundaryPath, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LegacyPolylines_JsonPreservesStoredDefaultAndVertexWidthPairs()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("legacy-widths-ac1032.dwg"));
        using var output = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, output, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(output.ToArray());
        var rows = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "POLYLINE_2D").ToArray();
        Assert.Equal(2, rows.Length);
        var defaults = rows[0].GetProperty("polylineDefaultWidths");
        Assert.Equal(0.75, defaults.GetProperty("start").GetDouble());
        Assert.Equal(1.25, defaults.GetProperty("end").GetDouble());
        var widths = rows[0].GetProperty("polylineVertexWidths").EnumerateArray()
            .Select(w => new DwgPoint2D(w.GetProperty("start").GetDouble(), w.GetProperty("end").GetDouble())).ToArray();
        Assert.Equal(new DwgPoint2D[] { new(0.5, 0.5), new(0.125, 0.875), new(0, 0) }, widths);
        Assert.False(rows[1].TryGetProperty("polylineDefaultWidths", out _));
        Assert.False(rows[1].TryGetProperty("polylineVertexWidths", out _));
        var polylines = doc.Entities.Where(e => e.TypeCode == 0x0F).OrderBy(e => e.Handle).ToArray();
        Assert.Equal(new DwgPoint2D(0.75, 1.25), polylines[0].PolylineDefaultWidths);
        Assert.Equal(widths, polylines[0].PolylineVertexWidths);
        Assert.Null(polylines[1].PolylineDefaultWidths);
        Assert.Null(polylines[1].PolylineVertexWidths);
        Assert.All(doc.Entities.Where(e => e.TypeCode == 0x0F), e =>
            Assert.Equal(new double[] { 1, 5, 1, 2, 0, 4, 2, 0.25, 4, 3, 0 }, e.Geometry));
    }

    [Fact]
    public void LegacyPolylines_JsonRetainsHeaderAndVertexRoleFlagsInAssemblyOrder()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("legacy-polyline-flags-ac1032.dwg"));
        var polylines = doc.Entities.Where(e => e.TypeCode == 0x0F).OrderBy(e => e.Handle).ToArray();
        Assert.Equal(3, polylines.Length);
        Assert.Equal(new uint?[] { 1, 129, 5 }, polylines.Select(p => p.Polyline2dFlags));
        Assert.Equal(new uint?[] { 0, 0, 6 }, polylines.Select(p => p.Polyline2dCurveType));
        Assert.Equal(new byte[] { 0, 0, 0 }, polylines[0].Polyline2dVertexFlags);
        Assert.Equal(new byte[] { 0, 0, 0 }, polylines[1].Polyline2dVertexFlags);
        Assert.Equal(new byte[] { 16, 8, 16 }, polylines[2].Polyline2dVertexFlags);
        Assert.All(polylines, p => Assert.Equal(1, p.Geometry![0]));

        using var output = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, output, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(output.ToArray());
        var rows = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "POLYLINE_2D").ToArray();
        Assert.False(rows[0].TryGetProperty("polyline2dFlags", out _));
        Assert.False(rows[0].TryGetProperty("polyline2dCurveType", out _));
        Assert.False(rows[0].TryGetProperty("polyline2dVertexFlags", out _));
        Assert.Equal(129, rows[1].GetProperty("polyline2dFlags").GetInt32());
        Assert.False(rows[1].TryGetProperty("polyline2dCurveType", out _));
        Assert.False(rows[1].TryGetProperty("polyline2dVertexFlags", out _));
        Assert.Equal(5, rows[2].GetProperty("polyline2dFlags").GetInt32());
        Assert.Equal(6, rows[2].GetProperty("polyline2dCurveType").GetInt32());
        Assert.Equal(new byte[] { 16, 8, 16 },
            rows[2].GetProperty("polyline2dVertexFlags").EnumerateArray().Select(f => f.GetByte()));
    }

    [Fact]
    public void LegacyPolylines_JsonRetainsPlaneAndSignedThicknessAfterAssembly()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("legacy-thickness-ac1032.dwg"));
        var polylines = doc.Entities.Where(e => e.TypeCode == 0x0F).OrderBy(e => e.Handle).ToArray();
        Assert.Equal(3, polylines.Length);
        using var output = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, output, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(output.ToArray());
        var rows = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "POLYLINE_2D").ToArray();
        Assert.Equal(3, rows.Length);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), Normal(rows[0]));
        Assert.Equal(new DwgPoint3D(0, 0, -1), Normal(rows[1]));
        Assert.Equal(new[] { 2.5, -1.5, 0 }, polylines.Select(p => p.PolylineThickness));
        Assert.Equal(2.5, rows[0].GetProperty("polylineThickness").GetDouble());
        Assert.Equal(-1.5, rows[1].GetProperty("polylineThickness").GetDouble());
        Assert.False(rows[2].TryGetProperty("polylineExtrusion", out _));
        Assert.False(rows[2].TryGetProperty("polylineThickness", out _));
        Assert.All(polylines, entity => Assert.Equal(new double[] { 1, 5, 1, 2, 0, 4, 2, 0.25, 4, 3, 0 }, entity.Geometry));
        static DwgPoint3D Normal(JsonElement row)
        {
            var normal = row.GetProperty("polylineExtrusion");
            return new(normal.GetProperty("x").GetDouble(), normal.GetProperty("y").GetDouble(), normal.GetProperty("z").GetDouble());
        }
    }

    [Fact]
    public void LegacyPolylines_PreserveOcsThroughVertexAssemblyAndExports()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("legacy-polyline-ocs-ac1032.dwg"));
        var polylines = doc.Entities.Where(e => e.TypeCode == 0x0F).OrderBy(e => e.Handle).ToArray();
        Assert.Equal(3, polylines.Length);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), polylines[0].PolylineExtrusion);
        Assert.Equal(new DwgPoint3D(0, 0, -1), polylines[1].PolylineExtrusion);
        Assert.Null(polylines[2].PolylineExtrusion);
        Assert.All(polylines, entity => Assert.Equal([1, 5, 1, 2, 0, 4, 2, 0, 4, 3, 0], entity.Geometry!));

        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "legacy-ocs" }).Document;
        Vector3d[][] corners =
        [
            [new(-1, 1.4, 5.2), new(-4, 1.4, 5.2), new(-4, 0.6, 5.8)],
            [new(-1, 2, -5), new(-4, 2, -5), new(-4, 3, -5)],
            [new(1, 2, 5), new(4, 2, 5), new(4, 3, 5)],
        ];
        for (int i = 0; i < polylines.Length; i++)
        {
            var element = Assert.Single(scene.Elements, e => e.SourceId == polylines[i].Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
            var instance = Assert.Single(scene.Instances, inst => inst.ElementId == element.Id);
            var geometry = Assert.Single(scene.Geometries, g => g.Id == instance.GeometryId);
            Assert.Equal(SceneTopology.Lines, geometry.Topology);
            foreach (var vertex in corners[i])
                Assert.Contains(geometry.Vertices, actual => (actual - vertex).Length < 1e-9);
            Assert.All(geometry.Vertices, actual => Assert.Contains(corners[i], vertex => (actual - vertex).Length < 1e-9));
        }

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var paths = System.Xml.Linq.XDocument.Load(svg).Descendants("{http://www.w3.org/2000/svg}path")
            .Select(p => (string)p.Attribute("d")!).ToArray();
        Assert.Equal(3, paths.Length);
        Assert.Contains("M -1 -1.4 L -4 -1.4 L -4 -0.6 Z", paths);
        Assert.Contains("M -1 -2 L -4 -2 L -4 -3 Z", paths);
        Assert.Contains("M 1 -2 L 4 -2 L 4 -3 L 1 -2 Z", paths);
    }

    [Theory]
    [InlineData(0x11, 0.6, 0.8)]
    [InlineData(0x12, 0.0, -1.0)]
    public void CircularEntity_ProjectsOcsIntoSceneAndSvg(ushort type, double normalY, double normalZ)
    {
        var stream = BuildStream(type, w =>
        {
            WritePackedDouble(w, 2);
            WritePackedDouble(w, 3);
            WritePackedDouble(w, 5);
            WritePackedDouble(w, 4);
            w.WriteBit(true); // zero thickness
            w.WriteBit(false); // explicitly stored extrusion
            WritePackedDouble(w, 0);
            WritePackedDouble(w, normalY);
            WritePackedDouble(w, normalZ);
            if (type == 0x11)
            {
                WritePackedDouble(w, 0);
                WritePackedDouble(w, Math.PI / 2);
            }
        });
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            Assert.Single(ObjectStreamWalker.Walk(stream, r2010Plus: true)), stream, 2018));
        Assert.Equal(type == 0x11 ? DwgEntityKind.Arc : DwgEntityKind.Circle, entity.Kind);
        Assert.Equal(new DwgPoint3D(0, normalY, normalZ), entity.CircularExtrusion);
        var doc = new DwgDocument("circular-ocs.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Family = DwgContainerFamily.R2004Family, Year = 2018 },
            MaintenanceVersion = 0, PreviewOffset = 0, Codepage = 30,
        }, [entity]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "circular-ocs" }).Document;
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        // For these normals OCS X = -world X and OCS Y = (0,-normalZ,normalY).
        Vector3d Lift(double x, double y) => new(-x, -normalZ * y + normalY * 5, normalY * y + normalZ * 5);
        var first = Lift(6, 3);
        Assert.True((first - geometry.Vertices[0]).Length < 1e-9);
        Assert.All(geometry.Vertices, point =>
        {
            Assert.Equal(5.0, point.Y * normalY + point.Z * normalZ, 9);
            Assert.Equal(4.0, (point - Lift(2, 3)).Length, 9);
        });
        if (type == 0x11)
            Assert.True((Lift(2, 7) - geometry.Vertices[^1]).Length < 1e-9);
        else
            Assert.Contains(geometry.Vertices, point => (point - Lift(-2, 3)).Length < 1e-9);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var svgDocument = System.Xml.Linq.XDocument.Load(svg);
        if (type == 0x11)
        {
            var path = Assert.Single(svgDocument.Descendants("{http://www.w3.org/2000/svg}path"));
            string data = (string)path.Attribute("d")!;
            var tokens = data.Split(' ');
            static double Coordinate(string value) => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal("M", tokens[0]);
            Assert.Equal("matrix(1 0 0 1 -2 -0.5999999999999996)", (string?)path.Attribute("transform"));
            Assert.Equal(-4, Coordinate(tokens[1]), 9);
            Assert.Equal(0, Coordinate(tokens[2]), 9);
            Assert.Equal("A", tokens[3]);
            Assert.Equal(4, Coordinate(tokens[4]), 9);
            Assert.Equal(3.2, Coordinate(tokens[5]), 9);
            Assert.Equal("0", tokens[8]); // Sweep flag includes the SVG Y flip.
            Assert.Equal(0, Coordinate(tokens[^2]), 9);
            Assert.Equal(3.2, Coordinate(tokens[^1]), 9);
        }
        else
        {
            var circle = Assert.Single(svgDocument.Descendants("{http://www.w3.org/2000/svg}circle"));
            Assert.Equal("-2", (string?)circle.Attribute("cx"));
            Assert.Equal("-3", (string?)circle.Attribute("cy"));
            Assert.Equal("4", (string?)circle.Attribute("r"));
            Assert.Empty(svgDocument.Descendants("{http://www.w3.org/2000/svg}path"));
        }

        using var jsonStream = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, jsonStream, DwgIO.Json.DwgJsonExportOptions.Default);
        jsonStream.Position = 0;
        using var json = JsonDocument.Parse(jsonStream);
        var normal = json.RootElement.GetProperty("entities")[0].GetProperty("circularExtrusion");
        Assert.Equal(0.0, normal.GetProperty("x").GetDouble());
        Assert.Equal(normalY, normal.GetProperty("y").GetDouble());
        Assert.Equal(normalZ, normal.GetProperty("z").GetDouble());
    }

    [Theory]
    [InlineData(0, false, "M 0 -1 L 4 -1 L 4 -4 L 0 -4 Z")]
    [InlineData(2, false, "M 4 -4 L 0 -4 L 0 -1 L 4 -1")]
    [InlineData(5, false, "M 4 -1 L 4 -4 M 0 -4 L 0 -1")]
    [InlineData(8, true, "M 0 -1 L 4 -1 L 4 -4")]
    [InlineData(15, false, null)]
    public void Face3d_PreservesHiddenEdgesWithoutRemovingTheSurface(ushort flags, bool triangle, string? expectedPath)
    {
        byte[] stream = BuildStream(0x1C, w =>
        {
            w.WriteBit(flags == 0); // no edge mask when all edges are visible
            w.WriteBit(false); // first Z is present
            w.WriteRawDouble(0); w.WriteRawDouble(1); w.WriteRawDouble(1);
            WriteNewDouble(w, 4); WriteNewDouble(w, 1); WriteNewDouble(w, 1);
            WriteNewDouble(w, 4); WriteNewDouble(w, 4); WriteNewDouble(w, 1);
            WriteNewDouble(w, triangle ? 4 : 0); WriteNewDouble(w, 4); WriteNewDouble(w, 1);
            if (flags != 0) w.WritePackedShortRaw(flags);
        });
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            Assert.Single(ObjectStreamWalker.Walk(stream, true)), stream, 2018));
        var doc = new DwgDocument("face-edges.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Family = DwgContainerFamily.R2004Family, Year = 2018 },
            MaintenanceVersion = 0, PreviewOffset = 0, Codepage = 30,
        }, [entity]);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var paths = System.Xml.Linq.XDocument.Load(svg).Descendants("{http://www.w3.org/2000/svg}path");
        if (expectedPath is null) Assert.Empty(paths);
        else Assert.Equal(expectedPath, (string?)Assert.Single(paths).Attribute("d"));

        Assert.Equal((byte)flags, entity.FaceInvisibleEdges);
        using var jsonStream = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, jsonStream, DwgIO.Json.DwgJsonExportOptions.Default);
        jsonStream.Position = 0;
        using var json = JsonDocument.Parse(jsonStream);
        bool hasMask = json.RootElement.GetProperty("entities")[0].TryGetProperty("faceInvisibleEdges", out var mask);
        Assert.Equal(flags != 0, hasMask);
        if (hasMask) Assert.Equal(flags, mask.GetUInt16());

        var geometry = Assert.Single(DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "face-edges" }).Document.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(triangle ? 3 : 6, geometry.Indices.Count);
    }

    [Theory]
    [InlineData(0x1F, 0.6, 0.8, -2.5)]
    [InlineData(0x20, 0.0, -1.0, 3.5)]
    public void PlanarSolid_ProjectsStoredCornersIntoSceneAndSvg(ushort type, double normalY, double normalZ, double thickness)
    {
        byte[] stream = BuildStream(type, w =>
        {
            w.WriteBit(false);
            WritePackedDouble(w, thickness);
            WritePackedDouble(w, 3);
            foreach (double value in new double[] { 0, 0, 4, 0, 0, 2, 4, 2 })
                w.WriteRawDouble(value);
            w.WriteBit(false);
            WritePackedDouble(w, 0);
            WritePackedDouble(w, normalY);
            WritePackedDouble(w, normalZ);
        });
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            Assert.Single(ObjectStreamWalker.Walk(stream, true)), stream, 2018));
        Assert.Equal(new DwgPoint3D(0, normalY, normalZ), entity.SolidExtrusion);
        Assert.Equal(thickness, entity.SolidThickness);
        Assert.Equal(new double[] { 0, 0, 3, 4, 0, 3, 0, 2, 3, 4, 2, 3 }, entity.Geometry!);
        var doc = new DwgDocument("solid-ocs.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Family = DwgContainerFamily.R2004Family, Year = 2018 },
            MaintenanceVersion = 0, PreviewOffset = 0, Codepage = 30,
        }, [entity]);
        var geometry = Assert.Single(DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "solid-ocs" }).Document.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Vector3d Lift(double x, double y) => new(-x, -normalZ * y + normalY * 3, normalY * y + normalZ * 3);
        foreach (var expected in new[] { Lift(0, 0), Lift(4, 0), Lift(0, 2), Lift(4, 2) })
            Assert.Contains(geometry.Vertices, actual => (actual - expected).Length < 1e-9);
        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var path = Assert.Single(System.Xml.Linq.XDocument.Load(svg).Descendants("{http://www.w3.org/2000/svg}path"));
        Assert.Equal(type == 0x1F ? "M 0 -1.8 L -4 -1.8 L -4 -0.2 L 0 -0.2 Z" : "M 0 0 L -4 0 L -4 -2 L 0 -2 Z",
            (string?)path.Attribute("d"));
        using var jsonStream = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, jsonStream, DwgIO.Json.DwgJsonExportOptions.Default);
        jsonStream.Position = 0;
        using var json = JsonDocument.Parse(jsonStream);
        var normal = json.RootElement.GetProperty("entities")[0].GetProperty("solidExtrusion");
        Assert.Equal(0, normal.GetProperty("x").GetDouble());
        Assert.Equal(normalY, normal.GetProperty("y").GetDouble());
        Assert.Equal(normalZ, normal.GetProperty("z").GetDouble());
    }

    [Fact]
    public void SceneSvgAndViewer_RenderPolylineEllipseSolidAndTrueColor()
    {
        var doc = new DwgDocument(
            "entities.dwg",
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
            [
                new DwgEntity
                {
                    Handle = 0x10,
                    TypeCode = 0x4D,
                    TypeName = "LWPOLYLINE",
                    Kind = DwgEntityKind.Polyline,
                    Geometry = [1.0, 0.0, 0.0, 0.0, 1.0, 10.0, 0.0, 0.0, 10.0, 10.0, 0.0],
                    ColorIndex = 256,
                    TrueColorRgb = 0x112233u,
                },
                new DwgEntity
                {
                    Handle = 0x11,
                    TypeCode = 0x23,
                    TypeName = "ELLIPSE",
                    Kind = DwgEntityKind.Ellipse,
                    Geometry = [5.0, 5.0, 0.0, 4.0, 0.0, 0.0, 0.5, 0.0, Math.Tau, 0.0, 1.0, 0.0],
                    ColorIndex = 3,
                },
                new DwgEntity
                {
                    Handle = 0x12,
                    TypeCode = 0x1F,
                    TypeName = "SOLID",
                    Kind = DwgEntityKind.Solid,
                    Geometry = [0, 0, 0, 2, 0, 0, 0, 2, 0, 2, 2, 0],
                    ColorIndex = 1,
                },
            ]);

        // IOScene
        var sceneResult = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "entities" });
        Assert.Equal(3, sceneResult.ElementsWithGeometry);
        Assert.DoesNotContain(sceneResult.Document.Validate(), d => d.Severity == SceneSeverity.Error);
        Assert.Equal(new RgbaColor(0x11, 0x22, 0x33), sceneResult.Document.Instances[0].Color);
        Assert.Equal(SceneTopology.Lines, sceneResult.Document.Geometries[0].Topology);
        Assert.True(sceneResult.Document.Geometries[0].Vertices.Count > 10); // bulge tessellated
        Assert.Equal(SceneTopology.Lines, sceneResult.Document.Geometries[1].Topology);
        var ellipseVertices = sceneResult.Document.Geometries[1].Vertices;
        Assert.All(ellipseVertices, vertex => Assert.Equal(5.0, vertex.Y));
        Assert.Equal(-2.0, ellipseVertices.Min(vertex => vertex.Z), 10);
        Assert.Equal(2.0, ellipseVertices.Max(vertex => vertex.Z), 10);
        Assert.Equal(SceneTopology.Triangles, sceneResult.Document.Geometries[2].Topology);
        Assert.Equal(new Vector3d(2.0, 2.0, 0.0), sceneResult.Document.Geometries[2].Vertices[2]);

        // SVG
        using var svgStream = new MemoryStream();
        DwgSvgExporter.Write(doc, svgStream);
        string svg = Encoding.UTF8.GetString(svgStream.ToArray());
        Assert.Contains("stroke=\"#112233\"", svg, StringComparison.Ordinal);
        Assert.Contains("A ", svg, StringComparison.Ordinal); // bulge arc in SVG path

        // Unified IOViewer HTML keeps entity geometries and colors natively.
        string htmlPath = Path.Combine(_directory, "entities.html");
        Export.DwgViewerExport.SaveViewer(doc, htmlPath, viewerOptions: new DwgViewerOptions { Mode = DwgViewerMode.Cad2D });
        string html = File.ReadAllText(htmlPath);
        Assert.Contains("id=\"ioviewer-meta\"", html, StringComparison.Ordinal);
        Assert.Contains("\"lines\":{\"count\":2", html, StringComparison.Ordinal);
        Assert.Contains("\"instances\":{\"count\":1", html, StringComparison.Ordinal);
        Assert.Contains("\"initial2DMode\":true", html, StringComparison.Ordinal);
    }

    private static byte[] BuildStream(ushort typeCode, Action<RecordBitWriter> writeBody, ushort colorValue = 2,
        Action<RecordBitWriter>? writeHandleStream = null)
    {
        var w = new RecordBitWriter();
        w.WriteRawByte(0xCA);
        w.WriteRawByte(0x0D);
        w.WriteRawByte(0x00);
        w.WriteRawByte(0x00);
        w.WriteRecord(p =>
        {
            p.WriteRawByte(0x00); // R2010+ handle-stream size placeholder
            p.WriteTwoBits(0);
            p.WriteRawByte((byte)typeCode);
            p.WriteHandle(0, 1);
            p.WriteTwoBits(2); // no extended data
            p.WriteBit(false); // no graphics
            p.WriteTwoBits(2); // model space
            p.WriteTwoBits(2); // 0 reactors
            p.WriteBit(false); // no xdict
            p.WriteBit(false); // no AcDs (R2013+)
            if (colorValue == 2)
            {
                p.WriteTwoBits(2); // BYBLOCK
            }
            else
            {
                p.WritePackedShortRaw(colorValue);
                if ((colorValue & 0x8000) != 0)
                {
                    WritePackedInt(p, 0x00123456);
                }
            }

            p.WriteTwoBits(1); // ltscale = 1.0
            p.WriteTwoBits(0); // lt flags
            p.WriteTwoBits(0); // plot style flags
            p.WriteTwoBits(0); // material flags
            p.WriteRawByte(0); // shadow flags
            p.WriteBit(false); // full visual style
            p.WriteBit(false); // face visual style
            p.WriteBit(false); // edge visual style
            p.WriteTwoBits(2); // invisibility 0
            p.WriteRawByte(0); // lineweight
            writeBody(p);
            if (writeHandleStream is not null)
            {
                int dataEndBit = p.BitsUsed;
                writeHandleStream(p);
                int handleStreamBits = p.BytesUsed * 8 - dataEndBit;
                p.PatchRawByte(0, (byte)handleStreamBits);
            }
        });
        return w.ToArray();
    }

    private static void WritePackedInt(RecordBitWriter w, uint value)
    {
        w.WriteTwoBits(0);
        w.WriteRawByte((byte)(value & 0xFF));
        w.WriteRawByte((byte)((value >> 8) & 0xFF));
        w.WriteRawByte((byte)((value >> 16) & 0xFF));
        w.WriteRawByte((byte)((value >> 24) & 0xFF));
    }

    private static void WritePackedDouble(RecordBitWriter w, double value)
    {
        if (value == 0.0)
        {
            w.WriteTwoBits(2);
            return;
        }

        if (value == 1.0)
        {
            w.WriteTwoBits(1);
            return;
        }

        w.WriteTwoBits(0);
        w.WriteRawDouble(value);
    }

    private static void WriteNewDouble(RecordBitWriter w, double value)
    {
        w.WriteTwoBits(3);
        w.WriteRawDouble(value);
    }
}
