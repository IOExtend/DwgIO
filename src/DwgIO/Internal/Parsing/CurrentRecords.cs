using System.Diagnostics.CodeAnalysis;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// One record per handle, in stream order. An incremental save leaves the superseded copies of a record in the
/// stream; the handle map points at the current one, which is also the last.
/// </summary>
internal sealed class CurrentRecords
{
    private readonly Dictionary<ulong, DwgObjectInfo> _byHandle;

    public CurrentRecords(IReadOnlyList<DwgObjectInfo> objects, DwgHandleMap? handleMap)
    {
        // A damaged map can hold a handle twice, so DwgHandleMap.Find is not used here.
        var mapped = handleMap?.Entries.Select(e => (e.Handle, e.Offset)).ToHashSet() ?? [];
        _byHandle = new Dictionary<ulong, DwgObjectInfo>(objects.Count);
        foreach (var info in objects)
        {
            if (!_byHandle.TryGetValue(info.Handle, out var other) || !IsMapped(other))
            {
                _byHandle[info.Handle] = info;
            }
        }

        Values = [.. objects.Where(info => ReferenceEquals(_byHandle[info.Handle], info))];

        bool IsMapped(DwgObjectInfo info) => mapped.Contains((info.Handle, (ulong)info.StreamOffset));
    }

    public IReadOnlyList<DwgObjectInfo> Values { get; }

    public bool TryGetValue(ulong handle, [NotNullWhen(true)] out DwgObjectInfo? info) => _byHandle.TryGetValue(handle, out info);
}
