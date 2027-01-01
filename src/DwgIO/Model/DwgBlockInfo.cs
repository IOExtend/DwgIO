namespace DwgIO.Model;

/// <summary>
/// A decoded <c>BLOCK_RECORD</c> (<c>BLOCK_HEADER</c>) entry: model space, paper space layouts, internal blocks and external references (XREFs).
/// </summary>
public sealed class DwgBlockInfo
{
    /// <summary>Handle of the <c>BLOCK_RECORD</c> object.</summary>
    public required ulong Handle { get; init; }

    /// <summary>Block name (e.g. <c>*Model_Space</c>, <c>*Paper_Space</c>, or a block/XREF name).</summary>
    public required string Name { get; init; }

    /// <summary>True when the block is anonymous (e.g. <c>*U1</c>, <c>*D1</c>).</summary>
    public bool IsAnonymous { get; init; }

    /// <summary>True when the block contains attribute definitions.</summary>
    public bool HasAttributes { get; init; }

    /// <summary>True when the block references an external drawing (XREF).</summary>
    public bool IsXref { get; init; }

    /// <summary>True when the external reference is an overlay rather than an attachment.</summary>
    public bool IsXrefOverlay { get; init; }

    /// <summary>
    /// True for an external reference that the host file does not mark as unloaded; false for an unloaded
    /// reference and for every other block. It does not say whether the referenced file exists or can be read.
    /// </summary>
    public bool IsLoaded { get; init; }

    /// <summary>Optional external reference file path recorded on the block header.</summary>
    public string? XrefPath { get; init; }

    /// <summary>Saved block description, or null when empty or unavailable.</summary>
    public string? Description { get; init; }

    /// <summary>Stored insertion unit code (DXF 70), or null when unavailable. Does not rescale geometry.</summary>
    public int? InsertionUnits { get; init; }

    /// <summary>Whether the block may be exploded (DXF 280), or null when unavailable.</summary>
    public bool? IsExplodable { get; init; }

    /// <summary>Stored block scaling mode (DXF 281): 0 for any scaling, 1 for uniform scaling, or null when unavailable.</summary>
    public int? ScalingMode { get; init; }

    /// <summary>Base point subtracted when inserting this block's entities as stored in the <c>BLOCK_RECORD</c>.</summary>
    public DwgPoint3D BasePoint { get; init; }

    /// <summary>
    /// Whether this is model space, the paper space of a layout or a block definition. Use this rather than
    /// <see cref="Name"/>: drawings can store <c>*Paper_Space</c> as the name of every sheet.
    /// </summary>
    public DwgSpace Space { get; internal set; }

    /// <summary>Optional handle of the owning <c>LAYOUT</c> object when this block backs a space/layout.</summary>
    public ulong? LayoutHandle { get; init; }

    private IReadOnlyList<ulong> _ownedEntityHandles = [];

    /// <summary>Handles of entities directly owned by this block record, in drawing order.</summary>
    public IReadOnlyList<ulong> OwnedEntityHandles
    {
        get => _ownedEntityHandles;
        init => _ownedEntityHandles = value;
    }

    /// <summary>Replaces the entity list with its resolved order.</summary>
    internal void SetOwnedEntityHandles(IReadOnlyList<ulong> handles) => _ownedEntityHandles = handles;

    /// <summary>The record's entire owner list was read without invalid references, including an explicitly empty list.</summary>
    internal bool HasOwnedEntityList { get; init; }
}
