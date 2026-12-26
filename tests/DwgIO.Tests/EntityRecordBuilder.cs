using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// Builds one entity record in the layout of AutoCAD 2004, 2007, 2010, 2013 or 2018. Write the type-specific fields to
/// <see cref="Body"/>, the strings with <see cref="AddString"/> at their place among the fields, and the
/// type-specific references with <see cref="AddHandle"/>.
/// </summary>
/// <remarks>
/// The common data stores an owner, a reactor, an extension dictionary, a linetype, a material (R2007+) and a plot
/// style reference. The shadow flags differ from the flags around them, so a reader with a wrong flag order loses
/// the type-specific references.
/// </remarks>
internal sealed class EntityRecordBuilder
{
    public const ulong EntityHandle = 0x50;
    public const ulong OwnerHandle = 0x20;
    public const ulong LayerHandle = 0x22;

    private const int StringChunk = 0x8000;
    private readonly int _year;
    private readonly ushort _typeCode;
    private readonly ulong _handle;
    private readonly ulong _ownerHandle;
    private readonly byte? _ownerHandleLength;
    private readonly byte _entityMode;
    private readonly int _handleStreamSizeByte;
    private readonly int _objectSizeBit;
    private readonly int _bodyStartBit;
    private readonly List<string> _strings = [];
    private readonly List<(byte Code, ulong Value)> _handles = [];

    public EntityRecordBuilder(int year, ushort typeCode, ulong handle = EntityHandle, ulong ownerHandle = OwnerHandle,
        byte? ownerHandleLength = null, byte entityMode = 0)
    {
        if (year is not (2004 or 2007 or 2010 or 2013 or 2018))
        {
            throw new ArgumentOutOfRangeException(nameof(year));
        }

        _year = year;
        _typeCode = typeCode;
        _handle = handle;
        _ownerHandle = ownerHandle;
        _ownerHandleLength = ownerHandleLength;
        _entityMode = entityMode;
        if (year >= 2010)
        {
            _handleStreamSizeByte = Body.BytesUsed;
            Body.WriteZeros(3); // handle-stream size as a three-byte VarUInt, patched in Build
            Body.WriteTwoBits(2); // object type: raw short form, also valid for class codes
            Body.WriteRawByte((byte)typeCode);
            Body.WriteRawByte((byte)(typeCode >> 8));
        }
        else
        {
            Body.WritePackedShortRaw(typeCode);
            _objectSizeBit = Body.BitsUsed;
            Body.WriteRawUInt32(0); // object data size in bits, patched in Build
        }

        Body.WriteHandle(0, 1, handle);
        WriteCommonData();
        _bodyStartBit = Body.BitsUsed;
    }

    /// <summary>Positioned at the first type-specific field.</summary>
    public RecordBitWriter Body { get; } = new();

    /// <summary>Adds the next string: inline in R2004, to the string stream since R2007.</summary>
    public EntityRecordBuilder AddString(string value)
    {
        if (_year < 2007)
        {
            Body.WritePackedShortRaw(checked((ushort)value.Length));
            foreach (byte b in Encoding.ASCII.GetBytes(value))
            {
                Body.WriteRawByte(b);
            }
        }
        else
        {
            _strings.Add(value);
        }

        return this;
    }

    /// <summary>Adds a type-specific reference; they follow the common ones in this order.</summary>
    public EntityRecordBuilder AddHandle(byte code, ulong value)
    {
        _handles.Add((code, value));
        return this;
    }

    /// <summary>Completes the record. The builder cannot be used afterwards.</summary>
    public EntityRecord Build()
    {
        int bodyEndBit = Body.BitsUsed;
        if (_year >= 2007)
        {
            WriteStringStream();
        }

        int dataEndBit = Body.BitsUsed;
        int ownerHandleBit = Body.BitsUsed;
        if (_entityMode == 0)
        {
            WriteHandle(4, _ownerHandle);
        }

        if (_ownerHandleLength is byte ownerHandleLength)
        {
            Body.PatchBits(ownerHandleBit + 4, ownerHandleLength, 4);
        }

        WriteHandle(4, 0x30); // reactor
        WriteHandle(3, 0x31); // extension dictionary
        WriteHandle(5, LayerHandle);
        WriteHandle(5, 0x32); // linetype
        if (_year >= 2007)
        {
            WriteHandle(5, 0x33); // material
        }

        WriteHandle(5, 0x34); // plot style
        foreach (var (code, value) in _handles)
        {
            WriteHandle(code, value);
        }

        if (_year >= 2010)
        {
            int size = Body.BytesUsed * 8 - dataEndBit;
            Body.PatchRawByte(_handleStreamSizeByte, (byte)(0x80 | (size & 0x7F)));
            Body.PatchRawByte(_handleStreamSizeByte + 1, (byte)(0x80 | ((size >> 7) & 0x7F)));
            Body.PatchRawByte(_handleStreamSizeByte + 2, checked((byte)(size >> 14)));
        }
        else
        {
            Body.PatchRawUInt32(_objectSizeBit, (uint)dataEndBit);
        }

        return new EntityRecord(Body.ToArray(), _year, _typeCode, _bodyStartBit, bodyEndBit) { Handle = _handle };
    }

