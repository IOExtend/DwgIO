namespace DwgIO.Model;

/// <summary>
/// A decoded <c>LAYOUT</c> entry associating a sheet or Model Space name with its <c>BLOCK_RECORD</c> and viewports.
/// </summary>
public sealed class DwgLayoutInfo
{
    /// <summary>Handle of the <c>LAYOUT</c> object.</summary>
    public required ulong Handle { get; init; }

    /// <summary>Layout display name (e.g. <c>Model</c>, <c>Layout1</c>).</summary>
    public required string Name { get; init; }

    /// <summary>Handle of the associated <c>BLOCK_RECORD</c> (<c>*Model_Space</c> or <c>*Paper_Space*</c>).</summary>
    public ulong? BlockHeaderHandle { get; init; }

    /// <summary>Legacy viewport reference: the last active viewport, or the sheet viewport if no active reference resolved.</summary>
    public ulong? OverallViewportHandle { get; init; }

    /// <summary>Handle of the last active viewport, which may be either the sheet or a floating viewport.</summary>
    public ulong? LastActiveViewportHandle => HasActiveViewport ? OverallViewportHandle : null;

    /// <summary>Handle of the paper-space viewport that represents the sheet itself, when known.</summary>
    public ulong? SheetViewportHandle { get; init; }

    /// <summary>
    /// True when the block holds viewports but which one is the sheet cannot be told, so that neither their order
    /// nor their views may be used to choose one.
    /// </summary>
    internal bool IsSheetViewportUnknown { get; init; }

    /// <summary>Layout viewport handles in stored order. May include the sheet viewport.</summary>
    public IReadOnlyList<ulong> ViewportHandles { get; init; } = [];

    /// <summary>
    /// False when the last active viewport reference is empty or unresolved, so that <see cref="OverallViewportHandle"/>
    /// comes from the layout's viewport list instead.
    /// </summary>
    internal bool HasActiveViewport { get; init; } = true;

    /// <summary>True when this layout represents Model Space (<c>Model</c> or <c>*Model_Space</c>).</summary>
    public bool IsModelSpace { get; init; }
}
