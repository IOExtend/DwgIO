using System.Globalization;
using System.Text.RegularExpressions;

namespace DwgIO.Model;

/// <summary>The decoded geometry flavour of an entity.</summary>
public enum DwgEntityKind
{
    /// <summary>No geometry decoder for this type code yet.</summary>
    Unknown,

    /// <summary>LINE: start and end points.</summary>
    Line,

    /// <summary>CIRCLE: centre and radius.</summary>
    Circle,

    /// <summary>ARC: centre, radius and start/end angles.</summary>
    Arc,

    /// <summary>POINT: a single location.</summary>
    Point,

    /// <summary>LWPOLYLINE: 2D lightweight polyline with elevation, closed flag, vertices and bulges.</summary>
    Polyline,

    /// <summary>ELLIPSE: centre, major axis, axis ratio, start/end parameters and plane normal.</summary>
    Ellipse,

    /// <summary>SOLID / TRACE: planar 4-corner filled quadrilateral (bowtie corner order).</summary>
    Solid,

    /// <summary>3DFACE: 3D 3- or 4-corner planar face.</summary>
    Face3d,

    /// <summary>RAY: semi-infinite ray (origin + unit direction).</summary>
    Ray,

    /// <summary>XLINE: infinite construction line (base point + unit direction).</summary>
    XLine,

    /// <summary>TEXT: single-line text annotation (position, height, rotation, width factor, oblique).</summary>
    Text,

    /// <summary>MTEXT: multiline text annotation (position, height, rotation, reference width, attachment).</summary>
    MText,

    /// <summary>INSERT / MINSERT: block or XREF placement with transform and optional grid tiling.</summary>
    Insert,

    /// <summary>POLYLINE_3D: 3D polyline with vertices and closed flag.</summary>
    Polyline3d,

    /// <summary>SPLINE: evaluated B-spline / NURBS curve as sampled 3D vertices, or the points it is fitted to.</summary>
    Spline,

    /// <summary>VIEWPORT: Paper Space viewport window into Model Space.</summary>
    Viewport,

    /// <summary>ATTRIB: attribute instance attached to a block insertion.</summary>
    Attrib,

    /// <summary>ATTDEF: attribute definition template inside a block definition.</summary>
    AttDef,

    /// <summary>DIMENSION_*: associative dimension with measurement, definition points and <c>*D</c> block.</summary>
    Dimension,

    /// <summary>LEADER: leader annotation line path.</summary>
    Leader,

    /// <summary>HATCH: associative boundary loops and pattern/solid fill.</summary>
    Hatch,

    /// <summary>BLOCK: block definition header marker.</summary>
    Block,

    /// <summary>ENDBLK: block definition end marker.</summary>
    EndBlk,

    /// <summary>SEQEND: end-of-subentities sequence marker.</summary>
    SeqEnd,

    /// <summary>VERTEX_*: one vertex or face of a POLYLINE. Its data is part of the POLYLINE it belongs to.</summary>
    Vertex,

    /// <summary>POLYLINE_PFACE: polyface mesh, see <see cref="DwgEntity.PolyfaceMesh"/>.</summary>
    PolyfaceMesh,

    /// <summary>POLYLINE_MESH: polygon mesh, see <see cref="DwgEntity.PolygonMesh"/>.</summary>
    PolygonMesh,

    /// <summary>MULTILEADER: leader lines with text or block content, see <see cref="DwgEntity.MultiLeader"/>.</summary>
    MultiLeader,
}

/// <summary>
/// A decoded drawing entity: common data plus geometry for supported entity types.
/// Entities of other type codes remain inventory-only.
/// </summary>
public sealed class DwgEntity
{
    // Data that few entities have. A drawing can hold a million entities, so it takes space only in those that set it.
    private RareData? _rare;

    private RareData Rare => _rare ??= new RareData();

    private sealed class RareData
    {
        public DwgPoint3D? PolylineExtrusion;
        public DwgPoint2D? PolylineDefaultWidths;
        public uint? Polyline2dFlags;
        public uint? Polyline2dCurveType;
        public IReadOnlyList<byte>? Polyline2dVertexFlags;
        public int? LegacyVertex2dId;
        public IReadOnlyList<int>? Polyline2dVertexIds;
        public byte? LegacyVertex2dFlags;
        public DwgPoint2D? LegacyVertex2dWidths;
        public DwgPoint2D[]? LegacyPolylineVertexWidths;
        public double LegacyPolylineThickness;
        public DwgPolyfaceMeshData? PolyfaceMesh;
        public DwgPolygonMeshData? PolygonMesh;
        public DwgPoint3D? LinePointExtrusion;
        public double LinePointThickness;
        public double PointRotation;
        public DwgPoint3D? CircularExtrusion;
        public double CircularThickness;
        public DwgPoint3D? SolidExtrusion;
        public double SolidThickness;
        public DwgPoint3D? TextExtrusion;
        public DwgPoint3D? MTextXAxis;
        public DwgPoint3D? MTextExtrusion;
        public DwgMTextLayout? MTextLayout;
        public DwgMTextBackground? MTextBackground;
        public short[]? MeshFields;
        public ulong? SeqEndHandle;
        public Internal.Parsing.StoredSequence? StoredSequence;
        public ulong[]? Polyline3dChildHandles;
        public ulong[]? Polyline2dChildHandles;
        public ulong[]? AssembledChildHandles;
        public uint? Transparency;
        public ulong? ColorBookHandle;
        public ulong? AttributeOwnerHandle;
        public ulong? ResolvedOwnerHandle;
        public DwgViewportData? Viewport;
        public DwgDimensionData? Dimension;
        public DwgHatchData? Hatch;
        public DwgLeaderData? Leader;
        public DwgMultiLeaderData? MultiLeader;
        public DwgSplineData? Spline;
    }

    /// <summary>Handle of the entity.</summary>
    public required ulong Handle { get; init; }

