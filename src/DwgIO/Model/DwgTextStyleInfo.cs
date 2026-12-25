namespace DwgIO.Model;

/// <summary>
/// A text style, or a shape file used by linetypes, decoded from a <c>STYLE</c> (type <c>0x35</c>) table record.
/// </summary>
public sealed class DwgTextStyleInfo
{
    /// <summary>Handle of the <c>STYLE</c> table record.</summary>
    public required ulong Handle { get; init; }

    /// <summary>Style name. Normally empty for a shape file, which <see cref="FontFile"/> identifies.</summary>
    public required string Name { get; init; }

    /// <summary>True when the style comes from an external reference.</summary>
    internal bool IsXrefDependent { get; init; }

    /// <summary>True when the record loads a shape file instead of describing a text style.</summary>
    public bool IsShapeFile { get; init; }

    /// <summary>True when text is written from top to bottom.</summary>
    public bool IsVertical { get; init; }

    /// <summary>Text height in drawing units; 0 when the height is chosen for each text.</summary>
    public double FixedHeight { get; init; }

    /// <summary>Horizontal scale of the characters.</summary>
    public double WidthFactor { get; init; }

    /// <summary>Slant of the characters in radians.</summary>
    public double ObliqueAngleRadians { get; init; }

    /// <summary>True when text is mirrored left to right.</summary>
    public bool IsBackward { get; init; }

    /// <summary>True when text is mirrored top to bottom.</summary>
    public bool IsUpsideDown { get; init; }

    /// <summary>The height last used with the style, in drawing units.</summary>
    public double LastHeight { get; init; }

    /// <summary>Font or shape file name as stored; empty when none is stored.</summary>
    public string FontFile { get; init; } = "";

    /// <summary>Big font file name for Asian characters; empty when none is stored.</summary>
    public string BigFontFile { get; init; } = "";
}
