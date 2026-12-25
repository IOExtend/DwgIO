using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>One symbol table: its control object and its decoded records.</summary>
/// <typeparam name="T">Decoded record type.</typeparam>
internal sealed class SymbolTable<T>
    where T : class
{
    private readonly Dictionary<ulong, T> _byHandle;

    internal SymbolTable(
        TableControlRecord? control,
        IReadOnlyList<T> records,
        IReadOnlyList<T> unlisted,
        IReadOnlyList<ulong> missingHandles,
        Dictionary<ulong, T> byHandle)
    {
        Control = control;
        Records = records;
        Unlisted = unlisted;
        MissingHandles = missingHandles;
        _byHandle = byHandle;
    }

    /// <summary>Null when the drawing has no readable control object for the table.</summary>
    public TableControlRecord? Control { get; }

    /// <summary>
    /// The records the control object lists, in its order (for linetypes followed by ByBlock and ByLayer), or every
    /// record in stream order when <see cref="Control"/> is null.
    /// </summary>
    public IReadOnlyList<T> Records { get; }

    /// <summary>Records the drawing still holds although its control object does not list them.</summary>
    public IReadOnlyList<T> Unlisted { get; }

    /// <summary>Handles the control object lists without a record of the table's type in the drawing.</summary>
    public IReadOnlyList<ulong> MissingHandles { get; }

    /// <summary>The record, listed or not; null for handle 0, a dangling handle or a record that failed to decode.</summary>
    public T? Find(ulong handle) => _byHandle.GetValueOrDefault(handle);

    /// <inheritdoc cref="Find(ulong)"/>
    public T? Find(HandleReference? reference) => reference is { IsNull: false } r ? Find(r.Target) : null;
}

/// <summary>The LAYER, LTYPE and STYLE tables and the named object dictionary of a drawing.</summary>
internal sealed class SymbolTables
{
    private Dictionary<ulong, DictionaryRecord> _dictionaries = [];

    private SymbolTables(SymbolTable<DwgLayerInfo> layers, SymbolTable<LinetypeRecord> linetypes, SymbolTable<TextStyleRecord> textStyles)
    {
        Layers = layers;
        Linetypes = linetypes;
        TextStyles = textStyles;
    }

    /// <summary>The tables of a drawing whose objects were not read.</summary>
    public static SymbolTables Empty { get; } = new(
        new(null, [], [], [], []), new(null, [], [], [], []), new(null, [], [], [], []));

    public SymbolTable<DwgLayerInfo> Layers { get; }

    public SymbolTable<LinetypeRecord> Linetypes { get; }

    public SymbolTable<TextStyleRecord> TextStyles { get; }

    /// <summary>The root dictionary; null when it is missing or unreadable.</summary>
    public DictionaryRecord? NamedObjects { get; private init; }

    /// <summary>
    /// A dictionary the root names directly, such as <c>ACAD_PLOTSTYLENAME</c> or <c>ACAD_MATERIAL</c>, whose entries
    /// give the names of layer plot styles and materials. Null when it is missing, dangling or unreadable.
    /// </summary>
    public DictionaryRecord? FindNamedDictionary(string name) =>
        NamedObjects?.Find(name) is { IsNull: false } target ? _dictionaries.GetValueOrDefault(target.Target) : null;