    /// <summary>Raw object type code.</summary>
    public required ushort TypeCode { get; init; }

    /// <summary>Type name for the code, e.g. "LINE".</summary>
    public required string TypeName { get; init; }

    /// <summary>Which geometry, if any, was decoded.</summary>
    public required DwgEntityKind Kind { get; init; }

    /// <summary>
    /// Geometry payload — meaning depends on <see cref="Kind"/>:
    /// <list type="bullet">
    /// <item><description><see cref="DwgEntityKind.Line"/>: <c>[x1, y1, z1, x2, y2, z2]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Circle"/>: <c>[cx, cy, cz, radius]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Arc"/>: <c>[cx, cy, cz, radius, startRad, endRad]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Point"/>: <c>[x, y, z]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Polyline"/>: <c>[isClosed (0|1), elevation, x0, y0, bulge0, ...]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Ellipse"/>: <c>[cx, cy, cz, mx, my, mz, ratio, startRad, endRad, nx, ny, nz]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Spline"/>: <c>[isClosed (0|1), x0, y0, z0, ...]</c>, the sampled curve or the fit points; see <see cref="Spline"/></description></item>
    /// <item><description><see cref="DwgEntityKind.Solid"/> / <see cref="DwgEntityKind.Face3d"/>: <c>[x1, y1, z1, x2, y2, z2, x3, y3, z3, x4, y4, z4]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Ray"/> / <see cref="DwgEntityKind.XLine"/>: <c>[x, y, z, dx, dy, dz]</c></description></item>
    /// <item><description><see cref="DwgEntityKind.Text"/> / <see cref="DwgEntityKind.Attrib"/> / <see cref="DwgEntityKind.AttDef"/>: <c>[x, y, elevation, height, rotationRad, widthFactor, obliqueRad, horizontalAlignment, verticalAlignment]</c>;
    ///     the anchor is <see cref="TextAlignmentPoint"/> for justified text other than aligned or fit, otherwise the insertion point</description></item>
    /// <item><description><see cref="DwgEntityKind.MText"/>: <c>[x, y, z, height, rotationRad, rectWidth, attachment]</c></description></item>
    /// </list>
    /// Null for non-decoded kinds.
    /// </summary>
    public double[]? Geometry { get; init; }

    /// <summary>The stored POLYLINE_2D or LWPOLYLINE extrusion normal. Null indicates the default normal (0, 0, 1).</summary>
    public DwgPoint3D? PolylineExtrusion { get => _rare?.PolylineExtrusion; init { if (_rare is not null || value is not null) Rare.PolylineExtrusion = value; } }

    /// <summary>Signed 2D polyline thickness along its extrusion direction, in drawing units.</summary>
    public double PolylineThickness => LwPolylineAppearance?.Thickness ?? LegacyPolylineThickness;

    /// <summary>LWPOLYLINE constant width in drawing units, or zero when not stored.</summary>
    public double PolylineConstantWidth => LwPolylineAppearance?.ConstantWidth ?? 0;

    /// <summary>Stored signed R2010+ LWPOLYLINE vertex identifiers in vertex order, or null without a complete array.</summary>
    public IReadOnlyList<int>? LwPolylineVertexIds => LwPolylineAppearance?.VertexIds;

    /// <summary>Whether the stored LWPOLYLINE linetype pattern continues across vertices.</summary>
    public bool LwPolylineLinetypeGeneration => LwPolylineAppearance?.LinetypeGeneration ?? false;

    /// <summary>Legacy POLYLINE_2D stored default start/end widths (X/Y), or null when both are zero.</summary>
    public DwgPoint2D? PolylineDefaultWidths { get => _rare?.PolylineDefaultWidths; init { if (_rare is not null || value is not null) Rare.PolylineDefaultWidths = value; } }

    /// <summary>Complete stored 2D polyline width pairs in vertex order (X = start, Y = end), or null.</summary>
    public IReadOnlyList<DwgPoint2D>? PolylineVertexWidths => LwPolylineAppearance?.VertexWidths ?? LegacyPolylineVertexWidths;

    /// <summary>Raw stored POLYLINE_2D header flags, including closure, fitting and linetype generation; null for other entity types.</summary>
    public uint? Polyline2dFlags { get => _rare?.Polyline2dFlags; init { if (_rare is not null || value is not null) Rare.Polyline2dFlags = value; } }

    /// <summary>Raw stored POLYLINE_2D curve type, including zero for no fit; null for other entity types.</summary>
    public uint? Polyline2dCurveType { get => _rare?.Polyline2dCurveType; init { if (_rare is not null || value is not null) Rare.Polyline2dCurveType = value; } }

    /// <summary>Complete stored VERTEX_2D role flags in assembled vertex order, including zero entries; null when unavailable.</summary>
    public IReadOnlyList<byte>? Polyline2dVertexFlags { get => _rare?.Polyline2dVertexFlags; init { if (_rare is not null || value is not null) Rare.Polyline2dVertexFlags = value; } }

    /// <summary>Stored R2010+ VERTEX_2D identifiers in verified vertex order, or null if incomplete, unverified or all zero.</summary>
    public IReadOnlyList<int>? Polyline2dVertexIds { get => _rare?.Polyline2dVertexIds; init { if (_rare is not null || value is not null) Rare.Polyline2dVertexIds = value; } }

    internal int? LegacyVertex2dId { get => _rare?.LegacyVertex2dId; init { if (_rare is not null || value is not null) Rare.LegacyVertex2dId = value; } }

    internal byte? LegacyVertex2dFlags { get => _rare?.LegacyVertex2dFlags; init { if (_rare is not null || value is not null) Rare.LegacyVertex2dFlags = value; } }

    internal DwgPoint2D? LegacyVertex2dWidths { get => _rare?.LegacyVertex2dWidths; init { if (_rare is not null || value is not null) Rare.LegacyVertex2dWidths = value; } }
    internal DwgPoint2D[]? LegacyPolylineVertexWidths { get => _rare?.LegacyPolylineVertexWidths; init { if (_rare is not null || value is not null) Rare.LegacyPolylineVertexWidths = value; } }

