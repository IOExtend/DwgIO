using System.Globalization;
using System.Text.Json;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>The public tables of a document and the table entries, owner and space of its entities.</summary>
public class DocumentTableTests
{
    private const ulong Model = 0x1F;
    private const ulong Paper = 0x20;
    private const ulong Sheet = 0x21;
    private const ulong Door = 0x22;
    private const ulong Missing = 0xFFFFFF;

    public static TheoryData<string> Drawings =>
    [
        "symbol-tables-ac1018.dwg", "symbol-tables-ac1024.dwg", "symbol-tables-ac1027.dwg", "symbol-tables-ac1032.dwg",
    ];

    [Theory]
    [MemberData(nameof(Drawings))]
    public void DocumentListsItsTables(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));

        Assert.Equal(["0", "Hidden", "Pipes"], Sorted(doc.Layers.Select(l => l.Name)));
        Assert.Equal(["ByBlock", "ByLayer", "Continuous", "Dashed_Test", "Gas_Test"], Sorted(doc.Linetypes.Select(l => l.Name)));
        Assert.Equal(["Notes", "Standard", "Symbols"], Sorted(doc.TextStyles.Select(s => s.Name)));
        Assert.Equal(
            [("*Model_Space", DwgSpace.Model), ("*Paper_Space", DwgSpace.Paper)], doc.Blocks.Select(b => (b.Name, b.Space)));

        var dashes = doc.Linetypes.Single(l => l.Name == "Gas_Test").Dashes;
        Assert.Equal([null, "Notes", "Symbols"], dashes.Select(d => doc.TextStyles.SingleOrDefault(s => s.Handle == d.TextStyleHandle)?.Name));
        Assert.Equal([null, null, 132], dashes.Select(d => d.ShapeNumber));
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void EntitiesResolveLayerLinetypeAndOwner(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));

        Assert.All(doc.Entities, e =>
        {
            Assert.Contains(e.Layer, doc.Layers);
            Assert.Equal((e.LayerHandle, e.LayerName), (e.Layer!.Handle, e.Layer.Name));
            Assert.Contains(e.Linetype, doc.Linetypes);
            Assert.Contains(e.EffectiveLinetype, doc.Linetypes);
            Assert.Equal(e.Space, doc.Blocks.Single(b => b.Handle == e.OwnerHandle).Space);
            Assert.Equal(e.IsModelSpace, e.Space == DwgSpace.Model);
        });

        var lines = doc.Entities.Where(e => e.Kind == DwgEntityKind.Line).ToList();
        AssertLinetype(lines[0], "Pipes", DwgLinetypeSource.ByLayer, "ByLayer", "Gas_Test");
        AssertLinetype(lines[1], "Hidden", DwgLinetypeSource.Explicit, "Gas_Test", "Gas_Test");
        var circle = doc.Entities.Single(e => e.Kind == DwgEntityKind.Circle);
        AssertLinetype(circle, "0", DwgLinetypeSource.Explicit, "Dashed_Test", "Dashed_Test");
        Assert.Equal(DwgSpace.Model, circle.Space);
        Assert.Equal(DwgSpace.Paper, doc.Entities.First(e => e.Kind == DwgEntityKind.Viewport).Space);

        static void AssertLinetype(DwgEntity entity, string layer, DwgLinetypeSource source, string assigned, string effective)
        {
            Assert.Equal(layer, entity.Layer!.Name);
            Assert.Equal(source, entity.LinetypeSource);
            Assert.Equal(assigned, entity.Linetype!.Name);
            Assert.Equal(effective, entity.EffectiveLinetype!.Name);
        }
    }

    [Fact]
    public void EntitiesOfABlockDefinitionAreToldApartFromTheSpaces()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("nonzero-block-base-ac1032.dwg"));

        var marker = doc.Blocks.Single(b => b.Name == "Marker");
        Assert.Equal(DwgSpace.BlockDefinition, marker.Space);
        var line = doc.Entities.Single(e => e.Handle == marker.OwnedEntityHandles.Single());
        Assert.Equal(DwgSpace.BlockDefinition, line.Space);
        Assert.Equal(marker.Handle, line.OwnerHandle);
        Assert.All(doc.Entities.Where(e => e.BlockHeaderHandle == marker.Handle), e => Assert.Equal(DwgSpace.Model, e.Space));
    }

    [Fact]
    public void AnAttributeIsOwnedByItsInsertAndIsInTheSameSpace()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("insert-owned-attribs-ac1032.dwg"));

        var attributes = doc.Entities.Where(e => e.Kind == DwgEntityKind.Attrib).ToList();
        Assert.NotEmpty(attributes);
        Assert.All(attributes, a =>
        {
            var insert = doc.Entities.Single(e => e.Handle == a.OwnerHandle);
            Assert.Equal(DwgEntityKind.Insert, insert.Kind);
            Assert.NotEqual(DwgSpace.Unknown, insert.Space);
            Assert.Equal(insert.Space, a.Space);
        });
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void WithoutLayersTheOtherPropertiesAreStillResolved(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName), new DwgReaderOptions { ReadLayers = false, ReadHeader = false });

        Assert.Empty(doc.Layers);
        var line = doc.Entities.First(e => e.Kind == DwgEntityKind.Line);
        Assert.NotNull(line.LayerHandle);
        Assert.Null(line.Layer);
        Assert.Equal("ByLayer", line.Linetype!.Name);
        Assert.Null(line.EffectiveLinetype);
        Assert.Equal(DwgSpace.Model, line.Space);
    }

    [Fact]
    public void WithoutObjectsTheTablesAreEmpty()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("symbol-tables-ac1032.dwg"), new DwgReaderOptions { ReadObjects = false });

        Assert.Empty(doc.Linetypes);
        Assert.Empty(doc.TextStyles);
        Assert.Empty(doc.Blocks);
    }

    [Fact]
    public void EveryLinetypeSourceIsResolved()
    {
        var tables = Tables();
        ulong Handle(string name) => tables.Linetypes.All.Single(l => l.Name == name).Handle;

        Check(Link(tables, Entity(1, linetype: EntityPropertySource.ByBlock)), DwgLinetypeSource.ByBlock, "ByBlock", "ByBlock");
        Check(Link(tables, Entity(1, linetype: EntityPropertySource.Default)), DwgLinetypeSource.Continuous, "Continuous", "Continuous");

        // Explicit references to the inheriting entries mean the same as the flags.
        Check(Explicit(Handle("ByLayer")), DwgLinetypeSource.ByLayer, "ByLayer", "Gas_Test");
        Check(Explicit(Handle("ByBlock")), DwgLinetypeSource.ByBlock, "ByBlock", "ByBlock");
        Check(Explicit(Handle("Dashed_Test")), DwgLinetypeSource.Explicit, "Dashed_Test", "Dashed_Test");

        // Dangling, null and missing references.
        Check(Explicit(Missing), DwgLinetypeSource.Explicit, null, null);
        Check(Explicit(0), DwgLinetypeSource.Explicit, null, null);
        Check(Link(tables, Entity(1, linetype: EntityPropertySource.Handle)), DwgLinetypeSource.Explicit, null, null);
        Check(Link(tables, Entity(1, layer: null)), DwgLinetypeSource.ByLayer, "ByLayer", null);
        Check(Link(SymbolTables.Empty, Entity(1)), DwgLinetypeSource.ByLayer, null, null);

        DwgEntity Explicit(ulong target) => Link(tables, Entity(1, linetype: EntityPropertySource.Handle, linetypeHandle: target));

        static void Check(DwgEntity entity, DwgLinetypeSource source, string? assigned, string? effective)
        {
            Assert.Equal(source, entity.LinetypeSource);
            Assert.Equal(assigned, entity.Linetype?.Name);
            Assert.Equal(effective, entity.EffectiveLinetype?.Name);
        }
    }

    [Fact]
    public void OwnerAndSpaceFollowTheStoredModeAndOwner()
    {
        DwgEntity[] entities =
        [
            Entity(1, mode: 2), Entity(2, mode: 1), Entity(3, owner: Sheet), Entity(4, owner: Door), Entity(5, owner: Model),
            Entity(6, owner: 4), // attribute or vertex of entity 4
            Entity(7, owner: 1),
        ];

        Link(Tables(), entities);

        Assert.Equal(
            [
                (Model, DwgSpace.Model), (Paper, DwgSpace.Paper), (Sheet, DwgSpace.Paper), (Door, DwgSpace.BlockDefinition),
                (Model, DwgSpace.Model), (4, DwgSpace.BlockDefinition), (1, DwgSpace.Model),
            ],
            entities.Select(e => (e.OwnerHandle!.Value, e.Space)));
    }

    [Fact]
    public void TheSheetThatListsAnEntityOwnsIt()
    {
        DwgEntity[] entities = [Entity(1, mode: 1), Entity(2, mode: 1), Entity(3, mode: 1), Entity(4, mode: 2)];

        // Without a control object, two sheets of the same name leave the active one open.
        var blocks = new BlockTable(null,
        [
            Block(Model, "*Model_Space"), Block(Paper, "*Paper_Space", 1), Block(Sheet, "*Paper_Space", 2, 4), Block(Door, "Door", 3),
        ]);
        EntityLinker.Link(entities, Tables(), blocks, header: null);

        Assert.Equal([Paper, Sheet, null, Model], entities.Select(e => e.OwnerHandle));
        Assert.Equal([DwgSpace.Paper, DwgSpace.Paper, DwgSpace.Paper, DwgSpace.Model], entities.Select(e => e.Space));

        // The list also decides when the active sheet is known.
        blocks = new BlockTable(null, [Block(Paper, "*Paper_Space"), Block(Sheet, "*Paper_Space0", 2)]);
        EntityLinker.Link(entities, Tables(), blocks, header: null);

        Assert.Equal([Paper, Sheet, Paper, null], entities.Select(e => e.OwnerHandle));
    }

    [Fact]
    public void UnresolvedOwnersLeaveTheSpaceUnknown()
    {
        DwgEntity[] entities =
        [
            Entity(1, owner: Missing), Entity(2, owner: 0), Entity(3, owner: 3), Entity(4, owner: 5), Entity(5, owner: 4),
            Entity(6, mode: 3), Entity(7, owner: 1),
        ];

        Link(Tables(), entities);

        Assert.All(entities, e => Assert.Equal(DwgSpace.Unknown, e.Space));
        Assert.Equal([Missing, null, 3, 5, 4, null, 1], entities.Select(e => e.OwnerHandle));

        // Without block records the stored mode still tells the space, but there is no record to name as the owner.
        var direct = Entity(1, mode: 2);
        EntityLinker.Link([direct], SymbolTables.Empty, BlockTable.Empty, header: null);
        Assert.Equal(DwgSpace.Model, direct.Space);
        Assert.Null(direct.OwnerHandle);
    }

    [Fact]
    public void AnEntityThatWasNotReadFromADrawingHasNoResolvedProperties()
    {
        var entity = new DwgEntity { Handle = 1, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line };

        Link(Tables(), entity);

        Assert.Null(entity.LinetypeSource);
        Assert.Null(entity.Linetype);
        Assert.Equal(DwgSpace.Unknown, entity.Space);
        Assert.Null(entity.OwnerHandle);
    }

    [Fact]
    public void JsonListsTheBlocks()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("nonzero-block-base-ac1032.dwg"));

        using var json = JsonDocument.Parse(doc.ToJson());

        var blocks = json.RootElement.GetProperty("blocks").EnumerateArray().ToList();
        Assert.Equal(doc.Blocks.Select(b => b.Name), blocks.Select(b => b.GetProperty("name").GetString()));
        var model = blocks.Single(b => b.GetProperty("space").GetString() == "Model");
        Assert.Equal(doc.Layouts.Single(l => l.IsModelSpace).Handle.ToString("X", CultureInfo.InvariantCulture), model.GetProperty("layoutHandle").GetString());
        var marker = blocks.Single(b => b.GetProperty("space").GetString() == "BlockDefinition");
        Assert.Equal("Marker", marker.GetProperty("name").GetString());
        Assert.Equal(doc.Blocks.Single(b => b.Name == "Marker").Handle.ToString("X", CultureInfo.InvariantCulture), marker.GetProperty("handle").GetString());
        Assert.Equal(1, marker.GetProperty("entityCount").GetInt32());
        Assert.False(marker.GetProperty("isAnonymous").GetBoolean());
        Assert.False(marker.GetProperty("isXref").GetBoolean());
        Assert.False(marker.TryGetProperty("layoutHandle", out _));
    }

    /// <summary>The references of every entity in a real drawing lead to a record or to a defined empty result.</summary>
    [SkippableFact]
    public void EntitiesOfAvailableDrawingsAreLinked()
    {
        var releases = new HashSet<int>();
        foreach (string file in TestFiles.DwgFiles())
        {
            DwgDocument doc;
            try
            {
                doc = DwgDocument.Open(file);
            }
            catch (DwgUnsupportedVersionException)
            {
                continue;
            }

            if (doc.Version.Family == DwgContainerFamily.R13R15) continue; // entity data is incomplete (#30)
            releases.Add(doc.Version.Year);
            var layers = doc.Layers.ToHashSet();
            Assert.Equal(layers.Count, layers.Select(l => l.Handle).Distinct().Count());
            Assert.All(doc.Entities, e =>
            {
                Assert.Contains(e.Layer!, layers);
                Assert.NotNull(e.Linetype);
                Assert.NotNull(e.EffectiveLinetype);
                Assert.NotNull(e.OwnerHandle);
                Assert.NotEqual(DwgSpace.Unknown, e.Space);
            });
        }

        Assert.Superset(new HashSet<int> { 2004, 2010, 2013, 2018 }, releases);
    }

    private static string[] Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];

    private static SymbolTables Tables() => DwgDocument.Open(TestFiles.PublicDrawing("symbol-tables-ac1032.dwg")).SymbolTables;

    private static DwgEntity Link(SymbolTables tables, params DwgEntity[] entities)
    {
        var blocks = new BlockTable(null,
        [
            Block(Model, "*Model_Space"), Block(Paper, "*Paper_Space"), Block(Sheet, "*Paper_Space0"), Block(Door, "Door"),
        ]);
        EntityLinker.Link(entities, tables, blocks, header: null);
        return entities[0];
    }

    private static BlockRecord Block(ulong handle, string name, params ulong[] owned) => new()
    {
        Info = new DwgBlockInfo { Handle = handle, Name = name, OwnedEntityHandles = owned }, CommonHandles = new ObjectHandles(),
    };

    /// <summary>A line with the given stored references. Its layer uses the linetype Gas_Test.</summary>
    private static DwgEntity Entity(
        ulong handle, byte mode = 0, ulong owner = Model, string? layer = "Pipes",
        EntityPropertySource linetype = EntityPropertySource.ByLayer, ulong? linetypeHandle = null)
    {
        var writer = new RecordBitWriter();
        if (mode == 0)
        {
            writer.WriteHandle(4, 4, owner);
        }

        writer.WriteHandle(5, 1, 0x10); // layer
        if (linetypeHandle is ulong target)
        {
            writer.WriteHandle(5, 4, target);
        }

        var common = EntityHandles.Read(
            new HandleStreamReader(new BitReaderMsb(writer.ToArray()), handle), new EntityHandleFlags { EntityMode = mode, Linetype = linetype });
        return new DwgEntity
        {
            Handle = handle,
            TypeCode = 0x13,
            TypeName = "LINE",
            Kind = DwgEntityKind.Line,
            CommonHandles = common,
            OwnerHandle = common.Owner?.TargetOrNull,
            Layer = Tables().Layers.All.SingleOrDefault(l => l.Name == layer),
        };
    }
}
