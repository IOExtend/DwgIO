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
        Func<DwgEntity, bool> belongs, out IReadOnlyList<ulong> handles)
    {
        handles = [];
        var followed = new List<ulong>();
        var seen = new HashSet<ulong>();
        ulong current = first;
        while (seen.Add(current))
        {
            if (!byHandle.TryGetValue(current, out var entity) || !belongs(entity))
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

    /// <summary>
    /// Whether a VERTEX or ATTRIB can be a member of the sequence of <paramref name="owner"/>: it stores that owner,
    /// or is stored without one.
    /// </summary>
    public static bool IsOwnedBy(DwgEntity child, ulong owner) =>
        child.CommonHandles is { Flags.EntityMode: 0 } common
        && (child.OwnerHandle is ulong stored ? stored == owner : common.IsOwnerKnown);
}
