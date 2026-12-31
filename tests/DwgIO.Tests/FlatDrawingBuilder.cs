using System.Buffers.Binary;
using DwgIO.Internal.Container;

namespace DwgIO.Tests;

/// <summary>Builds R13, R14 and R2000 files: locator table, plain sections, object records and object map.</summary>
internal sealed class FlatDrawingBuilder
{
    public const int LocatorTable = 0x19;

    private static readonly byte[] LocatorSentinel = Convert.FromHexString("95A04E2899821AE55E41E05F9D3A4D00");
    private static readonly byte[] HeaderSentinel = Convert.FromHexString("CF7B1F23FDDE38A95F7C68B84E6D335F");
    private static readonly byte[] ClassSentinel = Convert.FromHexString("8DA1C4B8C4A9F8C5C0DCF45FE7CFB68A");
    private static readonly byte[] PreviewSentinel = Convert.FromHexString("1F256D07D43628289D57CA3F9D44102B");

    private readonly string _magic;
    private readonly List<byte> _data = [];
    private readonly List<(byte Number, uint Offset, uint Size)> _locators = [];
    private readonly int _locatorCount;
    private uint _previewOffset;

    public FlatDrawingBuilder(string magic, int locatorCount)
    {
        _magic = magic;
        _locatorCount = locatorCount;
    }

    /// <summary>Map entries (handle, absolute file offset) in the order they are stored.</summary>
    public List<(ulong Handle, long Offset)> Map { get; } = [];

    /// <summary>File offset at which the next byte is placed.</summary>
    public int Position => LocatorTable + _locatorCount * 9 + 18 + _data.Count;

    /// <summary>A drawing with every section, a class-defined object and erased bytes between two records.</summary>
    public static FlatDrawingBuilder Complete(string magic, int locatorCount = 6)
    {
        var builder = new FlatDrawingBuilder(magic, locatorCount);
        if (locatorCount > 5)
        {
            builder.AddSection(5, new byte[123]);
        }

        builder.AddPreview([0]);
        builder.AddSection(0, Framed(HeaderSentinel, [1, 2, 3, 4]));
        builder.AddSection(1, Framed(ClassSentinel, Classes(("APP", "AcDbOne", "ONE"), ("APP", "AcDbTwo", "TWO"))));
        builder.AddBytes(0xCA, 0x0D, 0, 0);
        builder.AddRecord(0x2A, 0x13);
        builder.AddBytes(0xEE, 0xEE, 0xEE); // left from an erased object
        builder.AddRecord(0x12, 501);
        builder.Map.Reverse(); // ascending handles, descending offsets
        builder.AddMap();
        if (locatorCount > 3)
        {
            builder.AddLocator(3, 0, 0); // a record of a section the file does not have
        }

        if (locatorCount > 4)
        {
            builder.AddSection(4, [0, 0, 1, 0]);
        }

        return builder;
    }

    public void AddLocator(byte number, uint offset, uint size) => _locators.Add((number, offset, size));

    public void AddBytes(params byte[] bytes) => _data.AddRange(bytes);

    public void AddSection(byte number, byte[] bytes)
    {
        AddLocator(number, (uint)Position, (uint)bytes.Length);
        AddBytes(bytes);
    }

    public void AddPreview(byte[] content)
    {
        _previewOffset = (uint)Position;
        AddBytes(PreviewSentinel);
        AddBytes(BitConverter.GetBytes(content.Length));
        AddBytes(content);
        AddBytes([.. PreviewSentinel.Select(b => (byte)~b)]);
    }

