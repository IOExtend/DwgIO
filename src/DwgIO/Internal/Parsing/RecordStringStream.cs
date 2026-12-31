using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Reads inline codepage strings (R2004) or separate UTF-16LE string-stream strings (R2007+)
/// from an <c>AcDb:AcDbObjects</c> record.
/// </summary>
/// <remarks>
/// In R2007 records a string or a data field that leaves its own area throws. Later releases keep their lenient
/// reading: a missing string is empty, and damaged lengths are not always noticed.
/// </remarks>
internal sealed class RecordStringStream
{
    private const int StrictYear = 2007;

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
        string recordLabel,
        byte[]? record = null)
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
        if (year == StrictYear && (handleStreamBits == 0 || dataEndBit <= minDataBit))
        {
            // Every record ends with at least an owner reference, so no handle stream means a damaged object size.
            throw new DwgException($"{recordLabel} {info.Handle:X}: the object size does not fit the record.");
        }

        // A caller that already holds the record payload passes it, so it is not copied a second time.
        var slice = record ?? stream[info.BitsStart..(info.BitsStart + info.BitsLength)];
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

        var stringReader = new BitReaderMsb(slice, year == StrictYear ? stringEndBit : null);
        stringReader.SeekBit(stringStart);
        return new RecordStringStream(stringReader, stringEndBit, encoding, stringStart);
    }

    /// <summary>Keep an optional string read inside the area that holds the string, even in lenient releases.</summary>
    /// <remarks>
    /// A read from the string stream does not depend on where the data cursor stopped, so a data field that ran past
    /// the body does not prevent it.
    /// </remarks>
    public void LimitReaders(BitReaderMsb dataReader)
    {
        if (_stringReader is null)
        {
            dataReader.LimitTo(BodyEndBit);
        }
        else
        {
            _stringReader.LimitTo(_stringEndBit);
        }
    }

    /// <summary>
    /// Reads a string whose length is announced by the record, such as an MTEXT colour name. The announced
    /// characters must lie inside the string area (R2007+) or the record body (R2004). Unlike <see cref="Read"/>,
    /// a string that is missing or cut short throws instead of being read from the bits that follow it.
    /// </summary>
    /// <returns>The string, or null when the announced length is zero.</returns>
    /// <exception cref="DwgException">The announced string does not fit in its area.</exception>
    public string? ReadAnnounced(BitReaderMsb dataReader, string context, int year)
    {
        if (year < StrictYear)
        {
            return ReadBoundedString(dataReader, BodyEndBit, context, utf16: false, _encoding);
        }

        if (_stringReader is null)
        {
            throw new DwgException($"{context} is announced but the record has no string stream.");
        }

        return ReadBoundedString(_stringReader, _stringEndBit, context, utf16: true, Encoding.Unicode);
    }

    private static string? ReadBoundedString(BitReaderMsb reader, int endBit, string context, bool utf16,
        Encoding encoding)
    {
        int start = reader.PositionBit;
        if (start >= endBit)
        {
            throw new DwgException($"{context} is announced but no bits are left in its area.");
        }

        int count = (int)reader.ReadPackedShort();
        int byteCount = utf16 ? count * 2 : count;
        if (reader.PositionBit > endBit || reader.PositionBit + byteCount * 8L > endBit)
        {
            reader.SeekBit(start);
            throw new DwgException($"{context} announces {count} characters that do not fit in its area.");
        }

        if (count == 0)
        {
            return null;
        }

        var raw = new byte[byteCount];
        for (int i = 0; i < byteCount; i++)
        {
            raw[i] = reader.ReadRawByte();
        }

        return encoding.GetString(raw).TrimEnd('\0');
    }

    public string Read(BitReaderMsb dataReader, string context, int year)
    {
        if (year == StrictYear)
        {
            // From here on a data field cannot be read out of the string area.
            dataReader.LimitTo(BodyEndBit);
            return _stringReader is null ? string.Empty : _stringReader.ReadUtf16String(context);
        }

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
