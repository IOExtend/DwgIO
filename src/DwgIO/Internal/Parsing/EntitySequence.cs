using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// The first and last record that a release before R2004 stores for an owner of a sequence, in place of the full
/// list. A null handle is a stored null reference.
/// </summary>
internal readonly record struct StoredSequence(ulong? First, ulong? Last);

/// <summary>Follows the links between the entities of a sequence (releases before R2004).</summary>
internal static class EntitySequence
{
    /// <summary>
    /// Lists the handles from <paramref name="first"/> to <paramref name="last"/>. Returns false when a record is
    /// absent or does not belong to the owner, or the links end or repeat before the last record.
    /// </summary>
    public static bool TryFollow(ulong first, ulong last, IReadOnlyDictionary<ulong, DwgEntity> byHandle,
        Func<DwgEntity, bool> belongs, out IReadOnlyList<ulong> handles) =>
        TryFollow(first, last, handle => byHandle.GetValueOrDefault(handle), belongs, out handles);

    // Allow validation of a sequence from its current raw records before the complete entity list exists.
    internal static bool TryFollow(ulong first, ulong last, Func<ulong, DwgEntity?> read,
        Func<DwgEntity, bool> belongs, out IReadOnlyList<ulong> handles)
    {
        handles = [];
        var followed = new List<ulong>();
        var seen = new HashSet<ulong>();
        ulong current = first;
        while (seen.Add(current))
        {
            if (read(current) is not { } entity || !belongs(entity))
            {
                return false;
            }

            followed.Add(current);
            if (current == last)
            {
                handles = followed;
                return true;
            }

            if (entity.CommonHandles is not { } common)
            {
                return false;
            }

            if (common.NextEntity is { } next)
            {
                if (next.IsNull)
                {
                    return false;
                }

                current = next.Target;
                continue;
            }

            // The links are omitted only when the next entity has the handle right after this one.
            if (common.Flags.Links != EntityLinkPlacement.None || current == ulong.MaxValue)
            {
                return false;
            }

            current++;
        }

        return false;
    }

    // The same sequence validity rule is used for linking and for recovery from a raw inventory.
    internal static bool TryFollowStored(DwgEntity owner, IReadOnlyDictionary<ulong, DwgEntity> byHandle,
        IReadOnlyDictionary<ulong, ulong?> seqEndsByHandle, int year, out IReadOnlyList<ulong> members)
    {
        members = [];
        if (owner.StoredSequence is not { } ends || owner.SeqEndHandle is not ulong terminator
            || !seqEndsByHandle.TryGetValue(terminator, out ulong? terminatorOwner)
            || (terminatorOwner is ulong storedOwner && storedOwner != owner.Handle)
            || (year < 2000 && owner.TypeCode is 0x07 or 0x08
                && (!byHandle.TryGetValue(terminator, out var end) || !IsLegacyInsertTerminator(end, owner.Handle))))
            return false;

        return ends switch
        {
            (null, null) => owner.TypeCode is not (0x07 or 0x08),
            ({ } first, { } last) => byHandle.TryGetValue(last, out var lastChild) && Belongs(lastChild)
                && TryFollow(first, last, byHandle, Belongs, out members),
            _ => false,
        };

        bool Belongs(DwgEntity child) => IsOwnedBy(child, owner.Handle) && (owner.TypeCode switch
        {
            0x07 or 0x08 => child.Kind == DwgEntityKind.Attrib,
            0x0F => child.TypeCode == 0x0A,
            0x10 => child.TypeCode == 0x0B,
            0x1D => child.TypeCode is 0x0D or 0x0E,
            0x1E => child.TypeCode == 0x0C,
            _ => false,
        });
    }

    // A SEQEND marked directly in model or paper space does not store an owner at all.
    // Only a mode-0 terminator with a readable matching or explicitly null owner can verify an INSERT.
    internal static bool IsLegacyInsertTerminator(DwgEntity end, ulong owner) =>
        end.Kind == DwgEntityKind.SeqEnd
        && end.CommonHandles is { Flags.EntityMode: 0, IsOwnerKnown: true, Owner: { IsInvalid: false } reference }
        && (reference.IsNull || reference.Target == owner);

    /// <summary>
    /// Whether a VERTEX or ATTRIB can be a member of the sequence of <paramref name="owner"/>: it stores that owner,
    /// or is stored without one.
    /// </summary>
    public static bool IsOwnedBy(DwgEntity child, ulong owner) =>
        child.CommonHandles is { Flags.EntityMode: 0 } common
        && (child.OwnerHandle is ulong stored ? stored == owner : common.IsOwnerKnown);
}