    internal double LegacyPolylineThickness { get => _rare?.LegacyPolylineThickness ?? 0; init { if (_rare is not null || BitConverter.DoubleToInt64Bits(value) != 0) Rare.LegacyPolylineThickness = value; } }

    /// <summary>Whether a stored <c>POLYLINE_3D</c> carries a curve-fit or spline-fit marker, from its stored curve
    /// type or a fitted child vertex role. Fitted 3D polylines keep their stored vertices but are reported as
    /// unsupported by DXF export until their fitted geometry can be reconstructed.</summary>
    public bool IsPolyline3dFitted { get; init; }

    /// <summary>
    /// Vertices and faces of a <c>POLYLINE_PFACE</c>. Null for other types and when its vertex sequence is incomplete
    /// or inconsistent, which is reported in <see cref="DwgDocument.Diagnostics"/>.
    /// </summary>
    public DwgPolyfaceMeshData? PolyfaceMesh { get => _rare?.PolyfaceMesh; internal set { if (_rare is not null || value is not null) Rare.PolyfaceMesh = value; } }

    /// <summary>
    /// Vertex grid of a <c>POLYLINE_MESH</c>. Null for other types and when its vertex sequence is incomplete or
    /// inconsistent, which is reported in <see cref="DwgDocument.Diagnostics"/>.
    /// </summary>
    public DwgPolygonMeshData? PolygonMesh { get => _rare?.PolygonMesh; internal set { if (_rare is not null || value is not null) Rare.PolygonMesh = value; } }

    /// <summary>LINE/POINT extrusion direction. Null is the default (0, 0, 1); their stored positions remain in WCS.</summary>
    public DwgPoint3D? LinePointExtrusion { get => _rare?.LinePointExtrusion; init { if (_rare is not null || value is not null) Rare.LinePointExtrusion = value; } }

    /// <summary>LINE/POINT signed thickness in drawing units along the extrusion direction.</summary>
    public double LinePointThickness { get => _rare?.LinePointThickness ?? 0; init { if (_rare is not null || BitConverter.DoubleToInt64Bits(value) != 0) Rare.LinePointThickness = value; } }

    /// <summary>Stored POINT display rotation in radians, relative to the UCS at creation. Its position remains in WCS.</summary>
    public double PointRotation { get => _rare?.PointRotation ?? 0; init { if (_rare is not null || BitConverter.DoubleToInt64Bits(value) != 0) Rare.PointRotation = value; } }

    /// <summary>ARC/CIRCLE extrusion normal. A non-default value puts the center and angles in that object's coordinate system;
    /// null indicates the default normal (0, 0, 1). The geometry array retains its stored coordinates.</summary>
    public DwgPoint3D? CircularExtrusion { get => _rare?.CircularExtrusion; init { if (_rare is not null || value is not null) Rare.CircularExtrusion = value; } }

    /// <summary>ARC/CIRCLE signed thickness in drawing units along the extrusion direction.</summary>
    public double CircularThickness { get => _rare?.CircularThickness ?? 0; init { if (_rare is not null || BitConverter.DoubleToInt64Bits(value) != 0) Rare.CircularThickness = value; } }

    /// <summary>SOLID/TRACE extrusion normal. Null indicates default (0, 0, 1); stored corners remain in OCS.</summary>
    public DwgPoint3D? SolidExtrusion { get => _rare?.SolidExtrusion; init { if (_rare is not null || value is not null) Rare.SolidExtrusion = value; } }

    /// <summary>SOLID/TRACE signed thickness along the extrusion direction, in drawing units.</summary>
    public double SolidThickness { get => _rare?.SolidThickness ?? 0; init { if (_rare is not null || BitConverter.DoubleToInt64Bits(value) != 0) Rare.SolidThickness = value; } }

    /// <summary>3DFACE invisible-edge mask: bits 0–3 hide edges 1→2, 2→3, 3→4 and 4→1, respectively.</summary>
    public byte FaceInvisibleEdges { get; init; }

    /// <summary>TEXT/ATTRIB/ATTDEF extrusion normal. Null indicates default (0, 0, 1); stored anchor remains in OCS.</summary>
    public DwgPoint3D? TextExtrusion { get => _rare?.TextExtrusion; init { if (_rare is not null || value is not null) Rare.TextExtrusion = value; } }

    // Retain lightweight polyline width and thickness separately from the centerline geometry.
    internal DwgLwPolylineAppearance? LwPolylineAppearance { get; init; }

    // Keep the raw positions separate from the display anchor in Geometry.
    // Only TEXT, ATTRIB and ATTDEF entities allocate the raw placement.
    internal DwgTextPlacement? TextPlacement { get; init; }

    /// <summary>Stored TEXT, ATTRIB or ATTDEF insertion point in object coordinates (see <see cref="TextExtrusion"/>),
    /// or null for other entities.</summary>
    public DwgPoint3D? TextInsertionPoint => TextPlacement?.Insert;

    /// <summary>Stored alignment point of justified TEXT, ATTRIB or ATTDEF in object coordinates, or null when the
    /// horizontal and vertical justification are both the default (left, baseline).</summary>
    public DwgPoint3D? TextAlignmentPoint =>
        // The geometry holds the two justification codes as whole numbers.
        Geometry is { Length: >= 9 } g && ((int)g[7] | (int)g[8]) != 0 ? TextPlacement?.Alignment : null;

    /// <summary>Stored VERTEX_3D role flags, read while the vertex is folded into its owning 3D polyline.</summary>
    internal byte Vertex3dFlags { get; init; }

