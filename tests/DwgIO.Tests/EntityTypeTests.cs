using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class EntityTypeTests
{
    [Fact]
    public void Dictionary_IsNotAnEntity()
    {
        Assert.Equal("DICTIONARY", EntityDecoder.TypeName(0x2A));
        Assert.False(EntityDecoder.IsEntityCode(0x2A));
    }

    [Theory]
    [InlineData(0x01)] // TEXT
    [InlineData(0x13)] // LINE
    [InlineData(0x2B)] // OLEFRAME
    [InlineData(0x2F)] // MLINE
    public void DrawableFixedCodes_AreEntities(ushort typeCode)
    {
        Assert.True(EntityDecoder.IsEntityCode(typeCode));
    }

    [Theory]
    [InlineData(0x00)] // UNUSED
    [InlineData(0x09)] // reserved in the supported versions
    [InlineData(0x30)] // BLOCK CONTROL OBJ
    public void ObjectsAndOutOfRangeCodes_AreNotEntities(ushort typeCode)
    {
        Assert.False(EntityDecoder.IsEntityCode(typeCode));
    }

    [Theory]
    [InlineData(0x08, "MINSERT")]
    [InlineData(0x0B, "VERTEX_3D")]
    [InlineData(0x14, "DIMENSION_ORDINATE")]
    [InlineData(0x15, "DIMENSION_LINEAR")]
    [InlineData(0x16, "DIMENSION_ALIGNED")]
    [InlineData(0x1D, "POLYLINE_PFACE")]
    [InlineData(0x1F, "SOLID")]
    [InlineData(0x21, "SHAPE")]
    [InlineData(0x23, "ELLIPSE")]
    [InlineData(0x2E, "TOLERANCE")]
    [InlineData(0x31, "BLOCK_RECORD")]
    [InlineData(0x4A, "OLE2FRAME")]
    [InlineData(0x4D, "LWPOLYLINE")]
    [InlineData(0x4E, "HATCH")]
    [InlineData(0x50, "PLACEHOLDER")]
    [InlineData(0x52, "LAYOUT")]
    [InlineData(0x1F2, "PROXY_ENTITY")]
    [InlineData(0x1F3, "PROXY_OBJECT")]
    public void FixedCodes_HaveTheirLibredwgNames(ushort typeCode, string expected)
    {
        Assert.Equal(expected, EntityDecoder.TypeName(typeCode));
        Assert.Equal(expected, DwgObjectTypes.Name(typeCode));
    }

    [Theory]
    [InlineData(0x15)] // DIMENSION_LINEAR
    [InlineData(0x16)] // DIMENSION_ALIGNED
    [InlineData(0x1F)] // SOLID
    [InlineData(0x4D)] // LWPOLYLINE
    [InlineData(0x4E)] // HATCH
    [InlineData(0x4A)] // OLE2FRAME
    [InlineData(0x1F2)] // PROXY_ENTITY
    public void FilledAndLaterDrawableCodes_AreEntities(ushort typeCode)
    {
        Assert.True(EntityDecoder.IsEntityCode(typeCode));
        Assert.True(DwgObjectTypes.IsEntity(typeCode));
    }

    [Theory]
    [InlineData(0x30)] // BLOCK_CONTROL
    [InlineData(0x32)] // LAYER_CONTROL
    [InlineData(0x39)] // LTYPE
    [InlineData(0x48)] // GROUP
    [InlineData(0x4F)] // XRECORD
    [InlineData(0x51)] // VBA_PROJECT
    [InlineData(0x52)] // LAYOUT
    [InlineData(0x1F3)] // PROXY_OBJECT
    public void TableAndControlObjects_AreNotEntities(ushort typeCode)
    {
        Assert.False(EntityDecoder.IsEntityCode(typeCode));
        Assert.False(DwgObjectTypes.IsEntity(typeCode));
    }

    [Fact]
    public void EveryFixedCodeOfTheSpecificationHasANameAndAnExplicitFlag()
    {
        // Every slot of the specification's fixed-type list, the blank ones included.
        ushort[] codes = [.. Enumerable.Range(0, 0x53).Select(code => (ushort)code), 0x1F2, 0x1F3];
        // Spelled out: the flag does not follow from where a code lies.
        ushort[] entities =
        [
            0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x10, 0x11,
            0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, 0x20, 0x21,
            0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x29, 0x2B, 0x2C, 0x2D, 0x2E, 0x2F, 0x4A, 0x4D, 0x4E,
            0x1F2,
        ];

        foreach (ushort code in codes)
        {
            string name = DwgObjectTypes.Name(code);
            Assert.False(name.StartsWith("Object_", StringComparison.Ordinal), $"code 0x{code:X} has no name");
            Assert.True(entities.Contains(code) == DwgObjectTypes.IsEntity(code), $"wrong flag for {name}");
        }

        // One distinct name per code, and no row beyond the specification's list.
        Assert.Equal(codes.Length, DwgObjectTypes.KnownNames.Distinct().Count());
        Assert.Equal(codes.Length, DwgObjectTypes.KnownNames.Count);
    }

    [Theory]
    [InlineData(0x00, "UNUSED")]
    [InlineData(0x09, "RESERVED_09")]
    [InlineData(0x36, "RESERVED_36")]
    [InlineData(0x37, "RESERVED_37")]
    [InlineData(0x3A, "RESERVED_3A")]
    [InlineData(0x3B, "RESERVED_3B")]
    public void UnusedAndReservedCodes_AreNamedObjects(ushort typeCode, string expected)
    {
        Assert.Equal(expected, DwgObjectTypes.Name(typeCode));
        Assert.False(DwgObjectTypes.IsEntity(typeCode));
    }

    [Fact]
    public void UnknownAndClassCodes_FallBack()
    {
        Assert.Equal("Object_53", DwgObjectTypes.Name(0x53));
        Assert.False(DwgObjectTypes.IsEntity(0x53));
        Assert.Equal("Class_502", DwgObjectTypes.Name(502));
        Assert.False(DwgObjectTypes.IsEntity(502)); // without a class it is treated as an object
    }

    [Fact]
    public void ClassCodes_TakeTheirNameAndFlagFromTheDrawingsClasses()
    {
        var classes = new Dictionary<ushort, DwgClassInfo>
        {
            [500] = Class(500, "MULTILEADER", entity: true),
            [501] = Class(501, "DICTIONARYVAR", entity: false),
        };
        var writer = new RecordBitWriter();
        foreach (ushort code in new ushort[] { 500, 501, 502 })
        {
            writer.WriteRecord(record =>
            {
                record.WriteRawByte(0); // R2010+ handle-stream size
                record.WriteTwoBits(2); // object type as a raw short
                record.WriteRawByte((byte)code);
                record.WriteRawByte((byte)(code >> 8));
                record.WriteHandle(0, 1, (ulong)code);
            });
        }

        var objects = ObjectStreamWalker.Walk(writer.ToArray(), r2010Plus: true, classesByCode: classes);

        Assert.Equal(["MULTILEADER", "DICTIONARYVAR", "Class_502"], objects.Select(o => o.TypeName));
        Assert.Equal([true, false, false], objects.Select(o => DwgObjectTypes.IsEntityInDrawing(o.TypeCode, classes)));
        Assert.False(DwgObjectTypes.IsEntityInDrawing(500, classesByCode: null));
    }

    [Fact]
    public void ANamedEntityClass_IsAnEntityWhateverItsItemClassId()
    {
        var classes = new Dictionary<ushort, DwgClassInfo>
        {
            [0x2A] = Class(0x2A, "NAMED", entity: false),
            [500] = Class(500, "NAMED", entity: false),
            [501] = Class(501, "NAMED", entity: true),
            [502] = Class(502, "OTHER", entity: false),
            [503] = Class(503, "OTHER", entity: true),
        };
        HashSet<string> named = ["NAMED"];

        bool[] flags = [.. new ushort[] { 0x2A, 500, 501, 502, 503, 504 }
            .Select(code => DwgObjectTypes.IsEntityInDrawing(code, classes, named))];

        Assert.Equal([false, true, true, false, true, false], flags);
    }

    [Fact]
    public void ClassEntries_DoNotOverrideFixedCodes()
    {
        // A damaged class list can carry any number.
        var classes = new Dictionary<ushort, DwgClassInfo>
        {
            [0x13] = Class(0x13, "BOGUS_OBJECT", entity: false),
            [0x2A] = Class(0x2A, "BOGUS_ENTITY", entity: true),
        };

        Assert.True(DwgObjectTypes.IsEntityInDrawing(0x13, classes));
        Assert.False(DwgObjectTypes.IsEntityInDrawing(0x2A, classes));
    }

    [Fact]
    public void InspectAndJson_CountTypesByTheSameNames()
    {
        var header = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
            Codepage = 30, MaintenanceVersion = 0, PreviewOffset = 0,
        };
        // A class can carry the name of a fixed type, as LAYOUT does here.
        DwgObjectInfo[] records =
        [
            Record(1, 0x52),
            Record(2, 505, "LAYOUT"),
            Record(3, 0x4D),
            Record(4, 0x4E),
            Record(5, 500, "MULTILEADER"),
        ];
        var document = new DwgDocument("synthetic.dwg", header, [], objects: records);

        using var buffer = new MemoryStream();
        DwgJsonExporter.Write(document, buffer, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(buffer.ToArray());
        var byName = json.RootElement.GetProperty("objects").GetProperty("byTypeName").EnumerateObject()
            .Select(p => $"  {p.Name}: {p.Value.GetInt32()}")
            .ToArray();
        using var inspect = new StringWriter();
        Program.InspectDocument(document, inspect);
        var printed = inspect.ToString().ReplaceLineEndings("\n").Split('\n');

        Assert.Equal(["  LAYOUT: 2", "  LWPOLYLINE: 1", "  HATCH: 1", "  MULTILEADER: 1"], byName);
        Assert.All(byName, line => Assert.Contains(line, printed));
    }

    private static DwgClassInfo Class(ushort number, string name, bool entity) => new()
    {
        ClassNumber = number,
        ProxyFlags = 0,
        AppName = "ObjectDBX Classes",
        CppClassName = name,
        DxfName = name,
        ItemClassId = entity ? (ushort)0x1F2 : (ushort)0x1F3,
    };

    private static DwgObjectInfo Record(ulong handle, ushort typeCode, string? className = null) => new()
    {
        TypeCode = typeCode, ClassName = className, Handle = handle, StreamHandle = new DwgHandle(0, 1, handle),
        StreamOffset = 4, SizeBytes = 2, BitsStart = 6, BitsLength = 16,
    };

    [Fact]
    public void Dictionary_IsNotDecoded()
    {
        var info = new DwgObjectInfo
        {
            StreamOffset = 4,
            SizeBytes = 2,
            TypeCode = 0x2A,
            Handle = 0x10,
            StreamHandle = new DwgHandle(0, 1, 0x10),
            BitsStart = 4,
            BitsLength = 16,
        };

        Assert.Null(EntityDecoder.Decode(info, [], 2018));
    }
}
