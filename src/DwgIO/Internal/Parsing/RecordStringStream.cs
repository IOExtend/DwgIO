using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Reads inline codepage strings (R2004) or separate UTF-16LE string-stream strings (R2007+)
/// from an <c>AcDb:AcDbObjects</c> record.
/// </summary>
internal sealed class RecordStringStream
{
    private readonly BitReaderMsb? _stringReader;
    private readonly int _stringEndBit;
    private readonly Encoding _encoding;

    private RecordStringStream(BitReaderMsb? stringReader, int stringEndBit, Encoding encoding, int bodyEndBit)
    {
        BodyEndBit = bodyEndBit;
        _stringReader = stringReader;
        _stringEndBit = stringEndBit;
        _encoding = encoding;
    }

    /// <summary>
    /// Bit position, from the start of the record payload, at which the type-specific data ends: the start of the
    /// string stream, or the has-strings bit when there is none, or the start of the handle stream (R2004).
    /// </summary>
    public int BodyEndBit { get; }

    public static RecordStringStream Open(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        ushort codepage,
        ulong handleStreamBits,
        int minDataBit,
        string recordLabel)
    {
        Encoding encoding = MetadataByteCursor.GetEncoding(codepage);
        long totalPayloadBits = info.BitsLength * 8L;
        if (year < 2007)
        {
            return new RecordStringStream(null, 0, encoding, (int)(totalPayloadBits - (long)handleStreamBits));
        }

        if (handleStreamBits > (ulong)totalPayloadBits || totalPayloadBits - (long)handleStreamBits < 17)
        {
            throw new DwgException($"{recordLabel} {info.Handle:X}: invalid R2007+ string/handle stream framing.");
        }

        int dataEndBit = (int)(totalPayloadBits - (long)handleStreamBits);
        var slice = stream[info.BitsStart..(info.BitsStart + info.BitsLength)];
        var tailReader = new BitReaderMsb(slice);
        tailReader.SeekBit(dataEndBit - 1);
        if (!tailReader.ReadBit())
        {
            return new RecordStringStream(null, 0, encoding, dataEndBit - 1);
        }

        var lenReader = new BitReaderMsb(slice);
        int stringEndBit = dataEndBit - 17;
        lenReader.SeekBit(stringEndBit);
        int stringBits = lenReader.ReadRawByte() | (lenReader.ReadRawByte() << 8);
        if ((stringBits & 0x8000) != 0)
        {
            // String streams of at least 32768 bits use a second length word.
            stringEndBit -= 16;
            if (stringEndBit < minDataBit)
            {
                throw new DwgException($"{recordLabel} {info.Handle:X}: extended string stream length is truncated.");
            }

            lenReader.SeekBit(stringEndBit);
            int high = lenReader.ReadRawByte() | (lenReader.ReadRawByte() << 8);
            stringBits = (stringBits & 0x7FFF) | (high << 15);
        }

        int stringStart = stringEndBit - stringBits;
        if (stringStart < minDataBit)
        {
            throw new DwgException($"{recordLabel} {info.Handle:X}: string stream start {stringStart} overlaps data bits.");
        }

        var stringReader = new BitReaderMsb(slice);
        stringReader.SeekBit(stringStart);
        return new RecordStringStream(stringReader, stringEndBit, encoding, stringStart);
    }

    public string Read(BitReaderMsb dataReader, string context, int year)
    {
        if (year >= 2007)
        {
            if (_stringReader is null || _stringReader.PositionBit >= _stringEndBit)
            {
                return string.Empty;
            }

            return _stringReader.ReadUtf16String(context);
        }

        return dataReader.ReadCodepageString(_encoding, context);
    }
}
