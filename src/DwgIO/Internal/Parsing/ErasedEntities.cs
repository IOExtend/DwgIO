using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

internal static class ErasedEntities
{
    public static HashSet<ulong>? Find(
        int year, DwgHandleMap? map, bool hasUnreachedMapEntries, CurrentRecords current, BlockTable blocks,
        IReadOnlyList<DwgLayoutInfo> layouts, SymbolTables symbols, ulong? headerLayoutDictionary,
        byte[]? stream, Dictionary<ushort, DwgClassInfo>? classes,
        Action<string> diagnostic, out bool mapContradicted)
    {
        mapContradicted = false;
        if (stream is null || map is null || year is not (2013 or 2018))
        {
            return null;
        }

        var unlisted = new HashSet<ulong>();
        foreach (var record in current.Values)
        {
            if (DwgObjectTypes.IsEntityInDrawing(record.TypeCode, classes) && !current.IsListed(record.Handle))
            {
                unlisted.Add(record.Handle);
            }
        }

        if (unlisted.Count == 0)
        {
            return null;
        }
        // A complete index can still be unusable as evidence of absence. Individual rows can
        // select the current record even when the inventory did not reach every mapped offset.
        if (!map.IsComplete || hasUnreachedMapEntries)
        {
            mapContradicted = map.IsComplete;
            diagnostic($"handle map: incomplete; {unlisted.Count} entities it does not list are kept and may be erased");
            return null;
        }
        if (current.ListedHandleCount != map.Count)
        {
            mapContradicted = true;
            diagnostic($"handle map: duplicate handles; {unlisted.Count} entities it does not list are kept and may be erased");
            return null;
        }

        var named = new HashSet<ulong>();
        foreach (var block in blocks.Records)
        {
            if (!current.TryGetValue(block.Info.Handle, out var record) || !current.IsMapped(record))
            {
                continue;
            }

            // Back references (INSERTs) are not ownership evidence. Do not mistake a misread member
            // for a delimiter when a damaged block record stores the wrong member count.
            foreach (var member in block.OwnedEntities)
            {
                if (member is { Kind: HandleReferenceKind.HardOwner, IsInvalid: false } && unlisted.Contains(member.Target))
                {
                    named.Add(member.Target);
                }
            }
            AddDelimiter(block.BeginBlock, 0x04);
            AddDelimiter(block.EndBlock, 0x05);
        }

        if (named.Count > 0)
        {
            mapContradicted = true;
            diagnostic($"handle map: {named.Count} entities it does not list are named by a current block record; all unlisted entities are kept");
            return null;
        }

        // Mode 1 does not say which sheet holds the entity, so the lists of all current sheets together prove its absence.
        // A current block record that failed to parse leaves its name, and so its space, unknown: its list is unseen.
        bool allBlockRecordsRead = !current.Values.Any(record =>
            record.TypeCode == BlockRecordParser.BlockRecordTypeCode && current.IsMapped(record)
            && blocks.Find(record.Handle) is null);
        BlockRecord[] sheets = [.. blocks.Records.Where(b => b.Info.Space == DwgSpace.Paper
            && current.TryGetValue(b.Info.Handle, out var sheet) && current.IsMapped(sheet))];
        bool allSheetsKnown = allBlockRecordsRead && sheets.Length > 0 && ControlSheetsSeen() && AllLayoutSheetsSeen();
        var verified = new Dictionary<ulong, bool>();
        HashSet<ulong>? erased = null;
        foreach (ulong handle in unlisted)
        {
            // A block does not list ATTRIBs, vertices, or SEQENDs. Leave those records for the
            // retained INSERT/polyline to resolve and validate by its own forward references.
            // The entity reader still drops directly owned children of a proven erased parent.
            if (!current.TryGetValue(handle, out var candidate) || !IsBlockMember(candidate)
                || ReadOwner(candidate) is not { } stored)
            {
                continue;
            }
            bool complete = stored.EntityMode switch
            {
                0 => IsVerified(stored.Owner),
                1 => allSheetsKnown && sheets.All(sheet => IsVerified(sheet.Info.Handle)),
                2 => IsVerified(blocks.ModelSpaceHandle),
                _ => false,
            };
            if (complete)
                (erased ??= []).Add(handle);
        }
        return erased;

        // Nonactive sheets are among the ordinary block references. An unresolved slot could hide one.
        bool ControlSheetsSeen() => current.Values.All(record =>
            record.TypeCode != BlockControl.TypeCode || !current.IsMapped(record)
            || (blocks.Control is { IsComplete: true, PaperSpace: { IsInvalid: false } paper } control
                && control.Handle == record.Handle && (paper.IsNull || HasMappedSheet(paper.Target))
                && control.Records.All(reference => !reference.IsInvalid
                    && blocks.Find(reference.Target) is { Layout: { IsInvalid: false } }
                    && current.TryGetValue(reference.Target, out var target) && current.IsMapped(target))));

        bool HasMappedSheet(ulong handle) => sheets.Any(sheet => sheet.Info.Handle == handle);

        bool AllLayoutSheetsSeen()
        {
            if (headerLayoutDictionary is not ulong header)
            {
                return false;
            }
            // The root and header may name different dictionaries. Neither can prove the other's sheets absent.
            var byHandle = layouts.ToDictionary(layout => layout.Handle);
            var rootLayoutDictionary = symbols.NamedObjects?.Find("ACAD_LAYOUT");
            if (rootLayoutDictionary is { } root && (root.IsNull || root.IsInvalid || !HasSeenDictionary(root.Target)))
            {
                return false;
            }
            if (header != 0 && header != rootLayoutDictionary?.Target && !HasSeenDictionary(header))
            {
                return false;
            }
            return current.Values.Where(record => LayoutParser.IsLayout(record) && current.IsMapped(record))
                .All(record => HasSeenLayoutSheet(record.Handle));

            bool HasSeenDictionary(ulong handle) => symbols.FindDictionary(handle) is { } dictionary
                && dictionary.Entries.All(entry => !entry.Target.IsInvalid && HasSeenLayoutSheet(entry.Target.Target));

            // Only a resolved model block exempts a layout. A model name pointing elsewhere is conflicting evidence.
            bool HasSeenLayoutSheet(ulong handle) => byHandle.TryGetValue(handle, out var layout)
                && layout.BlockHeaderHandle is ulong block
                && (block == blocks.ModelSpaceHandle
                    || (!layout.IsModelSpace && HasMappedSheet(block)));
        }

        bool IsVerified(ulong? owner)
        {
            if (owner is not ulong handle || blocks.Find(handle) is not { } block)
                return false;
            if (!verified.TryGetValue(handle, out bool complete))
            {
                complete = VerifyMemberList(block);
                verified.Add(handle, complete);
            }
            return complete;
        }

        bool VerifyMemberList(BlockRecord block) => block.Info.HasOwnedEntityList
            && current.TryGetValue(block.Info.Handle, out var ownerRecord) && current.IsMapped(ownerRecord)
            && IsDelimiter(block, block.BeginBlock, 0x04) && IsDelimiter(block, block.EndBlock, 0x05)
            && block.OwnedEntities.All(reference => reference.Kind == HandleReferenceKind.HardOwner
                && current.TryGetValue(reference.Target, out var member) && current.IsMapped(member)
                && IsBlockMember(member) && BelongsTo(member, block));

        bool IsDelimiter(BlockRecord block, HandleReference? reference, ushort type) => reference is { IsInvalid: false } target
            && (target.IsNull || (target.Kind == HandleReferenceKind.HardOwner
                && current.TryGetValue(target.Target, out var record) && record.TypeCode == type && BelongsTo(record, block)));

        bool IsBlockMember(DwgObjectInfo record) =>
            record.TypeCode is not (0x02 or (>= 0x04 and <= 0x06) or (>= 0x0A and <= 0x0E))
            && DwgObjectTypes.IsEntityInDrawing(record.TypeCode, classes);

        // The same membership test as BlockTable.TryResolveOwnedEntities.
        bool BelongsTo(DwgObjectInfo record, BlockRecord block) => ReadOwner(record) is { } stored && stored.EntityMode switch
        {
            0 => stored.Owner == block.Info.Handle,
            1 => block.Info.Space == DwgSpace.Paper,
            2 => block.Info.Space == DwgSpace.Model,
            _ => false,
        };

        (uint EntityMode, ulong? Owner)? ReadOwner(DwgObjectInfo record)
        {
            try
            {
                return EntityDecoder.ReadOwner(record, stream, year);
            }
            catch (Exception ex) when (DwgDocument.IsParseFailure(ex))
            {
                // A damaged common header is not ownership evidence. Normal decoding reports it.
                return null;
            }
        }

        void AddDelimiter(HandleReference? reference, ushort type)
        {
            if (reference is { Kind: HandleReferenceKind.HardOwner, IsInvalid: false } target && unlisted.Contains(target.Target)
                && current.TryGetValue(target.Target, out var record) && record.TypeCode == type)
            {
                named.Add(target.Target);
            }
        }
    }
}