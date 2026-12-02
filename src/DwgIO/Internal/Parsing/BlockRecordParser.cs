using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses <c>BLOCK_RECORD</c> (<c>0x31</c>) table records from <c>AcDb:AcDbObjects</c> into <see cref="DwgBlockInfo"/>.
/// </summary>
internal static class BlockRecordParser
{
    public const ushort BlockRecordTypeCode = 0x31;

    public static DwgBlockInfo Parse(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        ushort codepage,
        IReadOnlySet<ulong>? knownLayoutHandles = null)
    {
        var reader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
        ulong handleStreamBits = year >= 2010 ? reader.ReadVarUInt() : 0UL;

        _ = reader.ReadObjectType(year >= 2010);
        _ = reader.ReadHandle();

        EntityDecoder.SkipExtendedData(reader);
        uint reactorCount = reader.ReadPackedInt();
        bool noXdic = reader.ReadBit();
        if (year >= 2013)
        {
            _ = reader.ReadBit(); // has AcDs binary data
        }

        var strings = RecordStringStream.Open(info, stream, year, codepage, handleStreamBits, reader.PositionBit, "BLOCK_RECORD");
        string name = strings.Read(reader, "BLOCK_RECORD", year);

        bool hasNoXrefIndex = reader.ReadBit(); // 64-flag
        if (!hasNoXrefIndex)
        {
            _ = reader.ReadPackedShort();
        }

        _ = reader.ReadBit(); // xref dependent
        bool isAnonymous = reader.ReadBit();
        bool hasAttributes = reader.ReadBit();
        bool isXref = reader.ReadBit();
        bool isXrefOverlay = reader.ReadBit();
        bool isLoaded = year >= 2000 && reader.ReadBit();

        uint ownedCount = year >= 2004 ? reader.ReadPackedInt() : 0U;
        string? xrefPath = isXref ? strings.Read(reader, "BLOCK_RECORD", year) : null;

        var (ownedHandles, layoutHandle) = ReadHandles(
            reader, info, year, handleStreamBits, reactorCount, noXdic, ownedCount, knownLayoutHandles);

        return new DwgBlockInfo
        {
            Handle = info.Handle,
            Name = name,
            IsAnonymous = isAnonymous,
            HasAttributes = hasAttributes,
            IsXref = isXref,
            IsXrefOverlay = isXrefOverlay,
            IsLoaded = isLoaded,
            XrefPath = string.IsNullOrWhiteSpace(xrefPath) ? null : xrefPath,
            LayoutHandle = layoutHandle,
            OwnedEntityHandles = ownedHandles,
        };
    }

    private static (List<ulong> OwnedHandles, ulong? LayoutHandle) ReadHandles(
        BitReaderMsb reader,
        DwgObjectInfo info,
        int year,
        ulong handleStreamBits,
        uint reactorCount,
        bool noXdic,
        uint ownedCount,
        IReadOnlySet<ulong>? knownLayoutHandles)
    {
        var owned = new List<ulong>();
        if (year >= 2010)
        {
            if (handleStreamBits == 0 || handleStreamBits > (ulong)info.BitsLength * 8)
            {
                return (owned, null);
            }

            reader.SeekBit(info.BitsLength * 8 - (int)handleStreamBits);
        }
        else if (year >= 2007)
        {
            return (owned, null);
        }

        var allHandles = new List<ulong>();
        try
        {
            while (reader.RemainingBits >= 8)
            {
                allHandles.Add(reader.ReadHandle().ResolveTarget(info.Handle));
            }
        }
        catch (DwgException)
        {
            // Return whatever handles were read cleanly.
        }

        // Handle stream layout for BLOCK_RECORD:
        // [0] BLOCK_CONTROL (owner), [1..reactorCount] reactors, [optional xdic], [owned entities...], BLOCK, ENDBLK, [inserts...], [LAYOUT].
        int skip = 1 + (int)Math.Min(reactorCount, (uint)allHandles.Count) + (noXdic ? 0 : 1);
        for (int i = 0; i < (int)ownedCount && skip + i < allHandles.Count; i++)
        {
            ulong h = allHandles[skip + i];
            if (h != 0)
            {
                owned.Add(h);
            }
        }

        ulong? layoutHandle = null;
        if (knownLayoutHandles is not null)
        {
            for (int i = allHandles.Count - 1; i >= skip; i--)
            {
                if (allHandles[i] != 0 && knownLayoutHandles.Contains(allHandles[i]))
                {
                    layoutHandle = allHandles[i];
                    break;
                }
            }
        }

        return (owned, layoutHandle);
    }
}
