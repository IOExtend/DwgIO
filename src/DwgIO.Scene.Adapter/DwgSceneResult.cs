using IOScene;

namespace DwgIO.Scene;

/// <summary>
/// The scene of a drawing and the report of the conversion: what was converted, what was left out and why.
/// </summary>
public sealed class DwgSceneResult
{
    /// <summary>The scene document, with one model per drawing.</summary>
    public required SceneDocument Document { get; init; }

    /// <summary>Findings of the conversion, in the order they were made.</summary>
    public IReadOnlyList<SceneDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Number of elements the scene holds.</summary>
    public int ElementCount { get; init; }

    /// <summary>Number of elements that carry at least one geometry.</summary>
    public int ElementsWithGeometry { get; init; }

    /// <summary>Number of entities the drawing decoded but the scene left out, because the record had no usable
    /// geometry or a kind the conversion does not place yet.</summary>
    public int EntitiesWithoutGeometry { get; init; }

    /// <summary>The length unit the conversion used, e.g. <c>m</c>.</summary>
    public string? LengthUnit { get; init; }

    /// <summary>Metres per drawing unit the conversion used, or null when unknown.</summary>
    public double? MetresPerUnit { get; init; }

    /// <summary>True when the unit came from the default instead of the drawing, which never names its unit.</summary>
    public bool UnitAssumed { get; init; }

    /// <summary>Decoded CAD text annotations (<c>TEXT</c>/<c>MTEXT</c>) in scene coordinates.</summary>
    public IReadOnlyList<DwgSceneAnnotation> Annotations { get; init; } = [];

    /// <summary>Switchable spaces and Paper Space sheets in the drawing.</summary>
    public IReadOnlyList<DwgSceneSheet> Sheets { get; init; } = [];

    /// <summary>Key of the initial sheet to open when Paper Space layouts are present.</summary>
    public string? InitialSheetKey { get; init; }
}

/// <summary>A CAD text label positioned in scene coordinates (metres).</summary>
public sealed record DwgSceneAnnotation(
    string Text,
    Vector3d Position,
    double Height,
    double RotationRadians,
    double Width,
    int Attachment,
    RgbaColor? Color,
    long? ElementId,
    string? SheetKey);

/// <summary>A space or Paper Space sheet grouping scene elements.</summary>
public sealed record DwgSceneSheet(
    string Key,
    string Name,
    bool IsModelSpace,
    BoundingBox3d? PaperBounds,
    IReadOnlyList<long> ElementIds);
