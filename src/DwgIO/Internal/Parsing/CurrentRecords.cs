using System.Diagnostics.CodeAnalysis;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// One record per handle, in stream order. An incremental save leaves the superseded copies of a record in the
/// stream; prefer the copy the handle map points at, otherwise the last in stream order.
/// </summary>
internal sealed class CurrentRecords
{
    private readonly Dictionary<ulong, DwgObjectInfo> _byHandle;
    private readonly HashSet<(ulong Handle, ulong Offset)> _mapped;
    private HashSet<ulong>? _listed;
    private HashSet<ulong>? _legacySequenceConflicts;
    private HashSet<ulong>? _legacyDictionaryOwners;

    // A null forward dictionary reference contradicts a complete current dictionary backlink.
    // Compute the owners once per inventory, not once per INSERT.
    internal bool HasLegacyDictionaryBacklink(ulong handle, byte[] stream, int year)
    {
        if (_legacyDictionaryOwners is null)
        {
            var owners = new HashSet<ulong>();
            foreach (var record in Values)
            {
                if (!SymbolTableParser.IsDictionary(record)) continue;
                try
                {
                    var common = ObjectRecord.Open(record, stream, year, codepage: 0).CommonHandles;
                    if (common.IsComplete && common.Owner is { IsInvalid: false, IsNull: false } owner)
                        owners.Add(owner.Target);
                }
                catch (DwgException)
                {
                    // An unread dictionary cannot establish a backlink.
                }
            }
            _legacyDictionaryOwners = owners;
        }
        return _legacyDictionaryOwners.Contains(handle);
    }

    // Used only by owner-only recovery; one raw inventory is shared across all such calls.
    internal bool HasLegacySequenceConflict(ulong handle, Func<HashSet<ulong>> build) =>
        (_legacySequenceConflicts ??= build()).Contains(handle);

    public CurrentRecords(IReadOnlyList<DwgObjectInfo> objects, DwgHandleMap? handleMap)
    {
        // A damaged map can hold a handle twice, so DwgHandleMap.Find is not used here.
        _mapped = handleMap?.Entries.Select(e => (e.Handle, e.Offset)).ToHashSet() ?? [];
        _byHandle = new Dictionary<ulong, DwgObjectInfo>(objects.Count);
        foreach (var info in objects)
        {
            if (!_byHandle.TryGetValue(info.Handle, out var other) || !IsMapped(other))
            {
                _byHandle[info.Handle] = info;
            }
        }

        Values = [.. objects.Where(info => ReferenceEquals(_byHandle[info.Handle], info))];
    }

    public IReadOnlyList<DwgObjectInfo> Values { get; }

    public bool IsMapped(DwgObjectInfo info) => _mapped.Contains((info.Handle, (ulong)info.StreamOffset));

    private HashSet<ulong> ListedHandles => _listed ??= _mapped.Select(entry => entry.Handle).ToHashSet();

    public int ListedHandleCount => ListedHandles.Count;

    public bool IsListed(ulong handle) => ListedHandles.Contains(handle);

    public bool TryGetValue(ulong handle, [NotNullWhen(true)] out DwgObjectInfo? info) => _byHandle.TryGetValue(handle, out info);

    internal static Dictionary<ulong, DwgEntity> SelectEntities(IEnumerable<DwgEntity> entities, DwgHandleMap? handleMap)
    {
        var selected = new Dictionary<ulong, DwgEntity>();
        HashSet<(ulong Handle, ulong Offset)>? mapped = null;
        foreach (var entity in entities)
        {
            if (entity.Handle != 0 && !selected.TryAdd(entity.Handle, entity) && !IsMapped(selected[entity.Handle]))
            {
                selected[entity.Handle] = entity;
            }
        }
        return selected;

        bool IsMapped(DwgEntity entity) => handleMap is not null && entity.StreamOffset is long offset
            && (mapped ??= handleMap.Entries.Select(e => (e.Handle, e.Offset)).ToHashSet()).Contains((entity.Handle, (ulong)offset));
    }
}
