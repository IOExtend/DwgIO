using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

internal static class ErasedEntities
{
    public static HashSet<ulong>? Find(
        int year, DwgHandleMap? map, bool hasUnreachedMapEntries, CurrentRecords current, BlockTable blocks,
        byte[]? stream, Dictionary<ushort, DwgClassInfo>? classes, Action<string> diagnostic, out bool mapContradicted)
    {
        mapContradicted = false;
        if (stream is null || map is null || (map.IsComplete && year is not (2013 or 2018)))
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

        ulong? paperBlock = blocks.Records.Where(b => b.Info.Space == DwgSpace.Paper).Take(2).ToArray()
            is [var onlyPaper] ? onlyPaper.Info.Handle : null;
        var verified = new Dictionary<ulong, bool>();
        HashSet<ulong>? erased = null;
        foreach (ulong handle in unlisted)
        {
            // A block does not list ATTRIBs, vertices, or SEQENDs. Leave those records for the
            // retained INSERT/polyline to resolve and validate by its own forward references.
            // The entity reader still drops directly owned children of a proven erased parent.
            if (!current.TryGetValue(handle, out var candidate) || !IsBlockMember(candidate)
                || ReadBlockOwner(candidate) is not ulong owner || blocks.Find(owner) is not { } block)
            {
                continue;
            }
            if (!verified.TryGetValue(owner, out bool complete))
            {
                complete = VerifyMemberList(block);
                verified.Add(owner, complete);
            }
            if (complete)
                (erased ??= []).Add(handle);
        }
        return erased;

        bool VerifyMemberList(BlockRecord block) => block.Info.HasOwnedEntityList
            && current.TryGetValue(block.Info.Handle, out var ownerRecord) && current.IsMapped(ownerRecord)
            && IsDelimiter(block.BeginBlock, 0x04) && IsDelimiter(block.EndBlock, 0x05)
            && block.OwnedEntities.All(reference => reference.Kind == HandleReferenceKind.HardOwner
                && current.TryGetValue(reference.Target, out var member) && current.IsMapped(member)
                && IsBlockMember(member) && ReadBlockOwner(member) == block.Info.Handle);

        bool IsDelimiter(HandleReference? reference, ushort type) => reference is { IsInvalid: false } target
            && (target.IsNull || (target.Kind == HandleReferenceKind.HardOwner
                && current.TryGetValue(target.Target, out var record) && record.TypeCode == type));

        bool IsBlockMember(DwgObjectInfo record) =>
            record.TypeCode is not (0x02 or (>= 0x04 and <= 0x06) or (>= 0x0A and <= 0x0E))
            && DwgObjectTypes.IsEntityInDrawing(record.TypeCode, classes);

        ulong? ReadBlockOwner(DwgObjectInfo record)
        {
            try
            {
                var (mode, owner) = EntityDecoder.ReadOwner(record, stream, year);
                return mode switch
                {
                    0 => owner,
                    1 => paperBlock, // mode 1 alone cannot distinguish multiple sheets
                    2 => blocks.ModelSpaceHandle,
                    _ => null,
                };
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