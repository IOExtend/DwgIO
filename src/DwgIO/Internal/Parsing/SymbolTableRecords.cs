using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>A linetype decoded from an <c>LTYPE</c> (<c>0x39</c>) table record.</summary>
internal sealed class LinetypeRecord
{
    public required ulong Handle { get; init; }

    public required string Name { get; init; }

    public bool IsXrefDependent { get; init; }

    public string Description { get; init; } = "";

    /// <summary>Length of one pattern repetition in drawing units; 0 for a continuous line.</summary>
    public double PatternLength { get; init; }

    public IReadOnlyList<LinetypeDash> Dashes { get; init; } = [];
}

/// <summary>One element of a linetype pattern, optionally with a shape or text drawn at it.</summary>
internal sealed record LinetypeDash
{
    /// <summary>Drawing units: positive for a dash, negative for a gap, 0 for a dot.</summary>
    public double Length { get; init; }

    /// <summary>Stored flag bits: 1 = absolute rotation, 2 = text, 4 = shape, 8 = text kept upright.</summary>
    public ushort Flags { get; init; }

    public bool IsRotationAbsolute => (Flags & 1) != 0;

    public bool HasText => (Flags & 2) != 0;

    public bool HasShape => (Flags & 4) != 0;

    /// <summary>The number of the shape in the shape file, or the place of the text in the record's string area.</summary>
    public ushort ShapeCode { get; init; }

    /// <summary>The embedded text; null without <see cref="HasText"/> or when it cannot be located.</summary>
    public string? Text { get; init; }

    public DwgPoint2D Offset { get; init; }

    public double Scale { get; init; }

    public double RotationRadians { get; init; }

    /// <summary>The STYLE of the text or shape file: null when not reached, a null reference for a plain dash.</summary>
    public HandleReference? Style { get; init; }
}

/// <summary>A text style or shape file decoded from a <c>STYLE</c> (<c>0x35</c>) table record.</summary>
internal sealed class TextStyleRecord
{
    public required ulong Handle { get; init; }

    /// <summary>Empty for a shape file, which is identified by <see cref="FontFile"/>.</summary>
    public required string Name { get; init; }

    public bool IsXrefDependent { get; init; }

    public bool IsShapeFile { get; init; }

    public bool IsVertical { get; init; }

    /// <summary>0 when the height is chosen for each text.</summary>
    public double FixedHeight { get; init; }

    public double WidthFactor { get; init; }

    public double ObliqueAngleRadians { get; init; }

    public bool IsBackward { get; init; }

    public bool IsUpsideDown { get; init; }

    public double LastHeight { get; init; }

    public string FontFile { get; init; } = "";

    public string BigFontFile { get; init; } = "";
}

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

    public static LayerReferences Read(HandleStreamReader handles, int year)
    {
        var result = new LayerReferences();
        try
        {
            result.XrefBlock = handles.Read(HandleReferenceKind.HardPointer);
            result.PlotStyle = handles.Read(HandleReferenceKind.HardPointer);
            result.Material = year >= 2007 ? handles.Read(HandleReferenceKind.HardPointer) : null;
            result.Linetype = handles.Read(HandleReferenceKind.HardPointer);
        }
        catch (DwgException)
        {
            // Keep what was read cleanly.
        }

        return result;
    }
}
