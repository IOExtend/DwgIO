namespace DwgIO.Scene;

/// <summary>Options of the DWG → scene conversion.</summary>
public sealed class DwgSceneOptions
{
    /// <summary>
    /// Length unit of the drawing's coordinates and the scale the conversion applies, as one value:
    /// <c>mm</c>, <c>cm</c>, <c>m</c> (the default, one drawing unit = one metre), <c>ft</c> or <c>in</c>.
    /// Used when <see cref="UseDrawingUnits"/> is <see langword="false"/>, or as the fallback when
    /// <c>$INSUNITS</c> is unitless or not mapped to a scene unit. The scene records the choice in
    /// <see cref="IOScene.SceneModel.SourceLengthUnit"/> and reports it in <see cref="DwgSceneResult.UnitAssumed"/>.
    /// </summary>
    public string LengthUnit { get; set; } = "m";

    /// <summary>
    /// When <see langword="true"/>, prefers <c>$INSUNITS</c> from <see cref="DwgDocument.HeaderVariables"/>
    /// whenever it maps to a supported scene unit (<c>mm</c>, <c>cm</c>, <c>m</c>, <c>ft</c>, or <c>in</c>),
    /// and sets <see cref="DwgSceneResult.UnitAssumed"/> to <see langword="false"/>. Defaults to <see langword="false"/>.
    /// </summary>
    public bool UseDrawingUnits { get; set; }

    /// <summary>
    /// Key of the scene model: stable, unique and non-empty, written to <see cref="IOScene.SceneModel.Key"/>. The
    /// default is the source file name without directory. A key must be given when a document converted from memory
    /// is read, which has no file name.
    /// </summary>
    public string? ModelKey { get; set; }

    /// <summary>
    /// Receives file-read progress when <see cref="DwgSceneReader.Read(string, DwgSceneOptions?)"/> or
    /// <see cref="DwgSceneReader.Read(Stream, string?, DwgSceneOptions?)"/> opens the drawing.
    /// </summary>
    public IProgress<DwgReadProgress>? ReadProgress { get; set; }

    /// <summary>When true (default), expands <c>INSERT</c>/<c>MINSERT</c> block references into scene geometry.</summary>
    public bool ExpandBlocks { get; set; } = true;

    /// <summary>When true, reads external reference (<c>XREF</c>) files by name from the host drawing's directory.
    /// Defaults to false. Enable only when the sibling files are trusted.</summary>
    public bool ResolveXrefs { get; set; }

    /// <summary>When true, skips entities marked invisible in the drawing, including invisible block
    /// references and their contents. Defaults to false for data exports; HTML previews enable it.</summary>
    public bool HideInvisibleEntities { get; set; }

    /// <summary>When true, skips entities on globally off or frozen layers. Frozen insertion layers also
    /// suppress their block contents. Legacy 3DFACEs and 2D polylines with unread layer references or unresolved nonzero targets are skipped as well.
    /// Defaults to false for data exports; HTML previews enable it.</summary>
    public bool HideInvisibleLayers { get; set; }

    /// <summary>When true (default), includes active Paper Space sheets and floating <c>VIEWPORT</c> projections.</summary>
    public bool IncludePaperSpace { get; set; } = true;
}