    private void WriteCommonData()
    {
        Body.WriteTwoBits(2); // no extended data
        Body.WriteBit(false); // no graphics
        Body.WriteTwoBits(_entityMode); // 0: an owner reference is stored, 1: paper space, 2: model space
        Body.WriteTwoBits(1); // one reactor
        Body.WriteRawByte(1);
        Body.WriteBit(false); // an extension dictionary reference is stored
        if (_year >= 2013)
        {
            Body.WriteBit(false); // no AcDs data
        }

        Body.WritePackedShortTag3(); // colour: BYLAYER
        Body.WriteTwoBits(1); // linetype scale 1
        Body.WriteTwoBits(3); // linetype reference
        if (_year >= 2007)
        {
            Body.WriteTwoBits(3); // material reference
            Body.WriteRawByte(1); // shadow flags
        }

        Body.WriteTwoBits(3); // plot style reference
        if (_year >= 2010)
        {
            Body.WriteBits(0, 3); // no visual styles
        }

        Body.WriteTwoBits(2); // visible
        Body.WriteRawByte(29); // lineweight: BYLAYER
    }

    private void WriteStringStream()
    {
        if (_strings.Count == 0)
        {
            Body.WriteBit(false);
            return;
        }

        int start = Body.BitsUsed;
        foreach (string value in _strings)
        {
            Body.WritePackedShortRaw(checked((ushort)value.Length));
            foreach (byte b in Encoding.Unicode.GetBytes(value))
            {
                Body.WriteRawByte(b);
            }
        }

        int bits = Body.BitsUsed - start;
        if (bits >= StringChunk)
        {
            WriteRawShort(checked((ushort)(bits / StringChunk)));
            bits = bits % StringChunk | StringChunk;
        }

        WriteRawShort((ushort)bits);
        Body.WriteBit(true);
    }

    private void WriteRawShort(ushort value)
    {
        Body.WriteRawByte((byte)value);
        Body.WriteRawByte((byte)(value >> 8));
    }

    private void WriteHandle(byte code, ulong value)
    {
        byte count = 0;
        while (count < 8 && value >> (8 * count) != 0)
        {
            count++;
        }

        Body.WriteHandle(code, count, value);
    }
}

/// <summary>A record from <see cref="EntityRecordBuilder"/>.</summary>
/// <param name="Payload">The record without its size prefix and CRC.</param>
/// <param name="Year">Release the layout belongs to.</param>
/// <param name="TypeCode">Object type code.</param>
/// <param name="BodyStartBit">First bit of the type-specific fields.</param>
/// <param name="BodyEndBit">First bit after the type-specific fields.</param>
internal sealed record EntityRecord(byte[] Payload, int Year, ushort TypeCode, int BodyStartBit, int BodyEndBit)
{
    /// <summary>Handle of the entity.</summary>
    public ulong Handle { get; init; } = EntityRecordBuilder.EntityHandle;

    /// <summary>Appends the record to an object stream.</summary>
    public void AppendTo(RecordBitWriter stream) => stream.WriteRecord(p =>
    {
        foreach (byte b in Payload)
        {
            p.WriteRawByte(b);
        }
    }, handleSizeBytes: Year >= 2010 ? 3 : 0);

    /// <summary>Decodes the record the way the document does.</summary>
    /// <param name="className">Class name for a code of 500 or above.</param>
    /// <param name="report">Receives the messages about optional data that could not be read.</param>
    public DwgEntity Decode(string? className = null, Action<string>? report = null) =>
        Assert.IsType<DwgEntity>(EntityDecoder.Decode(
            Info(className), Payload, Year, out _, out _, forceEntity: true, report: report));

    /// <summary>
    /// Opens the record at its first type-specific field. After a group's decode method has run on the result,
    /// the reader must stand at <see cref="RecordStringStream.BodyEndBit"/>.
    /// </summary>
    public (BitReaderMsb Reader, RecordStringStream Strings) OpenBody()
    {
        var reader = new BitReaderMsb(Payload);
        ulong handleStreamBits = ObjectRecordPreamble.ReadUpToHandle(reader, Year, Payload.Length * 8);
        _ = EntityDecoder.ReadCommonEntityData(reader, Year, Handle);
        var strings = RecordStringStream.Open(Info(null), Payload, Year, 30, handleStreamBits, reader.PositionBit, "record");
        return (reader, strings);
    }

    private DwgObjectInfo Info(string? className) => new()
    {
        StreamOffset = 0,
        SizeBytes = (uint)Payload.Length,
        TypeCode = TypeCode,
        ClassName = className,
        Handle = Handle,
        StreamHandle = new DwgHandle(0, 1, Handle),
        BitsStart = 0,
        BitsLength = Payload.Length,
    };
}