    /// <summary>The shorts of a mesh header or face record in stored order, from which the document builds
    /// <see cref="PolyfaceMesh"/> and <see cref="PolygonMesh"/>. Null for other types.</summary>
    internal short[]? MeshFields { get => _rare?.MeshFields; init { if (_rare is not null || value is not null) Rare.MeshFields = value; } }

    /// <summary>Stored MTEXT baseline direction in drawing coordinates when it has a nonzero Z component.
    /// The MTEXT anchor is already in drawing coordinates, not OCS.</summary>
    public DwgPoint3D? MTextXAxis { get => _rare?.MTextXAxis; init { if (_rare is not null || value is not null) Rare.MTextXAxis = value; } }

    /// <summary>Stored MTEXT plane normal. Null indicates (0, 0, 1); the anchor remains in drawing coordinates.</summary>
    public DwgPoint3D? MTextExtrusion { get => _rare?.MTextExtrusion; init { if (_rare is not null || value is not null) Rare.MTextExtrusion = value; } }

    /// <summary>Stored MTEXT drawing direction and line spacing, when a standalone MTEXT body was decoded.</summary>
    public DwgMTextLayout? MTextLayout { get => _rare?.MTextLayout; init { if (_rare is not null || value is not null) Rare.MTextLayout = value; } }

    /// <summary>Stored MTEXT background or text-frame settings, when the record contains them.</summary>
    public DwgMTextBackground? MTextBackground { get => _rare?.MTextBackground; init { if (_rare is not null || value is not null) Rare.MTextBackground = value; } }

    /// <summary>Whether the common DWG entity visibility flag hides this entity.</summary>
    public bool IsInvisible { get; init; }

    /// <summary>
    /// Whether the entity is in model space, in the paper space of a layout or in a block definition. A vertex or
    /// attribute is where the entity that owns it is.
    /// </summary>
    public DwgSpace Space { get; internal set; }

    /// <summary>Whether the entity is stored as belonging directly to model space; see also <see cref="Space"/>.</summary>
    public bool IsModelSpace { get; init; } = true;

    private readonly ulong? _explicitOwnerHandle;

    /// <summary>
    /// Handle of the owner: the <c>BLOCK_RECORD</c> in <see cref="DwgDocument.Blocks"/> that holds the entity, or for a
    /// vertex or attribute the entity it belongs to. The stored handle is returned even when the drawing has no such
    /// object. Null when no owner is known.
    /// </summary>
    public ulong? OwnerHandle
    {
        get => LegacyNullLayerSequenceRejected ? null : _explicitOwnerHandle ?? AttributeOwnerHandle ?? SpaceOwnerHandle ?? ResolvedOwnerHandle;
        init => _explicitOwnerHandle = value;
    }

    internal ulong? AttributeOwnerHandle { get => _rare?.AttributeOwnerHandle; set { if (_rare is not null || value is not null) Rare.AttributeOwnerHandle = value; } }

    /// <summary>Whether the entity decoder accepted an explicit null owner from the stored references.</summary>
    internal bool HasVerifiedNullOwner { get; init; }

    /// <summary>The block record resolved for a legacy entity whose stored owner is null.</summary>
    internal ulong? ResolvedOwnerHandle { get => _rare?.ResolvedOwnerHandle; set { if (_rare is not null || value is not null) Rare.ResolvedOwnerHandle = value; } }

    /// <summary>The model or active paper space record of an entity that states its space instead of an owner.</summary>
    internal ulong? SpaceOwnerHandle { get; set; }

    /// <summary>The common references of the record with their kinds. Null when the entity was not decoded from a record,
    /// and after <see cref="DwgDocument.ReleaseSectionBuffers"/>, because only the reader uses them.</summary>
    internal Internal.Parsing.EntityHandles? CommonHandles { get; set; }

    internal ulong[]? OwnedAttributeHandles { get; set; }
    /// <summary>Whether every stored attribute reference and the trailing SEQEND reference were read as non-null handles.</summary>
    internal bool HasCompleteAttributeList { get; set; }
    /// <summary>The source record's offset, when the entity was decoded from the object stream.</summary>
    internal long? StreamOffset { get; init; }

    /// <summary>The STYLE record of a <c>TEXT</c>, <c>MTEXT</c>, <c>ATTRIB</c> or <c>ATTDEF</c>; null when it was not read.</summary>
    internal ulong? TextStyleHandle { get; init; }

    /// <summary>Referenced <c>SEQEND</c> that closes the attributes of an <c>INSERT</c> or <c>MINSERT</c>, or before
    /// R2004 the vertices of a <c>POLYLINE</c>.</summary>
    internal ulong? SeqEndHandle { get => _rare?.SeqEndHandle; init { if (_rare is not null || value is not null) Rare.SeqEndHandle = value; } }

    /// <summary>The ends of the vertex or attribute sequence in a release before R2004, which lists no other member.</summary>
    internal Internal.Parsing.StoredSequence? StoredSequence { get => _rare?.StoredSequence; init { if (_rare is not null || value is not null) Rare.StoredSequence = value; } }

    /// <summary>For a <c>POLYLINE_3D</c> assembled from its owned records: the validated <c>VERTEX_3D</c> handles in
    /// stored order, then the trailing <c>SEQEND</c> handle. Null when the polyline was not assembled.</summary>
    internal ulong[]? Polyline3dChildHandles { get => _rare?.Polyline3dChildHandles; init { if (_rare is not null || value is not null) Rare.Polyline3dChildHandles = value; } }

    /// <summary>Exact referenced VERTEX_2D sequence and SEQEND, with complete stored widths.
    /// Null when geometry is only assembled from record order or widths are unknown.</summary>
    internal ulong[]? Polyline2dChildHandles { get => _rare?.Polyline2dChildHandles; init { if (_rare is not null || value is not null) Rare.Polyline2dChildHandles = value; } }

    /// <summary>Source vertices, faces and any validated terminator used to assemble a mesh or a fallback polyline.</summary>
    internal ulong[]? AssembledChildHandles { get => _rare?.AssembledChildHandles; set { if (_rare is not null || value is not null) Rare.AssembledChildHandles = value; } }

