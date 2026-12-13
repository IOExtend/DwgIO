namespace DwgIO.Model;

/// <summary>
/// Decoded geometry and view transform parameters of a Paper Space <c>VIEWPORT</c> entity (<c>0x22</c>).
/// </summary>
public sealed class DwgViewportData
{
    /// <summary>Viewport center on the paper sheet (X, Y, Z).</summary>
    public DwgPoint3D Center { get; init; }

    /// <summary>Viewport window width on the paper sheet.</summary>
    public double Width { get; init; }

    /// <summary>Viewport window height on the paper sheet.</summary>
    public double Height { get; init; }

    /// <summary>3D view target point in Model Space.</summary>
    public DwgPoint3D ViewTarget { get; init; }

    /// <summary>3D view direction vector from target toward camera.</summary>
    public DwgPoint3D ViewDirection { get; init; }

    /// <summary>2D view center in display coordinates.</summary>
    public DwgPoint2D ViewCenter { get; init; }

    /// <summary>Height of the Model Space window mapped into the viewport.</summary>
    public double ViewHeight { get; init; }

    /// <summary>View twist angle in radians.</summary>
    public double TwistAngleRadians { get; init; }

    /// <summary>Lens length (used by perspective viewports).</summary>
    public double LensLength { get; init; }

    /// <summary>Raw AutoCAD viewport status flags.</summary>
    public uint StatusFlags { get; init; }

    /// <summary>Layer table handles frozen in this viewport, independent of the drawing-wide layer state.</summary>
    public IReadOnlyList<ulong> FrozenLayerHandles { get; internal set; } = [];

    /// <summary>Paper-space clipping entity handle, when nonrectangular clipping is enabled.</summary>
    public ulong? ClipBoundaryHandle { get; internal set; }

    /// <summary>True when a nonrectangular clipping boundary is enabled.</summary>
    public bool HasNonRectangularClip => (StatusFlags & 0x10000) != 0;

    /// <summary>True when the viewport is turned on and maps a positive Model Space height into paper coordinates.</summary>
    public bool IsActive => Width > 0 && Height > 0 && ViewHeight > 0 && (StatusFlags & 0x20000) == 0;
}
