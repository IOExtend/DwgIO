using System.Text;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>Synthetic INSERT, MINSERT, BLOCK, ENDBLK and SEQEND records (#25).</summary>
public class BlockReferenceRecordTests
{
    private const ulong Handle = 0x10;
    private const ulong Owner = 0x20;
    private const ulong Layer = 0x22;
    private const ulong BlockRecord = 0x50;
    private const ushort CyrillicCodepage = 29; // ANSI_1251, for the pre-R2007 inline name

    public static TheoryData<int> Releases => [2004, 2007, 2010, 2013, 2018];

    [Theory]
    [MemberData(nameof(Releases))]
    public void Insert_ExposesPlacementAndKeepsRawHandles(int year)
    {
        var entity = Decode(year, 0x07, body =>
        {
            WriteInsertStart(body);
            body.WriteTwoBits(3);        // scale (1, 1, 1), nothing stored
            WritePackedDouble(body, 0.5);
            WriteTriple(body, 0, 0.6, 0.8);
            body.WriteBit(true);         // attributes follow
            WritePackedInt(body, 2);
        }, handles: [BlockRecord, 0x61, 0x62, 0x63]);

        Assert.Equal(DwgEntityKind.Insert, entity.Kind);
        var insert = Assert.IsType<DwgInsertData>(entity.Insert);
        Assert.Equal(new DwgPoint3D(10, 20, 30), insert.InsertionPoint);
        Assert.Equal(new DwgPoint3D(1, 1, 1), insert.Scale);
        Assert.Equal(0.5, insert.Rotation);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), insert.Extrusion);
        Assert.True(insert.HasAttributes);
        Assert.Equal((1, 1, 0.0, 0.0), (insert.ColumnCount, insert.RowCount, insert.ColumnSpacing, insert.RowSpacing));
        Assert.Equal(Owner, entity.OwnerHandle);
        Assert.Equal(Layer, entity.LayerHandle);
        Assert.Equal(BlockRecord, entity.BlockHeaderHandle);
        Assert.Equal([0x61UL, 0x62UL], entity.OwnedAttributeHandles!);
        Assert.Equal(0x63UL, entity.SeqEndHandle);
        Assert.Equal([10, 20, 30, 1, 1, 1, 0.5, 0, 0.6, 0.8, 1, 1, 0, 0], entity.Geometry!);
    }

    [Theory]
    [InlineData(0u, 2.0, 3.0, 4.0)]  // X raw, Y and Z stored against X
    [InlineData(0u, 2.0, 2.0, 2.0)]  // Y and Z omitted: both equal X
    [InlineData(1u, 1.0, 3.0, 4.0)]  // X is 1, Y and Z stored against 1
    [InlineData(1u, 1.0, 1.0, 1.0)]
    [InlineData(2u, -2.5, -2.5, -2.5)] // uniform
    [InlineData(3u, 1.0, 1.0, 1.0)]  // nothing stored
    public void Insert_DecodesEveryScaleEncoding(uint tag, double x, double y, double z)
    {
        var entity = Decode(2018, 0x07, body =>
        {
            WriteInsertStart(body);
            body.WriteTwoBits(tag);
            if (tag is 0 or 2)
            {
                body.WriteRawDouble(x);
            }

            if (tag is 0 or 1)
            {
                double fallback = tag == 0 ? x : 1.0;
                WriteDoubleWithDefault(body, y, fallback);
                WriteDoubleWithDefault(body, z, fallback);
            }

            WritePackedDouble(body, 1.25);
            WriteTriple(body, 0, 0, 1);
            body.WriteBit(false);
        }, handles: [BlockRecord]);

        var insert = Assert.IsType<DwgInsertData>(entity.Insert);
        Assert.Equal(new DwgPoint3D(x, y, z), insert.Scale);
        // The fields after the scale prove that the encoding consumed the right number of bits.
        Assert.Equal(1.25, insert.Rotation);
        Assert.Equal(new DwgPoint3D(0, 0, 1), insert.Extrusion);
        Assert.False(insert.HasAttributes);
        Assert.Null(entity.OwnedAttributeHandles);
        Assert.Null(entity.SeqEndHandle);
        Assert.Equal(BlockRecord, entity.BlockHeaderHandle);
    }

    [Theory]
    [MemberData(nameof(Releases))]
    public void MInsert_ExposesArrayLayout(int year)
    {
        var entity = Decode(year, 0x08, body =>
        {
            WriteInsertStart(body);
            body.WriteTwoBits(2);
            body.WriteRawDouble(2);
            WritePackedDouble(body, 0);
            WriteTriple(body, 0, 0, 1);
            body.WriteBit(true);
            WritePackedInt(body, 1);
            body.WritePackedShortRaw(3);  // columns
            body.WritePackedShortRaw(4);  // rows
            WritePackedDouble(body, 7);
            WritePackedDouble(body, -11);
        }, handles: [BlockRecord, 0x61, 0x63]);

        Assert.Equal(DwgEntityKind.Insert, entity.Kind);
        var insert = Assert.IsType<DwgInsertData>(entity.Insert);
        Assert.Equal(new DwgPoint3D(2, 2, 2), insert.Scale);
        Assert.Equal((3, 4, 7.0, -11.0), (insert.ColumnCount, insert.RowCount, insert.ColumnSpacing, insert.RowSpacing));
        Assert.Equal(BlockRecord, entity.BlockHeaderHandle);
        Assert.Equal([0x61UL], entity.OwnedAttributeHandles!);
        Assert.Equal(0x63UL, entity.SeqEndHandle);
    }

    [Fact]
    public void Insert_WithAnEmptyOwnedList_StillKeepsSeqEnd()
    {
        var entity = DecodeInsertWithAttributes(count: 0, handles: [BlockRecord, 0x63]);

        Assert.Empty(entity.OwnedAttributeHandles!);
        Assert.Equal(0x63UL, entity.SeqEndHandle);
    }

    [Fact]
    public void Insert_WithATruncatedHandleStream_PublishesNeitherListNorSeqEnd()
    {
        var entity = DecodeInsertWithAttributes(count: 2, handles: [BlockRecord, 0x61]);

        Assert.Equal(BlockRecord, entity.BlockHeaderHandle);
        Assert.Null(entity.OwnedAttributeHandles);
        Assert.Null(entity.SeqEndHandle);
    }

    [Theory]
    [MemberData(nameof(Releases))]
    public void Block_KeepsTheStoredName(int year)
    {
        var entity = Decode(year, 0x04, name: "Door-900 Дверь");

        Assert.Equal(DwgEntityKind.Block, entity.Kind);
        Assert.Equal("Door-900 Дверь", entity.BlockName);
        Assert.Equal(Owner, entity.OwnerHandle);
        Assert.Equal(Layer, entity.LayerHandle);
        Assert.Null(entity.Text);
    }

    [Theory]
    [InlineData((ushort)0x05, DwgEntityKind.EndBlk)]
    [InlineData((ushort)0x06, DwgEntityKind.SeqEnd)]
    public void EndMarkers_DecodeTheirCommonData(ushort typeCode, DwgEntityKind kind)
    {
        foreach (int year in new[] { 2004, 2007, 2010, 2013, 2018 })
        {
            var entity = Decode(year, typeCode);

            Assert.Equal(kind, entity.Kind);
            Assert.Equal(Owner, entity.OwnerHandle);
            Assert.Equal(Layer, entity.LayerHandle);
            Assert.Null(entity.Insert);
            Assert.Null(entity.BlockName);
        }
    }

    [Fact]
    public void PublicDrawings_DecodeEveryBlockReferenceAndDefinitionRecord()
    {
        int inserts = 0, attributed = 0;
        var releases = new HashSet<int>();
        foreach (string path in TestFiles.PublicDrawings())
        {
            var doc = DwgDocument.Open(path);
            if (doc.Version.Magic is "AC1012" or "AC1014") continue; // entity data is incomplete (#30)
            var records = doc.Objects.Where(o => o.TypeCode is >= 0x04 and <= 0x08).ToArray();
            var entities = doc.Entities.ToDictionary(e => e.Handle);
            var blocks = doc.Blocks.ToDictionary(b => b.Handle);
            foreach (var record in records)
            {
                var entity = entities[record.Handle];
                switch (record.TypeCode)
                {
                    case 0x04:
                        releases.Add(doc.FileHeader.Version.Year);
                        string name = blocks[entity.OwnerHandle ?? BlockOfSpace(doc, entity)].Name;
                        // The table may name an anonymous block without the number that the BLOCK record has.
                        if (name.StartsWith('*'))
                        {
                            Assert.StartsWith(name, entity.BlockName, StringComparison.OrdinalIgnoreCase);
                        }
                        else
                        {
                            Assert.Equal(name, entity.BlockName, ignoreCase: true);
                        }

                        break;
                    case 0x07 or 0x08:
                        inserts++;
                        Assert.NotNull(entity.Insert);
                        Assert.True(blocks.ContainsKey(entity.BlockHeaderHandle!.Value));
                        if (entity.Insert.HasAttributes)
                        {
                            attributed++;
                            Assert.Equal(DwgEntityKind.SeqEnd, entities[entity.SeqEndHandle!.Value].Kind);
                            Assert.All(entity.OwnedAttributeHandles!, h => Assert.Equal(DwgEntityKind.Attrib, entities[h].Kind));
                        }

                        break;
                }
            }

            Assert.DoesNotContain(doc.Diagnostics, d => records.Any(r => d.StartsWith($"entity {r.Handle:X} ", StringComparison.Ordinal)));
        }

        Assert.True(inserts > 0 && attributed > 0, "The public drawings must hold block references with and without attributes.");
        Assert.Superset(new HashSet<int> { 2000, 2004, 2010, 2013, 2018 }, releases);
    }

    [Fact]
    public void PublicRotatedArrays_ExposeScaleAndGrid()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("rotated-minsert-ac1032.dwg"));
        var arrays = doc.Entities.Where(e => e.TypeCode == 0x08).Select(e => e.Insert!).ToArray();

        Assert.Equal(3, arrays.Length);
        Assert.All(arrays, a =>
        {
            Assert.Equal(new DwgPoint3D(2, 3, 4), a.Scale);
            Assert.Equal((2, 2, 7.0, 11.0), (a.ColumnCount, a.RowCount, a.ColumnSpacing, a.RowSpacing));
        });
    }

    // Model and paper space BLOCK records store an entity mode instead of an owner handle. AutoCAD stores
    // "*Paper_Space" for every sheet's record, so only the name of the record found here is meaningful.
    private static ulong BlockOfSpace(DwgDocument doc, DwgEntity block)
    {
        static bool Named(DwgBlockInfo info, string name) => info.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        return block.IsModelSpace
            ? doc.Blocks.Single(b => Named(b, "*Model_Space")).Handle
            : doc.Blocks.First(b => Named(b, "*Paper_Space")).Handle;
    }

    private static DwgEntity DecodeInsertWithAttributes(uint count, ulong[] handles) => Decode(2018, 0x07, body =>
    {
        WriteInsertStart(body);
        body.WriteTwoBits(3);
        WritePackedDouble(body, 0);
        WriteTriple(body, 0, 0, 1);
        body.WriteBit(true);
        WritePackedInt(body, count);
    }, handles: handles);

    internal static DwgEntity DecodeArrayCounts(ushort columns, ushort rows) => Decode(2018, 0x08, body =>
    {
        WriteInsertStart(body);
        body.WriteTwoBits(3);
        WritePackedDouble(body, 0);
        WriteTriple(body, 0, 0, 1);
        body.WriteBit(false);
        body.WritePackedShortRaw(columns);
        body.WritePackedShortRaw(rows);
        WritePackedDouble(body, 7);
        WritePackedDouble(body, -11);
    }, handles: [BlockRecord]);

    private static void WriteInsertStart(RecordBitWriter body) => WriteTriple(body, 10, 20, 30);

    private static void WriteTriple(RecordBitWriter w, double x, double y, double z)
    {
        WritePackedDouble(w, x);
        WritePackedDouble(w, y);
        WritePackedDouble(w, z);
    }

    private static void WritePackedDouble(RecordBitWriter w, double value)
    {
        if (value == 1)
        {
            w.WriteTwoBits(1);
        }
        else if (value == 0)
        {
            w.WriteTwoBits(2);
        }
        else
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }

    private static void WriteDoubleWithDefault(RecordBitWriter w, double value, double fallback)
    {
        if (value == fallback)
        {
            w.WriteTwoBits(0);
        }
        else
        {
            w.WriteTwoBits(3);
            w.WriteRawDouble(value);
        }
    }

    private static void WritePackedInt(RecordBitWriter w, uint value)
    {
        if (value == 0)
        {
            w.WriteTwoBits(2);
        }
        else
        {
            w.WriteTwoBits(1);
            w.WriteRawByte(checked((byte)value));
        }
    }

    /// <summary>Builds one entity record in the framing of the given release and decodes it.</summary>
    private static DwgEntity Decode(int year, ushort typeCode, Action<RecordBitWriter>? body = null,
        string? name = null, ulong[]? handles = null)
    {
        var w = new RecordBitWriter();
        if (year >= 2010)
        {
            w.WriteRawByte(0);                  // handle stream size in bits, patched below
            w.WriteTwoBits(0);                  // object type: next byte
        }
        else
        {
            w.WriteTwoBits(1);                  // object type: packed short, one byte
        }

        w.WriteRawByte((byte)typeCode);
        int sizeAt = w.BitsUsed;
        if (year < 2010)
        {
            w.WriteRawUInt32(0);                // object data size in bits, patched below
        }

        w.WriteHandle(0, 1, Handle);
        w.WriteTwoBits(2);                      // no extended data
        w.WriteBit(false);                      // no graphics
        w.WriteTwoBits(0);                      // entity mode: explicit owner
        w.WriteTwoBits(2);                      // no reactors
        w.WriteBit(true);                       // no extension dictionary
        if (year >= 2013)
        {
            w.WriteBit(false);                  // no AcDs data
        }

        w.WriteTwoBits(2);                      // colour 0
        w.WriteTwoBits(1);                      // linetype scale 1
        w.WriteTwoBits(0);                      // linetype flags
        w.WriteTwoBits(0);                      // plot style flags
        if (year >= 2007)
        {
            w.WriteTwoBits(0);                  // material flags
            w.WriteRawByte(0);                  // shadow flags
        }

        if (year >= 2010)
        {
            w.WriteBits(0, 3);                  // no visual styles
        }

        w.WriteTwoBits(2);                      // visible
        w.WriteRawByte(0);                      // lineweight
        body?.Invoke(w);

        if (year >= 2007)
        {
            if (name is not null)
            {
                int stringStart = w.BitsUsed;
                w.WritePackedShortRaw((ushort)name.Length);
                foreach (byte b in Encoding.Unicode.GetBytes(name))
                {
                    w.WriteRawByte(b);
                }

                int stringBits = w.BitsUsed - stringStart;
                w.WriteRawByte((byte)stringBits);
                w.WriteRawByte((byte)(stringBits >> 8));
            }

            w.WriteBit(name is not null);       // string stream present
        }
        else if (name is not null)
        {
            byte[] bytes = MetadataByteCursor.GetEncoding(CyrillicCodepage).GetBytes(name);
            w.WritePackedShortRaw((ushort)bytes.Length);
            foreach (byte b in bytes)
            {
                w.WriteRawByte(b);
            }
        }

        int handleStart = w.BitsUsed;
        w.WriteHandle(4, 1, Owner);
        w.WriteHandle(5, 1, Layer);
        foreach (ulong handle in handles ?? [])
        {
            w.WriteHandle(3, 1, handle);
        }

        if (year >= 2010)
        {
            int handleBits = w.BytesUsed * 8 - handleStart;
            Assert.InRange(handleBits, 1, 127);
            w.PatchRawByte(0, (byte)handleBits);
        }
        else
        {
            w.PatchRawUInt32(sizeAt, (uint)handleStart);
        }

        byte[] payload = w.ToArray();
        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)payload.Length,
            TypeCode = typeCode,
            Handle = Handle,
            StreamHandle = new DwgHandle(0, 1, Handle),
            BitsStart = 0,
            BitsLength = payload.Length,
        };

        var entity = EntityDecoder.Decode(info, payload, year, codepage: CyrillicCodepage);
        Assert.NotNull(entity);
        return entity;
    }
}
