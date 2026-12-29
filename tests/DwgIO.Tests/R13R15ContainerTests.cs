using System.Buffers.Binary;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Dxf;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>The R13-R2000 container: locator table, section catalog and object inventory (#30).</summary>
public class R13R15ContainerTests
{
    private static readonly DwgReaderOptions InventoryOnly = new() { ReadHeader = false, ReadMetadata = false, ReadEntities = false };

    private static DwgReaderOptions Verified => new()
    {
        ReadHeader = false, ReadMetadata = false, ReadEntities = false, VerifyChecksums = true, Strict = true,
    };

    private static DwgDocument Open(byte[] file, DwgReaderOptions? options = null) =>
        DwgDocument.Open(new MemoryStream(file), "synthetic.dwg", options ?? InventoryOnly);

    [Theory]
    [InlineData(123, 0x12345678u)]
    [InlineData(129, 0xFFFF5678u)] // put an incidental -1 at offset 13, not a layout marker
    public void Open_R2000_ReadsAuxHeaderWithoutAMarker(int length, uint markerSlot)
    {
        var data = new byte[length];
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3), 15);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(7), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(11), markerSlot);
        if (length == 129)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(15), ushort.MaxValue);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(63), 2460311);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(67), 43200000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(79), 0xA17);
        var builder = new FlatDrawingBuilder("AC1015", 4);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddMap();
        builder.AddSection(5, data);

        var doc = Open(builder.Build(), new DwgReaderOptions
        {
            ReadObjects = false, ReadHeader = false, ReadClasses = false, VerifyChecksums = true, Strict = true,
        });

        var aux = Assert.IsType<DwgAuxHeader>(doc.AuxHeader);
        Assert.Equal(15, aux.DwgVersion);
        Assert.Equal(3u, aux.Numsaves);
        Assert.Equal((2460311u, 43200000u), aux.CreatedRaw);
        Assert.Equal(0xA17ul, aux.Handseed);
        Assert.Empty(doc.Diagnostics);
    }

    [Theory]
    [InlineData("AC1015", "R2000", 6)]
    [InlineData("AC1014", "R14", 5)]
    [InlineData("AC1012", "R13", 5)]
    public void Open_ListsSectionsAndInventoriesObjects(string magic, string release, int locators)
    {
        var doc = Open(FlatDrawingBuilder.Complete(magic, locators).Build(), Verified);

        Assert.Equal(release, doc.Version.Release);
        string[] expected = ["AcDb:Header", "AcDb:Classes", "AcDb:Handles", "AcDb:Template", "AcDb:Preview", "AcDb:AcDbObjects"];
        Assert.Equal(locators == 6 ? ["AcDb:AuxHeader", .. expected] : expected, doc.Sections.Select(s => s.Name));
        Assert.All(doc.Sections, s => Assert.Equal((1, 1, 0), (s.PageCount, s.Compression, s.Encryption)));
        Assert.Equal(4u, doc.Sections.Single(s => s.Name == "AcDb:Template").SectionId);
        Assert.Equal(uint.MaxValue, doc.Sections.Single(s => s.Name == "AcDb:AcDbObjects").SectionId);
        Assert.Equal([0, 0, 1, 0], doc.ReadSection("AcDb:Template"));

        Assert.Equal([(0x2Aul, "LINE"), (0x12ul, "TWO")], doc.Objects.Select(o => (o.Handle, o.TypeName)));
        Assert.Equal(["ONE", "TWO"], doc.Classes.Select(c => c.DxfName));
        Assert.Equal(doc.Objects[1].StreamOffset, (long)doc.HandleMap!.Find(0x12)!.Offset);

        // Offsets index the section, which starts with the marker as in later releases.
        byte[] stream = doc.ReadSection("AcDb:AcDbObjects");
        Assert.Equal(4, doc.Objects[0].StreamOffset);
        Assert.Equal(doc.Objects[0].SizeBytes, stream[4]);
        Assert.Empty(doc.Diagnostics);
    }

    [Fact]
    public void Open_WithoutSectionMap_ReadsTheVersionOnly()
    {
        var doc = Open(FlatDrawingBuilder.Complete("AC1015").Build(), new DwgReaderOptions { ReadSectionMap = false });

        Assert.Equal("R2000", doc.Version.Release);
        Assert.Empty(doc.Sections);
    }

    [Fact]
    public void Locators_OptionalRecordsMayBeAbsent()
    {
        var doc = Open(FlatDrawingBuilder.Complete("AC1015", 3).Build(), Verified);

        Assert.Equal(["AcDb:Header", "AcDb:Classes", "AcDb:Handles", "AcDb:Preview", "AcDb:AcDbObjects"], doc.Sections.Select(s => s.Name));
        Assert.Equal(2, doc.Objects.Count);
    }

    [Fact]
    public void Locators_UnknownRecordIsListedByNumber()
    {
        var builder = FlatDrawingBuilder.Complete("AC1015", 6);
        byte[] file = builder.Build();
        file[FlatDrawingBuilder.LocatorTable] = 9; // the auxiliary header's record number
        FlatDrawingBuilder.StoreLocatorCrc(file);

        Assert.Equal(123, Open(file, Verified).Sections.Single(s => s.Name == "Locator:9").Size);
    }

    [Fact]
    public void Locators_WithoutObjectMap_ReportsItAndOpens()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddLocator(0, 0, 0);
        builder.AddLocator(1, 0, 0);
        builder.AddLocator(2, 0, 0);

        var doc = Open(builder.Build());

        Assert.Empty(doc.Sections);
        Assert.Empty(doc.Objects);
        Assert.Contains(doc.Diagnostics, d => d.Contains("no AcDb:Handles section", StringComparison.Ordinal));
    }

    [Fact]
    public void Locators_WrongCrc_IsReportedOrRejected()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        file[FlatDrawingBuilder.LocatorTable + 6 * 9] ^= 1;

        var doc = Open(file);
        Assert.Contains("CRC", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        Assert.Equal(2, doc.Objects.Count);
        Assert.Contains("CRC", Assert.Throws<DwgException>(() => R13R15Container.Parse(file, verifyChecksums: true)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Locators_WrongSentinel_IsRejected()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        file[FlatDrawingBuilder.LocatorTable + 6 * 9 + 2] ^= 1;

        Assert.Contains("sentinel", Assert.Throws<DwgException>(() => R13R15Container.Parse(file)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1000u)]
    [InlineData(uint.MaxValue)]
    public void Locators_CountBeyondTheFile_IsRejected(uint count)
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x15), count);

        Assert.Contains("records", Assert.Throws<DwgException>(() => R13R15Container.Parse(file)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Locators_CountBeyondTheIdSpace_IsRejectedBeforeReadingTheTable()
    {
        const int count = 257;
        var builder = new FlatDrawingBuilder("AC1015", count);
        for (int i = 0; i < count; i++)
        {
            builder.AddLocator(unchecked((byte)i), 0, 0);
        }

        var source = new CountingSource(new MemoryByteSource(builder.Build()));
        Assert.Throws<DwgException>(() => R13R15Container.Parse(source, verifyChecksums: true));
        Assert.Equal((0x15L, sizeof(uint)), Assert.Single(source.Reads));
    }

    [Fact]
    public void Locators_RepeatedRecord_IsRejected()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        file[FlatDrawingBuilder.LocatorTable] = 0;

        Assert.Contains("repeats record 0", Assert.Throws<DwgException>(() => R13R15Container.Parse(file)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0u, 4u)] // inside the table
    [InlineData(0x7FFF_FFFFu, 4u)]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    [InlineData(200u, uint.MaxValue)]
    [InlineData(200u, 0x7FFF_FFFFu)]
    public void Locators_RangeOutsideTheFile_IsRejected(uint offset, uint size)
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(FlatDrawingBuilder.LocatorTable + 1), offset);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(FlatDrawingBuilder.LocatorTable + 5), size);

        Assert.Contains("outside the file", Assert.Throws<DwgException>(() => R13R15Container.Parse(file)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedFile_IsRejectedAtEveryLength()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        // The last section ends with the file, so every cut removes located bytes. The container's own checks
        // must reject it, not the catch-all of DwgDocument.Open.
        for (int length = 0; length < file.Length; length++)
        {
            Assert.Throws<DwgException>(() => R13R15Container.Parse(file[..length]));
        }
    }

    [Fact]
    public void DamagedByte_NeverEscapesAsAnotherException()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        for (int at = 6; at < file.Length; at++)
        {
            foreach (byte value in new byte[] { 0x00, 0x7F, 0xFF })
            {
                byte[] damaged = [.. file];
                damaged[at] = value;
                try
                {
                    var container = R13R15Container.Parse(damaged);
                    foreach (var entry in container.SectionMap.Sections)
                    {
                        byte[] bytes = container.ReadSection(new MemoryByteSource(damaged), entry);
                        if (entry.Name == "AcDb:Handles" && container.SectionMap.FindByName("AcDb:AcDbObjects") is { } objects)
                        {
                            ObjectStreamWalker.ReadMapped(container.ReadSection(new MemoryByteSource(damaged), objects),
                                container.ReadHandleMap(bytes, damaged.Length, null, 100),
                                container.ObjectRecordsStartOffset, hasObjectSize: true);
                        }
                    }
                }
                catch (DwgException)
                {
                    // the only failure a caller has to expect
                }
            }
        }
    }

    [Fact]
    public void Open_R2000Entities_DecodesWithoutADiagnostic()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddLineRecord(0x30);
        builder.AddMap();
        var options = new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, Strict = true };

        var doc = Open(builder.Build(), options);

        Assert.Equal((DwgEntityKind.Line, 0x30ul), (Assert.Single(doc.Entities).Kind, doc.Entities[0].Handle));
        Assert.Empty(doc.Diagnostics);
    }

    [Theory]
    [InlineData(0x50, 0x51)] // the named attributes are not in the drawing
    [InlineData(0, 0)]       // no attribute is named although attributes follow
    public void Open_R2000_ReportsAnAttributeSequenceThatCannotBeFollowed(ulong first, ulong last)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddInsertRecord(0x30, block: 0x40, first, last, seqEnd: 0x52);
        builder.AddMap();
        var options = new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false };

        var doc = Open(builder.Build(), options);

        var insert = Assert.Single(doc.Entities);
        Assert.Equal(DwgEntityKind.Insert, insert.Kind);
        Assert.Empty(insert.Attributes);
        Assert.Contains(
            "entity 30: the stored attribute sequence cannot be followed; the attribute list may be incomplete or out of order.",
            doc.Diagnostics);
    }

    [Fact]
    public void Open_R2000_LayoutNameMustEndBeforeTheHandleStream()
    {
        var doc = Open(MakeDrawing(truncated: false), Options(strict: true));
        Assert.Equal("T", Assert.Single(doc.Layouts).Name);

        byte[] truncated = MakeDrawing(truncated: true);
        Assert.Empty(Open(truncated, Options(strict: false)).Layouts);
        Assert.Contains("layout 30", Assert.Throws<DwgException>(() => Open(truncated, Options(strict: true))).Message,
            StringComparison.Ordinal);

        static DwgReaderOptions Options(bool strict) => new()
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true, Strict = strict,
        };

        static byte[] MakeDrawing(bool truncated)
        {
            var builder = new FlatDrawingBuilder("AC1015", 3);
            builder.AddSection(0, new byte[4]);
            builder.AddSection(1, new byte[4]);
            var record = new RecordBitWriter();
            record.WriteRecord(w =>
            {
                w.WritePackedShortRaw(0x52);
                int sizeBit = w.BitsUsed;
                w.WriteRawUInt32(0);
                w.WriteHandle(0, 1, 0x30);
                w.WriteTwoBits(2); // no extended data
                w.WriteTwoBits(2); // no reactors
                for (int i = 0; i < 27; i++) w.WriteTwoBits(2); // empty plot strings and zero settings
                w.WriteTwoBits(1); // one-character name
                w.WriteRawByte(1);
                if (truncated)
                    w.WriteBits('T' >> 1, 7); // the owner's leading zero would complete the character
                else
                    w.WriteRawByte((byte)'T');
                w.PatchRawUInt32(sizeBit, (uint)w.BitsUsed);
                w.WriteHandle(4, 1, 0x20); // owner
            }, handleSizeBytes: 0);
            builder.Map.Add((0x30, builder.Position));
            builder.AddBytes(record.ToArray());
            builder.AddMap();
            return builder.Build();
        }
    }

    [Fact]
    public void Open_R14Entities_ReportsIncompleteEntityDecoding()
    {
        var builder = new FlatDrawingBuilder("AC1014", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(0x06); // SEQEND, which has no fields of its own
        body.WriteHandle(0, 1, 0x30);
        body.WriteTwoBits(2);           // no extended data
        body.WriteBit(false);           // no graphics
        int sizeBit = body.BitsUsed;
        body.WriteRawUInt32(0);         // object size in bits
        body.WriteTwoBits(2);           // entity mode: model space
        body.WriteTwoBits(2);           // no reactors
        body.WriteBit(true);            // linetype BYLAYER
        body.WriteBit(true);            // no entity links
        body.WriteTwoBits(2);           // colour BYBLOCK
        body.WriteTwoBits(1);           // linetype scale 1.0
        body.WriteTwoBits(2);           // visible
        body.PatchRawUInt32(sizeBit, (uint)body.BitsUsed);
        body.WriteHandle(3, 0, 0);      // extension dictionary
        body.WriteHandle(5, 0, 0);      // layer
        byte[] payload = body.ToArray();
        byte[] record = [(byte)payload.Length, 0, .. payload];
        builder.Map.Add((0x30, builder.Position));
        builder.AddBytes(record);
        builder.AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, record)));
        builder.AddMap();
        byte[] file = builder.Build();
        var options = new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false };

        var doc = Open(file, options);

        Assert.Equal(0x30ul, Assert.Single(doc.Entities).Handle);
        Assert.Equal("R13-R14 entity decoding is incomplete: entity layers, block references and geometry may be missing or wrong.",
            Assert.Single(doc.Diagnostics));

        var strict = new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, Strict = true };
        Assert.Contains("incomplete", Assert.Throws<DwgException>(() => Open(file, strict)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Preview_OutsideTheFile_IsReportedAndLeftOut()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x0D), uint.MaxValue);
        FlatDrawingBuilder.StoreLocatorCrc(file);

        var doc = Open(file);

        Assert.DoesNotContain(doc.Sections, s => s.Name == "AcDb:Preview");
        Assert.Contains("AcDb:Preview", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(0x7000_0000L)]
    [InlineData(0x7_0000_0000L)]
    public void ObjectMap_OffsetOutsideTheFile_IsDroppedAndReported(long offset)
    {
        var doc = OpenWithMap(b => b.Map.Add((0x30, offset)));

        Assert.Equal([0x2Aul], doc.Objects.Select(o => o.Handle));
        Assert.Equal(1, doc.HandleMap!.Count);
        Assert.Contains("outside the file data", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectMap_RecordWithAnotherHandle_IsLeftOutAndReported()
    {
        var doc = OpenWithMap(b => b.AddRecord(0x31, 0x13, mapHandle: 0x30));

        Assert.Equal([0x2Aul], doc.Objects.Select(o => o.Handle));
        Assert.Contains("holds handle 31", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 0L)]
    [InlineData(true, 0L)]
    [InlineData(false, 0x7000_0000L)]
    [InlineData(true, 0x7000_0000L)]
    public void ObjectMap_OnlyOutOfRangeRow_IsNotAValidEmptyMap(bool readObjects, long offset)
    {
        var options = Verified;
        options.ReadClasses = false;
        options.ReadObjects = readObjects;

        var valid = Open(Build(hasRecord: true, invalidOffset: null), options);
        Assert.Empty(valid.Diagnostics);
        Assert.Contains(valid.Sections, s => s.Name == "AcDb:AcDbObjects");
        if (readObjects)
        {
            Assert.Equal(0x2Aul, Assert.Single(valid.Objects).Handle);
        }

        var empty = Open(Build(hasRecord: false, invalidOffset: null), options);
        Assert.Empty(empty.Diagnostics);
        Assert.DoesNotContain(empty.Sections, s => s.Name == "AcDb:AcDbObjects");
        Assert.Empty(empty.Objects);
        byte[] damaged = Build(hasRecord: false, invalidOffset: offset);
        Assert.Contains("outside the file data", Assert.Throws<DwgException>(() => Open(damaged, options)).Message,
            StringComparison.Ordinal);

        options.Strict = false;
        var recovered = Open(damaged, options);
        Assert.Contains("1 of 1 entries point outside the file data", Assert.Single(recovered.Diagnostics), StringComparison.Ordinal);
        Assert.DoesNotContain(recovered.Sections, s => s.Name == "AcDb:AcDbObjects");
        Assert.Empty(recovered.Objects);
        if (readObjects)
        {
            Assert.Equal(0, Assert.IsType<DwgHandleMap>(recovered.HandleMap).Count);
        }

        static byte[] Build(bool hasRecord, long? invalidOffset)
        {
            var builder = new FlatDrawingBuilder("AC1015", 3);
            builder.AddSection(0, new byte[4]);
            builder.AddSection(1, new byte[4]);
            if (hasRecord)
            {
                builder.AddRecord(0x2A, 0x13);
            }
            if (invalidOffset is long bad)
            {
                builder.Map.Add((0x2A, bad));
            }
            builder.AddMap();
            return builder.Build();
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void ObjectMap_OffsetInALocatedSectionDoesNotWidenTheObjectArea(bool templateAfterObjects, bool readObjects)
    {
        var builder = new FlatDrawingBuilder("AC1015", 5);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddLocator(3, 0, 0);
        int templateOffset = builder.Position;
        if (!templateAfterObjects)
        {
            builder.AddSection(4, new byte[180]);
        }

        int first = builder.Position;
        builder.AddRecord(0x30, 0x13);
        builder.AddRecord(0x32, 0x13);
        int end = builder.Position;
        if (templateAfterObjects)
        {
            builder.AddBytes(new byte[128]); // unrelated gap after the object area
            templateOffset = builder.Position;
            builder.AddSection(4, new byte[180]);
        }

        builder.Map.Add((0x33, templateOffset + (templateAfterObjects ? 1 : 0)));
        builder.AddMap();
        byte[] file = builder.Build();

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        options.ReadObjects = readObjects;
        options.MaxSectionBytes = 64;
        var doc = Open(file, options);
        Assert.Equal(end - first, doc.Sections.Single(s => s.Name == "AcDb:AcDbObjects").Size);
        Assert.Equal(file[first..end], doc.ReadSection("AcDb:AcDbObjects"));
        Assert.Equal(readObjects ? [0x30ul, 0x32ul] : [], doc.Objects.Select(o => o.Handle));
        if (readObjects)
        {
            var map = Assert.IsType<DwgHandleMap>(doc.HandleMap);
            Assert.Null(map.Find(0x33));
            Assert.Equal(0ul, map.Find(0x30)!.Offset);
        }
        string diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("inside a known section", diagnostic, StringComparison.Ordinal);
        Assert.Contains("handle 33", diagnostic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AC1012", false)]
    [InlineData("AC1014", false)]
    [InlineData("AC1015", false)]
    [InlineData("AC1015", true)]
    public void ObjectMap_OverstatedThumbnailSize_KeepsTheRecordsItCovers(string magic, bool verifyChecksums)
    {
        byte[] file = FlatDrawingBuilder.Complete(magic, magic == "AC1015" ? 6 : 5).Build();
        int preview = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(0x0D));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(preview + 16), file.Length - preview - 36); // up to the end of the file

        AssertBothObjects(file, verifyChecksums);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void ObjectMap_OverstatedLocatorSize_KeepsTheRecordsItCovers(byte number)
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        int record = Enumerable.Range(0, 6).Select(i => 0x19 + 9 * i).Single(at => file[at] == number);
        int offset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(record + 1));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(record + 5), file.Length - offset);

        AssertBothObjects(file, verifyChecksums: false); // the table CRC no longer matches
    }

    [Theory]
    [InlineData(0, "AcDb:Header")]
    [InlineData(1, "AcDb:Classes")]
    public void ObjectMap_LocatorStretchedPastAFramedSectionWithAValidTableCrc_KeepsTheRecordsItCovers(byte number, string name)
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        int record = LocatorRecord(file, number);
        int offset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(record + 1));
        int map = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(LocatorRecord(file, 2) + 1));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(record + 5), map - offset);
        FlatDrawingBuilder.StoreLocatorCrc(file);

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        var doc = Open(file, options);

        Assert.Equal([0x2Aul, 0x12ul], doc.Objects.Select(o => o.Handle));
        Assert.Contains(doc.Sections, s => s.Name == "AcDb:AcDbObjects");
        Assert.StartsWith($"{name}: the section locator gives {map - offset} bytes", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectMap_LocatorShorterThanAFramedSection_LeavesItsRecordShapedBytesOut()
    {
        var nested = new FlatDrawingBuilder("AC1015", 0);
        int nestedStart = nested.Position;
        nested.AddRecord(0x33, 0x13);
        byte[] inner = nested.Build()[nestedStart..];

        var builder = new FlatDrawingBuilder("AC1015", 3);
        int header = builder.Position;
        builder.AddSection(0, FlatDrawingBuilder.FramedHeader(inner));
        builder.AddSection(1, new byte[4]);
        int first = builder.Position;
        builder.AddRecord(0x30, 0x13);
        int end = builder.Position;
        builder.Map.Add((0x33, header + 20)); // behind the sentinel and the size field
        builder.AddMap();
        byte[] file = builder.Build();
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(LocatorRecord(file, 0) + 5), 20);
        FlatDrawingBuilder.StoreLocatorCrc(file);

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        var doc = Open(file, options);

        Assert.Equal([0x30ul], doc.Objects.Select(o => o.Handle));
        Assert.Equal(file[first..end], doc.ReadSection("AcDb:AcDbObjects"));
        Assert.Contains(doc.Diagnostics, d => d.StartsWith("AcDb:Header: the section locator gives 20 bytes", StringComparison.Ordinal));
        Assert.Contains(doc.Diagnostics, d => d.Contains("inside a known section", StringComparison.Ordinal));
        Assert.Equal(2, doc.Diagnostics.Count);
    }

    private static int LocatorRecord(byte[] file, byte number) =>
        Enumerable.Range(0, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(0x15)))
            .Select(i => FlatDrawingBuilder.LocatorTable + 9 * i)
            .Single(at => file[at] == number);

    private static void AssertBothObjects(byte[] file, bool verifyChecksums)
    {
        var doc = Open(file, new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false, VerifyChecksums = verifyChecksums,
        });

        Assert.Equal([0x2Aul, 0x12ul], doc.Objects.Select(o => o.Handle));
        Assert.DoesNotContain(doc.Diagnostics, d => d.Contains("inside a known section", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectMap_RecordShapedThumbnailBytes_AreLeftOutOfTheObjectArea(bool validRecordCrc)
    {
        byte[] file = DrawingWithRecordInThumbnail(validRecordCrc, out int first, out int end);

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        var doc = Open(file, options);

        Assert.Equal(end - first, doc.Sections.Single(s => s.Name == "AcDb:AcDbObjects").Size);
        Assert.Equal(file[first..end], doc.ReadSection("AcDb:AcDbObjects"));
        Assert.Equal([0x30ul, 0x32ul], doc.Objects.Select(o => o.Handle));
        string diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("inside a known section", diagnostic, StringComparison.Ordinal);
        Assert.Contains("handle 33", diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectMap_RecordShapedThumbnailBytes_KeepTheRecordsUnderASectionCap()
    {
        byte[] file = DrawingWithRecordInThumbnail(validRecordCrc: false, out int first, out int end);

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        options.MaxSectionBytes = 64;
        var doc = Open(file, options);

        Assert.Equal(end - first, doc.Sections.Single(s => s.Name == "AcDb:AcDbObjects").Size);
        Assert.Equal(file[first..end], doc.ReadSection("AcDb:AcDbObjects"));
        Assert.Equal([0x30ul, 0x32ul], doc.Objects.Select(o => o.Handle));
    }

    /// <summary>Two intact records after a confirmed thumbnail whose pixel data frames a record with handle 33.</summary>
    private static byte[] DrawingWithRecordInThumbnail(bool validRecordCrc, out int first, out int end)
    {
        var nested = new FlatDrawingBuilder("AC1015", 0);
        int recordStart = nested.Position;
        nested.AddRecord(0x33, 0x13);
        byte[] record = nested.Build()[recordStart..];
        if (!validRecordCrc)
        {
            record[^1] ^= 1;
        }

        byte[] bmp = new byte[54 + record.Length + 100];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)bmp.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28), 24);
        record.CopyTo(bmp, 54);

        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int previewOffset = builder.Position;
        builder.AddPreview(bmp);
        first = builder.Position;
        builder.AddRecord(0x30, 0x13);
        builder.AddRecord(0x32, 0x13);
        end = builder.Position;
        builder.Map.Add((0x33, previewOffset + 20 + 54));
        builder.AddMap();
        return builder.Build();
    }

    [Fact]
    public void ObjectMap_TwoHandlesForOneRecord_KeepsTheRecordOnce()
    {
        var doc = OpenWithMap(b => b.Map.Add((0x30, b.Map[0].Offset)));

        Assert.Equal([0x2Aul], doc.Objects.Select(o => o.Handle));
        Assert.Contains("1 of 2 entries", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectMap_IdenticalRows_AllowLookupsAndInventory(bool repeatRow)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddRecord(0x2A, 0x13);
        if (repeatRow)
        {
            builder.Map.Add(builder.Map[0]);
        }
        builder.AddMap();

        var options = Verified;
        options.ReadClasses = false;
        var doc = Open(builder.Build(), options);

        var record = Assert.Single(doc.Objects);
        Assert.Equal(0x2Aul, record.Handle);
        var map = Assert.IsType<DwgHandleMap>(doc.HandleMap);
        Assert.Equal((ulong)record.StreamOffset, map.Find(record.Handle)!.Offset);
        Assert.Null(map.Find(0xFF));
        Assert.Single(map.Entries);
        Assert.Empty(doc.Diagnostics);
    }

    [Fact]
    public void ObjectMap_ConflictingOffsets_DoNotPublishAnAmbiguousHandle()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddRecord(0x2A, 0x13);
        builder.AddRecord(0x2A, 0x13);
        builder.Map.Add(builder.Map[0]); // a later repeat must not restore the handle
        builder.AddRecord(0x2B, 0x13);
        builder.AddMap();
        byte[] file = builder.Build();

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        var doc = Open(file, options);

        var record = Assert.Single(doc.Objects);
        Assert.Equal(0x2Bul, record.Handle);
        var map = Assert.IsType<DwgHandleMap>(doc.HandleMap);
        Assert.Null(map.Find(0x2A));
        Assert.Equal((ulong)record.StreamOffset, map.Find(0x2B)!.Offset);
        Assert.Contains("conflicting offsets", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        options.Strict = true;
        Assert.Contains("conflicting offsets", Assert.Throws<DwgException>(() => Open(file, options)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectMap_RecordPastTheEndOfTheFile_IsLeftOutAndReported()
    {
        var doc = OpenWithMap(b =>
        {
            b.Map.Add((0x30, b.Position));
            b.AddBytes(0xFF, 0x7F); // 32767 bytes follow, says the size prefix
        });

        Assert.Equal([0x2Aul], doc.Objects.Select(o => o.Handle));
        Assert.Contains("runs past the end", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectMap_FirstRecordResemblingTheStreamPrefix_IsKept(bool hasPrefix)
    {
        byte[] prefix = [0xCA, 0x0D, 0, 0];
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        if (hasPrefix)
        {
            builder.AddBytes(prefix);
        }

        int first = builder.Position;
        builder.AddObjectRecord(0x30, 512, body =>
        {
            // A 3,530-byte payload and type 512 encode the four marker bytes without a marker.
            while ((body.BitsUsed + 7) / 8 < 3530)
            {
                body.WriteRawByte(0);
            }
        });
        builder.AddLineRecord(0x32);
        builder.AddMap();
        byte[] file = builder.Build();
        Assert.Equal(prefix, file[first..(first + prefix.Length)]);

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        var doc = Open(file, options);
        Assert.Equal([0x30ul, 0x32ul], doc.Objects.Select(o => o.Handle));
        Assert.Equal(512, doc.Objects[0].TypeCode);
        Assert.Equal(hasPrefix ? prefix.Length : 0, doc.Objects[0].StreamOffset);
        Assert.Empty(doc.Diagnostics);

        options.Strict = true;
        Assert.Equal([0x30ul, 0x32ul], Open(file, options).Objects.Select(o => o.Handle));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectMap_DamagedSizeOverASoundRecord_LeavesOutOnlyTheDamagedRecord(bool verifyChecksums)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddRecord(0x2A, 0x13);
        builder.AddRecord(0x30, 0x13);
        builder.AddRecord(0x31, 0x13);
        builder.AddMap();
        byte[] file = builder.Build();
        file[builder.Map[1].Offset] += 5; // the size of record 30 now runs into record 31

        var doc = Open(file, new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false, VerifyChecksums = verifyChecksums,
        });

        Assert.Equal([0x2Aul, 0x31ul], doc.Objects.Select(o => o.Handle));
        string diagnostic = Assert.Single(doc.Diagnostics);
        Assert.StartsWith("object map: 1 of 3 entries have no usable record; first: handle 30 at ", diagnostic, StringComparison.Ordinal);
        Assert.EndsWith(
            verifyChecksums ? "the record failed CRC verification" : "the record has a wrong CRC and conflicts with another record",
            diagnostic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadMapped_WrongCrcRecord_GivesWayOnlyToBetterEvidence(bool verifyChecksums)
    {
        var builder = new FlatDrawingBuilder("AC1015", 0);
        int start = builder.Position;
        builder.AddBytes(0xCA, 0x0D, 0, 0);
        builder.AddRecord(0x30, 0x13); // damaged, and another listed record starts inside its size
        builder.AddRecord(0x32, 0x13); // damaged, nothing speaks against it
        builder.AddRecord(0x31, 0x13); // sound
        builder.AddRecord(0x31, 0x13); // damaged copy of the sound one
        byte[] data = builder.Build()[start..];
        var map = MapWithin(builder, start);
        int[] offsets = [.. map.Entries.Select(e => (int)e.Offset)];
        data[offsets[0]] += 5;
        data[offsets[2] - 1] ^= 1;
        data[^1] ^= 1;

        var diagnostics = new List<string>();
        var objects = ObjectStreamWalker.ReadMapped(data, map, startOffset: 4, hasObjectSize: true, verifyChecksums, diagnostics.Add);

        static string Rejected(int count, string why) =>
            $"object map: {count} of 4 entries have no usable record; first: handle 30 at 4: the record {why}";
        if (verifyChecksums)
        {
            Assert.Equal([(0x31ul, (long)offsets[2])], objects.Select(o => (o.Handle, o.StreamOffset)));
            Assert.Equal([Rejected(3, "failed CRC verification")], diagnostics);
        }
        else
        {
            Assert.Equal([(0x32ul, (long)offsets[1]), (0x31ul, offsets[2])], objects.Select(o => (o.Handle, o.StreamOffset)));
            Assert.Equal(
                [
                    $"object stream: 1 records have a wrong CRC and are kept; first: handle 32 at {offsets[1]}",
                    Rejected(2, "has a wrong CRC and conflicts with another record"),
                ],
                diagnostics);
        }
    }

    [Fact]
    public void ReadMapped_OffsetsOutOfRange_AreReportedAndTheOtherRecordsKept()
    {
        var builder = new FlatDrawingBuilder("AC1015", 0);
        int start = builder.Position;
        builder.AddBytes(0xCA, 0x0D, 0, 0);
        builder.AddRecord(0x30, 0x13);
        builder.AddRecord(0x32, 0x13);
        byte[] data = builder.Build()[start..];
        ulong length = (ulong)data.Length;
        DwgHandleMapEntry[] sound = [.. MapWithin(builder, start).Entries];
        DwgHandleMapEntry[] entries =
        [
            new(10, 0), new(11, 3), new(12, length - 2), new(13, length - 1), new(14, length), new(15, length + 100),
            new(16, (ulong)int.MaxValue + 1), new(17, (1UL << 32) + sound[0].Offset), new(18, ulong.MaxValue),
            .. sound,
        ];

        var diagnostics = new List<string>();
        var objects = ObjectStreamWalker.ReadMapped(data, new DwgHandleMap { Entries = entries }, startOffset: 4,
            hasObjectSize: true, diagnostic: diagnostics.Add);

        Assert.Equal([0x30ul, 0x32ul], objects.Select(o => o.Handle));
        Assert.Equal(
            "object map: 9 of 11 entries have no usable record; first: handle A at 0: the offset is outside the object data",
            Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectMap_UnreadablePair_IsReportedEvenWithoutTheInventory(bool readObjects)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int recordOffset = builder.Position;
        builder.AddRecord(0x30, 0x13);
        builder.AddSection(2, MapWithUnreadablePair(0x30, recordOffset));
        byte[] file = builder.Build();

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        options.ReadObjects = readObjects;
        var doc = Open(file, options);
        Assert.Contains("unreadable delta pair", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);

        options.Strict = true;
        Assert.Contains("unreadable delta pair", Assert.Throws<DwgException>(() => Open(file, options)).Message, StringComparison.Ordinal);
    }

    /// <summary>A valid first block, a second block with only a handle delta, and the empty end block.</summary>
    private static byte[] MapWithUnreadablePair(ulong handle, long offset)
    {
        var pair = new List<byte>();
        ulong unsigned = handle;
        while (unsigned > 0x7F)
        {
            pair.Add((byte)(unsigned | 0x80));
            unsigned >>= 7;
        }
        pair.Add((byte)unsigned);
        ulong magnitude = (ulong)Math.Abs(offset);
        while (magnitude > 0x3F)
        {
            pair.Add((byte)(magnitude | 0x80));
            magnitude >>= 7;
        }
        pair.Add((byte)(magnitude | (offset < 0 ? 0x40u : 0u)));

        return [.. HandleMapTests.Block([.. pair]), .. HandleMapTests.Block(0x01), .. HandleMapTests.Block()];
    }

    [Fact]
    public void ObjectMap_UnusableInnerOffset_DoesNotHideAChecksumValidRecord()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        long first = builder.Position;
        builder.AddLineRecord(0x30);
        builder.AddLineRecord(0x32);
        builder.Map.Add((0x31, first + 2)); // inside the first record, names no usable record
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false, VerifyChecksums = true,
        });

        Assert.Equal([0x30ul, 0x32ul], doc.Objects.Select(o => o.Handle));
        Assert.Contains("1 of 3 entries", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AC1015", true)]
    [InlineData("AC1015", false)]
    [InlineData("AC1014", true)]
    [InlineData("AC1012", true)]
    public void ObjectMap_UnusableFinalOffset_DoesNotShortenTheObjectArea(string magic, bool readObjects)
    {
        var builder = new FlatDrawingBuilder(magic, 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        long first = builder.Position;
        builder.AddRecord(0x30, 0x13);
        long last = builder.Position;
        builder.AddObjectRecord(0x32, 0x13, data => data.WriteRawUInt32(0));
        long area = builder.Position - first;
        builder.Map.Add((0x33, last + 11)); // a zero size word inside the final record
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false, ReadObjects = readObjects,
            VerifyChecksums = true,
        });

        Assert.Equal(area, doc.Sections.Single(s => s.Name == "AcDb:AcDbObjects").Size);
        Assert.Equal(readObjects ? [0x30ul, 0x32ul] : [], doc.Objects.Select(o => o.Handle));
        if (readObjects)
        {
            Assert.Contains("1 of 3 entries", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(doc.Diagnostics);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void ObjectMap_StrayEntryInsideASoundRecord_DoesNotRemoveIt(bool strayCrcValid, bool verifyChecksums,
        bool strayIsLast)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int first = builder.Position;
        var (innerOffset, _) = AddRecordAroundRecord33(builder, strayCrcValid);
        if (!strayIsLast)
        {
            builder.AddRecord(0x34, 0x13);
        }
        int end = builder.Position;
        builder.Map.Add((0x33, innerOffset));
        builder.AddMap();
        byte[] file = builder.Build();

        var doc = Open(file, new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false, VerifyChecksums = verifyChecksums,
        });

        Assert.Equal(file[first..end], doc.ReadSection("AcDb:AcDbObjects"));
        // With a valid CRC the inner record is listed and sound too, so both stay.
        var expected = new List<ulong> { 0x32 };
        if (strayCrcValid)
        {
            expected.Add(0x33);
        }
        if (!strayIsLast)
        {
            expected.Add(0x34);
        }
        Assert.Equal(expected, doc.Objects.Select(o => o.Handle));
        if (strayCrcValid)
        {
            Assert.Empty(doc.Diagnostics);
        }
        else
        {
            string diagnostic = Assert.Single(doc.Diagnostics);
            Assert.StartsWith($"object map: 1 of {(strayIsLast ? 2 : 3)} entries have no usable record; first: handle 33 at ",
                diagnostic, StringComparison.Ordinal);
            Assert.EndsWith(
                verifyChecksums ? "the record failed CRC verification" : "the record has a wrong CRC and conflicts with another record",
                diagnostic, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    public void LocateObjects_OnlyExtendsForASoundRecordWithinTheBounds(bool verifyChecksums, bool crossesSection,
        bool wrongCrc)
    {
        var builder = new FlatDrawingBuilder("AC1015", crossesSection ? 4 : 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddBytes(0xCA, 0x0D, 0, 0);
        int start = builder.Position - 4;
        var (innerStart, innerEnd) = AddRecordAroundRecord33(builder, innerCrcValid: true);
        int end = builder.Position;
        if (crossesSection)
        {
            builder.AddLocator(4, (uint)innerEnd, (uint)(end - innerEnd));
        }
        builder.Map.Add((0x33, innerStart));
        builder.AddMap();
        byte[] file = builder.Build();
        if (wrongCrc)
        {
            file[end - 1] ^= 1;
        }

        // The marker makes the entire area exceed the limit even though the outer record alone fits.
        int limit = wrongCrc || crossesSection ? end - start : end - start - 1;
        var container = R13R15Container.Parse(file, verifyChecksums, maxSectionBytes: limit);
        var section = container.SectionMap.FindByName("AcDb:AcDbObjects")!;
        Assert.Equal(file[start..innerEnd], container.ReadSection(new MemoryByteSource(file), section));
        Assert.Empty(container.ParseDiagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocateObjects_UnusableRowInsideASoundRecord_DoesNotStretchTheObjectArea(bool verifyChecksums)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        var (start, end, innerOffset, strayOffset) = AddRecordAroundRecord33AndStray(builder);
        builder.Map.Add((0x33, innerOffset));
        builder.Map.Add((0x35, strayOffset));
        builder.AddMap();
        builder.AddBytes(new byte[200]); // long enough for the stray row's declared end
        byte[] file = builder.Build();
        Assert.Equal(34, end - start);
        Assert.Equal(start + 124, strayOffset + 2 + 96 + 2);

        var container = R13R15Container.Parse(file, verifyChecksums, maxSectionBytes: 34);
        var section = container.SectionMap.FindByName("AcDb:AcDbObjects")!;
        Assert.Equal(34u, section.Size);
        Assert.Equal(file[start..end], container.ReadSection(new MemoryByteSource(file), section));

        var doc = Open(file, new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false,
            VerifyChecksums = verifyChecksums, MaxSectionBytes = 34,
        });
        Assert.Equal([0x32ul, 0x33ul], doc.Objects.Select(o => o.Handle));
        Assert.Equal(file[start..end], doc.ReadSection("AcDb:AcDbObjects"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocateObjects_UnusableRowOutsideTheArea_KeepsTheDeclaredTail(bool verifyChecksums)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int start = builder.Position;
        builder.AddRecord(0x30, 0x13);
        int strayOffset = builder.Position;
        builder.AddBytes(96, 0);
        builder.AddBytes(new byte[8]);
        builder.Map.Add((0x35, strayOffset));
        builder.AddMap();
        builder.AddBytes(new byte[200]); // long enough for the stray row's declared end
        byte[] file = builder.Build();

        var container = R13R15Container.Parse(file, verifyChecksums, maxSectionBytes: 1024);
        var section = container.SectionMap.FindByName("AcDb:AcDbObjects")!;
        Assert.Equal((ulong)(strayOffset + 2 + 96 + 2 - start), section.Size);
        Assert.Equal(file[start..(strayOffset + 100)], container.ReadSection(new MemoryByteSource(file), section));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocateObjects_ScansRecordPrefixesInBoundedWindows(bool gap)
    {
        const int records = 30_000;
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int first = builder.Position;
        for (int i = 0; i < records; i++)
        {
            builder.AddRecord((ulong)(0x30 + i), 0x13);
        }
        int end = builder.Position;
        if (gap)
        {
            builder.AddBytes(0); // one unused byte before the next section
        }
        builder.AddMap();
        byte[] file = builder.Build();

        var source = new CountingSource(new MemoryByteSource(file));
        var container = R13R15Container.Parse(source, verifyChecksums: false);
        Assert.Equal((ulong)(end - first), container.SectionMap.FindByName("AcDb:AcDbObjects")!.Size);
        Assert.Empty(container.ParseDiagnostics);
        int readsInArea = source.Reads.Count(r => r.Offset < end && r.Offset + r.Count > first);
        Assert.InRange(readsInArea, 1, gap ? records / 10 : 20);
    }

    [Fact]
    public void VerifyChecksums_BadInnerRecordDoesNotShortenTheObjectArea()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int first = builder.Position;
        builder.AddLineRecord(0x30);
        var (innerOffset, _) = AddRecordAroundRecord33(builder, innerCrcValid: false);
        int end = builder.Position;
        builder.Map.Add((0x33, innerOffset));
        builder.AddMap();
        byte[] file = builder.Build();

        var options = Verified;
        options.ReadClasses = false;
        options.Strict = false;
        var doc = Open(file, options);
        Assert.Equal(file[first..end], doc.ReadSection("AcDb:AcDbObjects"));
        Assert.Equal([0x30ul, 0x32ul], doc.Objects.Select(o => o.Handle));
        Assert.Contains("handle 33", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        Assert.Contains("failed CRC verification", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void VerifyChecksums_ReportsDamagedRecordAndSection()
    {
        var options = new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadEntities = false, VerifyChecksums = true,
        };
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        var intact = R13R15Container.Parse(file);

        byte[] badRecord = [.. file];
        badRecord[OffsetOf(intact, file, "AcDb:AcDbObjects") + 4 + 2 + 3] ^= 1; // the unused object size
        var unverified = Open(badRecord);
        Assert.Equal([0x2Aul, 0x12ul], unverified.Objects.Select(o => o.Handle));
        Assert.Equal("object stream: 1 records have a wrong CRC and are kept; first: handle 2A at 4",
            Assert.Single(unverified.Diagnostics));
        var strict = new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadEntities = false, Strict = true };
        Assert.Contains("wrong CRC", Assert.Throws<DwgException>(() => Open(badRecord, strict)).Message, StringComparison.Ordinal);

        var doc = Open(badRecord, options);
        Assert.Equal([0x12ul], doc.Objects.Select(o => o.Handle));
        Assert.Contains("CRC", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);

        foreach (string name in new[] { "AcDb:Header", "AcDb:Classes", "AcDb:Handles" })
        {
            byte[] badSection = [.. file];
            var entry = intact.SectionMap.FindByName(name)!;
            // The CRC of a framed section precedes its 16-byte sentinel; the map ends with one.
            badSection[OffsetOf(intact, file, name) + (int)entry.Size - (name == "AcDb:Handles" ? 1 : 17)] ^= 1;
            Assert.Throws<DwgException>(() => intact.ReadSection(new MemoryByteSource(badSection), entry, verifyChecksums: true));
            Assert.Equal((int)entry.Size, intact.ReadSection(new MemoryByteSource(badSection), entry).Length);
        }
    }

    [Fact]
    public void LocateObjects_BoundsTerminalChecksumReads()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int first = builder.Position;
        var offsets = new List<int>();
        for (ulong handle = 0x30; handle < 0x36; handle++)
        {
            offsets.Add(builder.Position);
            builder.AddObjectRecord(handle, 0x13, data => data.WriteBits(0, 40));
        }
        int end = builder.Position;
        builder.AddMap();
        byte[] file = builder.Build();
        foreach (int next in offsets.Skip(1).Append(end))
        {
            file[next - 1] ^= 1;
        }

        var source = new CountingSource(new MemoryByteSource(file));
        const int limit = 32; // the map fits, but there is not enough CRC budget to check all six records
        var container = R13R15Container.Parse(source, verifyChecksums: true, maxSectionBytes: limit);
        // Full checksum reads start at a candidate and exceed the six-byte prefix probe.
        int checksumBytes = source.Reads.Where(r => r.Offset >= first && r.Offset < end
            && offsets.Contains((int)r.Offset) && r.Count > 6).Sum(r => r.Count + 2);
        Assert.InRange(checksumBytes, 1, 2 * limit);
        Assert.Equal((ulong)(end - first), container.SectionMap.FindByName("AcDb:AcDbObjects")!.Size);
    }

    [Fact]
    public void LocateObjects_ReadsARecordNamedByRepeatedRowsOnce()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int preview = builder.Position;
        builder.AddPreview([0]);
        int first = builder.Position;
        builder.AddObjectRecord(0x30, 0x13, data =>
        {
            for (int i = 0; i < 30_000; i++)
            {
                data.WriteRawByte(0);
            }
        });
        int end = builder.Position;
        for (int i = 1; i < 64; i++)
        {
            builder.Map.Add(builder.Map[0]);
        }
        builder.AddMap();
        byte[] file = builder.Build();
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(preview + 16), file.Length - preview - 36); // covers the record

        var source = new CountingSource(new MemoryByteSource(file));
        var container = R13R15Container.Parse(source, verifyChecksums: true, maxSectionBytes: 64 * 1024);

        Assert.InRange(source.Reads.Sum(r => (long)r.Count), end - first, 2L * file.Length);
        Assert.Equal((ulong)(end - first), container.SectionMap.FindByName("AcDb:AcDbObjects")!.Size);
        Assert.Empty(container.ParseDiagnostics);
    }

    [Fact]
    public void LocateObjects_ChargesRecordRecoveryToTheChecksumBudget()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int preview = builder.Position;
        builder.AddPreview([0]);
        var offsets = new List<int>();
        for (ulong handle = 0x30; handle < 0x36; handle++)
        {
            offsets.Add(builder.Position);
            builder.AddObjectRecord(handle, 0x13, data => data.WriteBits(0, 40));
        }
        builder.AddMap();
        byte[] file = builder.Build();
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(preview + 16), file.Length - preview - 36); // covers the records

        var source = new CountingSource(new MemoryByteSource(file));
        const int limit = 32; // the map fits, but the six records take more than twice this
        var container = R13R15Container.Parse(source, verifyChecksums: true, maxSectionBytes: limit);

        int checksumBytes = source.Reads.Where(r => offsets.Contains((int)r.Offset) && r.Count > 6).Sum(r => r.Count + 2);
        Assert.InRange(checksumBytes, 1, 2 * limit);
        Assert.Contains(container.ParseDiagnostics, d => d.Contains("checksum-verified", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadSection_HonoursTheSizeLimits()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();

        var small = R13R15Container.Parse(file, maxSectionBytes: 100);
        Assert.Throws<DwgException>(() => small.ReadSection(new MemoryByteSource(file), small.SectionMap.FindByName("AcDb:AuxHeader")!));

        var budget = R13R15Container.Parse(file, maxDecompressedBytes: 200);
        var aux = budget.SectionMap.FindByName("AcDb:AuxHeader")!;
        Assert.Equal(123, budget.ReadSection(new MemoryByteSource(file), aux).Length);
        Assert.Throws<DwgException>(() => budget.ReadSection(new MemoryByteSource(file), aux));
    }

    [Fact]
    public void LocateObjects_HonoursTheBudgetBeforeReadingTheHandleMap()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        var intact = R13R15Container.Parse(file);
        var handles = intact.SectionMap.FindByName("AcDb:Handles")!;
        int mapOffset = OffsetOf(intact, file, "AcDb:Handles");
        var source = new CountingSource(new MemoryByteSource(file));

        Assert.Throws<DwgException>(() =>
            R13R15Container.Parse(source, maxDecompressedBytes: (int)handles.Size - 1));
        Assert.DoesNotContain(source.Reads,
            r => r.Offset < mapOffset + (long)handles.Size && r.Offset + r.Count > mapOffset);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LocateObjects_ReportsHandleMapLimitsOnce(bool readObjects, bool limitEntries)
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        var options = Verified;
        options.ReadClasses = false;
        options.ReadObjects = readObjects;
        var intact = Open(file, options);
        Assert.Contains(intact.Sections, s => s.Name == "AcDb:AcDbObjects");
        Assert.Equal(readObjects ? 2 : 0, intact.Objects.Count);
        long mapSize = (long)intact.Sections.Single(s => s.Name == "AcDb:Handles").Size;

        string expected;
        if (limitEntries)
        {
            options.MaxObjectCount = 1;
            expected = "entry cap";
        }
        else
        {
            options.MaxSectionBytes = mapSize - 1;
            expected = "more than the limit";
        }

        string message = Assert.Throws<DwgException>(() => Open(file, options)).Message;
        Assert.Contains("1 diagnostic(s)", message, StringComparison.Ordinal);
        Assert.Contains(expected, message, StringComparison.Ordinal);

        options.Strict = false;
        var limited = Open(file, options);
        Assert.Contains(limited.Sections, s => s.Name == "AcDb:Handles");
        Assert.DoesNotContain(limited.Sections, s => s.Name == "AcDb:AcDbObjects");
        Assert.Null(limited.HandleMap);
        Assert.Empty(limited.Objects);
        string diagnostic = Assert.Single(limited.Diagnostics);
        Assert.Contains("AcDb:AcDbObjects", diagnostic, StringComparison.Ordinal);
        Assert.Contains(expected, diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_R2000_ReusesTheCheckedHandleMapForTheObjectInventory()
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        var intact = R13R15Container.Parse(file);
        long handles = (long)intact.SectionMap.FindByName("AcDb:Handles")!.Size;
        long objects = (long)intact.SectionMap.FindByName("AcDb:AcDbObjects")!.Size;
        var options = new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false,
            MaxDecompressedBytes = handles + objects,
        };

        var doc = Open(file, options);

        Assert.Empty(doc.Diagnostics);
        Assert.Equal(2, doc.Objects.Count);
        Assert.Equal(2, doc.HandleMap!.Count);
    }

    [Fact]
    public void Open_R2000_ReadsTheTablesAndBlocks()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddObjectRecord(0x01, BlockControl.TypeCode, data => data.WriteBits(0x101, 10), 0, 0, 0x43, 0x41, 0); // one entry, model space
        builder.AddObjectRecord(0x02, SymbolTableParser.LayerControlTypeCode, data => data.WriteBits(0x101, 10), 0, 0, 0x10); // one entry
        builder.AddObjectRecord(0x10, LayerParser.LayerTypeCode, data =>
        {
            WriteEntryName(data, "Walls");
            data.WritePackedShortRaw(0x0011);   // frozen, plottable
            data.WritePackedShortRaw(80);       // colour
        }, 0x02, 0, 0, 0, 0x15);                // owner, extension dictionary, xref block, plot style, linetype
        builder.AddObjectRecord(0x15, SymbolTableParser.LinetypeTypeCode, data =>
        {
            WriteEntryName(data, "Dashed");
            WriteText(data, "Dashes");
            data.WriteTwoBits(1);               // pattern length 1.0
            data.WriteRawByte((byte)'A');
            data.WriteRawByte(0);               // no dashes
        }, 0, 0, 0);
        builder.AddObjectRecord(0x16, SymbolTableParser.StyleTypeCode, data =>
        {
            WriteEntryName(data, "Notes");
            data.WriteBits(0, 2);               // not a shape file, not vertical
            data.WriteBits(0b100110, 6);        // height 0, width factor 1, oblique angle 0
            data.WriteRawByte(0);               // generation flags
            data.WriteTwoBits(1);               // last height 1
            WriteText(data, "arial.ttf");
            WriteText(data, "");
        }, 0, 0, 0);
        builder.AddObjectRecord(0x41, BlockRecordParser.BlockRecordTypeCode, data =>
        {
            WriteEntryName(data, "*Model_Space");
            data.WriteBits(0b01000, 5);         // has attributes
            data.WriteBits(0b010101, 6);        // base point (1, 1, 1)
            WriteText(data, "");                // xref path
            data.WriteRawByte(1);               // one INSERT
            data.WriteRawByte(0);
        }, 0x01, 0, 0, 0x44, 0, 0, 0x47, 0x48, 0x50); // ..., BLOCK, no first or last entity, ENDBLK, insert, layout
        builder.AddObjectRecord(0x43, BlockRecordParser.BlockRecordTypeCode, data =>
        {
            WriteEntryName(data, "Ref");
            data.WriteBits(0b00100, 5);         // external reference, loaded
            data.WriteBits(0b101010, 6);        // base point (0, 0, 0)
            WriteText(data, "ref.dwg");
            data.WriteRawByte(0);
        }, 0x01, 0, 0, 0x49, 0x4A, 0);          // an external reference names no first and last entity
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false, VerifyChecksums = true, Strict = true,
        });

        var layer = Assert.Single(doc.Layers);
        Assert.Equal(("Walls", 80, true, true), (layer.Name, layer.ColorIndex, layer.IsFrozen, layer.IsPlottable));
        Assert.Equal(0x15ul, layer.References!.Linetype!.Value.Target);
        var linetype = Assert.Single(doc.Linetypes);
        Assert.Equal(("Dashed", "Dashes"), (linetype.Name, linetype.Description));
        var style = Assert.Single(doc.TextStyles);
        Assert.Equal(("Notes", "arial.ttf"), (style.Name, style.FontFile));

        Assert.Equal(["*Model_Space", "Ref"], doc.Blocks.Select(b => b.Name));
        Assert.Equal((true, DwgSpace.Model), (doc.Blocks[0].HasAttributes, doc.Blocks[0].Space));
        Assert.Equal(new DwgPoint3D(1, 1, 1), doc.Blocks[0].BasePoint);
        Assert.Equal((true, true, "ref.dwg"), (doc.Blocks[1].IsXref, doc.Blocks[1].IsLoaded, doc.Blocks[1].XrefPath));
        var model = doc.BlockTable.Records[0];
        Assert.Equal((0x44ul, 0x47ul), (model.BeginBlock!.Value.Target, model.EndBlock!.Value.Target));
        Assert.Equal([0x48ul], model.Inserts.Select(r => r.Target));
        Assert.Equal(0x50ul, model.Layout!.Value.Target);
        var external = doc.BlockTable.Records[1];
        Assert.Equal((0x49ul, 0x4Aul), (external.BeginBlock!.Value.Target, external.EndBlock!.Value.Target));
        Assert.Empty(model.Info.OwnedEntityHandles);
    }

    [Fact]
    public void Open_R2000_ResolvesBlockMembershipFromTheStoredSequence()
    {
        var options = new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false };
        var doc = Open(TwoModelSpaceLines(), options);

        var block = Assert.Single(doc.Blocks);
        Assert.Equal(0x41ul, block.Handle);
        Assert.Equal([0x30ul, 0x31ul], block.OwnedEntityHandles);
        Assert.Equal([0x30ul, 0x31ul], doc.Entities.Select(e => e.Handle));
        Assert.All(doc.Entities, e => Assert.Equal(0x41ul, e.OwnerHandle));
        Assert.Empty(doc.Diagnostics);

        using var json = JsonDocument.Parse(doc.ToJson());
        Assert.Equal(2, json.RootElement.GetProperty("blocks")[0].GetProperty("entityCount").GetInt32());
    }

    [Fact]
    public void Open_R2000_ListsANullOwnerMemberWithoutAssigningAnOwner()
    {
        var doc = Open(BuildR2000NullOwnerBlockDrawing(), new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });
        Assert.Equal([0x30ul], Assert.Single(doc.Blocks).OwnedEntityHandles);
        var line = Assert.Single(doc.Entities);
        Assert.True(line.CommonHandles!.Owner!.Value.IsNull);
        Assert.Null(line.OwnerHandle);
        Assert.Equal(DwgSpace.Unknown, line.Space);
        Assert.Empty(doc.Diagnostics);

        using var output = new MemoryStream();
        var skipped = Assert.Single(DwgDxfExporter.WriteDrawing(doc, output).Skipped);
        Assert.Equal((line.Handle, DwgDxfSkipReason.MissingReference), (skipped.Handle, skipped.Reason));
    }

    private static byte[] BuildR2000NullOwnerBlockDrawing()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0);
        builder.AddBlockRecord(0x41, "Fixture", firstEntity: 0x30, lastEntity: 0x30);
        builder.AddMap();
        return builder.Build();
    }

    [Theory]
    [InlineData(0x33, 0x41, new ulong[] { 0x30, 0x33, 0x31 }, false, true)]  // intact, and not in file order
    [InlineData(0x33, 0x41, new ulong[] { 0x30, 0x33 }, true, false)]        // the last linked entity is missing
    [InlineData(0x35, 0x41, new ulong[] { 0x30, 0x31, 0x33 }, true, true)]   // the first link names a missing entity
    [InlineData(0x33, 0x42, new ulong[] { 0x30, 0x31 }, true, true)]         // a linked entity belongs to another block
    public void Open_R2000_ReportsABrokenBlockSequence(ulong firstLink, ulong middleOwner, ulong[] members, bool broken, bool includeLast)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0x41, next: firstLink);
        if (includeLast)
        {
            builder.AddOwnedLineRecord(0x31, owner: 0x41, previous: 0x33);
        }

        builder.AddOwnedLineRecord(0x33, owner: middleOwner, previous: 0x30, next: 0x31);
        builder.AddBlockRecord(0x41, "*Model_Space", firstEntity: 0x30, lastEntity: 0x31);
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false });

        Assert.Equal(members, Assert.Single(doc.Blocks).OwnedEntityHandles);
        Assert.False(doc.Blocks[0].HasOwnedEntityList); // R2000 stores no list, so absence from it proves nothing
        Assert.Equal(broken, doc.Diagnostics.Any(d => d.StartsWith("block 41: the stored entity sequence", StringComparison.Ordinal)));
        using var json = JsonDocument.Parse(doc.ToJson());
        Assert.Equal(members.Length, json.RootElement.GetProperty("blocks")[0].GetProperty("entityCount").GetInt32());
    }

    [Fact]
    public void Open_R2000_RecoversOwnerlessModelEntitiesFromABrokenSequence()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0, next: 0x33, entityMode: 2);
        builder.AddOwnedLineRecord(0x31, owner: 0, previous: 0x33, entityMode: 2);
        builder.AddOwnedLineRecord(0x32, owner: 0, entityMode: 1);
        builder.AddBlockRecord(0x41, "*Model_Space", 0x30, 0x31);
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false });

        Assert.Equal([0x30ul, 0x31ul], Assert.Single(doc.Blocks).OwnedEntityHandles);
        Assert.Equal(0x41ul, doc.Entities.Single(e => e.Handle == 0x30).OwnerHandle);
        Assert.Equal(0x41ul, doc.Entities.Single(e => e.Handle == 0x31).OwnerHandle);
        Assert.Contains(doc.Diagnostics, d => d.StartsWith("block 41: the stored entity sequence", StringComparison.Ordinal));
        using var json = JsonDocument.Parse(doc.ToJson());
        Assert.Equal(2, json.RootElement.GetProperty("blocks")[0].GetProperty("entityCount").GetInt32());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Open_R2000_RecoversOnlyUnclaimedPaperEntitiesForTheBrokenActiveSheet(bool conflict, bool reverseBlockOrder)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0, next: 0x34, entityMode: 1);
        builder.AddOwnedLineRecord(0x31, owner: 0, entityMode: 1);
        builder.AddOwnedLineRecord(0x32, owner: 0, entityMode: 1);
        (ulong Handle, string Name, ulong First, ulong Last)[] sheets =
        [
            (0x41, "*Paper_Space", 0x30, 0x31),
            (0x42, "*Paper_Space0", 0x32, 0x32),
            (0x43, "*Paper_Space1", conflict ? 0x32ul : 0, conflict ? 0x32ul : 0),
        ];
        foreach (var (handle, name, first, last) in reverseBlockOrder ? Enumerable.Reverse(sheets) : sheets)
        {
            builder.AddBlockRecord(handle, name, first, last);
        }
        builder.Map.Sort((a, b) => a.Handle.CompareTo(b.Handle));
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false });

        Assert.Equal([0x30ul, 0x31ul], doc.Blocks.Single(b => b.Handle == 0x41).OwnedEntityHandles);
        Assert.Equal(conflict ? [] : [0x32ul], doc.Blocks.Single(b => b.Handle == 0x42).OwnedEntityHandles);
        Assert.Empty(doc.Blocks.Single(b => b.Handle == 0x43).OwnedEntityHandles);
        Assert.Equal(0x41ul, doc.Entities.Single(e => e.Handle == 0x30).OwnerHandle);
        Assert.Equal(0x41ul, doc.Entities.Single(e => e.Handle == 0x31).OwnerHandle);
        Assert.Equal(conflict ? null : 0x42ul, doc.Entities.Single(e => e.Handle == 0x32).OwnerHandle);
        Assert.Contains(doc.Diagnostics, d => d.StartsWith("block 41: the stored entity sequence", StringComparison.Ordinal));
        Assert.Equal(conflict, doc.Diagnostics.Any(d => d.Contains("ambiguous block membership", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData((byte)4, 0x42ul, false, true)] // explicit owner names another block
    [InlineData((byte)7, 0x42ul, false, true)] // unreadable owner reference
    [InlineData((byte)4, 0ul, true, false)]    // genuinely stored null owner
    public void Open_R2000_RequiresAKnownOwnerToAcceptANullOwner(byte ownerCode, ulong owner, bool member, bool broken)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        if (owner != 0)
        {
            builder.AddBlockRecord(0x42, "*Paper_Space", firstEntity: 0x30, lastEntity: 0x30);
        }
        builder.AddOwnedLineRecord(0x30, owner, ownerCode: ownerCode);
        builder.AddBlockRecord(0x41, "*Model_Space", firstEntity: 0x30, lastEntity: 0x30);
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false });

        Assert.Equal(member ? [0x30ul] : [], doc.Blocks.Single(b => b.Handle == 0x41).OwnedEntityHandles);
        Assert.Equal(broken, doc.Diagnostics.Any(d => d.StartsWith("block 41: the stored entity sequence", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("*Model_Space", 2u, true)]
    [InlineData("*Paper_Space", 1u, true)]
    [InlineData("*Paper_Space0", 1u, true)]  // the mode does not name the sheet
    [InlineData("Part", 2u, false)]
    [InlineData("Part", 1u, false)]
    [InlineData("*Model_Space", 1u, false)]
    [InlineData("*Paper_Space", 2u, false)]
    [InlineData("*Model_Space", 3u, false)]  // reserved: it stores no owner and names no space
    [InlineData("*Paper_Space", 3u, false)]
    public void Open_R2000_ChecksTheEntityModeAgainstTheSpaceOfTheBlock(string name, uint entityMode, bool belongs)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0x41, next: 0x33);
        builder.AddOwnedLineRecord(0x31, owner: 0x41, previous: 0x33);
        builder.AddOwnedLineRecord(0x33, owner: 0x41, previous: 0x30, next: 0x31, entityMode: entityMode);
        builder.AddBlockRecord(0x41, name, firstEntity: 0x30, lastEntity: 0x31);
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false });

        ulong[] members = belongs ? [0x30, 0x33, 0x31] : [0x30, 0x31];
        Assert.Equal(members, Assert.Single(doc.Blocks).OwnedEntityHandles);
        Assert.Equal(!belongs, doc.Diagnostics.Any(d => d.StartsWith("block 41: the stored entity sequence", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("*Paper_Space0", 0, false)]
    [InlineData("*Paper_Space0", 0, true)]
    [InlineData("DOOR", 0, false)]
    [InlineData("DOOR", 0, true)]
    [InlineData("*Paper_Space0", 0x42, false)]
    [InlineData("*Paper_Space0", 0x42, true)]
    public void Open_R2000_DoesNotListAnEntityWithANullOwnerInTwoBlocks(string secondName, int storedOwner, bool reverseBlockOrder)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddObjectRecord(0x01, BlockControl.TypeCode, data => data.WriteBits(0x101, 10), 0, 0, 0x42, 0, 0x41);
        builder.AddOwnedLineRecord(0x30, (ulong)storedOwner);
        (ulong Handle, string Name)[] blocks = [(0x41, "*Paper_Space"), (0x42, secondName)];
        foreach (var (handle, name) in reverseBlockOrder ? Enumerable.Reverse(blocks) : blocks)
        {
            builder.AddBlockRecord(handle, name, 0x30, 0x30);
        }

        builder.Map.Sort((a, b) => a.Handle.CompareTo(b.Handle));
        builder.AddMap();
        var doc = Open(builder.Build(), new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });

        bool ambiguous = storedOwner == 0;
        Assert.Empty(doc.Blocks.Single(b => b.Handle == 0x41).OwnedEntityHandles);
        Assert.Equal(ambiguous ? [] : [0x30ul], doc.Blocks.Single(b => b.Handle == 0x42).OwnedEntityHandles);
        Assert.Equal(ambiguous ? null : 0x42ul, Assert.Single(doc.Entities).OwnerHandle);
        Assert.Equal(ambiguous, doc.Diagnostics.Any(d => d.Contains("ambiguous block membership", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Open_R2000_DoesNotAssignAPaperEntityClaimedByTwoSheets(bool conflict, bool reverseBlockOrder)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddObjectRecord(0x01, BlockControl.TypeCode, data => data.WriteBits(0x101, 10), 0, 0, 0x42, 0, 0x41);
        builder.AddOwnedLineRecord(0x30, owner: 0, entityMode: 1);
        builder.AddOwnedLineRecord(0x31, owner: 0, next: 0x32, entityMode: 1);
        builder.AddOwnedLineRecord(0x32, owner: 0, previous: 0x31, entityMode: 1);
        ulong firstSheetLine = conflict ? 0x32ul : 0x30ul;
        ulong[] sheetOrder = reverseBlockOrder ? [0x42, 0x41] : [0x41, 0x42];
        foreach (ulong sheet in sheetOrder)
        {
            if (sheet == 0x41)
            {
                builder.AddBlockRecord(sheet, "*Paper_Space", firstSheetLine, firstSheetLine);
            }
            else
            {
                builder.AddBlockRecord(sheet, "*Paper_Space0", 0x31, 0x32);
            }
        }

        builder.Map.Sort((a, b) => a.Handle.CompareTo(b.Handle));
        builder.AddMap();
        var doc = Open(builder.Build(), new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true,
        });

        Assert.Equal(sheetOrder, doc.Blocks.Select(b => b.Handle));
        Assert.Equal(conflict ? [] : [0x30ul], doc.Blocks.Single(b => b.Handle == 0x41).OwnedEntityHandles);
        Assert.Equal(conflict ? [0x31ul] : [0x31ul, 0x32ul], doc.Blocks.Single(b => b.Handle == 0x42).OwnedEntityHandles);
        Assert.Equal(0x41ul, doc.Entities.Single(e => e.Handle == 0x30).OwnerHandle); // active-sheet fallback if unclaimed
        Assert.Equal(0x42ul, doc.Entities.Single(e => e.Handle == 0x31).OwnerHandle);
        var disputed = doc.Entities.Single(e => e.Handle == 0x32);
        Assert.Equal(DwgSpace.Paper, disputed.Space);
        Assert.Equal(conflict ? null : 0x42ul, disputed.OwnerHandle);
        var membershipDiagnostics = doc.Diagnostics.Where(d => d.Contains("ambiguous block membership", StringComparison.Ordinal));
        if (conflict)
        {
            Assert.Contains("32", Assert.Single(membershipDiagnostics), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(membershipDiagnostics);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VerifyChecksums_DoesNotUseADamagedObjectMap(bool readObjects)
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        var intact = R13R15Container.Parse(file);
        int size = (int)intact.SectionMap.FindByName("AcDb:Handles")!.Size;
        file[OffsetOf(intact, file, "AcDb:Handles") + size - 1] ^= 1; // the CRC of the empty end block
        var options = new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadEntities = false, ReadObjects = readObjects, VerifyChecksums = true,
        };

        var doc = Open(file, options);

        Assert.Contains("AcDb:Handles: the section failed CRC verification", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Sections, s => s.Name == "AcDb:AcDbObjects");
        Assert.Null(doc.HandleMap);
        Assert.Empty(doc.Objects);
        Assert.Throws<DwgException>(() => doc.ReadSection("AcDb:Handles"));
        options.Strict = true;
        Assert.Contains("CRC", Assert.Throws<DwgException>(() => Open(file, options)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_R2000_DoesNotKeepTheObjectMapBytes(bool readObjects)
    {
        byte[] file = FlatDrawingBuilder.Complete("AC1015").Build();
        var container = R13R15Container.Parse(file);
        var handles = container.SectionMap.FindByName("AcDb:Handles")!;
        Assert.True(container.TryGetHandleMapSection(handles, out _));

        var doc = new DwgDocument("synthetic.dwg", container, DwgFileHeader.Parse(file),
            new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadEntities = false, ReadObjects = readObjects }, file);

        Assert.Equal(readObjects ? 2 : 0, doc.Objects.Count);
        Assert.False(container.TryGetHandleMapSection(handles, out _));
    }

    [Fact]
    public void Open_R2000_ReportsABlockWhoseOnlyEntityIsMissing()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddBlockRecord(0x41, "*Model_Space", firstEntity: 0x30, lastEntity: 0x30);
        builder.AddMap();

        var doc = Open(builder.Build(), new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false });

        Assert.Empty(Assert.Single(doc.Blocks).OwnedEntityHandles);
        Assert.Contains(doc.Diagnostics, d => d.StartsWith("block 41: the stored entity sequence", StringComparison.Ordinal));
    }

    [Fact]
    public void Open_R2000_WithoutEntities_ReportsUnreadBlockMembership()
    {
        var options = new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false,
        };
        var doc = Open(TwoModelSpaceLines(), options);

        Assert.Empty(doc.Entities);
        Assert.Empty(Assert.Single(doc.Blocks).OwnedEntityHandles);
        Assert.Contains("block membership is not read", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_AC1015_ReadsStoredHeaderAfterBothPreR2004ViewportHandles()
    {
        var sample = new HeaderLayoutTests.HeaderSample
        {
            ViewportEntityHeader = 0x77,
            ViewportEntityHeaderControl = 0x78,
        };
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, HeaderLayoutTests.BuildHeader(2000, sample));
        builder.AddSection(1, new byte[4]);
        builder.AddMap();
        string folder = Path.Combine(Path.GetTempPath(), "dwgio-r2000-header-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "header.dwg");
            File.WriteAllBytes(path, builder.Build());

            var opened = Assert.IsType<DwgHeaderVariables>(DwgDocument.Open(path).HeaderVariables);
            var stored = DwgDocument.ReadStoredHeaderVariables(path);
            foreach (var header in new[] { opened, stored })
            {
                Assert.Equal(0x10UL, header.Handles.CurrentLayer);
                Assert.Equal(sample.ExtMin, header.ExtMin);
                Assert.Equal(sample.ExtMax, header.ExtMax);
                Assert.Equal(0x0DUL, header.Handles.GroupDictionary);
                Assert.Equal(DwgInsUnits.Millimeters, header.InsUnits);
            }

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, Program.Run(["inspect", path, "--header-only"], output, error));
            Assert.Empty(error.ToString());
            string report = output.ToString();
            Assert.Contains("insunits=Millimeters", report, StringComparison.Ordinal);
            Assert.Contains("Stored model extents: min=(-10, -20, -1)  max=(1852.25, 111.5, 5.25)", report, StringComparison.Ordinal);
            Assert.Contains("Current layer: (handle=10)", report, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>An R2000 model-space block whose stored sequence links the two LINEs as its members.</summary>
    private static byte[] TwoModelSpaceLines()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0x41, next: 0x31);
        builder.AddOwnedLineRecord(0x31, owner: 0x41, previous: 0x30);
        builder.AddBlockRecord(0x41, "*Model_Space", firstEntity: 0x30, lastEntity: 0x31);
        builder.AddMap();
        return builder.Build();
    }

    [Theory]
    [InlineData("AC1012")]
    [InlineData("AC1014")]
    public void Open_R13R14_ReadsLayersAndReportsOtherUnreadTableRecordsOnce(string magic)
    {
        var builder = new FlatDrawingBuilder(magic, 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddObjectRecord(0x02, SymbolTableParser.LayerControlTypeCode, data => data.WriteBits(0x101, 10), 0, 0, 0x10); // one entry
        foreach (var (handle, name) in new[] { (0x10ul, "W"), (0x11ul, "Walls") })
        {
            builder.AddObjectRecord(handle, LayerParser.LayerTypeCode, data =>
            {
                WriteEntryName(data, name);
                data.WriteBits(handle == 0x10 ? 0b0000ul : 0b1111ul, 4); // on/unlocked or frozen, off, frozen in new viewports, locked
                data.WritePackedShortRaw(80);   // colour
            }, 0x02, 0, 0, 0x15);               // owner, extension dictionary, xref block, linetype
        }

        builder.AddObjectRecord(0x15, SymbolTableParser.LinetypeTypeCode, data => WriteEntryName(data, "Dashed"), 0, 0, 0);
        builder.AddObjectRecord(0x16, SymbolTableParser.StyleTypeCode, data => WriteEntryName(data, "Notes"), 0, 0, 0);
        builder.AddObjectRecord(0x41, BlockRecordParser.BlockRecordTypeCode, data => WriteEntryName(data, "*Model_Space"), 0, 0, 0);
        builder.AddMap();
        byte[] file = builder.Build();

        var doc = Open(file, new DwgReaderOptions { ReadHeader = false, ReadMetadata = false, ReadClasses = false, VerifyChecksums = true });

        Assert.Equal([0x02ul, 0x10ul, 0x11ul, 0x15ul, 0x16ul, 0x41ul], doc.Objects.Select(o => o.Handle));
        Assert.Equal(["W", "Walls"], doc.Layers.Select(l => l.Name));
        var on = doc.Layers[0];
        Assert.True(on.IsOn);
        Assert.True(on.IsPlottable);
        Assert.Equal(-3, on.LineWeight);
        Assert.Equal(80, on.ColorIndex);
        var off = doc.Layers[1];
        Assert.True(off.IsOff && off.IsFrozen && off.IsFrozenInNewViewports && off.IsLocked);
        Assert.All(doc.Layers, layer => Assert.Equal(0x15ul, layer.References!.Linetype!.Value.Target));
        Assert.All(doc.Layers, layer => Assert.Null(layer.References!.PlotStyle));
        Assert.Single(doc.SymbolTables.Layers.Records);
        Assert.Single(doc.SymbolTables.Layers.Unlisted);
        Assert.Empty(doc.Linetypes);
        Assert.Empty(doc.TextStyles);
        Assert.Empty(doc.Blocks);
        Assert.Contains("linetypes and", Assert.Single(doc.Diagnostics, d => d.StartsWith("R13-R14 table records are not read", StringComparison.Ordinal)), StringComparison.Ordinal);
        // A deliberately truncated legacy block is now attempted and rejected, without
        // affecting the independent layer inventory.
        Assert.Contains(doc.Diagnostics, d => d.StartsWith("block 41 @", StringComparison.Ordinal));
        Assert.Equal(2, doc.Diagnostics.Count);
        var withoutLayers = Open(file, new DwgReaderOptions { ReadLayers = false, ReadHeader = false, ReadMetadata = false, ReadClasses = false, ReadEntities = false });
        Assert.Empty(withoutLayers.Layers);
    }

    /// <summary>Writes the name and the cross-reference fields a table record starts with.</summary>
    private static void WriteEntryName(RecordBitWriter record, string name)
    {
        WriteText(record, name);
        record.WriteBit(false);             // 64-flag
        record.WriteTwoBits(2);             // xref index
        record.WriteBit(false);             // xref dependent
    }

    private static void WriteText(RecordBitWriter record, string text)
    {
        record.WritePackedShortRaw((ushort)text.Length);
        foreach (char c in text)
        {
            record.WriteRawByte((byte)c);
        }
    }

    /// <summary>Opens a drawing of one good record (2A) and whatever <paramref name="change"/> adds.</summary>
    private static DwgDocument OpenWithMap(Action<FlatDrawingBuilder> change)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddRecord(0x2A, 0x13);
        change(builder);
        builder.AddMap();
        return Open(builder.Build(), new DwgReaderOptions
        {
            ReadHeader = false, ReadMetadata = false, ReadEntities = false, ReadClasses = false,
        });
    }

    /// <summary>
    /// Appends a 34-byte sound record 32 around sound record 33 and, just after it inside that record, a
    /// two-byte size prefix whose frame declares 124 bytes from the start of record 32.
    /// </summary>
    private static (int Start, int End, int InnerOffset, int StrayOffset) AddRecordAroundRecord33AndStray(
        FlatDrawingBuilder builder)
    {
        var nested = new FlatDrawingBuilder("AC1015", 0);
        int nestedStart = nested.Position;
        nested.AddRecord(0x33, 0x13);
        byte[] inner = nested.Build()[nestedStart..];

        int start = builder.Position;
        int innerOffset = 0;
        int strayOffset = 0;
        builder.AddObjectRecord(0x32, 0x13, data =>
        {
            int padding = (8 - data.BitsUsed % 8) % 8;
            data.WriteBits(0, padding);
            innerOffset = start + 2 + data.BytesUsed;
            foreach (byte value in inner)
            {
                data.WriteRawByte(value);
            }
            strayOffset = start + 2 + data.BytesUsed;
            data.WriteRawByte(96); // 2 prefix bytes + 96 size + 2 CRC: start + 24 + 100 = start + 124
            data.WriteRawByte(0);
            while (data.BytesUsed < 30)
            {
                data.WriteRawByte(0);
            }
        });
        return (start, builder.Position, innerOffset, strayOffset);
    }

    /// <summary>
    /// Appends sound record 32 around record 33 and returns the inner record's bounds. The outer record goes on after it.
    /// </summary>
    private static (int Start, int End) AddRecordAroundRecord33(FlatDrawingBuilder builder, bool innerCrcValid)
    {
        var nested = new FlatDrawingBuilder("AC1015", 0);
        int nestedStart = nested.Position;
        nested.AddRecord(0x33, 0x13);
        byte[] inner = nested.Build()[nestedStart..];
        if (!innerCrcValid)
        {
            inner[^1] ^= 1; // header and handle still match
        }

        int outer = builder.Position;
        int innerOffset = 0;
        builder.AddObjectRecord(0x32, 0x13, data =>
        {
            int alignedBytes = (data.BitsUsed + 7) / 8;
            data.WriteBits(0, alignedBytes * 8 - data.BitsUsed);
            innerOffset = outer + 2 + alignedBytes; // the outer size prefix is two bytes
            foreach (byte value in inner)
            {
                data.WriteRawByte(value);
            }

            data.WriteRawUInt32(0);
        });
        return (innerOffset, innerOffset + inner.Length);
    }

    /// <summary>The map of a builder without locators, with offsets from <paramref name="start"/>.</summary>
    private static DwgHandleMap MapWithin(FlatDrawingBuilder builder, int start) =>
        new() { Entries = [.. builder.Map.Select(e => new DwgHandleMapEntry(e.Handle, (ulong)(e.Offset - start)))] };

    private static int OffsetOf(R13R15Container container, byte[] file, string name)
    {
        var layout = new List<SectionPageLayout>();
        container.ReadSection(new MemoryByteSource(file), container.SectionMap.FindByName(name)!, pageLayout: layout);
        return (int)layout[0].FileOffset;
    }

    private sealed class CountingSource(ByteSource inner) : ByteSource
    {
        public List<(long Offset, int Count)> Reads { get; } = [];

        public override long Length => inner.Length;

        protected override void ReadCore(long offset, Span<byte> destination)
        {
            Reads.Add((offset, destination.Length));
            inner.Read(offset, destination);
        }
    }
}
