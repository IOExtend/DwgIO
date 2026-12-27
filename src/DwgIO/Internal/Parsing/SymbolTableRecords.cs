namespace DwgIO.Internal.Parsing;

/// <summary>A table's control object: the ordered references to its records.</summary>
internal sealed class TableControlRecord
{
    public required ulong Handle { get; init; }

    /// <summary>Stored entries. An erased record leaves a null reference.</summary>
    public required IReadOnlyList<HandleReference> Entries { get; init; }

    /// <summary>The <c>ByBlock</c> linetype (LTYPE_CONTROL only), stored outside <see cref="Entries"/>.</summary>
    public HandleReference? ByBlock { get; init; }

    /// <summary>The <c>ByLayer</c> linetype (LTYPE_CONTROL only), stored outside <see cref="Entries"/>.</summary>
    public HandleReference? ByLayer { get; init; }
}

/// <summary>A <c>DICTIONARY</c> (<c>0x2A</c>) or <c>ACDBDICTIONARYWDFLT</c> object.</summary>
internal sealed class DictionaryRecord
{
    public required ulong Handle { get; init; }

    /// <summary>Entries in stored order; names are normally unique, but that is not enforced here.</summary>
    public required IReadOnlyList<DictionaryEntry> Entries { get; init; }

    /// <summary>What to do with duplicates when merging drawings (DXF group 281).</summary>
    public ushort CloningFlag { get; init; }

    /// <summary>Whether the dictionary owns its entries, whatever kind their references state.</summary>
    public bool IsHardOwner { get; init; }

    /// <summary>The object used for a missing name (<c>ACDBDICTIONARYWDFLT</c> only).</summary>
    public HandleReference? DefaultEntry { get; init; }

    /// <summary>The first entry of this name, ignoring case as dictionary keys do; null when there is none.</summary>
    public HandleReference? Find(string name)
    {
        foreach (var entry in Entries)
        {
            if (entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Target;
            }
        }

        return null;
    }
}

internal readonly record struct DictionaryEntry(string Name, HandleReference Target);

/// <summary>
/// The references a LAYER record stores after the common ones. A property is null when it is not stored in the
/// release or was not reached.
/// </summary>
internal sealed class LayerReferences
{
    /// <summary>The BLOCK_RECORD of the external reference the layer comes from.</summary>
    public HandleReference? XrefBlock { get; private set; }

    /// <summary>The plot style placeholder, an entry of <c>ACAD_PLOTSTYLENAME</c>.</summary>
    public HandleReference? PlotStyle { get; private set; }

    /// <summary>Stored from R2007.</summary>
    public HandleReference? Material { get; private set; }

    public HandleReference? Linetype { get; private set; }

    // report receives a message for a linetype reference that could not be read or has an unassigned code.
    public static LayerReferences Read(HandleStreamReader handles, int year, Action<string>? report = null)
    {
        var result = new LayerReferences();
        try
        {
            result.XrefBlock = handles.Read(HandleReferenceKind.HardPointer);
            result.PlotStyle = year >= 2000 ? handles.Read(HandleReferenceKind.HardPointer) : null;
            result.Material = year >= 2007 ? handles.Read(HandleReferenceKind.HardPointer) : null;
            result.Linetype = handles.Read(HandleReferenceKind.HardPointer);
        }
        catch (DwgException)
        {
            // Keep what was read cleanly.
        }

        // A stored null is valid; an unassigned code or a missing reference is damage that the layer must report.
        if (result.Linetype is null)
        {
            report?.Invoke("linetype reference could not be read");
        }
        else if (result.Linetype.Value.IsInvalid)
        {
            report?.Invoke($"linetype reference has unassigned or out-of-range code {result.Linetype.Value.Code}");
        }

        return result;
    }
}