    /// <summary>Referenced <c>BLOCK_RECORD</c> handle when the entity is an <c>INSERT</c>, <c>MINSERT</c> or dimension.</summary>
    public ulong? BlockHeaderHandle
    {
        get => LegacyNullLayerSequenceRejected ? null : _blockHeaderHandle;
        init => _blockHeaderHandle = value;
    }

    private readonly ulong? _blockHeaderHandle;

    /// <summary>Decoded placement when the entity is an <c>INSERT</c> or <c>MINSERT</c>.</summary>
    public DwgInsertData? Insert { get; init; }

    private readonly string? _storedBlockName;

    /// <summary>Block name: the name stored in a <c>BLOCK</c> record, or, for an <c>INSERT</c> or <c>MINSERT</c>,
    /// the name of the block record it references. For an anonymous block it is the numbered name
    /// (<c>*U25</c>) stored in the <c>BLOCK</c> record that the block record owns. Null for other entity types
    /// and when the reference does not resolve.</summary>
    public string? BlockName
    {
        get => _storedBlockName ?? ReferencedBlockName;
        init => _storedBlockName = value;
    }

    internal string? ReferencedBlockName { get; set; }

    /// <summary>The <c>ATTRIB</c> entities of an <c>INSERT</c> or <c>MINSERT</c>, in the order of its attribute
    /// references: <see cref="Attrib"/> holds the tag and <see cref="Text"/> the value. A reference that does not
    /// resolve is left out and reported in <see cref="DwgDocument.Diagnostics"/>. Empty for other entity
    /// types.</summary>
    public IReadOnlyList<DwgEntity> Attributes { get; internal set; } = [];

    /// <summary>Decoded Paper Space viewport portal data when the entity is a <c>VIEWPORT</c>.</summary>
    public DwgViewportData? Viewport { get => _rare?.Viewport; init { if (_rare is not null || value is not null) Rare.Viewport = value; } }

    /// <summary>Decoded attribute metadata when the entity is an <c>ATTRIB</c> or <c>ATTDEF</c>.</summary>
    public DwgAttribData? Attrib { get; init; }

    /// <summary>Stored control points and knots, or fit points, when the entity is a <c>SPLINE</c>.</summary>
    public DwgSplineData? Spline { get => _rare?.Spline; init { if (_rare is not null || value is not null) Rare.Spline = value; } }

    /// <summary>Decoded dimension data when the entity is a <c>DIMENSION_*</c> or <c>ARC_DIMENSION</c>.</summary>
    public DwgDimensionData? Dimension { get => _rare?.Dimension; init { if (_rare is not null || value is not null) Rare.Dimension = value; } }

    /// <summary>Decoded boundary paths and fill metadata when the entity is a <c>HATCH</c>.</summary>
    public DwgHatchData? Hatch { get => _rare?.Hatch; init { if (_rare is not null || value is not null) Rare.Hatch = value; } }

    /// <summary>Decoded path, annotation reference and style when the entity is a <c>LEADER</c>.</summary>
    public DwgLeaderData? Leader { get => _rare?.Leader; init { if (_rare is not null || value is not null) Rare.Leader = value; } }

    /// <summary>Decoded leader lines, content and style values when the entity is a <c>MULTILEADER</c>.</summary>
    public DwgMultiLeaderData? MultiLeader { get => _rare?.MultiLeader; init { if (_rare is not null || value is not null) Rare.MultiLeader = value; } }

    /// <summary>DXF 62 colour index from the common preamble: the low 9 bits of the stored colour value,
    /// so 0 is BYBLOCK, 1 to 255 are indexed colours and 256 is BYLAYER.</summary>
    public int ColorIndex { get; init; }

    /// <summary>Optional 24-bit true colour (<c>0x00RRGGBB</c>) from the common preamble when stored.</summary>
    public uint? TrueColorRgb { get; init; }

    /// <summary>Raw common entity transparency word, including its flags. Null when absent; zero is a stored value.</summary>
    public uint? Transparency { get => _rare?.Transparency; init { if (_rare is not null || value is not null) Rare.Transparency = value; } }

    /// <summary>Handle of the referenced colour-book DBCOLOR object when present. Its RGB value is not decoded here.</summary>
    public ulong? ColorBookHandle { get => _rare?.ColorBookHandle; init { if (_rare is not null || value is not null) Rare.ColorBookHandle = value; } }

    /// <summary>Where the entity takes its linetype from; null when the entity was not read from a drawing.</summary>
    public DwgLinetypeSource? LinetypeSource { get; internal set; }

    /// <summary>
    /// The assigned linetype from <see cref="DwgDocument.Linetypes"/>. This is the <c>ByLayer</c> or <c>ByBlock</c>
    /// linetype when the entity inherits it; see <see cref="EffectiveLinetype"/>. Null when it cannot be resolved.
    /// </summary>
    public DwgLinetypeInfo? Linetype { get; internal set; }

    /// <summary>
    /// The linetype after resolving <c>ByLayer</c> to the linetype of <see cref="Layer"/>; null when that cannot be
    /// resolved. <c>ByBlock</c> is kept, because the linetype then depends on the block reference.
    /// </summary>
    public DwgLinetypeInfo? EffectiveLinetype { get; internal set; }

    /// <summary>DXF 48 linetype scale from the common preamble.</summary>
    public double LineTypeScale { get; init; }

    /// <summary>Decoded DXF group 370 lineweight in hundredths of a millimetre,
    /// or -1 (BYLAYER), -2 (BYBLOCK), -3 (DEFAULT). Null means unavailable or unrecognized.</summary>
    public short? LineWeight { get; init; }

    /// <summary>Resolved handle of the entity's <c>LAYER</c> table record, when decoded.</summary>
    public ulong? LayerHandle { get; init; }

