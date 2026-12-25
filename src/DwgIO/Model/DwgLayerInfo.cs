using DwgIO.Internal.Parsing;

namespace DwgIO.Model;

/// <summary>
/// A layer definition decoded from a <c>LAYER</c> (type <c>0x33</c>) table record.
/// </summary>
public sealed class DwgLayerInfo
{
    /// <summary>Handle of the <c>LAYER</c> table record.</summary>
    public required ulong Handle { get; init; }

    /// <summary>Layer name (for example <c>"0"</c> or <c>"Walls"</c>).</summary>
    public required string Name { get; init; }

    /// <summary>DXF 62 AutoCAD Color Index (1–255; defaults to 7).</summary>
    public int ColorIndex { get; init; } = 7;

    /// <summary>Optional 24-bit true colour (<c>0x00RRGGBB</c>) when the layer uses RGB colour.</summary>
    public uint? TrueColorRgb { get; init; }

    /// <summary>True when the layer is frozen (entities on this layer are normally hidden).</summary>
    public bool IsFrozen { get; init; }

    /// <summary>True when the layer is switched off (entities on this layer are hidden).</summary>
    public bool IsOff { get; init; }

    /// <summary>True when the layer is switched on (<c>!IsOff</c>).</summary>
    public bool IsOn => !IsOff;

    /// <summary>True when frozen by default in newly created viewports.</summary>
    public bool IsFrozenInNewViewports { get; init; }

    /// <summary>True when locked against editing.</summary>
    public bool IsLocked { get; init; }

    /// <summary>True when entities on this layer are plotted (DXF group 290).</summary>
    public bool IsPlottable { get; init; } = true;

    /// <summary>Decoded lineweight in hundredths of a millimetre, or -1 (BYLAYER), -2 (BYBLOCK), -3 (DEFAULT).</summary>
    public short LineWeight { get; init; } = -3;

    /// <summary>Offset of the record in the object stream, which tells copies left by incremental saves apart.</summary>
    internal long StreamOffset { get; init; }

    /// <summary>True when the layer comes from an external reference.</summary>
    internal bool IsXrefDependent { get; init; }

    /// <summary>The linetype, plot style and material of the layer; null when the layer was not read from a drawing.</summary>
    internal LayerReferences? References { get; init; }

    /// <summary>True when the layer is both switched on and not frozen.</summary>
    public bool IsVisible => IsOn && !IsFrozen;
}