    /// <summary>Decodes the tables. A record that cannot be decoded is reported and left out.</summary>
    /// <param name="source">The object stream and the records in it.</param>
    /// <param name="layers">The layers already decoded from the same records.</param>
    /// <param name="roots">Handles from the drawing header; without them the objects are found by type.</param>
    /// <param name="reportFailure">Receives every record that cannot be decoded.</param>
    public static SymbolTables Read(
        SymbolTableSource source,
        IReadOnlyList<DwgLayerInfo> layers,
        DwgHeaderHandles? roots,
        Action<DwgObjectInfo, Exception> reportFailure)
    {
        var current = CurrentRecords(source);
        var layersByOffset = new Dictionary<long, DwgLayerInfo>(layers.Count);
        foreach (var layer in layers)
        {
            layersByOffset.TryAdd(layer.StreamOffset, layer);
        }

        var rootInfo = Locate(roots?.NamedObjectsDictionary ?? 0, SymbolTableParser.IsDictionary)
            ?? current.Values.FirstOrDefault(IsRootDictionary);
        var root = rootInfo is null ? null : ParseDictionary(rootInfo);
        var named = new Dictionary<ulong, DictionaryRecord>();
        var visited = new HashSet<ulong>();
        foreach (var entry in root?.Entries ?? [])
        {
            if (visited.Add(entry.Target.Target)
                && Locate(entry.Target.Target, SymbolTableParser.IsDictionary) is { } info
                && ParseDictionary(info) is { } dictionary)
            {
                named.Add(info.Handle, dictionary);
            }
        }

        return new SymbolTables(
            ReadTable(SymbolTableParser.LayerControlTypeCode, roots?.LayerControl, LayerParser.LayerTypeCode,
                info => layersByOffset.GetValueOrDefault(info.StreamOffset)),
            ReadTable(SymbolTableParser.LinetypeControlTypeCode, roots?.LinetypeControl, SymbolTableParser.LinetypeTypeCode,
                info => TryParse(info, SymbolTableParser.ParseLinetype)),
            ReadTable(SymbolTableParser.StyleControlTypeCode, roots?.StyleControl, SymbolTableParser.StyleTypeCode,
                info => TryParse(info, SymbolTableParser.ParseTextStyle)))
        {
            NamedObjects = root,
            _dictionaries = named,
        };

        DwgObjectInfo? Locate(ulong handle, Func<DwgObjectInfo, bool> isExpected) =>
            current.TryGetValue(handle, out var info) && isExpected(info) ? info : null;

        DictionaryRecord? ParseDictionary(DwgObjectInfo info) => TryParse(info, SymbolTableParser.ParseDictionary);

        T? TryParse<T>(DwgObjectInfo info, Func<ObjectRecord, T> parse)
            where T : class
        {
            try
            {
                return parse(source.Open(info));
            }
            catch (Exception ex) when (DwgDocument.IsParseFailure(ex))
            {
                reportFailure(info, ex);
                return null;
            }
        }

        // Only the root dictionary has no owner.
        bool IsRootDictionary(DwgObjectInfo info)
        {
            if (info.TypeCode != SymbolTableParser.DictionaryTypeCode)
            {
                return false;
            }

            try
            {
                return source.Open(info).CommonHandles.Owner is { IsNull: true, IsInvalid: false };
            }
            catch (Exception ex) when (DwgDocument.IsParseFailure(ex))
            {
                return false;
            }
        }

        SymbolTable<T> ReadTable<T>(ushort controlType, ulong? controlHandle, ushort recordType, Func<DwgObjectInfo, T?> parse)
            where T : class
        {
            var controlInfo = Locate(controlHandle ?? 0, info => info.TypeCode == controlType)
                ?? current.Values.FirstOrDefault(info => info.TypeCode == controlType);
            var control = controlInfo is null
                ? null
                : TryParse(controlInfo, SymbolTableParser.ParseControl);

            var byHandle = new Dictionary<ulong, T>();
            var inStreamOrder = new List<(ulong Handle, T Record)>();
            foreach (var info in current.Values)
            {
                if (info.TypeCode == recordType && parse(info) is { } record)
                {
                    byHandle.Add(info.Handle, record);
                    inStreamOrder.Add((info.Handle, record));
                }
            }

            if (control is null)
            {
                return new SymbolTable<T>(null, [.. inStreamOrder.Select(r => r.Record)], [], [], byHandle);
            }

            var listed = new List<T>();
            var missing = new List<ulong>();
            var seen = new HashSet<ulong>();
            HandleReference?[] references = [.. control.Entries, control.ByBlock, control.ByLayer];
            foreach (var reference in references)
            {
                if (reference is not { IsNull: false } target || !seen.Add(target.Target))
                {
                    continue;
                }

                if (byHandle.TryGetValue(target.Target, out var record))
                {
                    listed.Add(record);
                }
                else if (Locate(target.Target, info => info.TypeCode == recordType) is null)
                {
                    missing.Add(target.Target);
                }
            }

            return new SymbolTable<T>(
                control, listed, [.. inStreamOrder.Where(r => !seen.Contains(r.Handle)).Select(r => r.Record)], missing, byHandle);
        }
    }

    /// <summary>
    /// One record per handle, in stream order. An incremental save leaves the superseded copies of a record in the
    /// stream; the handle map points at the current one, which is also the last.
    /// </summary>
    private static OrderedRecords CurrentRecords(SymbolTableSource source)
    {
        // A damaged map can hold a handle twice, so DwgHandleMap.Find is not used here.
        var mapped = source.HandleMap?.Entries.Select(e => (e.Handle, e.Offset)).ToHashSet() ?? [];
        var byHandle = new Dictionary<ulong, DwgObjectInfo>(source.Objects.Count);
        foreach (var info in source.Objects)
        {
            if (!byHandle.TryGetValue(info.Handle, out var other) || !IsMapped(other))
            {
                byHandle[info.Handle] = info;
            }
        }

        return new OrderedRecords(byHandle, [.. source.Objects.Where(info => ReferenceEquals(byHandle[info.Handle], info))]);

        bool IsMapped(DwgObjectInfo info) => mapped.Contains((info.Handle, (ulong)info.StreamOffset));
    }

    private sealed class OrderedRecords(Dictionary<ulong, DwgObjectInfo> byHandle, IReadOnlyList<DwgObjectInfo> values)
    {
        public IReadOnlyList<DwgObjectInfo> Values => values;

        public bool TryGetValue(ulong handle, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DwgObjectInfo? info) =>
            byHandle.TryGetValue(handle, out info);
    }
}

/// <summary>The decompressed object stream of an R2004 or later drawing with what is needed to open its records.</summary>
internal sealed record SymbolTableSource(
    IReadOnlyList<DwgObjectInfo> Objects, DwgHandleMap? HandleMap, byte[] Stream, int Year, ushort Codepage)
{
    public ObjectRecord Open(DwgObjectInfo info) => ObjectRecord.Open(info, Stream, Year, Codepage);
}