    /// <summary>The entity's layer from <see cref="DwgDocument.Layers"/>; null when <see cref="LayerHandle"/> does not lead
    /// to a decoded layer or layers were not read.</summary>
    public DwgLayerInfo? Layer { get; init; }

    /// <summary>Name of the entity's layer, resolved from <see cref="DwgDocument.Layers"/> when decoded.</summary>
    public string? LayerName { get; init; }

    /// <summary>
    /// True when the layer of a legacy (R13/R14) primitive or single-line text (TEXT, ATTRIB, ATTDEF) is unknown: its
    /// layer reference was not read, because its stored size did not match its body, or was not reached, or its code is
    /// unassigned. This includes POLYLINE_2D when its common references are unverified.
    /// For a legacy SOLID or TRACE the common references must also be read completely, because a truncated
    /// body can consume part of the handle stream and shift them. A null <see cref="LayerHandle"/> then means the layer
    /// is unknown, not the default layer 0, so DXF writers do not place such an entity on a layer. A stored null
    /// reference is not unread.
    /// </summary>
    public bool LayerUnread
    {
        get => _layerUnread || LegacyNullLayerSequenceRejected;
        init => _layerUnread = value;
    }

    private readonly bool _layerUnread;

    // Set by the final sequence linker if a locally plausible null-layer insert loses a conflicting claim.
    internal bool LegacyNullLayerSequenceRejected { get; set; }

    /// <summary>ACI colour index inherited from the entity's layer, when <see cref="LayerHandle"/> resolved.</summary>
    public int? LayerColorIndex { get; init; }

    /// <summary>24-bit true colour inherited from the entity's layer, when configured on that layer.</summary>
    public uint? LayerTrueColorRgb { get; init; }

    /// <summary>Effective ACI colour index: resolves BYLAYER (256) to <see cref="LayerColorIndex"/> when known.</summary>
    public int EffectiveColorIndex => ColorIndex == 256 && LayerColorIndex is int layerIdx ? layerIdx : ColorIndex;

    /// <summary>Effective 24-bit true colour: uses entity true colour, else resolves BYLAYER (256) to <see cref="LayerTrueColorRgb"/>.</summary>
    public uint? EffectiveTrueColorRgb => TrueColorRgb ?? (ColorIndex == 256 ? LayerTrueColorRgb : null);

    /// <summary>Stored text of <see cref="DwgEntityKind.Text"/>, <see cref="DwgEntityKind.MText"/>,
    /// <see cref="DwgEntityKind.Attrib"/>, <see cref="DwgEntityKind.AttDef"/> (the default value),
    /// <see cref="DwgEntityKind.Dimension"/> (the override) and <see cref="DwgEntityKind.MultiLeader"/> (its text
    /// content) entities, with any formatting codes.</summary>
    public string? Text { get; init; }

    /// <summary>Human-readable text for <see cref="DwgEntityKind.Text"/>, <see cref="DwgEntityKind.MText"/>,
    /// <see cref="DwgEntityKind.Attrib"/>, <see cref="DwgEntityKind.AttDef"/>, <see cref="DwgEntityKind.Dimension"/>
    /// and <see cref="DwgEntityKind.MultiLeader"/> with MTEXT formatting and CAD Unicode/special escapes decoded.</summary>
    public string? PlainText => Text is null ? null : Kind switch
    {
        DwgEntityKind.MText or DwgEntityKind.Dimension or DwgEntityKind.MultiLeader => StripMTextFormatting(Text),
        _ when Attrib is { HasMTextValue: true } => StripMTextFormatting(Text),
        _ => DecodeCadEscapes(Text),
    };

