using DwgIO.Model;

namespace DwgIO.Dxf;

/// <summary>Why <see cref="DwgDxfExporter.WriteDrawing(DwgDocument, Stream)"/> left an entity out.</summary>
public enum DwgDxfSkipReason
{
    /// <summary>The reader has no decoder for this entity type.</summary>
    NotDecoded,

    /// <summary>The record is damaged or was not read; <see cref="DwgDocument.Diagnostics"/> tells more about damage.</summary>
    DecodingFailed,

    /// <summary>The type is written, but not this variant of it.</summary>
    UnsupportedVariant,

    /// <summary>The decoded data is incomplete, not finite or outside what DXF can store.</summary>
    InvalidData,

    /// <summary>The layer, block or entity that the entity needs is not in the drawing or is not written.</summary>
    MissingReference,

    /// <summary>An older copy of an entity, left in the file by an incremental save.</summary>
    Superseded,

    /// <summary>A deleted entity whose record the file still holds: neither the handle map nor its owner lists it.</summary>
    Erased,
}

/// <summary>An entity that <see cref="DwgDxfExporter.WriteDrawing(DwgDocument, Stream)"/> left out.</summary>
/// <param name="Handle">Handle of the entity in the drawing; null when the drawing stores none.</param>
/// <param name="TypeName">Type name as in <see cref="DwgEntity.TypeName"/>, for example <c>3DSOLID</c>.</param>
/// <param name="Reason">Reason category, for grouping.</param>
/// <param name="Detail">One sentence for the user.</param>
public sealed record DwgDxfSkippedEntity(ulong? Handle, string TypeName, DwgDxfSkipReason Reason, string Detail);

/// <summary>Number of skipped entities of one type with the same reason.</summary>
/// <param name="TypeName">Type name as in <see cref="DwgEntity.TypeName"/>.</param>
/// <param name="Reason">Reason category.</param>
/// <param name="Count">Number of entities.</param>
public sealed record DwgDxfSkipCount(string TypeName, DwgDxfSkipReason Reason, int Count);

/// <summary>
/// What <see cref="DwgDxfExporter.WriteDrawing(DwgDocument, Stream)"/> did with every entity record of the drawing: each one is counted in
/// <see cref="Written"/> or <see cref="Merged"/>, or listed in <see cref="Skipped"/>. The exception is an R2013 or R2018 entity that the
/// reader recognized as erased: it is not in <see cref="DwgDocument.Entities"/> and is not counted here.
/// </summary>
public sealed class DwgDxfDrawingResult
{
    internal DwgDxfDrawingResult(IReadOnlyDictionary<string, int> writtenByType, int merged, IReadOnlyList<DwgDxfSkippedEntity> skipped)
    {
        WrittenByType = writtenByType;
        Written = writtenByType.Values.Sum();
        Merged = merged;
        Skipped = skipped;
        SkippedByType =
        [
            .. skipped.GroupBy(s => (s.TypeName, s.Reason))
                .Select(g => new DwgDxfSkipCount(g.Key.TypeName, g.Key.Reason, g.Count()))
                .OrderBy(c => c.TypeName, StringComparer.Ordinal).ThenBy(c => c.Reason),
        ];
    }

    /// <summary>
    /// Number of drawing entities written. A few arcs and ellipses that are almost closed take two DXF entities, but
    /// count once.
    /// </summary>
    public int Written { get; }

    /// <summary><see cref="Written"/> by type name as in <see cref="DwgEntity.TypeName"/>.</summary>
    public IReadOnlyDictionary<string, int> WrittenByType { get; }

    /// <summary>
    /// Number of <c>BLOCK</c>, <c>ENDBLK</c>, <c>VERTEX</c> and <c>SEQEND</c> records. The file holds them as part of the
    /// block, polyline or block reference they belong to.
    /// </summary>
    public int Merged { get; }

    /// <summary>The entities left out, in the order of the drawing's records.</summary>
    public IReadOnlyList<DwgDxfSkippedEntity> Skipped { get; }

    /// <summary><see cref="Skipped"/> counted by type and reason.</summary>
    public IReadOnlyList<DwgDxfSkipCount> SkippedByType { get; }
}
