using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

internal static class ErasedEntities
{
    public static HashSet<ulong>? Find(
        int year, DwgHandleMap? map, bool hasUnreachedMapEntries, CurrentRecords current, BlockTable blocks,
        Dictionary<ushort, DwgClassInfo>? classes, Action<string> diagnostic, out bool mapContradicted)
    {
        mapContradicted = false;
        if (map is null || (map.IsComplete && year is not (2013 or 2018)))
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

        return unlisted;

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