    /// <summary>One-line description: type, handle and decoded geometry.</summary>
    public override string ToString() =>
        Kind switch
        {
            DwgEntityKind.Line when Geometry is { Length: 6 } g =>
                string.Create(CultureInfo.InvariantCulture, $"LINE {Handle:X}: ({g[0]:F3},{g[1]:F3},{g[2]:F3}) → ({g[3]:F3},{g[4]:F3},{g[5]:F3})"),
            DwgEntityKind.Circle when Geometry is { Length: 4 } g =>
                string.Create(CultureInfo.InvariantCulture, $"CIRCLE {Handle:X}: c=({g[0]:F3},{g[1]:F3},{g[2]:F3}) r={g[3]:F3}"),
            DwgEntityKind.Arc when Geometry is { Length: 6 } g =>
                string.Create(CultureInfo.InvariantCulture, $"ARC {Handle:X}: c=({g[0]:F3},{g[1]:F3},{g[2]:F3}) r={g[3]:F3} [{g[4]:F3}..{g[5]:F3} rad]"),
            DwgEntityKind.Point when Geometry is { Length: 3 } g =>
                string.Create(CultureInfo.InvariantCulture, $"POINT {Handle:X}: ({g[0]:F3},{g[1]:F3},{g[2]:F3})"),
            DwgEntityKind.Polyline when Geometry is { Length: >= 2 } g =>
                string.Create(CultureInfo.InvariantCulture, $"LWPOLYLINE {Handle:X}: {(g.Length - 2) / 3} vertices{(g[0] != 0 ? " (closed)" : "")}"),
            DwgEntityKind.Ellipse when Geometry is { Length: 12 } g =>
                string.Create(CultureInfo.InvariantCulture, $"ELLIPSE {Handle:X}: c=({g[0]:F3},{g[1]:F3},{g[2]:F3}) major=({g[3]:F3},{g[4]:F3},{g[5]:F3}) ratio={g[6]:F3}"),
            DwgEntityKind.Solid when Geometry is { Length: 12 } g =>
                string.Create(CultureInfo.InvariantCulture, $"{TypeName} {Handle:X}: ({g[0]:F3},{g[1]:F3},{g[2]:F3}) .. ({g[9]:F3},{g[10]:F3},{g[11]:F3})"),
            DwgEntityKind.Face3d when Geometry is { Length: 12 } g =>
                string.Create(CultureInfo.InvariantCulture, $"3DFACE {Handle:X}: ({g[0]:F3},{g[1]:F3},{g[2]:F3}) .. ({g[9]:F3},{g[10]:F3},{g[11]:F3})"),
            DwgEntityKind.Ray or DwgEntityKind.XLine when Geometry is { Length: 6 } g =>
                string.Create(CultureInfo.InvariantCulture, $"{TypeName} {Handle:X}: p=({g[0]:F3},{g[1]:F3},{g[2]:F3}) d=({g[3]:F3},{g[4]:F3},{g[5]:F3})"),
            DwgEntityKind.Text or DwgEntityKind.MText or DwgEntityKind.Attrib or DwgEntityKind.AttDef when Geometry is { Length: >= 4 } g =>
                string.Create(CultureInfo.InvariantCulture, $"{TypeName} {Handle:X}: ({g[0]:F3},{g[1]:F3},{g[2]:F3}) h={g[3]:F3} \"{SingleLine(PlainText)}\""),
            DwgEntityKind.Dimension when Dimension is { } dim =>
                string.Create(CultureInfo.InvariantCulture, $"{TypeName} {Handle:X}: m={dim.ActualMeasurement:F3} \"{SingleLine(PlainText)}\""),
            DwgEntityKind.Leader when Geometry is { Length: >= 4 } g =>
                string.Create(CultureInfo.InvariantCulture, $"LEADER {Handle:X}: {(g.Length - 1) / 3} vertices"),
            DwgEntityKind.PolyfaceMesh when PolyfaceMesh is { } mesh =>
                string.Create(CultureInfo.InvariantCulture, $"{TypeName} {Handle:X}: {mesh.Vertices.Count} vertices, {mesh.Faces.Count} faces"),
            DwgEntityKind.PolygonMesh when PolygonMesh is { } mesh =>
                string.Create(CultureInfo.InvariantCulture, $"{TypeName} {Handle:X}: {mesh.MVertexCount} x {mesh.NVertexCount}, {mesh.Vertices.Count} vertices"),
            DwgEntityKind.MultiLeader when MultiLeader is { } leader =>
                string.Create(CultureInfo.InvariantCulture, $"{TypeName} {Handle:X}: {leader.Roots.Sum(root => root.Lines.Count)} leader lines{(Text is null ? "" : $" \"{SingleLine(PlainText)}\"")}"),
            DwgEntityKind.Hatch when Hatch is { } hatch =>
                string.Create(CultureInfo.InvariantCulture, $"HATCH {Handle:X}: {(hatch.IsGradient ? "GRADIENT" : hatch.IsSolidFill ? "SOLID" : hatch.PatternName)} ({hatch.Loops.Count} loops)"),
            _ => $"{TypeName} {Handle:X}",
        };

    // The summary is one line, so stored breaks and tabs are shown as escapes.
    private static string? SingleLine(string? text)
    {
        if (text is null || !text.Any(char.IsControl))
        {
            return text;
        }

        var sb = new System.Text.StringBuilder(text.Length + 8);
        foreach (char c in text)
        {
            switch (c)
            {
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(char.IsControl(c) ? ' ' : c); break;
            }
        }

        return sb.ToString();
    }

    private static string DecodeCadEscapes(string raw)
    {
        if (raw.IndexOf("\\U+", StringComparison.OrdinalIgnoreCase) < 0 && raw.IndexOf("%%", StringComparison.Ordinal) < 0)
        {
            return raw;
        }

        var sb = new System.Text.StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (TryReadUnicodeEscape(raw, i, out char ch, out int nextIdx))
            {
                sb.Append(ch);
                i = nextIdx;
                continue;
            }

            if (raw[i] == '%' && i + 2 < raw.Length && raw[i + 1] == '%' && TryReadPercentEscape(raw[i + 2], out char? sym))
            {
                if (sym is { } s)
                {
                    sb.Append(s);
                }

                i += 2;
                continue;
            }

            sb.Append(raw[i]);
        }

        return sb.ToString();
    }

    private static bool TryReadUnicodeEscape(string s, int index, out char decoded, out int lastConsumedIndex)
    {
        // AutoCAD represents UTF-16 code units as \U+XXXX (hex).
        if (index + 6 < s.Length
            && s[index] == '\\'
            && s[index + 1] is 'U' or 'u'
            && s[index + 2] == '+'
            && ushort.TryParse(s.AsSpan(index + 3, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
        {
            decoded = (char)code;
            lastConsumedIndex = index + 6;
            return true;
        }

        decoded = default;
        lastConsumedIndex = index;
        return false;
    }

    private static bool TryReadPercentEscape(char code, out char? symbol)
    {
        switch (char.ToLowerInvariant(code))
        {
            case 'd': symbol = '\u00B0'; return true; // degree °
            case 'p': symbol = '\u00B1'; return true; // plus-minus ±
            case 'c': symbol = '\u2300'; return true; // diameter ⌀
            case '%': symbol = '%'; return true;
            case 'u':
            case 'o': symbol = null; return true;     // toggle underline / overline
            default: symbol = null; return false;
        }
    }

    private const string ParagraphNumber = @"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?";
    private const string ParagraphTabStop = "[crD]?" + ParagraphNumber;
    private const string ParagraphProperty =
        @"(?:[abilr|](?:\*|" + ParagraphNumber + ")" +
        "|q[lrcdj*]" +
        @"|s(?:\*|[eam]" + ParagraphNumber + ")" +
        "|t(?:[z*]|" + ParagraphTabStop + "(?:," + ParagraphTabStop + ")*)?)";

    // Some writers place the scaling flag between properties or omit the comma between adjacent properties.
    private static readonly Regex MTextParagraphProperties = new(
        @"\Ax*" + ParagraphProperty + "(?:,?x*" + ParagraphProperty + @")*x*\z",
        RegexOptions.NonBacktracking);

    private static string StripMTextFormatting(string raw)
    {
        if (raw.IndexOf('\\') < 0 && raw.IndexOf('{') < 0 && raw.IndexOf('}') < 0 && raw.IndexOf('^') < 0
            && raw.IndexOf("%%", StringComparison.Ordinal) < 0)
        {
            return raw;
        }

        var sb = new System.Text.StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c is '{' or '}')
            {
                continue;
            }

            if (c == '%' && i + 2 < raw.Length && raw[i + 1] == '%' && TryReadPercentEscape(raw[i + 2], out char? sym))
            {
                if (sym is { } s)
                {
                    sb.Append(s);
                }

                i += 2;
                continue;
            }

            // Control characters are stored as a caret pair, and a literal caret as caret-space.
            if (c == '^' && i + 1 < raw.Length && raw[i + 1] is 'I' or 'J' or 'M' or ' ')
            {
                switch (raw[++i])
                {
                    case 'I': sb.Append('\t'); break;
                    case 'J': sb.Append('\n'); break;
                    case ' ': sb.Append('^'); break;
                }

                continue;
            }

            if (c != '\\' || i + 1 >= raw.Length)
            {
                sb.Append(c);
                continue;
            }

            if (TryReadUnicodeEscape(raw, i, out char unicode, out int lastIdx))
            {
                sb.Append(unicode);
                i = lastIdx;
                continue;
            }

            char next = raw[i + 1];
            switch (next)
            {
                case 'P':
                case 'N': // column break
                case 'X': // dimension line separator
                    sb.Append('\n');
                    i++;
                    break;
                case 'M' when i + 2 < raw.Length && raw[i + 2] == '+':
                    // A multibyte character escape, not a command ending in ';'. It is left as stored.
                    sb.Append("\\M");
                    i++;
                    break;
                case 'p':
                {
                    // Paragraph properties (indentation, alignment, tabs) end at ';'.
                    // A missing terminator must not consume the next formatting command or group.
                    var arguments = raw.AsSpan(i + 2);
                    int end = arguments.IndexOfAny(";\\{}\r\n".AsSpan());
                    if (end > 0 && arguments[end] == ';' && MTextParagraphProperties.IsMatch(arguments[..end]))
                    {
                        i += end + 2;
                    }
                    else
                    {
                        sb.Append("\\p");
                        i++;
                    }

                    break;
                }
                case '~':
                    sb.Append(' ');
                    i++;
                    break;
                case '\\':
                case '{':
                case '}':
                    sb.Append(next);
                    i++;
                    break;
                case 'L':
                case 'l':
                case 'O':
                case 'o':
                case 'K':
                case 'k':
                    i++;
                    break;
                case 'S':
                case 's':
                    i = AppendMTextStack(raw, i + 2, sb) - 1;
                    break;
                default:
                {
                    int semi = raw.IndexOf(';', i + 2);
                    if (semi > i + 1 && semi - i <= 128)
                    {
                        i = semi;
                    }
                    else
                    {
                        i++;
                    }

                    break;
                }
            }
        }

        return sb.ToString();
    }

    private static int AppendMTextStack(string raw, int start, System.Text.StringBuilder output)
    {
        int initialLength = output.Length;
        bool hasSeparator = false;
        for (int i = start; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == ';' && i > start)
            {
                return i + 1;
            }

            if (c == '\\' && i + 1 < raw.Length && raw[i + 1] is ';' or '#' or '/' or '^' or '\\')
            {
                output.Append(raw[++i]);
            }
            else if (c is '\\' or '\r' or '\n')
            {
                break;
            }
            else if (!hasSeparator && c is '/' or '#' or '^')
            {
                // Both fraction layouts share the same plain-text representation.
                output.Append('/');
                hasSeparator = true;

                // The space of a "^ " pair belongs to the caret, not to the lower text.
                if (c == '^' && i + 1 < raw.Length && raw[i + 1] == ' ')
                {
                    i++;
                }
            }
            else
            {
                // Braces within a terminated stack are literal text.
                output.Append(c);
            }
        }

        // No terminator: let the ordinary parser handle the remainder of the label.
        output.Length = initialLength;
        return start;
    }
}

