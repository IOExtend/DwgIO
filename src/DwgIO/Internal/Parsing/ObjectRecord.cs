using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// A non-entity record (table entry, control object, dictionary) opened past its common part: the data reader is at
/// the first type-specific field and the handle reader at the first type-specific reference.
/// </summary>
internal sealed class ObjectRecord
{
    private readonly byte[] _stream;
    private readonly ushort _codepage;
    private readonly ulong _handleStreamBits;
    private readonly int _commonDataEndBit;
    private RecordStringStream? _strings;

    private ObjectRecord(DwgObjectInfo info, byte[] stream, int year, ushort codepage)
    {
        Info = info;
        Year = year;
        _stream = stream;
        _codepage = codepage;

        byte[] record = stream[info.BitsStart..(info.BitsStart + info.BitsLength)];
        Data = new BitReaderMsb(record);
        _handleStreamBits = ObjectRecordPreamble.ReadUpToHandle(Data, year, info.BitsLength * 8);
        EntityDecoder.SkipExtendedData(Data);
        uint reactorCount = Data.ReadPackedInt();
        // R13 to R2000 have no flag and always store the reference, as a null one when there is no dictionary.
        bool hasExtensionDictionary = year < 2004 || !Data.ReadBit();
        if (year >= 2013)
        {
            _ = Data.ReadBit(); // has AcDs binary data
        }

        _commonDataEndBit = Data.PositionBit;
        Handles = HandleStreamReader.Open(record, info.Handle, _handleStreamBits, _commonDataEndBit);
        CommonHandles = ObjectHandles.Read(Handles, reactorCount, hasExtensionDictionary);
    }

    public DwgObjectInfo Info { get; }

    public int Year { get; }

    /// <summary>Type-specific data fields.</summary>
    public BitReaderMsb Data { get; }

    /// <summary>Type-specific references. Reads throw when <see cref="CommonHandles"/> is not complete.</summary>
    public HandleStreamReader Handles { get; }

    public ObjectHandles CommonHandles { get; }

    /// <summary>Encoding of the 8-bit strings (before R2007).</summary>
    public Encoding Encoding => MetadataByteCursor.GetEncoding(_codepage);

    /// <summary>Opens a record of an R2000 or later drawing.</summary>
    /// <param name="info">Inventory entry of the record.</param>
    /// <param name="stream">The decompressed <c>AcDb:AcDbObjects</c> section.</param>
    /// <param name="year">Release year of the drawing.</param>
    /// <param name="codepage">Codepage of the inline strings (before R2007).</param>
    /// <exception cref="DwgException">The common data is truncated. Damaged references do not throw here.</exception>
    public static ObjectRecord Open(DwgObjectInfo info, byte[] stream, int year, ushort codepage) =>
        new(info, stream, year, codepage);

    /// <summary>Reads the next string: inline before R2007, from the string stream since.</summary>
    public string ReadString()
    {
        _strings ??= RecordStringStream.Open(
            Info, _stream, Year, _codepage, _handleStreamBits, _commonDataEndBit, Info.TypeName);
        return _strings.Read(Data, Info.TypeName, Year);
    }
}
