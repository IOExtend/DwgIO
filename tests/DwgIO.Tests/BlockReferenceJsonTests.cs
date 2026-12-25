using System.Text.Json;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>Block name, placement and attributes of INSERT and MINSERT in the JSON export (#25).</summary>
public class BlockReferenceJsonTests
{
    [Theory]
    [InlineData("AC1018")]
    [InlineData("AC1024")]
    [InlineData("AC1027")]
    [InlineData("AC1032")]
    public void PublicDrawing_WritesBlockPlacementAndAttributes(string signature)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing($"block-references-{signature.ToLowerInvariant()}.dwg"));
        Assert.Equal(signature, doc.Version.Magic);
        Assert.DoesNotContain(doc.Diagnostics, d => d.StartsWith("entity ", StringComparison.Ordinal));

        using var json = JsonDocument.Parse(doc.ToJson());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray().ToArray();
        var references = entities.Where(e => e.GetProperty("kind").GetString() == "Insert").ToArray();
        Assert.Equal(3, references.Length);

        var plain = Assert.Single(references, e => Text(e, "type") == "INSERT" && Text(e, "block") == "Symbol");
        AssertPlacement(plain, new(10, 20, 30), new(2, 3, 4), Math.PI / 6, new(0, 0.6, 0.8));
        AssertNoGrid(plain);
        Assert.Equal(0, plain.GetProperty("attributes").GetArrayLength());

        var attributed = Assert.Single(references, e => Text(e, "block") == "Door");
        AssertPlacement(attributed, new(100, 50, 0), new(1, 1, 1), 0, new(0, 0, 1));
        AssertNoGrid(attributed);
        AssertAttributes(entities, attributed, ("MARK", "D-101"), ("SIZE", "900 x 2100 \u00D8"));

        var array = Assert.Single(references, e => Text(e, "type") == "MINSERT");
        Assert.Equal("Symbol", Text(array, "block"));
        AssertPlacement(array, new(0, 100, 0), new(1, 1, 1), Math.PI / 2, new(0, 0, 1));
        AssertGrid(array, 3, 2, 7, 11);
        Assert.Equal(0, array.GetProperty("attributes").GetArrayLength());
    }

    [Fact]
    public void PublicDrawing_WithoutAttributes_WritesAnEmptyList()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("nonzero-block-base-ac1032.dwg"));
        using var json = JsonDocument.Parse(doc.ToJson());
        var references = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("kind").GetString() == "Insert")
            .OrderBy(e => e.GetProperty("insert").GetProperty("insertionPoint").GetProperty("x").GetDouble()).ToArray();

        Assert.Equal(2, references.Length);
        AssertPlacement(references[0], new(10, 20, 30), new(1, 1, 1), 0, new(0, 0, 1));
        AssertPlacement(references[1], new(40, 50, 60), new(2, 3, 4), Math.PI / 2, new(0, 0, 1));
        Assert.All(references, e =>
        {
            Assert.Equal("Marker", Text(e, "block"));
            Assert.Equal(0, e.GetProperty("attributes").GetArrayLength());
        });
    }

    [Fact]
    public void PublicDrawing_ArrayWithAttributes_WritesGridAndValues()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("minsert-attributes-ac1032.dwg"));
        using var json = JsonDocument.Parse(doc.ToJson());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray().ToArray();
        var array = Assert.Single(entities, e => e.GetProperty("kind").GetString() == "Insert");

        Assert.Equal("Marker", Text(array, "block"));
        AssertPlacement(array, new(10, 20, 30), new(2, 3, 1), Math.PI / 2, new(0, 0.6, 0.8));
        AssertGrid(array, 2, 2, 7, 11);
        AssertAttributes(entities, array, ("ID", "ARRAY_LABEL"));
    }

    [Fact]
    public void Write_UnresolvedNameAndNonFiniteValues_OmitsTheNameAndWritesNulls()
    {
        var reference = new DwgEntity
        {
            Handle = 0x10,
            TypeCode = 0x07,
            TypeName = "INSERT",
            Kind = DwgEntityKind.Insert,
            Insert = new DwgInsertData
            {
                InsertionPoint = new DwgPoint3D(1, double.NaN, 3),
                Scale = new DwgPoint3D(1, 1, double.PositiveInfinity),
                Rotation = double.NaN,
                Extrusion = new DwgPoint3D(0, 0, 1),
                HasAttributes = false,
            },
        };
        var definition = new DwgEntity
        {
            Handle = 0x20, TypeCode = 0x04, TypeName = "BLOCK", Kind = DwgEntityKind.Block, BlockName = "DOOR",
        };
        var header = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
            Codepage = 30, MaintenanceVersion = 0, PreviewOffset = 0,
        };

        using var json = JsonDocument.Parse(new DwgDocument("synthetic.dwg", header, [reference, definition]).ToJson());
        var entities = json.RootElement.GetProperty("entities");
        var insert = entities[0].GetProperty("insert");

        Assert.False(entities[0].TryGetProperty("block", out _));
        Assert.Equal(JsonValueKind.Null, insert.GetProperty("insertionPoint").GetProperty("y").ValueKind);
        Assert.Equal(JsonValueKind.Null, insert.GetProperty("scale").GetProperty("z").ValueKind);
        Assert.Equal(JsonValueKind.Null, insert.GetProperty("rotation").ValueKind);
        Assert.Equal(0, entities[0].GetProperty("attributes").GetArrayLength());
        // The members belong to block references only.
        Assert.False(entities[1].TryGetProperty("block", out _));
        Assert.False(entities[1].TryGetProperty("insert", out _));
        Assert.False(entities[1].TryGetProperty("attributes", out _));
    }

    private static string? Text(JsonElement entity, string name) => entity.GetProperty(name).GetString();

    private static void AssertPlacement(JsonElement entity, DwgPoint3D point, DwgPoint3D scale, double rotation,
        DwgPoint3D extrusion)
    {
        var insert = entity.GetProperty("insert");
        AssertPoint(point, insert.GetProperty("insertionPoint"));
        AssertPoint(scale, insert.GetProperty("scale"));
        Assert.Equal(rotation, insert.GetProperty("rotation").GetDouble(), 12);
        AssertPoint(extrusion, insert.GetProperty("extrusion"));
    }

    private static void AssertPoint(DwgPoint3D expected, JsonElement point)
    {
        Assert.Equal(expected.X, point.GetProperty("x").GetDouble(), 12);
        Assert.Equal(expected.Y, point.GetProperty("y").GetDouble(), 12);
        Assert.Equal(expected.Z, point.GetProperty("z").GetDouble(), 12);
    }

    private static void AssertGrid(JsonElement entity, int columns, int rows, double columnSpacing, double rowSpacing)
    {
        var insert = entity.GetProperty("insert");
        Assert.Equal(columns, insert.GetProperty("columnCount").GetInt32());
        Assert.Equal(rows, insert.GetProperty("rowCount").GetInt32());
        Assert.Equal(columnSpacing, insert.GetProperty("columnSpacing").GetDouble());
        Assert.Equal(rowSpacing, insert.GetProperty("rowSpacing").GetDouble());
    }

    private static void AssertNoGrid(JsonElement entity)
    {
        var insert = entity.GetProperty("insert");
        foreach (string name in new[] { "columnCount", "rowCount", "columnSpacing", "rowSpacing" })
        {
            Assert.False(insert.TryGetProperty(name, out _), name);
        }
    }

    // Each listed attribute carries its tag and value and points at the ATTRIB entry holding the same data.
    private static void AssertAttributes(JsonElement[] entities, JsonElement reference,
        params (string Tag, string Value)[] expected)
    {
        var attributes = reference.GetProperty("attributes").EnumerateArray().ToArray();
        Assert.Equal(expected, attributes.Select(a => (Text(a, "tag")!, Text(a, "value")!)));
        foreach (var attribute in attributes)
        {
            var entry = Assert.Single(entities, e => Text(e, "handle") == Text(attribute, "handle"));
            Assert.Equal("Attrib", Text(entry, "kind"));
            Assert.Equal(Text(attribute, "tag"), Text(entry.GetProperty("attrib"), "tag"));
            Assert.Equal(Text(attribute, "value"), Text(entry, "text"));
        }
    }
}