    /// <summary>Appends an object record and its map entry; <paramref name="mapHandle"/> overrides the latter.</summary>
    public void AddRecord(ulong handle, ushort typeCode, ulong? mapHandle = null)
    {
        Map.Add((mapHandle ?? handle, Position));
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(typeCode);
        if (string.CompareOrdinal(_magic, "AC1015") >= 0)
        {
            body.WriteRawUInt32(0); // object size in bits
        }

        body.WriteHandle(0, (byte)(handle > 0xFF ? 2 : 1), handle);
        byte[] payload = body.ToArray();
        byte[] record = [(byte)payload.Length, 0, .. payload];
        AddBytes(record);
        AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, record)));
    }

    /// <summary>Appends an R2000 LINE record with default common entity data and a line from (1, 0) to (2, 0).</summary>
    public void AddLineRecord(ulong handle)
    {
        Map.Add((handle, Position));
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(0x13);
        int sizeBit = body.BitsUsed;
        body.WriteRawUInt32(0); // object size in bits
        body.WriteHandle(0, 1, handle);
        body.WriteTwoBits(2);   // no extended data
        body.WriteBit(false);   // no graphics preview
        body.WriteTwoBits(0);   // entity mode
        body.WriteTwoBits(2);   // no reactors
        body.WriteBit(true);    // no extension dictionary
        body.WriteTwoBits(2);   // colour BYBLOCK
        body.WriteTwoBits(1);   // linetype scale 1.0
        body.WriteTwoBits(0);   // linetype flags
        body.WriteTwoBits(0);   // plot-style flags
        body.WriteTwoBits(2);   // not invisible
        body.WriteRawByte(0);   // lineweight
        body.WriteBit(true);    // z is zero
        body.WriteRawDouble(1.0);
        body.WriteTwoBits(0);   // end x = start x
        body.WriteRawDouble(2.0);
        body.WriteTwoBits(0);   // end y = start y
        body.WriteBit(true);    // thickness 0
        body.WriteBit(true);    // extrusion default
        body.PatchRawUInt32(sizeBit, (uint)((body.BitsUsed + 7) / 8 * 8));
        byte[] payload = body.ToArray();
        byte[] record = [(byte)payload.Length, 0, .. payload];
        AddBytes(record);
        AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, record)));
    }

    /// <summary>
    /// Appends an R2000 model-space INSERT record, which names its block record and, if present, its first and last
    /// ATTRIB and its SEQEND.
    /// </summary>
    public void AddInsertRecord(ulong handle, ulong block, ulong firstAttribute = 0, ulong lastAttribute = 0, ulong seqEnd = 0,
        bool hasAttributes = true, double x = 0)
    {
        Map.Add((handle, Position));
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(0x07);
        int sizeBit = body.BitsUsed;
        body.WriteRawUInt32(0); // object size in bits
        body.WriteHandle(0, 1, handle);
        body.WriteTwoBits(2);   // no extended data
        body.WriteBit(false);   // no graphics preview
        body.WriteTwoBits(2);   // entity mode: model space
        body.WriteTwoBits(2);   // no reactors
        body.WriteBit(true);    // no entity links
        body.WriteTwoBits(2);   // colour BYBLOCK
        body.WriteTwoBits(1);   // linetype scale 1.0
        body.WriteTwoBits(0);   // linetype flags
        body.WriteTwoBits(0);   // plot-style flags
        body.WriteTwoBits(2);   // not invisible
        body.WriteRawByte(0);   // lineweight
        body.WriteTwoBits(x == 0 ? 2u : 0u);
        if (x != 0)
            body.WriteRawDouble(x);
        body.WriteBits(0b1010, 4); // insertion Y and Z are zero
        body.WriteTwoBits(3);   // scale (1, 1, 1)
        body.WriteTwoBits(2);   // rotation 0
        body.WriteBits(0b101001, 6); // extrusion (0, 0, 1)
        body.WriteBit(hasAttributes); // attributes follow
        body.PatchRawUInt32(sizeBit, (uint)body.BitsUsed);
        body.WriteHandle(3, 1, 0);                        // extension dictionary
        body.WriteHandle(5, 1, 0);                        // layer
        body.WriteHandle(5, 1, (byte)block);              // block record
        if (hasAttributes)
        {
            body.WriteHandle(4, 1, (byte)firstAttribute);
            body.WriteHandle(4, 1, (byte)lastAttribute);
            body.WriteHandle(3, 1, (byte)seqEnd);
        }
        byte[] payload = body.ToArray();
        byte[] record = [(byte)payload.Length, 0, .. payload];
        AddBytes(record);
        AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, record)));
    }

    /// <summary>
    /// Appends an R2000 block record named <paramref name="name"/> that names its first and last entities.
    /// </summary>
    public void AddBlockRecord(ulong handle, string name, ulong firstEntity = 0, ulong lastEntity = 0, string? xrefPath = null)
    {
        AddObjectRecord(handle, 0x31, data =>
        {
            WriteFlatText(data, name);
            data.WriteBit(false);               // 64-flag
            data.WriteTwoBits(2);               // xref index
            data.WriteBit(false);               // xref dependent
            data.WriteBits(xrefPath is null ? 0u : 0b00100u, 5); // external attachment when a path is supplied
            data.WriteBits(xrefPath is null ? 0b010101u : 0b101010u, 6); // existing block base or origin for the xref
            WriteFlatText(data, xrefPath ?? "");
            data.WriteRawByte(0);               // no INSERTs
        }, xrefPath is null ? [0x01, 0, 0, 0x60, firstEntity, lastEntity, 0x61, 0] : [0x01, 0, 0, 0x60, 0x61, 0]);
    }

    private static void WriteFlatText(RecordBitWriter record, string text)
    {
        record.WritePackedShortRaw((ushort)text.Length);
        foreach (char c in text)
        {
            record.WriteRawByte((byte)c);
        }
    }

    /// <summary>
    /// Appends an R2000 LINE record with a stored owner and the previous and next entity links of its block.
    /// An <paramref name="entityMode"/> of 1 (paper space) or 2 (model space) stores no owner.
    /// </summary>
    public void AddOwnedLineRecord(ulong handle, ulong owner, ulong? previous = null, ulong? next = null, uint entityMode = 0,
        byte ownerCode = 4, double endX = 1)
    {
        Map.Add((handle, Position));
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(0x13);
        int sizeBit = body.BitsUsed;
        body.WriteRawUInt32(0); // object size in bits
        body.WriteHandle(0, 1, handle);
        body.WriteTwoBits(2);   // no extended data
        body.WriteBit(false);   // no graphics preview
        body.WriteTwoBits(entityMode);
        body.WriteTwoBits(2);   // no reactors
        body.WriteBit(false);   // previous and next entity links are stored
        body.WriteTwoBits(2);   // colour BYBLOCK
        body.WriteTwoBits(1);   // linetype scale 1.0
        body.WriteTwoBits(0);   // linetype flags
        body.WriteTwoBits(0);   // plot-style flags
        body.WriteTwoBits(2);   // not invisible
        body.WriteRawByte(0);   // lineweight
        body.WriteBit(true);    // z is zero
        body.WriteRawDouble(1.0);
        body.WriteTwoBits(endX == 1 ? 0u : 3u);
        if (endX != 1)
            body.WriteRawDouble(endX);
        body.WriteRawDouble(2.0);
        body.WriteTwoBits(0);   // end y = start y
        body.WriteBit(true);    // thickness 0
        body.WriteBit(true);    // extrusion default
        body.PatchRawUInt32(sizeBit, (uint)body.BitsUsed);
        if (entityMode == 0)
        {
            body.WriteHandle(ownerCode, 1, owner);   // owner
        }

        body.WriteHandle(3, 1, 0);                // extension dictionary
        body.WriteHandle(4, 1, previous ?? 0);    // previous entity
        body.WriteHandle(4, 1, next ?? 0);        // next entity
        body.WriteHandle(5, 1, 0);                // layer
        byte[] payload = body.ToArray();
        byte[] record = [(byte)payload.Length, 0, .. payload];
        AddBytes(record);
        AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, record)));
    }

    /// <summary>
    /// Appends a non-entity record without reactors: <paramref name="writeData"/> writes the type's own
    /// fields, then come the references. The record has no extension dictionary flag, so the first reference is
    /// the owner and the second the dictionary. R13 and R14 store the object size after the extended data.
    /// </summary>
    public void AddObjectRecord(ulong handle, ushort typeCode, Action<RecordBitWriter> writeData, params ulong[] references)
    {
        Map.Add((handle, Position));
        var body = new RecordBitWriter();
        body.WritePackedShortRaw(typeCode);
        bool sizeAfterType = string.CompareOrdinal(_magic, "AC1015") >= 0;
        int sizeBit = body.BitsUsed;
        if (sizeAfterType)
        {
            body.WriteRawUInt32(0); // object size in bits
        }

        body.WriteHandle(0, (byte)(handle > 0xFF ? 2 : 1), handle);
        body.WriteTwoBits(2);   // no extended data
        if (!sizeAfterType)
        {
            sizeBit = body.BitsUsed;
            body.WriteRawUInt32(0);
        }

        body.WriteTwoBits(2);   // no reactors
        writeData(body);
        body.PatchRawUInt32(sizeBit, (uint)body.BitsUsed);
        foreach (ulong reference in references)
        {
            body.WriteHandle(4, 1, reference);
        }

        byte[] payload = body.ToArray();
        byte[] record = [(byte)payload.Length, (byte)(payload.Length >> 8), .. payload]; // below 32 KiB
        AddBytes(record);
        AddBytes(BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, record)));
    }

    /// <summary>Stores <see cref="Map"/> as locator record 2: one block of pairs and the empty end block.</summary>
    public void AddMap()
    {
        var pairs = new List<byte>();
        ulong lastHandle = 0;
        long lastOffset = 0;
        foreach (var (handle, offset) in Map)
        {
            WriteUnsigned(pairs, handle - lastHandle);
            WriteSigned(pairs, offset - lastOffset);
            (lastHandle, lastOffset) = (handle, offset);
        }

        AddSection(2, [.. MapBlock([.. pairs]), .. MapBlock([])]);
    }

    public byte[] Build()
    {
        if (_locators.Count != _locatorCount)
        {
            throw new InvalidOperationException($"{_locators.Count} locators for a table of {_locatorCount}.");
        }

        var file = new byte[Position];
        System.Text.Encoding.ASCII.GetBytes(_magic).CopyTo(file, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x0D), _previewOffset);
        file[0x13] = 30; // Windows-1252
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x15), _locatorCount);
        int at = LocatorTable;
        foreach (var (number, offset, size) in _locators)
        {
            file[at] = number;
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 1), offset);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 5), size);
            at += 9;
        }

        LocatorSentinel.CopyTo(file, at + 2);
        _data.CopyTo(file, at + 18);
        StoreLocatorCrc(file);
        return file;
    }

    /// <summary>Recomputes the CRC of the locator table after a test changed the table.</summary>
    public static void StoreLocatorCrc(byte[] file)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(0x15));
        int mask = count switch { 3 => 0xA598, 4 => 0x8101, 5 => 0x3CC4, 6 => 0x8461, _ => 0 };
        int at = LocatorTable + count * 9;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)(DwgCrc.Crc16(0, file.AsSpan(0, at)) ^ mask));
    }

    /// <summary>A header section that frames itself with its size, CRC and sentinels.</summary>
    public static byte[] FramedHeader(byte[] data) => Framed(HeaderSentinel, data);

    private static byte[] Framed(byte[] sentinel, byte[] data)
    {
        byte[] sized = [.. BitConverter.GetBytes(data.Length), .. data];
        return [.. sentinel, .. sized, .. BitConverter.GetBytes(DwgCrc.Crc16(0xC0C1, sized)), .. sentinel.Select(b => (byte)~b)];
    }

    private static byte[] Classes(params (string App, string Cpp, string Dxf)[] classes)
    {
        var writer = new RecordBitWriter();
        for (int i = 0; i < classes.Length; i++)
        {
            writer.WritePackedShortRaw((ushort)(500 + i));
            writer.WritePackedShortRaw(0);
            foreach (string text in new[] { classes[i].App, classes[i].Cpp, classes[i].Dxf })
            {
                writer.WritePackedShortRaw((ushort)text.Length);
                foreach (char c in text)
                {
                    writer.WriteRawByte((byte)c);
                }
            }

            writer.WriteBit(false);
            writer.WritePackedShortRaw(0x1F3);
        }

        return writer.ToArray();
    }

    private static byte[] MapBlock(byte[] pairs)
    {
        int size = pairs.Length + 2;
        byte[] block = [(byte)(size >> 8), (byte)size, .. pairs];
        ushort crc = DwgCrc.Crc16(0xC0C1, block);
        return [.. block, (byte)(crc >> 8), (byte)crc];
    }

    private static void WriteUnsigned(List<byte> output, ulong value)
    {
        while (value > 0x7F)
        {
            output.Add((byte)(value | 0x80));
            value >>= 7;
        }

        output.Add((byte)value);
    }

    // Seven bits per byte; the last byte holds six and the sign.
    private static void WriteSigned(List<byte> output, long value)
    {
        ulong magnitude = (ulong)Math.Abs(value);
        while (magnitude > 0x3F)
        {
            output.Add((byte)(magnitude | 0x80));
            magnitude >>= 7;
        }

        output.Add((byte)(magnitude | (value < 0 ? 0x40u : 0u)));
    }
}
