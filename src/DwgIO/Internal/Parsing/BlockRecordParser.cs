using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses <c>BLOCK_RECORD</c> (<c>0x31</c>) table records from <c>AcDb:AcDbObjects</c> into <see cref="BlockRecord"/>.
/// </summary>
internal static class BlockRecordParser
{
    public const ushort BlockRecordTypeCode = 0x31;

    /// <param name="info">Inventory entry of the record.</param>
    /// <param name="stream">The decompressed <c>AcDb:AcDbObjects</c> section.</param>
    /// <param name="year">Release year of the drawing (R2000 or later).</param>
    /// <param name="codepage">Codepage of the inline strings (before R2007).</param>
    /// <param name="knownLayoutHandles">The layouts of the drawing; <see cref="DwgBlockInfo.LayoutHandle"/> is one of these or null.</param>
    /// <exception cref="DwgException">The name, flags or base point cannot be read. Damaged references do not throw.</exception>
    public static BlockRecord Parse(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        ushort codepage,
        IReadOnlySet<ulong> knownLayoutHandles)
    {
        var record = ObjectRecord.Open(info, stream, year, codepage);
        var data = record.Data;
        string name = record.ReadString();
        bool isXrefDependent = ObjectRecordPreamble.ReadTableEntryXrefFields(data, year);
        bool isAnonymous = data.ReadBit();
        bool hasAttributes = data.ReadBit();
        bool isXref = data.ReadBit();
        bool isXrefOverlay = data.ReadBit();
        bool isUnloaded = year >= 2000 && data.ReadBit(); // 0 for a loaded external reference and for any other block
        bool isExternal = isXref || isXrefOverlay;
        uint ownedCount = year < 2004 || isExternal ? 0 : data.ReadPackedInt(); // nor stored for an external reference
        var basePoint = new DwgPoint3D(data.ReadPackedDouble(), data.ReadPackedDouble(), data.ReadPackedDouble());
        string? xrefPath = isXref ? record.ReadString() : null;

        var handles = record.Handles;
        HandleReference? beginBlock = null;
        HandleReference? firstEntity = null;
        HandleReference? lastEntity = null;
        HandleReference[] owned = [];
        HandleReference? endBlock = null;
        HandleReference[] inserts = [];
        HandleReference? layout = null;
        bool hasOwnedEntityList = false;
        try
        {
            _ = handles.Read(HandleReferenceKind.HardPointer); // null in every drawing seen
            beginBlock = handles.Read(HandleReferenceKind.HardOwner);
            if (year < 2004 && !isExternal)
            {
                // Before R2004 the record names the first and the last entity, not every owned one.
                firstEntity = handles.Read(HandleReferenceKind.SoftPointer);
                lastEntity = handles.Read(HandleReferenceKind.SoftPointer);
            }

            owned = handles.ReadMany(ownedCount, HandleReferenceKind.HardOwner);
            endBlock = handles.Read(HandleReferenceKind.HardOwner);

            if (!isXref)
            {
                _ = record.ReadString(); // the path is stored, empty, for the other blocks too
            }

            inserts = handles.ReadMany(ReadInsertCount(data), HandleReferenceKind.SoftPointer);
            layout = handles.Read(HandleReferenceKind.HardPointer);
            // A short owner count can shift ENDBLK and the references after it without causing a failed read.
            // Only the final partial byte is padding; an unread full byte means this is not the stored sequence.
            // Before R2004 the record stores no list, so its absence says nothing about the entities.
            hasOwnedEntityList = year >= 2004 && !isXref && !isXrefOverlay && handles.MaxRemaining == 0
                && !endBlock.Value.IsInvalid && !layout.Value.IsInvalid
                && !Array.Exists(inserts, static reference => reference.IsInvalid)
                && AreDistinctMemberReferences(owned, info.Handle, beginBlock.Value.Target, endBlock.Value.Target);
        }
        catch (DwgException)
        {
            // Keep what was read cleanly; without the layout the record is not complete.
        }

        return new BlockRecord
        {
            Info = new DwgBlockInfo
            {
                Handle = info.Handle,
                Name = name,
                IsAnonymous = isAnonymous,
                HasAttributes = hasAttributes,
                IsXref = isXref,
                IsXrefOverlay = isXrefOverlay,
                IsLoaded = (isXref || isXrefOverlay) && !isUnloaded,
                XrefPath = string.IsNullOrWhiteSpace(xrefPath) ? null : xrefPath,
                BasePoint = basePoint,
                LayoutHandle = layout is { } l && knownLayoutHandles.Contains(l.Target) ? l.Target : null,
                OwnedEntityHandles = [.. owned.Where(r => !r.IsNull).Select(r => r.Target)],
                HasOwnedEntityList = hasOwnedEntityList,
            },
            CommonHandles = record.CommonHandles,
            IsXrefDependent = isXrefDependent,
            BeginBlock = beginBlock,
            FirstEntity = firstEntity,
            LastEntity = lastEntity,
            OwnedEntities = owned,
            EndBlock = endBlock,
            Inserts = inserts,
            Layout = layout,
            IsComplete = layout is not null,
        };
    }

    private static bool AreDistinctMemberReferences(HandleReference[] owned, ulong block, ulong begin, ulong end)
    {
        if (owned.Length == 0)
        {
            return true;
        }

        var seen = new HashSet<ulong>();
        foreach (var reference in owned)
        {
            if (reference.IsNull || reference.IsInvalid || reference.Target == block || reference.Target == begin
                || reference.Target == end || !seen.Add(reference.Target))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The count is stored in unary: one non-zero byte per INSERT, then a zero byte.</summary>
    private static uint ReadInsertCount(Container.BitReaderMsb data)
    {
        uint count = 0;
        while (data.ReadRawByte() != 0)
        {
            count++;
        }

        return count;
    }
}
