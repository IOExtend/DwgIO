using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>Block names and ATTRIB entities attached to INSERT and MINSERT (#25).</summary>
public class BlockReferenceLinkingTests
{
    private const ulong Door = 0x50;

    private static readonly DwgBlockInfo[] Blocks = [new() { Handle = Door, Name = "DOOR" }];

    [Fact]
    public void Insert_WithoutAttributes_ResolvesTheNameAndListsNothing()
    {
        var insert = Insert(0x10, handles: null, seqEnd: null);
        var stray = Attribute(0x61, "STRAY", "not referenced");

        Assert.Empty(Link(insert, stray));

        Assert.Equal("DOOR", insert.BlockName);
        Assert.Empty(insert.Attributes);
        Assert.Null(stray.BlockName);
        Assert.Empty(stray.Attributes);
    }

    [Theory]
    [InlineData((ushort)0x07)]
    [InlineData((ushort)0x08)]
    public void Insert_WithSeveralAttributes_FollowsItsReferencesRatherThanRecordOrder(ushort typeCode)
    {
        var first = Attribute(0x61, "MARK", "D-1", owner: 0x10);
        var second = Attribute(0x62, "WIDTH", "900");     // ownerless: the reference settles it
        var third = Attribute(0x63, "FIRE", "EI30", owner: 0x10);
        var other = Attribute(0x71, "MARK", "D-2", owner: 0x20);
        var insert = Insert(0x10, [0x61, 0x62, 0x63], seqEnd: 0x64, typeCode: typeCode);
        var neighbour = Insert(0x20, [0x71], seqEnd: 0x72);

        var diagnostics = Link(third, other, insert, SeqEnd(0x72), second, neighbour, SeqEnd(0x64), first);

        Assert.Empty(diagnostics);
        Assert.Equal("DOOR", insert.BlockName);
        Assert.Equal([first, second, third], insert.Attributes);
        Assert.Equal([("MARK", "D-1"), ("WIDTH", "900"), ("FIRE", "EI30")],
            insert.Attributes.Select(a => (a.Attrib!.Tag, a.Text!)));
        Assert.Equal([other], neighbour.Attributes);
    }

    [Fact]
    public void Insert_OfAnIncrementallySavedDrawing_ListsTheCurrentCopyOfAnAttribute()
    {
        var replaced = Attribute(0x61, "MARK", "D-1");
        var current = Attribute(0x61, "MARK", "D-2");
        var insert = Insert(0x10, [0x61], seqEnd: 0x62);

        Assert.Empty(Link(insert, replaced, SeqEnd(0x62), current));

        Assert.Equal([current], insert.Attributes);
    }

    [Theory]
    [InlineData(0x99UL, "entity 10: block record 99 not found")]
    [InlineData(null, "entity 10: no block record reference")]
    public void Insert_WithAnUnresolvedBlockReference_KeepsItsAttributes(ulong? block, string expected)
    {
        var attribute = Attribute(0x61, "MARK", "D-1");
        var insert = Insert(0x10, [0x61], seqEnd: 0x62, block: block);

        var diagnostics = Link(insert, attribute, SeqEnd(0x62));

        Assert.Equal([expected], diagnostics);
        Assert.Null(insert.BlockName);
        Assert.Equal([attribute], insert.Attributes);
    }

    [Fact]
    public void Insert_SkipsAndReportsReferencesThatAreNotItsAttributes()
    {
        var own = Attribute(0x61, "MARK", "D-1");
        var foreign = Attribute(0x62, "MARK", "D-2", owner: 0x30);
        var text = new DwgEntity { Handle = 0x63, TypeName = "TEXT", TypeCode = 0x01, Kind = DwgEntityKind.Text };
        var insert = Insert(0x10, [0x61, 0x62, 0x63, 0x64, 0, 0x61], seqEnd: 0x65);

        var diagnostics = Link(insert, own, foreign, text, SeqEnd(0x65));

        Assert.Equal([own], insert.Attributes);
        const string other = "is repeated or is not an ATTRIB of this insert";
        Assert.Equal(
        [
            $"entity 10: attribute reference 62 {other}",
            $"entity 10: attribute reference 63 {other}",
            "entity 10: attribute reference 64 not found",
            "entity 10: attribute reference 0 not found",
            $"entity 10: attribute reference 61 {other}",
        ], diagnostics);
    }

    [Fact]
    public void Inserts_OfAnonymousBlocks_TakeTheNumberFromTheBlockRecordTheyOwn()
    {
        DwgBlockInfo[] records =
        [
            new() { Handle = 0x50, Name = "*U" },
            new() { Handle = 0x51, Name = "*U" },
            new() { Handle = 0x52, Name = "*U" },               // owns no BLOCK record
            new() { Handle = 0x53, Name = "DOOR" },
            new() { Handle = 0x54, Name = "*Model_Space" },
            new() { Handle = 0x55, Name = "*Paper_Space" },
        ];
        var inserts = records
            .Select(r => Insert(r.Handle - 0x40, handles: null, seqEnd: null, block: r.Handle))
            .ToArray();
        DwgEntity[] definitions =
        [
            Definition(0x60, record: 0x50, "*U25"),
            Definition(0x61, record: 0x51, "*U18"),
            Definition(0x63, record: 0x53, "OTHER"),
            Definition(0x64, record: 0x54, "*Model_Space_1"),
            Definition(0x65, record: 0x55, "*Paper_Space0"),
        ];
        var diagnostics = new List<string>();

        DwgDocument.LinkBlockReferences([.. inserts, .. definitions], records, diagnostics.Add);

        Assert.Empty(diagnostics);
        Assert.Equal(["*U25", "*U18", "*U", "DOOR", "*Model_Space", "*Paper_Space"], inserts.Select(i => i.BlockName));
    }

    [Theory]
    [InlineData(0x10UL, null)]
    [InlineData(null, null)]    // no stored owner to compare
    [InlineData(0x20UL, "entity 10: SEQEND 62 belongs to 20, not to this insert")]
    public void Insert_ReportsASeqEndThatBelongsToAnotherEntity(ulong? owner, string? expected)
    {
        var insert = Insert(0x10, [0x61], seqEnd: 0x62);

        var diagnostics = Link(insert, Attribute(0x61, "MARK", "D-1"), SeqEnd(0x62, owner));

        Assert.Equal(expected is null ? [] : [expected], diagnostics);
    }

    [Fact]
    public void Inserts_ClaimingOneOwnerlessAttribute_BothLeaveItOut()
    {
        var shared = Attribute(0x61, "MARK", "D-1");
        var first = Insert(0x10, [0x61], seqEnd: 0x62);
        var second = Insert(0x20, [0x61], seqEnd: 0x63);

        var diagnostics = Link(first, second, shared, SeqEnd(0x62), SeqEnd(0x63));

        Assert.Empty(first.Attributes);
        Assert.Empty(second.Attributes);
        Assert.Equal(2, diagnostics.Count);
    }

    [Theory]
    [InlineData(null)]    // no terminator reference
    [InlineData(0x99UL)]  // no such record
    [InlineData(0x61UL)]  // not a SEQEND
    public void Insert_WithAMissingSeqEnd_KeepsItsAttributes(ulong? seqEnd)
    {
        var attribute = Attribute(0x61, "MARK", "D-1");
        var insert = Insert(0x10, [0x61], seqEnd);

        var diagnostics = Link(insert, attribute);

        Assert.Equal(["entity 10: SEQEND not found"], diagnostics);
        Assert.Equal([attribute], insert.Attributes);
    }

    [Fact]
    public void Insert_WithUnreadableAttributeReferences_ReportsThem()
    {
        var insert = Insert(0x10, handles: null, seqEnd: null, hasAttributes: true);

        var diagnostics = Link(insert, Attribute(0x61, "MARK", "D-1", owner: 0x10));

        Assert.Equal(["entity 10: attribute references could not be read"], diagnostics);
        Assert.Empty(insert.Attributes);
    }

    [Fact]
    public void Insert_WithoutBlockRecords_StillLinksItsAttributes()
    {
        var insert = Insert(0x10, [0x61], seqEnd: 0x62);
        var attribute = Attribute(0x61, "MARK", "D-1", owner: 0x10);
        var diagnostics = new List<string>();

        DwgDocument.LinkBlockReferences([insert, attribute, SeqEnd(0x62, 0x10)], blocks: null, diagnostics.Add);

        Assert.Empty(diagnostics);
        Assert.Equal([attribute], insert.Attributes);
    }

    [Fact]
    public void PublicDrawings_LinkEveryBlockReference()
    {
        int plain = 0, attributed = 0, arrays = 0;
        foreach (string path in TestFiles.PublicDrawings())
        {
            var doc = DwgDocument.Open(path);
            var blocks = doc.Blocks.ToDictionary(b => b.Handle);
            var definitions = doc.Entities
                .Where(e => e is { Kind: DwgEntityKind.Block, OwnerHandle: not null })
                .ToDictionary(e => e.OwnerHandle!.Value, e => e.BlockName);
            foreach (var insert in doc.Entities.Where(e => e.Kind == DwgEntityKind.Insert))
            {
                // An anonymous record is named without the number that its BLOCK record has.
                ulong handle = insert.BlockHeaderHandle!.Value;
                string record = blocks[handle].Name;
                Assert.Equal(record.StartsWith('*') ? definitions[handle] : record, insert.BlockName);
                Assert.Equal(insert.OwnedAttributeHandles ?? [], insert.Attributes.Select(a => a.Handle));
                Assert.All(insert.Attributes, a =>
                {
                    Assert.Equal(insert.Handle, a.OwnerHandle);
                    Assert.False(string.IsNullOrEmpty(a.Attrib!.Tag));
                    Assert.NotNull(a.Text);
                });
                Assert.DoesNotContain(doc.Diagnostics,
                    d => d.StartsWith($"entity {insert.Handle:X}:", StringComparison.Ordinal));

                _ = insert.Attributes.Count == 0 ? plain++ : attributed++;
                arrays += insert.TypeCode == 0x08 ? 1 : 0;
            }
        }

        Assert.True(plain > 0 && attributed > 0 && arrays > 0,
            "The public drawings must hold plain, attributed and array block references.");
    }

    private static List<string> Link(params DwgEntity[] entities)
    {
        var diagnostics = new List<string>();
        DwgDocument.LinkOwnedAttributes(entities);
        DwgDocument.LinkBlockReferences(entities, Blocks, diagnostics.Add);
        return diagnostics;
    }

    private static DwgEntity Insert(ulong handle, ulong[]? handles, ulong? seqEnd, ulong? block = Door,
        ushort typeCode = 0x07, bool? hasAttributes = null) => new()
    {
        Handle = handle,
        TypeCode = typeCode,
        TypeName = typeCode == 0x08 ? "MINSERT" : "INSERT",
        Kind = DwgEntityKind.Insert,
        BlockHeaderHandle = block,
        OwnedAttributeHandles = handles,
        SeqEndHandle = seqEnd,
        Insert = new DwgInsertData
        {
            InsertionPoint = default,
            Scale = new DwgPoint3D(1, 1, 1),
            Rotation = 0,
            Extrusion = new DwgPoint3D(0, 0, 1),
            HasAttributes = hasAttributes ?? handles is not null,
        },
    };

    private static DwgEntity Attribute(ulong handle, string tag, string value, ulong? owner = null) => new()
    {
        Handle = handle,
        TypeCode = 0x02,
        TypeName = "ATTRIB",
        Kind = DwgEntityKind.Attrib,
        OwnerHandle = owner,
        Text = value,
        Attrib = new DwgAttribData { Tag = tag },
    };

    private static DwgEntity SeqEnd(ulong handle, ulong? owner = null) =>
        new() { Handle = handle, TypeCode = 0x06, TypeName = "SEQEND", Kind = DwgEntityKind.SeqEnd, OwnerHandle = owner };

    private static DwgEntity Definition(ulong handle, ulong record, string name) => new()
    {
        Handle = handle,
        TypeCode = 0x04,
        TypeName = "BLOCK",
        Kind = DwgEntityKind.Block,
        OwnerHandle = record,
        BlockName = name,
    };
}