/// <summary>Raw paragraph layout settings of an MTEXT entity, independent of preview rendering.</summary>
/// <param name="DrawingDirection">Stored direction code (for example 1: left to right; 3: top to bottom; 5: by style).</param>
/// <param name="LineSpacingStyle">Stored line spacing mode (1: at least; 2: exact).</param>
/// <param name="LineSpacingFactor">Multiplier of the default line spacing, not a distance in drawing units.</param>
public readonly record struct DwgMTextLayout(uint DrawingDirection, uint LineSpacingStyle, double LineSpacingFactor);

/// <summary>Raw MTEXT background settings, separate from text color and geometry.</summary>
/// <param name="Flags">Stored flags: bit 1 fill, bit 2 drawing window color, bit 16 text frame.</param>
/// <param name="Scale">Stored fill box scale; not finite when the record stores no scale.</param>
/// <param name="Color">Stored background color, including color method and raw additional byte; null when the
/// record stores no color, which is the case for a drawing-window mode without its optional fields.</param>
/// <param name="ColorName">Optional stored color name.</param>
/// <param name="ColorBook">Optional stored color book name.</param>
/// <param name="Transparency">Raw stored background transparency; null when the record stores none.</param>
public sealed record DwgMTextBackground(uint Flags, double Scale, DwgStoredColor? Color,
    string? ColorName, string? ColorBook, uint? Transparency);

internal sealed record DwgTextPlacement(DwgPoint3D Insert, DwgPoint3D? Alignment, double Thickness, int GenerationFlags);

internal sealed record DwgLwPolylineAppearance(double ConstantWidth, double Thickness, DwgPoint2D[]? VertexWidths, bool LinetypeGeneration = false, int[]? VertexIds = null);
