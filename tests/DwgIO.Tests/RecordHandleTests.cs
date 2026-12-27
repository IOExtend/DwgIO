using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class RecordHandleTests
{
    private const ulong Record = 0x50;

    public static TheoryData<int> SupportedYears => new() { 2004, 2007, 2010, 2013, 2018 };

    [Theory]
    [InlineData(0, 0x3C, 0x3C, (int)HandleReferenceKind.HardPointer)] // no stored kind: the field's kind applies
    [InlineData(2, 0x3C, 0x3C, (int)HandleReferenceKind.SoftOwner)]
    [InlineData(3, 0x3C, 0x3C, (int)HandleReferenceKind.HardOwner)]
    [InlineData(4, 0x3C, 0x3C, (int)HandleReferenceKind.SoftPointer)]
    [InlineData(5, 0x3C, 0x3C, (int)HandleReferenceKind.HardPointer)]
    [InlineData(6, 0, 0x51, (int)HandleReferenceKind.HardPointer)]
    [InlineData(8, 0, 0x4F, (int)HandleReferenceKind.HardPointer)]
    [InlineData(10, 0x107, 0x157, (int)HandleReferenceKind.HardPointer)]
    [InlineData(12, 0x14, 0x3C, (int)HandleReferenceKind.HardPointer)]
    public void EveryAssignedCodeResolvesAgainstTheRecordHandle(byte code, ulong value, ulong target, int kind)
    {
        var reference = Handles((code, value)).Read(HandleReferenceKind.HardPointer);

        Assert.Equal(new HandleReference(code, target, (HandleReferenceKind)kind), reference);
        Assert.Equal(target, reference.TargetOrNull);
        Assert.Equal(code >= 6, reference.IsRelative);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    public void AnUnassignedCodeIsInvalidButDoesNotLoseTheNextReference(byte code)
    {
        var handles = Handles((code, 0x3C), (5, 0x3D));

        var invalid = handles.Read();
        Assert.True(invalid.IsInvalid);
        Assert.Null(invalid.TargetOrNull);
        Assert.Equal(0x3DUL, handles.Read().Target);
    }

    [Theory]
    [InlineData(6, 0UL, ulong.MaxValue)]
    [InlineData(8, 0UL, 0UL)]
    [InlineData(8, 0UL, 1UL)]
    [InlineData(10, 1UL, ulong.MaxValue)]
    [InlineData(12, 0x50UL, 0x50UL)]
    [InlineData(12, 0x51UL, 0x50UL)]
    public void ARelativeReferenceOutsideTheHandleRangeIsInvalid(byte code, ulong value, ulong recordHandle)
    {
        var reference = HandleReference.Resolve(new DwgHandle(code, 8, value), recordHandle, HandleReferenceKind.SoftPointer);

        Assert.True(reference.IsInvalid);
        Assert.True(reference.IsNull);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AStoredNullReferenceIsValid(byte code)
    {
        var reference = Handles((code, 0)).Read();

        Assert.True(reference.IsNull);
        Assert.False(reference.IsInvalid);
    }

    [Theory]
    [InlineData(new byte[] { 0x52, 0x01 })] // two bytes declared, one stored
    [InlineData(new byte[] { 0x59, 1, 2, 3, 4, 5, 6, 7, 8, 9 })] // no handle is longer than eight bytes
    [InlineData(new byte[] { 0x52, 0x01, 0x02 }, 23)] // the last bit is missing
    public void AnUnreadableReferenceStopsAllLaterReads(byte[] bytes, int? endBit = null)
    {
        var handles = new HandleStreamReader(new BitReaderMsb(bytes, endBit), Record);

        Assert.Throws<DwgException>(() => handles.Read());
        Assert.Equal(0, handles.MaxRemaining);
        Assert.Throws<DwgException>(() => handles.Read());
    }

    [Fact]
    public void ACountLargerThanTheStreamIsRejectedBeforeReading()
    {
        var handles = Handles((5, 0x10), (5, 0x11));

        Assert.Throws<DwgException>(() => handles.ReadMany(uint.MaxValue));
        Assert.Throws<DwgException>(() => handles.Read());
    }

    [Fact]
    public void ACountedListKeepsStoredOrderAndLeavesTheNextReference()
    {
        var handles = Handles((3, 0x12), (6, 0), (3, 0x11), (5, 0x99));

        Assert.Equal([0x12UL, 0x51UL, 0x11UL], handles.ReadMany(3, HandleReferenceKind.HardOwner).Select(r => r.Target));
        Assert.Empty(handles.ReadMany(0));
        Assert.Equal(0x99UL, handles.Read().Target);
        Assert.Equal(0, handles.MaxRemaining);
    }

    [Theory]
    [InlineData(0UL, 0, false)]
    [InlineData(17UL, 0, false)] // larger than the record
    [InlineData(ulong.MaxValue, 0, false)]
    [InlineData(16UL, 1, false)] // overlaps the data
    [InlineData(16UL, 0, true)]
    public void TheHandleStreamMustFitTheRecord(ulong handleStreamBits, int minStartBit, bool available)
    {
        var handles = HandleStreamReader.Open([0x51, 0x3C], Record, handleStreamBits, minStartBit);

        Assert.Equal(available, handles.IsAvailable);
        if (!available)
        {
            Assert.Throws<DwgException>(() => handles.Read());
        }
    }

    [Fact]
    public void EntityHandlesAreReadInStoredOrder()
    {
        var handles = Handles(
            (4, 0x10), (4, 0x11), (8, 0), (3, 0x12), (5, 0x13), (5, 0x14), (5, 0x15), (5, 0x16), (5, 0x17),
            (5, 0x18), (5, 0x19), (5, 0x1A), (5, 0x99));

        var result = EntityHandles.Read(handles, AllEntityHandles);

        Assert.True(result.IsComplete);
        Assert.True(result.IsOwnerKnown);
        Assert.Equal(new HandleReference(4, 0x10, HandleReferenceKind.SoftPointer), result.Owner);
        Assert.Equal(
            [new(4, 0x11, HandleReferenceKind.SoftPointer), new HandleReference(8, 0x4F, HandleReferenceKind.SoftPointer)],
            result.Reactors);
        Assert.Equal(new HandleReference(3, 0x12, HandleReferenceKind.HardOwner), result.ExtensionDictionary);
        Assert.Equal(
            [0x13UL, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A],
            new[]
            {
                result.BookColor, result.Layer, result.Linetype, result.Material, result.PlotStyle,
                result.FullVisualStyle, result.FaceVisualStyle, result.EdgeVisualStyle,
            }.Select(r => r!.Value.Target));
        Assert.Equal(0x99UL, handles.Read().Target); // first type-specific reference
    }

    [Theory]
    [InlineData(1, (int)EntityPropertySource.ByLayer)]
    [InlineData(2, (int)EntityPropertySource.ByBlock)]
    [InlineData(2, (int)EntityPropertySource.Default)]
    public void OnlyTheLayerIsReadWhenTheFlagsExcludeTheRest(byte entityMode, int flag)
    {
        var source = (EntityPropertySource)flag;
        var handles = Handles((5, 0x14), (5, 0x99));

        var result = EntityHandles.Read(handles, new EntityHandleFlags
        {
            EntityMode = entityMode, Linetype = source, Material = source, PlotStyle = source,
        });

        Assert.True(result.IsComplete);
        Assert.True(result.IsOwnerKnown);
        Assert.Equal(0x14UL, result.Layer!.Value.Target);
        Assert.Empty(result.Reactors);
        Assert.All(
            new[]
            {
                result.Owner, result.ExtensionDictionary, result.BookColor, result.Linetype, result.Material,
                result.PlotStyle, result.FullVisualStyle, result.FaceVisualStyle, result.EdgeVisualStyle,
            },
            r => Assert.Null(r));
        Assert.Equal(0x99UL, handles.Read().Target);
    }

    [Fact]
    public void TruncatedEntityHandlesKeepOnlyTheReferencesBeforeTheCut()
    {
        (byte, ulong)[] all = [.. Enumerable.Range(0x10, 12).Select(i => ((byte)5, (ulong)i))];
        for (int count = 0; count < all.Length; count++)
        {
            // A lone code byte follows, so the cut falls inside a reference.
            byte[] bytes = [.. Encode(all[..count]), 0x51];
            var handles = new HandleStreamReader(new BitReaderMsb(bytes), Record);

            var result = EntityHandles.Read(handles, AllEntityHandles);

            Assert.False(result.IsComplete);
            Assert.Equal(count > 0, result.IsOwnerKnown);
            Assert.Equal(count > 0, result.Owner is not null);
            Assert.Equal(count > 2 ? 2 : 0, result.Reactors.Count);
            Assert.Equal(count > 3, result.ExtensionDictionary is not null);
            Assert.Equal(count > 5 ? 0x15UL : null, result.Layer?.Target);
            Assert.Null(result.EdgeVisualStyle);
            Assert.Throws<DwgException>(() => handles.Read());
        }
    }

    [Theory]
    [InlineData(7, 0x10)] // unassigned code
    [InlineData(12, 0x7F)] // before the first handle
    public void AnInvalidOwnerIsNotKnownButTheLaterReferencesAreRead(byte code, ulong value)
    {
        var result = EntityHandles.Read(Handles((code, value), (5, 0x14)), default);

        Assert.True(result.IsComplete);
        Assert.True(result.Owner!.Value.IsInvalid);
        Assert.False(result.IsOwnerKnown);
        Assert.Equal(0x14UL, result.Layer!.Value.Target);

        // A stored null reference is valid: the entity has no owner.
        Assert.True(EntityHandles.Read(Handles((4, 0), (5, 0x14)), default).IsOwnerKnown);
    }

    [Fact]
    public void AMissingHandleStreamLeavesTheOwnerUnknown()
    {
        var missing = new HandleStreamReader(null, Record);

        // Even a mode without an owner reference is not trusted when the record framing is broken.
        Assert.False(EntityHandles.Read(missing, new EntityHandleFlags { EntityMode = 2 }).IsOwnerKnown);
        Assert.False(ObjectHandles.Read(missing, 0, hasExtensionDictionary: false).IsComplete);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ObjectRecordStopsAtTheTypeSpecificFieldsAndReferences(int year)
    {
        byte[] payload = BuildObjectRecord(year, reactorCount: 2, (4, 0x01), (4, 0x0C), (10, 0x20), (3, 0x42), (5, 0), (12, 0x10));

        var record = ObjectRecord.Open(Info(payload, 0x33), payload, year, codepage: 30);

        Assert.True(record.CommonHandles.IsComplete);
        Assert.Equal(new HandleReference(4, 0x01, HandleReferenceKind.SoftPointer), record.CommonHandles.Owner);
        Assert.Equal([0x0CUL, 0x70UL], record.CommonHandles.Reactors.Select(r => r.Target));
        Assert.Equal(new HandleReference(3, 0x42, HandleReferenceKind.HardOwner), record.CommonHandles.ExtensionDictionary);
        Assert.True(record.Handles.Read(HandleReferenceKind.HardPointer).IsNull);
        Assert.Equal(new HandleReference(12, 0x40, HandleReferenceKind.HardPointer), record.Handles.Read(HandleReferenceKind.HardPointer));
        Assert.Equal("AB", record.ReadString());
        Assert.Equal(0x5AUL, record.Data.ReadPackedShort());
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ObjectRecordWithDamagedReferencesStillGivesItsData(int year)
    {
        byte[] payload = BuildObjectRecord(year, reactorCount: 200, (4, 0x01), (4, 0x0C));

        var record = ObjectRecord.Open(Info(payload, 0x33), payload, year, codepage: 30);

        Assert.False(record.CommonHandles.IsComplete);
        Assert.Equal(0x01UL, record.CommonHandles.Owner!.Value.Target);
        Assert.Empty(record.CommonHandles.Reactors);
        Assert.Throws<DwgException>(() => record.Handles.Read());
        Assert.Equal("AB", record.ReadString());
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void EntityDecoderResolvesRelativeReferencesAgainstTheEntity(int year)
    {
        byte[] payload = BuildInsert(year, (10, 0x10), (6, 0), (3, 0x42), (12, 0x20), (5, 0x15), (8, 0));

        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(Info(payload, 0x07), payload, year));

        Assert.Equal(0x60UL, entity.OwnerHandle);
        Assert.Equal(0x30UL, entity.LayerHandle);
        Assert.Equal(0x4FUL, entity.BlockHeaderHandle);
        var common = Assert.IsType<EntityHandles>(entity.CommonHandles);
        Assert.Equal(new HandleReference(6, 0x51, HandleReferenceKind.SoftPointer), Assert.Single(common.Reactors));
        Assert.Equal(new HandleReference(3, 0x42, HandleReferenceKind.HardOwner), common.ExtensionDictionary);
        Assert.Equal(EntityPropertySource.Handle, common.Flags.Linetype);
        Assert.Equal(new HandleReference(5, 0x15, HandleReferenceKind.HardPointer), common.Linetype);
        Assert.Null(common.PlotStyle);
    }

    /// <summary>Every reference of the common sections points at a record that exists and has a fitting type.</summary>
    [SkippableFact]
    public void ReferencesInAvailableDrawingsResolveToExistingObjects()
    {
        var releases = new HashSet<int>();
        foreach (string file in TestFiles.DwgFiles())
        {
            DwgDocument document;
            try
            {
                document = DwgDocument.Open(file);
            }
            catch (DwgUnsupportedVersionException)
            {
                continue;
            }

            if (document.Version.Magic is "AC1012" or "AC1014") continue; // entity data is incomplete (#30)
            int year = document.Version.Year;
            releases.Add(year);
            byte[] stream = document.ReadSection("AcDb:AcDbObjects");
            var typeCodes = new Dictionary<ulong, ushort>();
            foreach (var info in document.Objects)
            {
                typeCodes.TryAdd(info.Handle, info.TypeCode);
            }

            Assert.NotEmpty(document.Entities);
            foreach (var entity in document.Entities)
            {
                var common = Assert.IsType<EntityHandles>(entity.CommonHandles);
                Assert.True(common.IsComplete);
                Assert.Equal(common.Flags.EntityMode == 0, common.Owner is not null);
                AssertTarget(common.Layer, 0x33);
                AssertTarget(common.Linetype, 0x39);
                AssertExists(common.Owner);
                if (entity.Kind == DwgEntityKind.Insert)
                {
                    Assert.Equal(0x31, typeCodes[entity.BlockHeaderHandle!.Value]);
                }
            }

            // Entities that could not be decoded are not in document.Entities, so the type decides.
            var classes = document.Classes.ToDictionary(c => c.ClassNumber);
            foreach (var info in document.Objects.Where(o => !DwgObjectTypes.IsEntityInDrawing(o.TypeCode, classes)))
            {
                var record = ObjectRecord.Open(info, stream, year, document.FileHeader.Codepage);
                Assert.True(record.CommonHandles.IsComplete);
                AssertExists(record.CommonHandles.Owner);
                Assert.All(record.CommonHandles.Reactors, r => AssertExists(r));
                AssertExists(record.CommonHandles.ExtensionDictionary);
                ushort? control = info.TypeCode is >= 0x31 and <= 0x45 && info.TypeCode % 2 == 1 ? (ushort)(info.TypeCode - 1) : null;
                if (control is ushort expected)
                {
                    AssertTarget(record.CommonHandles.Owner, expected); // a table entry belongs to its table's control object
                }
            }

            void AssertExists(HandleReference? reference)
            {
                if (reference is { } r)
                {
                    Assert.False(r.IsInvalid);
                    Assert.True(r.IsNull || typeCodes.ContainsKey(r.Target));
                }
            }

            void AssertTarget(HandleReference? reference, ushort typeCode)
            {
                if (reference is { } r)
                {
                    Assert.Equal(typeCode, typeCodes[r.Target]);
                }
            }
        }

        Assert.Superset(new HashSet<int> { 2000, 2004, 2010, 2013, 2018 }, releases);
    }

    private static EntityHandleFlags AllEntityHandles => new()
    {
        EntityMode = 0,
        ReactorCount = 2,
        HasExtensionDictionary = true,
        HasBookColor = true,
        Linetype = EntityPropertySource.Handle,
        Material = EntityPropertySource.Handle,
        PlotStyle = EntityPropertySource.Handle,
        HasFullVisualStyle = true,
        HasFaceVisualStyle = true,
        HasEdgeVisualStyle = true,
    };

    private static HandleStreamReader Handles(params (byte Code, ulong Value)[] references) =>
        new(new BitReaderMsb(Encode(references)), Record);

    private static byte[] Encode((byte Code, ulong Value)[] references)
    {
        var w = new RecordBitWriter();
        WriteReferences(w, references);
        return w.ToArray();
    }

    private static void WriteReferences(RecordBitWriter w, (byte Code, ulong Value)[] references)
    {
        foreach (var (code, value) in references)
        {
            byte count = 0;
            while (count < 8 && value >> (8 * count) != 0)
            {
                count++;
            }

            w.WriteHandle(code, count, value);
        }
    }

    internal static DwgObjectInfo Info(byte[] payload, ushort typeCode) => new()
    {
        StreamOffset = 0,
        SizeBytes = (uint)payload.Length,
        TypeCode = typeCode,
        Handle = Record,
        StreamHandle = new DwgHandle(0, 1, Record),
        BitsStart = 0,
        BitsLength = payload.Length,
    };

    /// <summary>A table-like object with extended data, the string "AB" and one packed short.</summary>
    private static byte[] BuildObjectRecord(int year, byte reactorCount, params (byte, ulong)[] references) =>
        BuildRecord(year, 0x33, w =>
        {
            w.WriteTwoBits(1);
            w.WriteRawByte(reactorCount);
            w.WriteBit(false); // has an extension dictionary
            if (year >= 2013)
            {
                w.WriteBit(false); // no AcDs data
            }

            if (year < 2007)
            {
                w.WriteTwoBits(1);
                w.WriteRawByte(2);
                w.WriteRawByte((byte)'A');
                w.WriteRawByte((byte)'B');
            }

            w.WriteTwoBits(1);
            w.WriteRawByte(0x5A);
            if (year >= 2007)
            {
                int stringStart = w.BitsUsed;
                w.WriteTwoBits(1);
                w.WriteRawByte(2);
                w.WriteRawByte((byte)'A');
                w.WriteRawByte(0);
                w.WriteRawByte((byte)'B');
                w.WriteRawByte(0);
                int stringBits = w.BitsUsed - stringStart;
                w.WriteRawByte((byte)stringBits);
                w.WriteRawByte(0);
                w.WriteBit(true); // has strings
            }
        }, references);

    /// <summary>An INSERT with an owner, one reactor, an extension dictionary and an explicit linetype.</summary>
    private static byte[] BuildInsert(int year, params (byte, ulong)[] references) =>
        BuildRecord(year, 0x07, w =>
        {
            w.WriteBit(false); // no graphics
            w.WriteTwoBits(0); // explicit owner
            w.WriteTwoBits(1);
            w.WriteRawByte(1); // one reactor
            w.WriteBit(false); // has an extension dictionary
            if (year >= 2013)
            {
                w.WriteBit(false); // no AcDs data
            }

            w.WritePackedShortTag3(); // BYLAYER
            w.WriteTwoBits(1); // linetype scale 1
            w.WriteTwoBits(3); // explicit linetype
            if (year >= 2007)
            {
                w.WriteTwoBits(0); // material by layer
                w.WriteRawByte(0); // shadow flags
            }

            w.WriteTwoBits(0); // plot style by layer

            if (year >= 2010)
            {
                w.WriteBits(0, 3); // no visual styles
            }

            w.WriteTwoBits(2); // visible
            w.WriteRawByte(29); // lineweight by layer
            for (int i = 0; i < 3; i++)
            {
                w.WriteTwoBits(2); // insertion point 0
            }

            w.WriteTwoBits(3); // unit scale
            w.WriteTwoBits(2); // rotation 0
            for (int i = 0; i < 2; i++)
            {
                w.WriteTwoBits(2); // extrusion X, Y
            }

            w.WriteTwoBits(1); // extrusion Z
            w.WriteBit(false); // no attributes
            if (year >= 2007)
            {
                w.WriteBit(false); // no strings
            }
        }, references);

    internal static byte[] BuildRecord(int year, byte typeCode, Action<RecordBitWriter> writeBody, (byte, ulong)[] references)
    {
        var w = new RecordBitWriter();
        int sizeBit = 0;
        if (year >= 2010)
        {
            w.WriteRawByte(0); // handle stream size, patched below
            w.WriteTwoBits(0);
            w.WriteRawByte(typeCode);
        }
        else
        {
            w.WriteTwoBits(1);
            w.WriteRawByte(typeCode);
            sizeBit = w.BitsUsed;
            w.WriteRawUInt32(0); // object data size, patched below
        }

        w.WriteHandle(0, 1, Record);
        w.WriteTwoBits(1);
        w.WriteRawByte(2); // two bytes of extended data
        w.WriteHandle(5, 1, 0x09);
        w.WriteRawByte(0xFF);
        w.WriteRawByte(0xFF);
        w.WriteTwoBits(2); // end of extended data
        writeBody(w);
        int dataEnd = w.BitsUsed;
        WriteReferences(w, references);
        byte[] payload = w.ToArray();
        if (year >= 2010)
        {
            w.PatchRawByte(0, checked((byte)(payload.Length * 8 - dataEnd)));
            Assert.True(payload.Length * 8 - dataEnd < 0x80);
        }
        else
        {
            w.PatchRawUInt32(sizeBit, (uint)dataEnd);
        }

        return w.ToArray();
    }
}
