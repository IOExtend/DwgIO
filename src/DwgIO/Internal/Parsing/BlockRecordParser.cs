using System.Buffers.Binary;
using DwgIO.Internal.Container;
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
    /// <param name="year">Release year of the drawing (R13 or later).</param>
    /// <param name="codepage">Codepage of the inline strings (before R2007).</param>
    /// <param name="knownLayoutHandles">The layouts of the drawing; <see cref="DwgBlockInfo.LayoutHandle"/> is one of these or null.</param>
    /// <param name="current">Current object records for checking the legacy block delimiters, when available.</param>
    /// <exception cref="DwgException">The name, flags or base point cannot be read. Damaged references do not throw.</exception>
    public static BlockRecord Parse(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        ushort codepage,
        IReadOnlySet<ulong> knownLayoutHandles,
        CurrentRecords? current = null)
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
        string? xrefPath = null;
        bool xrefPathDamaged = false;
        if (isXref || year < 2000)
        {
            try
            {
                xrefPath = record.ReadString(bounded: year >= 2007);
            }
            catch (DwgException) when (year >= 2007)
            {
                xrefPathDamaged = true; // the path is in the string stream; the typed body is still readable
            }
        }

        if (year < 2000 && data.RemainingBits != 0)
            throw new DwgException($"The legacy block body has {data.RemainingBits} unread bits before its handles.");

        // The path, insert count and description are in the data and string streams, not the handle stream. They are
        // read before the references, so a damaged reference cannot drop the description and a damaged description
        // cannot drop the references.
        var (description, descriptionDamaged, insertCount) =
            ReadDescriptionFields(record, isXref, year, xrefPathDamaged);
        var handles = record.Handles;
        HandleReference? beginBlock = null;
        HandleReference? firstEntity = null;
        HandleReference? lastEntity = null;
        HandleReference[] owned = [];
        HandleReference? endBlock = null;
        HandleReference[] inserts = [];
        HandleReference? layout = null;
        bool hasOwnedEntityList = false;
        bool legacyReferencesValid = false;
        try
        {
            var reserved = handles.Read(HandleReferenceKind.HardPointer); // null in every drawing seen
            beginBlock = handles.Read(HandleReferenceKind.HardOwner);
            if (year < 2004 && !isExternal)
            {
                // Before R2004 the record names the first and the last entity, not every owned one.
                firstEntity = handles.Read(HandleReferenceKind.SoftPointer);
                lastEntity = handles.Read(HandleReferenceKind.SoftPointer);
            }

            owned = handles.ReadMany(ownedCount, HandleReferenceKind.HardOwner);
            endBlock = handles.Read(HandleReferenceKind.HardOwner);

            if (year < 2000)
            {
                // These releases end after ENDBLK. They do not store an insert count, insert list or layout.
                // Check the framing before treating first and last as an entity sequence.
                legacyReferencesValid = record.CommonHandles.IsComplete
                    && Valid(record.CommonHandles.Owner, HandleReferenceKind.SoftPointer, nonNull: true)
                    && record.CommonHandles.Reactors.All(r => Valid(r, HandleReferenceKind.SoftPointer, nonNull: false))
                    && Valid(record.CommonHandles.ExtensionDictionary, HandleReferenceKind.HardOwner, nonNull: false)
                    && Valid(reserved, HandleReferenceKind.HardPointer, nonNull: false) && reserved.IsNull
                    && Valid(beginBlock, HandleReferenceKind.HardOwner, nonNull: true)
                    && Valid(endBlock, HandleReferenceKind.HardOwner, nonNull: true)
                    && beginBlock.Value.Target != endBlock.Value.Target
                    && beginBlock.Value.Target != info.Handle && endBlock.Value.Target != info.Handle
                    && (isExternal || (Valid(firstEntity, HandleReferenceKind.SoftPointer, nonNull: false)
                        && Valid(lastEntity, HandleReferenceKind.SoftPointer, nonNull: false)
                        && firstEntity!.Value.IsNull == lastEntity!.Value.IsNull
                        && (firstEntity.Value.IsNull || (IsMember(firstEntity.Value.Target) && IsMember(lastEntity.Value.Target)))))
                    && handles.MaxRemaining == 0
                    && LegacyDelimitersValid(beginBlock!.Value.Target, endBlock!.Value.Target, info.Handle, name,
                        stream, year, codepage, current);

                bool IsMember(ulong target) => target != info.Handle
                    && target != beginBlock!.Value.Target && target != endBlock!.Value.Target;
            }
            else if (insertCount is { } count)
            {
                inserts = handles.ReadMany(count, HandleReferenceKind.SoftPointer);
                layout = handles.Read(HandleReferenceKind.HardPointer);
                // A short owner count can shift ENDBLK and the references after it without causing a failed read.
                // Only the final partial byte is padding; an unread full byte means this is not the stored sequence.
                // Before R2004 the record stores no list, so its absence says nothing about the entities.
                hasOwnedEntityList = year >= 2004 && !isXref && !isXrefOverlay && handles.MaxRemaining == 0
                    && !endBlock.Value.IsInvalid && !layout.Value.IsInvalid
                    && !Array.Exists(inserts, static reference => reference.IsInvalid)
                    && AreDistinctMemberReferences(owned, info.Handle, beginBlock.Value.Target, endBlock.Value.Target);
            }
        }
        catch (DwgException)
        {
            // Keep completed references even when the optional description cannot be read.
        }

        // The settings follow the insert count in the data stream, and the description is in the string stream from
        // R2007, so a damaged description or path does not move them. The count itself is an inference when its
        // terminator is missing: publish the tail only when the handle stream holds exactly the inserts and layout it
        // announces, with every slot fully consumed and nothing left over. An invalid reference code keeps its slot.
        bool countCorroborated = insertCount is { } announced && inserts.Length == announced
            && layout is not null && handles.MaxRemaining == 0;
        var settings = year >= 2007 && countCorroborated ? ReadBlockSettings(record) : default;

        bool legacySequenceRejected = year < 2000 && !legacyReferencesValid;
        if (legacySequenceRejected)
        {
            // The name and base point are still framed, but never follow an unverified sequence.
            beginBlock = firstEntity = lastEntity = endBlock = null;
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
                XrefPath = string.IsNullOrWhiteSpace(xrefPath) || (year < 2000 && !isExternal) ? null : xrefPath,
                Description = string.IsNullOrEmpty(description) ? null : description,
                InsertionUnits = settings.Units,
                IsExplodable = settings.Explodable,
                ScalingMode = settings.Scaling,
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
            SequenceRejected = legacySequenceRejected,
            IsComplete = year < 2000 ? !legacySequenceRejected : layout is not null,
            DescriptionDamaged = descriptionDamaged,
            XrefPathDamaged = xrefPathDamaged,
            SettingsDamaged = settings.Damaged,
        };
    }

    private static bool LegacyDelimitersValid(ulong beginBlock, ulong endBlock, ulong blockHandle, string name,
        byte[] stream, int year, ushort codepage, CurrentRecords? current)
    {
        if (current is null)
        {
            return true;
        }

        return IsOwnedDelimiter(beginBlock, 0x04, blockHandle, name, stream, year, codepage, current)
            && IsOwnedDelimiter(endBlock, 0x05, blockHandle, name, stream, year, codepage, current);
    }

    private static bool IsOwnedDelimiter(ulong handle, ushort typeCode, ulong blockHandle, string name,
        byte[] stream, int year, ushort codepage, CurrentRecords current)
    {
        if (!current.TryGetValue(handle, out var record) || record.TypeCode != typeCode)
        {
            return false;
        }

        try
        {
            var (mode, owner) = EntityDecoder.ReadOwner(record, stream, year, current, codepage);
            return mode switch
            {
                0 => owner == blockHandle,
                1 => name.StartsWith("*Paper_Space", StringComparison.OrdinalIgnoreCase),
                2 => name.Equals("*Model_Space", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }
        catch (DwgException)
        {
            return false;
        }
    }

    private static bool Valid(HandleReference? reference, HandleReferenceKind kind, bool nonNull) =>
        reference is { IsInvalid: false } value && value.Kind == kind && (!nonNull || !value.IsNull);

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

    /// <summary>
    /// Reads the path, the insert count and the description of an R2000 or later record. None of them is in the handle
    /// stream. An empty or absent description is not damaged; a description whose stored length overruns its area is.
    /// From R2007 the strings are in their own stream, so a damaged path or description leaves the data stream, and
    /// with it the insert count, readable. Before R2007 an unreadable path loses every position after it.
    /// </summary>
    private static (string? Description, bool Damaged, uint? InsertCount) ReadDescriptionFields(
        ObjectRecord record, bool isXref, int year, bool xrefPathDamaged)
    {
        if (year < 2000)
        {
            return (null, false, null);
        }

        bool pathDamaged = xrefPathDamaged;
        try
        {
            if (!isXref)
            {
                _ = record.ReadString(); // the path is stored, empty, for the other blocks too
            }
        }
        catch (DwgException)
        {
            if (year < 2007)
            {
                // The inline string position is unknown, so neither the description nor the insert count can be placed.
                return (null, true, null);
            }

            pathDamaged = true; // the string position is unknown, but the data stream is not affected
        }

        uint? insertCount = null;
        try
        {
            insertCount = ReadInsertCount(record.Data);
        }
        catch (DwgException)
        {
            // Without the terminator the inline description before R2007 has no known position.
        }

        if (pathDamaged)
        {
            return (null, true, insertCount);
        }

        if (insertCount is null && year < 2007)
        {
            return (null, true, null);
        }

        // Before R2007 the description is inline after the insert count. A record that ends there has no description
        // field to damage, which is the same as an empty one.
        if (year < 2007 && record.Data.PositionBit >= record.BodyEndBit)
        {
            return (null, false, insertCount);
        }

        try
        {
            return (record.ReadString(bounded: true), false, insertCount);
        }
        catch (DwgException)
        {
            return (null, true, insertCount);
        }
    }

    private static (int? Units, bool? Explodable, int? Scaling, bool Damaged) ReadBlockSettings(ObjectRecord record)
    {
        // R2007+ stores the settings after the preview, before the separate string stream.
        // Accept only a complete tail; a bad preview length must not change handle decoding.
        var data = record.Data;
        try
        {
            int end = record.BodyEndBit;
            data.LimitTo(end);
            if (data.RemainingBits == 0)
                return default;

            uint tag = data.ReadTwoBits();
            if (tag == 3)
                return (null, null, null, true);

            uint size = tag == 0 ? data.ReadRawUInt32() : tag == 1 ? data.ReadRawByte() : 0u;
            if (size == 0 && data.RemainingBits == 0)
                return default; // a zero length alone is not a settings tail

            if (size * 8L <= data.RemainingBits)
            {
                int previewStart = data.PositionBit;
                data.SkipBytes((int)size);
                int start = data.PositionBit;
                if (ReadSettingsTail(data, start, end) is { } settings)
                {
                    // The record end does not distinguish byte-form units from a preview byte followed by the
                    // compact unitless tag. Check both adjacent preview ends before publishing either reading.
                    // The compact zero preview length has no payload that could be off by one.
                    if (tag != 2 && ((size > 0 && HasConflictingUnits(start - 8)) || HasConflictingUnits(start + 8))
                        && !MatchesUncompressedBitmapExtent(data, previewStart, size))
                        return (null, null, null, true);

                    return (settings.Units, settings.Explodable, settings.Scaling, false);

                    bool HasConflictingUnits(int alternative) =>
                        ReadSettingsTail(data, alternative, end) is { } other && other.Units != settings.Units;
                }
            }
        }
        catch (DwgException)
        {
            // The preview length is truncated or the preceding fields overran the body.
        }

        return (null, null, null, true);
    }

    private static (int Units, bool Explodable, int Scaling)? ReadSettingsTail(BitReaderMsb data, int start, int end)
    {
        // The packed short consumes 2, 10 or 18 bits; the flag and scaling byte consume another nine.
        int width = end - start;
        if (width is not (11 or 19 or 27))
            return null;

        data.SeekBit(start);
        uint tag = data.ReadTwoBits();
        int units = (tag, width) switch
        {
            (0, 27) => data.ReadRawByte() | data.ReadRawByte() << 8,
            (1, 19) => data.ReadRawByte(),
            (2, 11) => 0,
            _ => -1,
        };
        if (units is < 0 or > 24 || (tag == 1 && units == 0)) // zero has its own tag
            return null;

        bool explodable = data.ReadBit();
        int scaling = data.ReadRawByte();
        return scaling <= 1 ? (units, explodable, scaling) : null;
    }

    private static bool MatchesUncompressedBitmapExtent(BitReaderMsb data, int start, uint size)
    {
        // A bare uncompressed BITMAPINFOHEADER gives an independent end: header, palette and padded pixel rows.
        // An unrecognized preview does not break a tie, and we never recover settings from a different boundary.
        const int headerSize = 40;
        if (size < headerSize)
            return false;

        data.SeekBit(start);
        if (data.ReadRawUInt32() != headerSize)
            return false;

        Span<byte> fields = stackalloc byte[headerSize - 4];
        for (int i = 0; i < fields.Length; i++)
            fields[i] = data.ReadRawByte();

        int width = BinaryPrimitives.ReadInt32LittleEndian(fields);
        int height = BinaryPrimitives.ReadInt32LittleEndian(fields[4..]);
        ushort planes = BinaryPrimitives.ReadUInt16LittleEndian(fields[8..]);
        ushort bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(fields[10..]);
        uint compression = BinaryPrimitives.ReadUInt32LittleEndian(fields[12..]);
        if (width <= 0 || height == 0 || planes != 1 || compression != 0
            || bitsPerPixel is not (1 or 4 or 8 or 16 or 24 or 32))
            return false;

        uint imageSize = BinaryPrimitives.ReadUInt32LittleEndian(fields[16..]);
        uint colours = BinaryPrimitives.ReadUInt32LittleEndian(fields[28..]);
        if (bitsPerPixel <= 8)
        {
            uint paletteCapacity = 1u << bitsPerPixel;
            if (colours > paletteCapacity)
                return false;
            if (colours == 0)
                colours = paletteCapacity;
        }

        ulong prefix = headerSize + 4UL * colours;
        ulong rowBytes = (((ulong)width * bitsPerPixel + 31) / 32) * 4;
        ulong pixelBytes = rowBytes * (ulong)Math.Abs((long)height);
        return prefix <= size && pixelBytes == size - prefix && (imageSize == 0 || imageSize == pixelBytes);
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
