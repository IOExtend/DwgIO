using DwgIO.Internal.Parsing;

namespace DwgIO.Model;

/// <summary>Where an entity takes its linetype from.</summary>
public enum DwgLinetypeSource
{
    /// <summary>The linetype of the entity's layer.</summary>
    ByLayer,

    /// <summary>The linetype of the block reference the entity is shown through.</summary>
    ByBlock,

    /// <summary>The <c>Continuous</c> linetype.</summary>
    Continuous,

    /// <summary>A linetype assigned to the entity itself.</summary>
    Explicit,
}

/// <summary>
/// A linetype decoded from an <c>LTYPE</c> (type <c>0x39</c>) table record.
/// </summary>
public sealed class DwgLinetypeInfo
{
    /// <summary>Handle of the <c>LTYPE</c> table record.</summary>
    public required ulong Handle { get; init; }

    /// <summary>Linetype name (for example <c>Continuous</c>, <c>ByLayer</c> or <c>DASHED</c>).</summary>
    public required string Name { get; init; }

    /// <summary>True when the linetype comes from an external reference.</summary>
    internal bool IsXrefDependent { get; init; }

    /// <summary>Description shown to the user; empty when none is stored.</summary>
    public string Description { get; init; } = "";

    /// <summary>Length of one pattern repetition in drawing units; 0 for a continuous line.</summary>
    public double PatternLength { get; init; }

    /// <summary>The pattern elements in order; empty for a continuous line.</summary>
    public IReadOnlyList<DwgLinetypeDash> Dashes { get; init; } = [];
}

/// <summary>One element of a linetype pattern, optionally with a shape or text drawn at it.</summary>
public sealed record DwgLinetypeDash
{
    /// <summary>Length in drawing units: positive for a dash, negative for a gap, 0 for a dot.</summary>
    public double Length { get; init; }

    /// <summary>Stored flag bits: 1 = absolute rotation, 2 = text, 4 = shape, 8 = text kept upright.</summary>
    internal ushort Flags { get; init; }

    /// <summary>True when <see cref="RotationRadians"/> is relative to the drawing instead of the line.</summary>
    public bool IsRotationAbsolute => (Flags & 1) != 0;

    /// <summary>True when the element draws text.</summary>
    public bool HasText => (Flags & 2) != 0;

    /// <summary>True when the element draws a shape from a shape file.</summary>
    public bool HasShape => (Flags & 4) != 0;

    /// <summary>The number of the shape in the shape file, or the place of the text in the record's string area.</summary>
    internal ushort ShapeCode { get; init; }

    /// <summary>Number of the shape in its shape file; null without <see cref="HasShape"/>.</summary>
    public int? ShapeNumber => HasShape ? ShapeCode : null;

    /// <summary>The embedded text; null without <see cref="HasText"/> or when it cannot be located.</summary>
    public string? Text { get; init; }

    /// <summary>Offset of the shape or text from the end of the dash, in drawing units.</summary>
    public DwgPoint2D Offset { get; init; }

    /// <summary>Scale of the shape or text.</summary>
    public double Scale { get; init; }

    /// <summary>Rotation of the shape or text in radians.</summary>
    public double RotationRadians { get; init; }

    /// <summary>The STYLE of the text or shape file: null when not reached, a null reference for a plain dash.</summary>
    internal HandleReference? Style { get; init; }

    /// <summary>Handle of the text style or shape file in <see cref="DwgDocument.TextStyles"/>; null for a plain dash.</summary>
    public ulong? TextStyleHandle => Style?.TargetOrNull;
}
