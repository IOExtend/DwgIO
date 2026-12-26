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

    /// <summary>Handle of the layout's last active / overall viewport (typically Viewport #1 in Paper Space).</summary>
    public ulong? OverallViewportHandle { get; init; }

    /// <summary>Handles of floating viewports attached to this layout.</summary>
    public IReadOnlyList<ulong> ViewportHandles { get; init; } = [];

    /// <summary>
    /// False when the last active viewport reference is empty or unresolved, so that <see cref="OverallViewportHandle"/>
    /// comes from the layout's viewport list instead.
    /// </summary>
    internal bool HasActiveViewport { get; init; } = true;

    /// <summary>True when this layout represents Model Space (<c>Model</c> or <c>*Model_Space</c>).</summary>
    public bool IsModelSpace { get; init; }
}
