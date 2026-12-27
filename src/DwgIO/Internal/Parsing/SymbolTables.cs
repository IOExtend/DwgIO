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
        IReadOnlyList<T> all,
        Dictionary<ulong, T> byHandle)
    {
        Control = control;
        Records = records;
        Unlisted = unlisted;
        MissingHandles = missingHandles;
        All = all;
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

    /// <summary>Every record <see cref="Find(ulong)"/> can return, listed or not, in stream order.</summary>
    public IReadOnlyList<T> All { get; }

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

    private SymbolTables(SymbolTable<DwgLayerInfo> layers, SymbolTable<DwgLinetypeInfo> linetypes, SymbolTable<DwgTextStyleInfo> textStyles)
    {
        Layers = layers;
        Linetypes = linetypes;
        TextStyles = textStyles;
    }

    /// <summary>The tables of a drawing whose objects were not read.</summary>
    public static SymbolTables Empty { get; } = new(
        new(null, [], [], [], [], []), new(null, [], [], [], [], []), new(null, [], [], [], [], []));

    public SymbolTable<DwgLayerInfo> Layers { get; }

    public SymbolTable<DwgLinetypeInfo> Linetypes { get; }

    public SymbolTable<DwgTextStyleInfo> TextStyles { get; }

    /// <summary>The root dictionary; null when it is missing or unreadable.</summary>
    public DictionaryRecord? NamedObjects { get; private init; }

    /// <summary>
    /// A dictionary the root names directly, such as <c>ACAD_PLOTSTYLENAME</c> or <c>ACAD_MATERIAL</c>, whose entries
    /// give the names of layer plot styles and materials. Null when it is missing, dangling or unreadable.
    /// </summary>
    public DictionaryRecord? FindNamedDictionary(string name) =>
        NamedObjects?.Find(name) is { IsNull: false } target ? FindDictionary(target.Target) : null;

    public DictionaryRecord? FindDictionary(ulong handle) => _dictionaries.GetValueOrDefault(handle);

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
        var current = source.Current ?? new CurrentRecords(source.Objects, source.HandleMap);
        var layersByOffset = new Dictionary<long, DwgLayerInfo>(layers.Count);
        foreach (var layer in layers)
        {
            layersByOffset.TryAdd(layer.StreamOffset, layer);
        }

        // Only the layer table is decoded before R2000; do not interpret the
        // other legacy table bodies or dictionaries with later layouts.
        if (source.Year < 2000)
            return new SymbolTables(
                ReadTable(SymbolTableParser.LayerControlTypeCode, roots?.LayerControl, LayerParser.LayerTypeCode,
                    info => layersByOffset.GetValueOrDefault(info.StreamOffset)),
                Empty.Linetypes, Empty.TextStyles);

        var rootInfo = Locate(roots?.NamedObjectsDictionary ?? 0, SymbolTableParser.IsDictionary)
            ?? current.Values.FirstOrDefault(IsRootDictionary);
        var root = rootInfo is null ? null : ParseDictionary(rootInfo);
        var named = new Dictionary<ulong, DictionaryRecord>();
        var visited = new HashSet<ulong>();
        foreach (var entry in root?.Entries ?? [])
        {
            ReadDictionary(entry.Target.Target);
        }
        // For paper erasure, the header names the layout dictionary independently of the root.
        if (source.Year is 2013 or 2018 && roots is { LayoutsDictionary: not 0 })
        {
            ReadDictionary(roots.LayoutsDictionary);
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

        void ReadDictionary(ulong handle)
        {
            if (visited.Add(handle) && Locate(handle, SymbolTableParser.IsDictionary) is { } info
                && ParseDictionary(info) is { } dictionary)
            {
                named.Add(handle, dictionary);
            }
        }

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

            T[] all = [.. inStreamOrder.Select(r => r.Record)];
            if (control is null)
            {
                return new SymbolTable<T>(null, all, [], [], all, byHandle);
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
                control, listed, [.. inStreamOrder.Where(r => !seen.Contains(r.Handle)).Select(r => r.Record)], missing, all, byHandle);
        }
    }
}

/// <summary>The decompressed object stream of an R2004 or later drawing with what is needed to open its records.
/// <paramref name="Current"/> is the drawing's already built record set; when null it is built from the objects.</summary>
internal sealed record SymbolTableSource(
    IReadOnlyList<DwgObjectInfo> Objects, DwgHandleMap? HandleMap, byte[] Stream, int Year, ushort Codepage,
    CurrentRecords? Current = null)
{
    public ObjectRecord Open(DwgObjectInfo info) => ObjectRecord.Open(info, Stream, Year, Codepage);
}
