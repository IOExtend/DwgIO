using System.Globalization;
using System.Numerics;
using System.Reflection;
using DwgIO.Model;
using IOScene;
using RgbaColor = IOScene.RgbaColor;
using Vector3d = IOScene.Vector3d;

namespace DwgIO.Scene;

/// <summary>Converts an AutoCAD drawing, or a <see cref="DwgDocument"/> read by DwgIO, into a <see cref="SceneDocument"/>.</summary>
/// <remarks>
/// Expands <c>INSERT</c> / <c>MINSERT</c> blocks, resolves sibling external references (<c>XREF</c>s), converts
/// Paper Space sheets and floating <c>VIEWPORT</c>s, and maps Model Space and Paper Space text annotations.
/// </remarks>
public static class DwgSceneReader
{
    private static readonly string Producer = "DwgIO.Scene "
        + typeof(DwgSceneReader).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private const int CircleSegments = 64;
    private const double ArcRadiansPerSegment = 5.0 * Math.PI / 180.0;
    private const int MinArcSegments = 8;
    private const int MaxInsertDepth = 16;
    private const double HatchFillOffset = 0.0005;

    /// <summary>Reads the drawing at <paramref name="path"/> with <see cref="DwgDocument.Open(string, DwgReaderOptions?)"/> and converts it.</summary>
    public static DwgSceneResult Read(string path, DwgSceneOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var resolved = options ?? new DwgSceneOptions();
        string key = resolved.ModelKey is { Length: > 0 } explicitKey ? explicitKey : Path.GetFileName(path);
        if (resolved.ModelKey is { Length: 0 })
        {
            throw new ArgumentException("DwgSceneOptions.ModelKey must not be empty; leave it null to use the file name.", nameof(options));
        }

        var readerOptions = new DwgReaderOptions
        {
            ReleaseSectionBuffers = true,
            Progress = resolved.ReadProgress,
        };
        var document = DwgDocument.Open(path, readerOptions);
        return Convert(document, key, document.SourcePath, resolved);
    }

    /// <summary>Reads a drawing from <paramref name="stream"/> without closing it and converts it.</summary>
    public static DwgSceneResult Read(Stream stream, string? documentName = null, DwgSceneOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var resolved = options ?? new DwgSceneOptions();
        string? key = resolved.ModelKey ?? documentName;
        if (string.IsNullOrEmpty(key))
        {
            throw new ArgumentException("DwgSceneOptions.ModelKey or documentName must not be empty when reading a stream.", nameof(options));
        }

        var readerOptions = new DwgReaderOptions
        {
            ReleaseSectionBuffers = true,
            Progress = resolved.ReadProgress,
        };
        return Convert(DwgDocument.Open(stream, documentName ?? key, readerOptions), key, null, resolved);
    }

    /// <summary>Converts an already opened <see cref="DwgDocument"/> into a <see cref="DwgSceneResult"/>.</summary>
    public static DwgSceneResult Read(DwgDocument document, DwgSceneOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(options.ModelKey))
        {
            throw new ArgumentException("DwgSceneOptions.ModelKey must not be empty; a document converted from memory has no file name.", nameof(options));
        }

        return Convert(document, options.ModelKey, document.SourcePath, options);
    }

    /// <summary>Tells whether <see cref="DwgSceneOptions.LengthUnit"/> accepts <paramref name="unit"/>.</summary>
    public static bool IsSupportedUnit(string unit) => unit is "mm" or "cm" or "m" or "ft" or "in";

    private static DwgSceneResult Convert(DwgDocument document, string key, string? path, DwgSceneOptions options)
    {
        (string effectiveUnit, bool unitAssumed) = ResolveLengthUnit(document, options);
        double metresPerUnit = MetresPerUnit(effectiveUnit);

        var ctx = new ConversionContext(document, key, path, options, effectiveUnit, metresPerUnit);
        ctx.Build();

        return new DwgSceneResult
        {
            Document = ctx.Scene,
            Diagnostics = ctx.Diagnostics,
            ElementCount = ctx.ElementCount,
            ElementsWithGeometry = ctx.ElementsWithGeometry,
            EntitiesWithoutGeometry = ctx.EntitiesWithoutGeometry,
            LengthUnit = effectiveUnit,
            MetresPerUnit = metresPerUnit,
            UnitAssumed = unitAssumed,
            Annotations = ctx.Annotations,
            Sheets = ctx.Sheets,
            InitialSheetKey = ctx.InitialSheetKey,
        };
    }

    private static (string Unit, bool Assumed) ResolveLengthUnit(DwgDocument document, DwgSceneOptions options)
    {
        if (options.UseDrawingUnits && document.HeaderVariables is { } header && header.TryGetSceneUnit(out string headerUnit))
        {
            return (headerUnit, false);
        }

        return (options.LengthUnit, true);
    }

    private static double MetresPerUnit(string unit) => unit switch
    {
        "mm" => 0.001,
        "cm" => 0.01,
        "m" => 1.0,
        "ft" => 0.3048,
        "in" => 0.0254,
        _ => throw new ArgumentException($"DwgSceneOptions.LengthUnit '{unit}' is not supported; use mm, cm, m, ft or in.", nameof(unit)),
    };

    private sealed class ConversionContext
    {
        private readonly DwgDocument _rootDoc;
        private readonly string? _rootPath;
        private readonly DwgSceneOptions _options;
        private readonly double _rootScale;
        // Keys are paths as GetXrefKey chooses them: case aliases of one file share a key, while drawings
        // whose names differ only by case on a case-sensitive volume stay separate.
        private readonly Dictionary<string, DwgDocument> _xrefCache = new(StringComparer.Ordinal);
        private readonly HashSet<string> _activeXrefPaths = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _xrefKeys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XrefSpellingGroup> _xrefSpellings = new(StringComparer.OrdinalIgnoreCase);
        // Pairs of indices into the vertices of the scene geometry; without indices the vertices themselves are the pairs.
        private readonly List<(Vector3d[] Vertices, IReadOnlyList<int> Indices, RgbaColor? Color, string? Layer, ViewportLayer? Layers)> _modelSegments = [];
        private readonly List<(Vector3d Origin, Vector3d Direction, bool IsRay, RgbaColor? Color, string? Layer, ViewportLayer? Layers)> _constructionLines = [];
        // SweepEnd is set for a swept POINT: its mark is drawn only where the swept segment does not show on the sheet.
        private readonly List<(Vector3d Position, RgbaColor? Color, string? Layer, ViewportLayer? Layers, Vector3d? SweepEnd)> _modelPoints = [];
        private readonly List<(SceneGeometry Geometry, RgbaColor? Color, string? Layer, ViewportLayer? Layers, Vector3d PlaneNormal, bool IsHatch)> _modelPlanarFills = [];
        private readonly List<(DwgSceneAnnotation Annotation, Vector3d Baseline, ViewportLayer? Layers)> _modelAnnotations = [];

        private sealed record ViewportLayer(ulong Handle, ViewportLayer? Parent);

        public SceneDocument Scene { get; }
        public List<SceneDiagnostic> Diagnostics { get; } = [];
        public SortedDictionary<string, int> WithoutGeometry { get; } = new(StringComparer.Ordinal);
        // Explicit rejections already have their own diagnostics; count them once without adding a generic warning.
        public int EntitiesWithoutGeometry => WithoutGeometry.Values.Sum() + _nonFiniteCount
            + _invalidCircularExtrusionCount + _invalidSolidExtrusionCount
            + _invalidPolylineExtrusionCount + _invalidHatchExtrusionCount + _invalidLinePointExtrusionCount;
        public List<DwgSceneAnnotation> Annotations { get; } = [];
        public List<DwgSceneSheet> Sheets { get; } = [];
        public string? InitialSheetKey { get; private set; }
        public int ElementCount { get; private set; }
        public int ElementsWithGeometry { get; private set; }
        private readonly Dictionary<DwgDocument, Dictionary<ulong, DwgLayerInfo>> _layersByDocument = [];
        private bool _trackViewportLayers;
        private int _geometryId;
        private int _nonFiniteCount;
        private int _invalidCircularExtrusionCount;
        private int _invalidLinePointExtrusionCount;
        private int _invalidSolidExtrusionCount;
        private int _invalidPolylineExtrusionCount;
        private int _invalidHatchExtrusionCount;
        private int _linePointOutlineCount;

        public ConversionContext(DwgDocument doc, string key, string? path, DwgSceneOptions options, string effectiveUnit, double metresPerUnit)
        {
            _rootDoc = doc;
            _rootPath = path;
            _options = options;
            _rootScale = metresPerUnit;
            Scene = new SceneDocument { Title = key };
            Scene.Models.Add(new SceneModel
            {
                Id = 1,
                Key = key,
                Name = key,
                Path = path,
                SourceFormat = "dwg",
                Producer = Producer,
                SourceLengthUnit = effectiveUnit,
                Application = doc.AppInfo is { Name.Length: > 0 } appInfo ? appInfo.Name : null,
                CreatedAt = doc.SummaryInfo?.CreatedUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            });

            foreach (string message in doc.Diagnostics)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "document", $"{key}: {message}"));
            }
        }

        public void Build()
        {
            if (_rootDoc.Blocks.Count == 0 && _rootDoc.Layouts.Count == 0)
            {
                var ids = new List<long>();
                // Even unfiltered exports need the decoded INSERT owner to resolve attached attribute colors.
                var entitiesByHandle = IndexAttributeOwners(_rootDoc);
                foreach (var entity in _rootDoc.Entities)
                {
                    var owner = entitiesByHandle is null ? null : FindOwningInsert(entity, entitiesByHandle);
                    if (IsLegacyUnresolvedLayer(_rootDoc, entity)
                        || (owner is not null && IsLegacyUnresolvedLayer(_rootDoc, owner)))
                    {
                        continue;
                    }

                    if ((!_options.IncludePaperSpace && !(owner ?? entity).IsModelSpace)
                        || (_options.HideInvisibleEntities && (entity.IsInvisible || owner?.IsInvisible == true)))
                    {
                        continue;
                    }

                    var ownerLayer = owner is null ? null : GlobalLayer(_rootDoc, owner, null);
                    if (ownerLayer?.IsFrozen == true || GlobalLayer(_rootDoc, entity, ownerLayer)?.IsVisible == false)
                    {
                        continue;
                    }

                    var (aci, rgb) = owner is null ? (256, (uint?)null) : ResolveColor(owner, 256, null, null);
                    var layer = owner is null ? ((int Aci, uint? Rgb)?)null : LayerColor(owner, null);
                    EmitEntity(_rootDoc, entity, Affine3d.Identity, _rootScale, aci, rgb, ResolveOpacity(owner),
                        sheetKey: null, recordForViewports: false, ids, insertionLayer: layer);
                }
            }
            else
            {
                BuildStructured();
            }

            if (WithoutGeometry.Count > 0)
            {
                string kinds = string.Join(", ", WithoutGeometry.Select(kvp => $"{kvp.Key} {kvp.Value}"));
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Info, "entities-without-geometry",
                    $"{WithoutGeometry.Values.Sum()} entities have no geometry the scene places yet ({kinds})."));
            }

            if (_nonFiniteCount > 0)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "non-finite-geometry",
                    $"{_nonFiniteCount} entities had non-finite coordinates and are placed without geometry."));
            }

            if (_invalidLinePointExtrusionCount > 0)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "invalid-line-point-extrusion",
                    $"{_invalidLinePointExtrusionCount} LINE or POINT entities had invalid thickness extrusion normals and are placed without geometry."));
            }

            if (_linePointOutlineCount > 0)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "line-point-sweep-outline",
                    $"{_linePointOutlineCount} LINE entities had thickness sweeps that could not keep a consistent winding after placement and are drawn as outlines."));
            }

            if (_invalidCircularExtrusionCount > 0)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "invalid-circular-extrusion",
                    $"{_invalidCircularExtrusionCount} ARC or CIRCLE entities had invalid extrusion normals and are placed without geometry."));
            }
            if (_invalidSolidExtrusionCount > 0)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "invalid-solid-extrusion",
                    $"{_invalidSolidExtrusionCount} SOLID or TRACE entities had invalid extrusion normals and are placed without geometry."));
            }
            if (_invalidPolylineExtrusionCount > 0)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "invalid-polyline-extrusion",
                    $"{_invalidPolylineExtrusionCount} 2D polyline entities had invalid extrusion normals and are placed without geometry."));
            }
            if (_invalidHatchExtrusionCount > 0)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "invalid-hatch-extrusion",
                    $"{_invalidHatchExtrusionCount} HATCH entities had invalid extrusion normals and are placed without geometry."));
            }
        }

        private void BuildStructured()
        {
            var docIndex = IndexDocument(_rootDoc);
            bool hasPaperLayouts = _options.IncludePaperSpace && docIndex.PaperLayouts.Count > 0;
            bool needModelForViewports = hasPaperLayouts && docIndex.PaperLayouts.Any(l => l.Viewports.Count > 0);
            _trackViewportLayers = needModelForViewports && docIndex.PaperLayouts.Any(l => l.Viewports.Any(v => v.FrozenLayerHandles.Count > 0));

            var modelElementIds = new List<long>();
            if (docIndex.ModelBlockHandle is ulong modelHandle)
            {
                FlattenBlock(docIndex, modelHandle, Affine3d.Identity, _rootScale, 256, null, byte.MaxValue,
                    sheetKey: hasPaperLayouts ? "model" : null,
                    recordForViewports: needModelForViewports,
                    depth: 0,
                    visitedBlocks: [],
                    elementIds: modelElementIds);
            }
            else if (_rootDoc.Version.Year < 2000)
            {
                // A missing model block does not erase entities stored directly in model space.
                FlattenLegacySpace(DwgSpace.Model, modelElementIds);
            }

            if (_rootDoc.Version.Year < 2000 && _options.IncludePaperSpace && !_options.HideInvisibleLayers)
            {
                // Retain unassigned geometry as stored, without guessing a space or expanding a block.
                var unassignedIds = new List<long>();
                foreach (var entity in _rootDoc.Entities)
                {
                    var owner = FindOwningInsert(entity, docIndex.EntitiesByHandle);
                    if ((owner ?? entity) is { Space: DwgSpace.Unknown, OwnerHandle: null }
                        && (!_options.HideInvisibleEntities || (!entity.IsInvisible && owner?.IsInvisible != true)))
                        EmitEntity(_rootDoc, entity, Affine3d.Identity, _rootScale, 256, null, ResolveOpacity(owner),
                            sheetKey: null, recordForViewports: false, unassignedIds);
                }
            }

            if (_options.IncludePaperSpace && _rootDoc.Version.Year < 2000 && _rootDoc.Layouts.Count == 0)
            {
                // These releases have no named layouts. Keep their paper geometry in the unsheeted scene.
                FlattenLegacySpace(DwgSpace.Paper, []);
            }

            if (_options.IncludePaperSpace && docIndex.PaperLayouts.Count > 0)
            {
                var paperSheets = new List<DwgSceneSheet>();
                foreach (var layout in docIndex.PaperLayouts)
                {
                    var sheetElementIds = new List<long>();
                    string sheetKey = $"sheet:{layout.Layout.Handle:X}";
                    string sheetName = layout.Layout.Name;

                    FlattenBlock(docIndex, layout.BlockHandle, Affine3d.Identity, _rootScale, 256, null, byte.MaxValue,
                        sheetKey: sheetKey,
                        recordForViewports: false,
                        depth: 0,
                        visitedBlocks: [],
                        elementIds: sheetElementIds);

                    int annotationsBeforeViewports = Annotations.Count;
                    bool hasSupportedClip = false;
                    foreach (var vp in layout.Viewports)
                    {
                        ViewportClip? clip = null;
                        if (vp.HasNonRectangularClip)
                        {
                            if (vp.ClipBoundaryHandle is ulong handle
                                && docIndex.EntitiesByBlock.TryGetValue(layout.BlockHandle, out var sheetEntities)
                                && sheetEntities.Find(e => e.Handle == handle) is { } boundary)
                                clip = ViewportClip.Create(vp, boundary, _rootScale);

                            if (clip is null)
                                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "unsupported-viewport-clip",
                                    $"A viewport on '{sheetName}' has an unsupported clipping boundary; used its rectangle."));
                            else
                                hasSupportedClip = true;
                        }
                        EmitViewportContent(vp, sheetKey, sheetElementIds, clip);
                    }

                    bool hasElements = sheetElementIds.Count > 0;
                    // Projected labels are sheet content even when there are no geometry instances.
                    bool hasProjectedAnnotations = Annotations.Count > annotationsBeforeViewports;
                    if (hasElements || hasProjectedAnnotations || hasSupportedClip || layout.Viewports.Any(vp => vp.FrozenLayerHandles.Count > 0))
                    {
                        var bounds = hasElements ? ComputeElementBounds(sheetElementIds) : null;
                        // A sheet element can exist without contributing any geometry to its bounds.
                        if (bounds is null && (!hasElements || hasProjectedAnnotations))
                            bounds = ComputeViewportBounds(layout.Viewports);
                        paperSheets.Add(new DwgSceneSheet(sheetKey, sheetName, IsModelSpace: false, bounds, sheetElementIds));
                    }
                }

                if (paperSheets.Count > 0)
                {
                    Sheets.AddRange(paperSheets);
                    InitialSheetKey = paperSheets[0].Key;
                    if (modelElementIds.Count > 0)
                    {
                        var modelBounds = ComputeElementBounds(modelElementIds);
                        Sheets.Add(new DwgSceneSheet("model", "Model", IsModelSpace: true, modelBounds, modelElementIds));
                    }
                }
            }

            ClearUnresolvedModelAnnotationKeys();

            void FlattenLegacySpace(DwgSpace space, List<long> elementIds)
            {
                var entities = _rootDoc.Entities.Where(e => (FindOwningInsert(e, docIndex.EntitiesByHandle) ?? e).Space == space);
                FlattenBlock(docIndex, null, Affine3d.Identity, _rootScale, 256, null, byte.MaxValue,
                    sheetKey: null, recordForViewports: false, depth: 0, visitedBlocks: [], elementIds,
                    rootEntities: entities);
            }
        }

        private void FlattenBlock(
            DocIndex index,
            ulong? blockHandle,
            Affine3d transform,
            double scaleToMetres,
            int byBlockAci,
            uint? byBlockRgb,
            byte byBlockOpacity,
            string? sheetKey,
            bool recordForViewports,
            int depth,
            HashSet<ulong> visitedBlocks,
            List<long> elementIds,
            (int Aci, uint? Rgb)? insertionLayer = null,
            ViewportLayer? viewportLayers = null,
            DwgLayerInfo? insertionVisibility = null,
            IEnumerable<DwgEntity>? rootEntities = null)
        {
            if (depth > MaxInsertDepth || (blockHandle is ulong handle && !visitedBlocks.Add(handle)))
            {
                return;
            }

            try
            {
                var entities = rootEntities;
                if (blockHandle is ulong current)
                {
                    if (!index.Blocks.TryGetValue(current, out var block))
                    {
                        return;
                    }

                    if (block.IsXref)
                    {
                        if (_options.ResolveXrefs && !string.IsNullOrWhiteSpace(block.XrefPath))
                        {
                            ResolveAndFlattenXref(block.XrefPath, index.Document.SourcePath ?? _rootPath, transform,
                                scaleToMetres, byBlockAci, byBlockRgb, byBlockOpacity,
                                sheetKey, recordForViewports, depth + 1, elementIds, viewportLayers, insertionVisibility);
                        }

                        return;
                    }

                    entities = index.EntitiesByBlock.GetValueOrDefault(current);
                }

                if (entities is null)
                {
                    return;
                }

                foreach (var entity in entities)
                {
                    if (_options.HideInvisibleEntities && entity.IsInvisible)
                    {
                        continue;
                    }

                    if (IsLegacyUnresolvedLayer(index.Document, entity))
                    {
                        continue;
                    }

                    var entityLayer = GlobalLayer(index.Document, entity, insertionVisibility);
                    if (entity.Kind == DwgEntityKind.Insert && entity.Geometry is { Length: >= 14 } ig && _options.ExpandBlocks)
                    {
                        // An off insertion layer hides inherited layer-0 entities, but explicit child
                        // layers can still be visible. A frozen insertion layer suppresses the entire block.
                        if (entityLayer?.IsFrozen == true || entity.BlockHeaderHandle is not ulong targetHandle)
                        {
                            continue;
                        }

                        var targetBase = index.Blocks.TryGetValue(targetHandle, out var tb) ? tb.BasePoint : default;
                        var nextLayer = LayerColor(entity, insertionLayer);
                        var nextViewportLayers = recordForViewports ? AddViewportLayer(index.Document, entity, viewportLayers) : null;
                        var (nextAci, nextRgb) = ResolveColor(entity, byBlockAci, byBlockRgb, insertionLayer);
                        int cols = Math.Clamp((int)Math.Round(ig[10]), 1, 256);
                        int rows = Math.Clamp((int)Math.Round(ig[11]), 1, 256);
                        double colSp = ig[12], rowSp = ig[13];

                        for (int r = 0; r < rows; r++)
                        {
                            for (int c = 0; c < cols; c++)
                            {
                                var local = Affine3d.FromInsert(ig, targetBase, c * colSp, r * rowSp);
                                var composed = Affine3d.Multiply(transform, local);
                                FlattenBlock(index, targetHandle, composed, scaleToMetres, nextAci, nextRgb, ResolveOpacity(entity, byBlockOpacity),
                                    sheetKey, recordForViewports, depth + 1, visitedBlocks, elementIds, nextLayer, nextViewportLayers, entityLayer);
                            }
                        }

                        continue;
                    }

                    var owner = FindOwningInsert(entity, index.EntitiesByHandle);
                    if (owner is not null && IsLegacyUnresolvedLayer(index.Document, owner))
                    {
                        continue;
                    }

                    var ownerLayer = owner is null ? null : GlobalLayer(index.Document, owner, insertionVisibility);
                    var effectiveLayer = owner is null ? entityLayer : GlobalLayer(index.Document, entity, ownerLayer);
                    if (effectiveLayer?.IsVisible == false || ownerLayer?.IsFrozen == true
                        || (_options.HideInvisibleEntities && owner?.IsInvisible == true))
                    {
                        continue;
                    }

                    if (entity.Kind == DwgEntityKind.Dimension && entity.BlockHeaderHandle is ulong dimBlockHandle && index.Blocks.ContainsKey(dimBlockHandle))
                    {
                        int geometryBefore = ElementsWithGeometry;
                        int annotationsBefore = Annotations.Count;
                        var (nextAci, nextRgb) = ResolveColor(entity, byBlockAci, byBlockRgb, insertionLayer);
                        FlattenBlock(index, dimBlockHandle, transform, scaleToMetres, nextAci, nextRgb, ResolveOpacity(entity, byBlockOpacity),
                            sheetKey, recordForViewports, depth + 1, visitedBlocks, elementIds, insertionLayer,
                            recordForViewports ? AddViewportLayer(index.Document, entity, viewportLayers) : null, entityLayer);
                        if (ElementsWithGeometry != geometryBefore || Annotations.Count != annotationsBefore)
                        {
                            continue;
                        }
                    }

                    var (aci, rgb) = owner is null ? (byBlockAci, byBlockRgb) : ResolveColor(owner, byBlockAci, byBlockRgb, insertionLayer);
                    // Attached attributes on layer 0 use their owning INSERT's layer.
                    var layer = owner is null ? insertionLayer : LayerColor(owner, insertionLayer);
                    var parentLayers = recordForViewports && owner is not null
                        ? AddViewportLayer(index.Document, owner, viewportLayers)
                        : viewportLayers;
                    double[]? attributeArray = _options.ExpandBlocks && owner?.TypeCode == 0x08 ? owner.Geometry : null;
                    EmitEntity(index.Document, entity, transform, scaleToMetres, aci, rgb,
                        ResolveOpacity(owner, byBlockOpacity), sheetKey, recordForViewports,
                        elementIds, layer, parentLayers, attributeArray);
                }
            }
            finally
            {
                if (blockHandle is ulong current)
                    visitedBlocks.Remove(current);
            }
        }

        private void ResolveAndFlattenXref(
            string xrefRawPath,
            string? hostPath,
            Affine3d transform,
            double hostScaleToMetres,
            int byBlockAci,
            uint? byBlockRgb,
            byte byBlockOpacity,
            string? sheetKey,
            bool recordForViewports,
            int depth,
            List<long> elementIds,
            ViewportLayer? viewportLayers,
            DwgLayerInfo? insertionVisibility)
        {
            if (ResolveXrefFilePath(xrefRawPath, hostPath) is not { } resolved)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Info, "missing-xref",
                    $"External reference '{xrefRawPath}' could not be found next to the drawing."));
                return;
            }

            string key = GetXrefKey(resolved);
            if (!_activeXrefPaths.Add(key))
            {
                return;
            }

            try
            {
                if (!_xrefCache.TryGetValue(key, out var xrefDoc))
                {
                    xrefDoc = DwgDocument.Open(resolved, new DwgReaderOptions { ReleaseSectionBuffers = true });
                    _xrefCache[key] = xrefDoc;
                }

                double xrefScale = hostScaleToMetres;
                if (_options.UseDrawingUnits && xrefDoc.HeaderVariables is { } xhv && xhv.TryGetSceneUnit(out string xUnit))
                {
                    xrefScale = MetresPerUnit(xUnit);
                }

                // Scale transform translation by host->xref unit ratio when xref uses different drawing units.
                double unitRatio = hostScaleToMetres / xrefScale;
                var scaledTransform = new Affine3d(
                    transform.XAxis,
                    transform.YAxis,
                    transform.ZAxis,
                    new Vector3d(transform.Translation.X * unitRatio, transform.Translation.Y * unitRatio, transform.Translation.Z * unitRatio));

                var xIndex = IndexDocument(xrefDoc);
                if (xIndex.ModelBlockHandle is ulong modelHandle)
                {
                    FlattenBlock(xIndex, modelHandle, scaledTransform, xrefScale, byBlockAci, byBlockRgb, byBlockOpacity,
                        sheetKey, recordForViewports, depth, [], elementIds, viewportLayers: viewportLayers, insertionVisibility: insertionVisibility);
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "xref-load-failed",
                    $"Failed to load external reference '{resolved}': {ex.Message}"));
            }
            finally
            {
                _activeXrefPaths.Remove(key);
            }
        }

        private static string? ResolveXrefFilePath(string xrefRawPath, string? hostPath)
        {
            if (string.IsNullOrEmpty(hostPath))
            {
                return null;
            }

            string? hostDir = Path.GetDirectoryName(hostPath);
            string fileName = Path.GetFileName(xrefRawPath.Replace('\\', '/'));
            if (string.IsNullOrEmpty(hostDir) || string.IsNullOrEmpty(fileName)
                || !Path.GetExtension(fileName).Equals(".dwg", StringComparison.OrdinalIgnoreCase)
                || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return null;
            }

            var sibling = new FileInfo(Path.Combine(hostDir, fileName));
            return sibling.Exists && (sibling.Attributes & FileAttributes.ReparsePoint) == 0
                ? sibling.FullName
                : null;
        }

        // Keep literal paths unless two case variants open the same filesystem object. Exact path hits
        // need no identity query; identify new spellings only after a case collision.
        private string GetXrefKey(string path)
        {
            if (_xrefKeys.TryGetValue(path, out var key))
            {
                return key;
            }

            if (!_xrefSpellings.TryGetValue(path, out var group))
            {
                _xrefSpellings[path] = new XrefSpellingGroup(path);
                return _xrefKeys[path] = path;
            }

            return _xrefKeys[path] = group.GetKey(path);
        }

        private sealed class XrefSpellingGroup(string firstPath)
        {
            private Dictionary<XrefFileIdentity, string>? _identifiedPaths;

            internal string GetKey(string path)
            {
                if (_identifiedPaths is null)
                {
                    _identifiedPaths = [];
                    if (XrefFileIdentity.Read(firstPath) is { } firstIdentity)
                        _identifiedPaths.Add(firstIdentity, firstPath);
                }

                if (XrefFileIdentity.Read(path) is not { } identity)
                    return path;
                if (_identifiedPaths.TryGetValue(identity, out var key))
                    return key;

                _identifiedPaths.Add(identity, path);
                return path;
            }
        }

        private void EmitEntity(
            DwgDocument ownerDoc,
            DwgEntity entity,
            Affine3d transform,
            double scale,
            int byBlockAci,
            uint? byBlockRgb,
            byte byBlockOpacity,
            string? sheetKey,
            bool recordForViewports,
            List<long> elementIds,
            (int Aci, uint? Rgb)? insertionLayer = null,
            ViewportLayer? viewportLayers = null,
            double[]? attributeArray = null)
        {
            // A legacy face, 2D polyline or INSERT with an unverified layer is not known to be on the visible default layer.
            // Keep its decoded geometry in unfiltered data exports, but do not show it in visibility-filtered views.
            if (IsLegacyUnresolvedLayer(ownerDoc, entity))
            {
                return;
            }

            var layers = recordForViewports ? AddViewportLayer(ownerDoc, entity, viewportLayers) : null;
            if (entity.Kind is DwgEntityKind.Block or DwgEntityKind.EndBlk or DwgEntityKind.SeqEnd or DwgEntityKind.Viewport
                || IsStructuralRecord(entity))
            {
                return;
            }

            if (entity.Kind is DwgEntityKind.Attrib or DwgEntityKind.AttDef)
            {
                bool isVisible = entity.Kind == DwgEntityKind.Attrib
                    ? entity.Attrib?.IsInvisible != true
                    : entity.Attrib is { IsConstant: true, IsInvisible: false };
                if (!isVisible)
                {
                    return;
                }
            }

            if (entity.Kind is DwgEntityKind.Text or DwgEntityKind.MText or DwgEntityKind.Attrib or DwgEntityKind.AttDef
                && entity.Geometry is { Length: >= 5 } tg)
            {
                string? plain = entity.PlainText;
                if (string.IsNullOrWhiteSpace(plain))
                {
                    return;
                }

                if (entity.TextExtrusion is { } textNormal
                    && !OcsAxes.IsValidNormal(new Vector3d(textNormal.X, textNormal.Y, textNormal.Z)))
                {
                    return;
                }

                var textTransform = WithOcs(transform, entity.TextExtrusion);
                var pos = textTransform.Apply(new Vector3d(tg[0], tg[1], tg[2])) * scale;
                double textHeight = tg[3] * scale * textTransform.UniformScaleXY;
                if (!IsFinite(pos) || !double.IsFinite(textHeight) || textHeight <= 0)
                {
                    return;
                }

                var spatialBaseline = entity.Kind == DwgEntityKind.MText && entity.MTextXAxis is { } axis
                    ? TransformMTextBaseline(axis, transform)
                    : null;
                var xDir = spatialBaseline ?? textTransform.ApplyVector(new Vector3d(Math.Cos(tg[4]), Math.Sin(tg[4]), 0));

                double rot = Math.Atan2(xDir.Y, xDir.X);
                double width = entity.Kind == DwgEntityKind.MText && tg.Length >= 6 ? tg[5] * scale * transform.UniformScaleXY : 0;
                int att = MapAttachment(entity, tg);
                RgbaColor? col = ColourOf(entity, byBlockAci, byBlockRgb, byBlockOpacity, insertionLayer);

                ElementCount++;
                var el = CreateElement(ownerDoc, entity);
                Scene.Elements.Add(el);
                elementIds.Add(el.Id);

                var ann = new DwgSceneAnnotation(plain, pos, textHeight, rot, width, att, col, el.Id, sheetKey);
                var baseline = recordForViewports && spatialBaseline is null
                    ? ViewportTextBaseline(textTransform, tg[4], xDir)
                    : xDir;
                AddAnnotation(ann, baseline, recordForViewports, layers);
                if (attributeArray is { Length: >= 14 } grid)
                {
                    // ATTRIB anchors are already in the MINSERT's containing space.
                    // Translate by the cell offset, not by the block's full (scaled) transform.
                    int cols = grid[12] == 0 ? 1 : Math.Clamp((int)Math.Round(grid[10]), 1, 256);
                    int rows = grid[13] == 0 ? 1 : Math.Clamp((int)Math.Round(grid[11]), 1, 256);
                    var (axisX, axisY, _) = OcsAxes.Basis(new Vector3d(grid[7], grid[8], grid[9]), 0);
                    double c = Math.Cos(grid[6]), s = Math.Sin(grid[6]);
                    var colStep = cols > 1 ? transform.ApplyVector((axisX * c + axisY * s) * grid[12]) * scale : Vector3d.Zero;
                    var rowStep = rows > 1 ? transform.ApplyVector((-axisX * s + axisY * c) * grid[13]) * scale : Vector3d.Zero;
                    for (int row = 0; row < rows; row++)
                    {
                        for (int colIndex = row == 0 ? 1 : 0; colIndex < cols; colIndex++)
                        {
                            var cell = pos + colStep * colIndex + rowStep * row;
                            if (IsFinite(cell))
                            {
                                AddAnnotation(ann with { Position = cell }, baseline, recordForViewports, layers);
                            }
                        }
                    }
                }

                return;
            }

            bool isStructured = _rootDoc.Blocks.Count > 0 || _rootDoc.Layouts.Count > 0;
            ElementCount++;
            var element = CreateElement(ownerDoc, entity);
            Scene.Elements.Add(element);
            elementIds.Add(element.Id);

            if (entity.Geometry is { } coords && !coords.All(double.IsFinite))
            {
                _nonFiniteCount++;
                return;
            }

            if (entity.Kind is DwgEntityKind.Line or DwgEntityKind.Point)
            {
                if (!double.IsFinite(entity.LinePointThickness))
                {
                    _nonFiniteCount++;
                    return;
                }

                if (entity.LinePointThickness != 0 && entity.LinePointExtrusion is { } linePointNormal
                    && !TryNormalization(linePointNormal, out _, out _))
                {
                    _invalidLinePointExtrusionCount++;
                    return;
                }
            }

            if (entity.Kind is DwgEntityKind.Arc or DwgEntityKind.Circle
                && entity.CircularExtrusion is { } normal
                && !OcsAxes.IsValidNormal(new Vector3d(normal.X, normal.Y, normal.Z)))
            {
                _invalidCircularExtrusionCount++;
                return;
            }

            if (entity.Kind == DwgEntityKind.Solid
                && entity.SolidExtrusion is { } solidNormal
                && !OcsAxes.IsValidNormal(new Vector3d(solidNormal.X, solidNormal.Y, solidNormal.Z)))
            {
                _invalidSolidExtrusionCount++;
                return;
            }

            // Coordinates in an explicitly invalid OCS cannot be placed in the default plane.
            // Match SVG's plane checks instead of letting OcsAxes.Basis substitute UnitZ.
            if (entity.Kind == DwgEntityKind.Polyline
                && entity.PolylineExtrusion is { } polylineNormal
                && !OcsAxes.IsValidNormal(new Vector3d(polylineNormal.X, polylineNormal.Y, polylineNormal.Z)))
            {
                _invalidPolylineExtrusionCount++;
                return;
            }

            if (entity.Kind == DwgEntityKind.Hatch
                && entity.Hatch is { Extrusion: var hatchExtrusion }
                && !OcsAxes.IsValidNormal(new Vector3d(hatchExtrusion.X, hatchExtrusion.Y, hatchExtrusion.Z)))
            {
                _invalidHatchExtrusionCount++;
                return;
            }

            var instanceColor = ColourOf(entity, byBlockAci, byBlockRgb, byBlockOpacity, insertionLayer);
            if (recordForViewports && entity.Kind is DwgEntityKind.Ray or DwgEntityKind.XLine &&
                entity.Geometry is [var x, var y, var z, var dx, var dy, var dz])
            {
                var start = transform.Apply(new Vector3d(x, y, z)) * scale;
                var direction = transform.ApplyVector(new Vector3d(dx, dy, dz));
                if (IsFinite(start) && IsFinite(direction))
                    _constructionLines.Add((start, direction, entity.Kind == DwgEntityKind.Ray, instanceColor, entity.LayerName, layers));
            }

            var dimensionBaseline = Vector3d.Zero;
            var dimensionLabel = entity.Dimension is { } dimension
                ? DimensionLabel(ownerDoc, entity, dimension, element.Id, sheetKey, transform, scale, instanceColor, out dimensionBaseline)
                : null;
            if (dimensionLabel is not null)
            {
                AddAnnotation(dimensionLabel, dimensionBaseline, recordForViewports, layers);
            }

            List<(int From, int To)>? meshEdges = recordForViewports && entity.Kind is DwgEntityKind.PolyfaceMesh or DwgEntityKind.PolygonMesh ? [] : null;
            bool linePointOutline = false;
            (SceneTopology topology, Vector3d[] vertices, IReadOnlyList<int> indices)? built = entity.Kind switch
            {
                DwgEntityKind.Line when entity.Geometry is { Length: 6 } g =>
                    BuildLinePoint(LineVertices(g), entity, transform, scale, out linePointOutline),
                DwgEntityKind.Circle when entity.Geometry is { Length: 4 } g =>
                    (SceneTopology.Lines, TransformVertices(CircleVertices(g), WithOcs(transform, entity.CircularExtrusion), scale), SharedIndices(CircleSegments, closed: true)),
                DwgEntityKind.Arc when entity.Geometry is { Length: 6 } g =>
                    BuildArc(g, WithOcs(transform, entity.CircularExtrusion), scale),
                DwgEntityKind.Point when entity.Geometry is { Length: 3 } g =>
                    BuildLinePoint(PointVertices(g), entity, transform, scale, out _),
                DwgEntityKind.Polyline when entity.Geometry is { Length: >= 8 } g =>
                    BuildPolyline(g, entity.PolylineExtrusion, transform, scale),
                DwgEntityKind.Polyline3d when entity.Geometry is { Length: >= 7 } g =>
                    BuildVertexStrip(g, transform, scale, allowClosed: true),
                DwgEntityKind.Spline when entity.Geometry is { Length: >= 7 } g =>
                    BuildVertexStrip(g, transform, scale, allowClosed: true),
                DwgEntityKind.Leader when entity.Geometry is { Length: >= 7 } g =>
                    BuildVertexStrip(g, transform, scale, allowClosed: false),
                DwgEntityKind.Hatch when entity.Hatch is { Loops.Count: > 0 } h =>
                    BuildHatchOutline(h, transform, scale),
                DwgEntityKind.Dimension when entity.Dimension is { XLine1Point: { } x1, XLine2Point: { } x2 } =>
                    (SceneTopology.Lines,
                     [
                         transform.Apply(new Vector3d(x1.X, x1.Y, x1.Z)) * scale,
                         transform.Apply(new Vector3d(x2.X, x2.Y, x2.Z)) * scale,
                     ],
                     Array.Empty<int>()),
                DwgEntityKind.Ellipse when entity.Geometry is { Length: 12 } g =>
                    BuildEllipse(g, transform, scale),
                DwgEntityKind.Solid when entity.Geometry is { Length: 12 } g =>
                    BuildQuad(g, WithOcs(transform, entity.SolidExtrusion), scale, bowtieOrder: true),
                DwgEntityKind.Face3d when entity.Geometry is { Length: 12 } g =>
                    BuildQuad(g, transform, scale, bowtieOrder: false),
                DwgEntityKind.PolyfaceMesh when entity.PolyfaceMesh is { } mesh =>
                    BuildPolyface(mesh, transform, scale, meshEdges),
                DwgEntityKind.PolygonMesh when entity.PolygonMesh is { } mesh =>
                    BuildPolygonMesh(mesh, transform, scale, meshEdges),
                _ => null,
            };
            if (linePointOutline) _linePointOutlineCount++;

            if (built is null)
            {
                if (dimensionLabel is null && (entity.Kind == DwgEntityKind.Unknown || entity.Geometry is null))
                {
                    if (!isStructured || entity.Kind != DwgEntityKind.Insert)
                    {
                        WithoutGeometry[entity.TypeName] = WithoutGeometry.TryGetValue(entity.TypeName, out int n) ? n + 1 : 1;
                    }
                }

                return;
            }

            if (!built.Value.vertices.All(IsFinite))
            {
                _nonFiniteCount++;
                return;
            }

            ElementsWithGeometry++;
            _geometryId++;
            var geometry = new SceneGeometry
            {
                Id = _geometryId,
                Topology = built.Value.topology,
                Vertices = built.Value.vertices,
                Indices = built.Value.indices,
            };
            Scene.Geometries.Add(geometry);
            Scene.Instances.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = geometry.Id,
                Color = instanceColor,
            });

            // A swept LINE or POINT can be edge-on in a view: the default extrusion is vertical, so a top view sees
            // the sweep flat. Keep its linework (or its anchor) as a second geometry on the same element, as solid
            // HATCH does, so the view still shows the entity.
            if (entity.Kind == DwgEntityKind.Line && built.Value.topology == SceneTopology.Triangles)
            {
                _geometryId++;
                Scene.Geometries.Add(new SceneGeometry
                {
                    Id = _geometryId,
                    Topology = SceneTopology.Lines,
                    Vertices = built.Value.vertices,
                    Indices = FaceEdgePairs(built.Value.vertices, 0),
                });
                Scene.Instances.Add(new SceneInstance { ElementId = element.Id, GeometryId = _geometryId, Color = instanceColor });
            }
            else if (entity.Kind == DwgEntityKind.Point && built.Value.topology == SceneTopology.Lines)
            {
                _geometryId++;
                Scene.Geometries.Add(new SceneGeometry
                {
                    Id = _geometryId,
                    Topology = SceneTopology.Points,
                    Vertices = [built.Value.vertices[0]],
                    Indices = Array.Empty<int>(),
                });
                Scene.Instances.Add(new SceneInstance { ElementId = element.Id, GeometryId = _geometryId, Color = instanceColor });
            }

            // A swept POINT's segment is recorded with its anchor below, so the sheet can choose between them.
            if (recordForViewports && built.Value.topology == SceneTopology.Lines && entity.Kind != DwgEntityKind.Point)
            {
                _modelSegments.Add((built.Value.vertices, built.Value.indices, instanceColor, entity.LayerName, layers));
            }

            // The wireframe viewport shows the swept LINE's perimeter, not the triangulation diagonal.
            if (recordForViewports && entity.Kind == DwgEntityKind.Line && built.Value.topology == SceneTopology.Triangles)
            {
                var edges = FaceEdgePairs(built.Value.vertices, 0);
                if (edges.Count > 0) _modelSegments.Add((built.Value.vertices, edges, instanceColor, entity.LayerName, layers));
            }

            if (recordForViewports && entity.Kind == DwgEntityKind.Face3d)
            {
                var vertices = built.Value.vertices;
                var edges = FaceEdgePairs(vertices, entity.FaceInvisibleEdges);
                if (edges.Count > 0) _modelSegments.Add((vertices, edges, instanceColor, entity.LayerName, layers));
            }

            if (meshEdges is { Count: > 0 })
            {
                _modelSegments.Add((built.Value.vertices, [.. meshEdges.SelectMany(e => new[] { e.From, e.To })], instanceColor, entity.LayerName, layers));
            }

            // SOLID and TRACE are planar fills; 3DFACE remains a boundary-only sheet projection.
            if (recordForViewports && entity.Kind == DwgEntityKind.Solid)
            {
                var extrusion = entity.SolidExtrusion ?? new DwgPoint3D(0, 0, 1);
                var planeNormal = transform.ApplyAreaNormal(new Vector3d(extrusion.X, extrusion.Y, extrusion.Z));
                _modelPlanarFills.Add((geometry, instanceColor, entity.LayerName, layers, planeNormal, false));
            }

            if (recordForViewports && built.Value.topology == SceneTopology.Points)
            {
                foreach (var point in built.Value.vertices)
                    _modelPoints.Add((point, instanceColor, entity.LayerName, layers, null));
            }

            // A swept POINT keeps its segment for the sheet and its anchor for the mark, which is drawn
            // only where the segment does not show: along the extrusion, or outside the window.
            if (recordForViewports && entity.Kind == DwgEntityKind.Point && built.Value.topology == SceneTopology.Lines)
                _modelPoints.Add((built.Value.vertices[0], instanceColor, entity.LayerName, layers, built.Value.vertices[1]));

            if (entity.Kind == DwgEntityKind.Hatch
                && entity.Hatch is { IsSolidFill: true, IsGradient: false, Loops.Count: > 0 } solidHatch)
            {
                if (BuildHatchSolidFill(solidHatch, transform, scale) is { } fill && fill.vertices.All(IsFinite))
                {
                    _geometryId++;
                    var fillGeom = new SceneGeometry
                    {
                        Id = _geometryId,
                        Topology = fill.topology,
                        Vertices = fill.vertices,
                        Indices = fill.indices,
                    };
                    Scene.Geometries.Add(fillGeom);
                    Scene.Instances.Add(new SceneInstance
                    {
                        ElementId = element.Id,
                        GeometryId = fillGeom.Id,
                        Color = instanceColor,
                    });
                    if (recordForViewports)
                    {
                        var hatchNormal = new Vector3d(solidHatch.Extrusion.X, solidHatch.Extrusion.Y, solidHatch.Extrusion.Z);
                        // Keep the verified plane normal without normalizing away exact perpendicular directions.
                        var planeNormal = transform.ApplyAreaNormal(hatchNormal);
                        _modelPlanarFills.Add((fillGeom, instanceColor, entity.LayerName, layers, planeNormal, true));
                    }
                }
            }
        }

        private bool IsLegacyUnresolvedLayer(DwgDocument document, DwgEntity entity) =>
            _options.HideInvisibleLayers && document.Version.Year < 2000
            && (entity.Kind is DwgEntityKind.Face3d or DwgEntityKind.Insert || entity.TypeCode == 0x0F)
            && (entity.LayerUnread || (entity.LayerHandle is not (null or 0) && entity.Layer is null));

        private DwgLayerInfo? GlobalLayer(DwgDocument document, DwgEntity entity, DwgLayerInfo? inherited)
        {
            if (!_options.HideInvisibleLayers)
            {
                return null;
            }

            if (!_layersByDocument.TryGetValue(document, out var layers))
            {
                layers = new Dictionary<ulong, DwgLayerInfo>(document.Layers.Count);
                foreach (var layer in document.Layers)
                {
                    layers.TryAdd(layer.Handle, layer);
                }

                _layersByDocument.Add(document, layers);
            }

            var own = entity.LayerHandle is ulong handle ? layers.GetValueOrDefault(handle) : null;
            return inherited is not null && (own?.Name ?? entity.LayerName) == "0" ? inherited : own;
        }

        private ViewportLayer? AddViewportLayer(DwgDocument document, DwgEntity entity, ViewportLayer? parent)
        {
            // Handles are scoped to the root drawing. A host INSERT can hide an XREF, but identical
            // numeric handles inside the external drawing do not identify layers in the host.
            if (!_trackViewportLayers || document != _rootDoc || entity.LayerHandle is not ulong handle || handle == 0
                || parent is not null && entity.LayerName == "0")
                return parent;

            return new ViewportLayer(handle, parent);
        }

        private (Vector3d Center, Vector3d HalfSize) ViewportFrame(DwgViewportData viewport)
        {
            var center = new Vector3d(viewport.Center.X, viewport.Center.Y, viewport.Center.Z) * _rootScale;
            var halfSize = new Vector3d(viewport.Width * _rootScale * 0.5, viewport.Height * _rootScale * 0.5, 0);
            return (center, halfSize);
        }

        private BoundingBox3d? ComputeViewportBounds(IReadOnlyList<DwgViewportData> viewports)
        {
            var bounds = BoundingBox3d.Empty;
            foreach (var viewport in viewports)
            {
                var (center, halfSize) = ViewportFrame(viewport);
                var min = center - halfSize;
                var max = center + halfSize;
                if (IsFinite(min) && IsFinite(max) && min.X < max.X && min.Y < max.Y)
                {
                    bounds = bounds.Encapsulate(min).Encapsulate(max);
                }
            }

            return bounds.IsEmpty ? null : bounds;
        }

        private void EmitViewportContent(DwgViewportData vp, string sheetKey, List<long> sheetElementIds, ViewportClip? clip)
        {
            double paperScale = _rootScale;
            var (centerPaper, _) = ViewportFrame(vp);
            double vpScale = vp.Height / vp.ViewHeight;

            // A rectangular window is defined in view space. Applying the zoom
            // before clipping can round points on its boundary out of the window.
            double halfViewHeight = vp.ViewHeight * 0.5 * paperScale;
            int aspectExponent = -Math.ILogB(Math.Max(vp.Width, vp.Height)) - 1;
            double aspectWidth = Math.ScaleB(vp.Width, aspectExponent);
            double aspectHeight = Math.ScaleB(vp.Height, aspectExponent);
            double halfViewWidth = halfViewHeight * aspectWidth / aspectHeight;
            if (halfViewWidth > 0 && double.IsFinite(halfViewWidth))
            {
                // Keep the largest representable offset inside the exact aspect-ratio bound.
                double error = DifferenceOfProducts(halfViewHeight, aspectWidth, halfViewWidth, aspectHeight);
                halfViewWidth += error / aspectHeight;
                if (DifferenceOfProducts(halfViewWidth, aspectHeight, halfViewHeight, aspectWidth) > 0)
                    halfViewWidth = Math.BitDecrement(halfViewWidth);
            }
            var halfViewSize = new Vector3d(halfViewWidth, halfViewHeight, 0);
            double clipScale = clip is null ? 1 : vpScale;

            var dir = new Vector3d(vp.ViewDirection.X, vp.ViewDirection.Y, vp.ViewDirection.Z);
            var (vx, vy, vz) = OcsAxes.Basis(dir, vp.TwistAngleRadians);
            var targetM = new Vector3d(vp.ViewTarget.X * paperScale, vp.ViewTarget.Y * paperScale, vp.ViewTarget.Z * paperScale);
            double vcX = vp.ViewCenter.X * paperScale;
            double vcY = vp.ViewCenter.Y * paperScale;

            Vector3d ProjectViewOffset(Vector3d worldM)
            {
                var d = worldM - targetM;
                return new Vector3d(Vector3d.Dot(d, vx) - vcX, Vector3d.Dot(d, vy) - vcY, 0);
            }

            Vector3d ProjectClipOffset(Vector3d worldM) => ProjectViewOffset(worldM) * clipScale;

            var batches = new Dictionary<(string Layer, RgbaColor? Color, SceneTopology Topology), List<Vector3d>>();
            List<Vector3d> GetBatch(string? layer, RgbaColor? color, SceneTopology topology)
            {
                var key = (layer ?? "0", color, topology);
                if (!batches.TryGetValue(key, out var list))
                {
                    list = [];
                    batches[key] = list;
                }

                return list;
            }

            var frozen = vp.FrozenLayerHandles.Count == 0 ? null : vp.FrozenLayerHandles.ToHashSet();
            bool Hidden(ViewportLayer? layer)
            {
                if (frozen is null) return false;
                for (; layer is not null; layer = layer.Parent)
                    if (frozen.Contains(layer.Handle)) return true;
                return false;
            }

            // Longest piece added since the last reset; tells a swept POINT whether its segment shows.
            double longestPiece = 0;
            void AddPaperSegment(Vector3d from, Vector3d to, string? layer, RgbaColor? color)
            {
                if (from == to || !IsFinite(from) || !IsFinite(to)) return;
                var list = GetBatch(layer, color, SceneTopology.Lines);
                list.Add(from);
                list.Add(to);
                longestPiece = Math.Max(longestPiece, (to - from).Length);
            }

            var localMin = clip?.Min ?? -halfViewSize;
            var localMax = clip?.Max ?? halfViewSize;
            var cuts = clip is not null ? new List<double>() : null;

            void AddClippedSegment(Vector3d from, Vector3d to, string? layer, RgbaColor? color)
            {
                if (clip is null)
                {
                    AddPaperSegment(centerPaper + from * vpScale, centerPaper + to * vpScale, layer, color);
                    return;
                }
                clip.ClipSegment(from, to, cuts!, (a, b) =>
                {
                    if (clip.TryPlaceSegment(a, b, centerPaper, out var paperFrom, out var paperTo))
                        AddPaperSegment(paperFrom, paperTo, layer, color);
                });
            }

            void AddModelSegment(Vector3d fromM, Vector3d toM, string? layer, RgbaColor? color)
            {
                var start = ProjectClipOffset(fromM);
                var end = ProjectClipOffset(toM);
                var direction = end - start;
                if (!IsFinite(direction)) direction = end * 0.5 - start * 0.5;
                if (TryClipViewportLine(start, direction, localMin, localMax, out var from, out var to, segmentEnd: end))
                    AddClippedSegment(from, to, layer, color);
            }

            foreach (var (vertices, indices, color, layer, layers) in _modelSegments)
            {
                if (Hidden(layers)) continue;
                int count = indices.Count > 0 ? indices.Count : vertices.Length;
                for (int i = 0; i + 1 < count; i += 2)
                    AddModelSegment(vertices[indices.Count > 0 ? indices[i] : i],
                        vertices[indices.Count > 0 ? indices[i + 1] : i + 1], layer, color);
            }

            var viewNormal = OcsAxes.IsValidNormal(dir) ? dir : vz;
            foreach (var (origin, direction, isRay, color, layer, layers) in _constructionLines)
            {
                if (Hidden(layers)) continue;
                // The cross product vanishes for a direction along the view, even when
                // dotting that direction with the rounded viewport axes would leave a residual.
                var transverse = Vector3d.Cross(viewNormal, direction);
                var projectedDirection = new Vector3d(Vector3d.Dot(transverse, vy), -Vector3d.Dot(transverse, vx), 0);
                if (TryClipViewportLine(ProjectClipOffset(origin), projectedDirection, localMin, localMax, out var from, out var to, isRay: isRay))
                    AddClippedSegment(from, to, layer, color);
            }

            // Compare the horizontal anchor bound without rounding the aspect ratio.
            bool ContainsAnchor(Vector3d viewOffset, Vector3d offset) =>
                clip?.Contains(offset) ?? (Math.Abs(viewOffset.Y) <= halfViewHeight
                    && DifferenceOfProducts(Math.Abs(viewOffset.X), aspectHeight, halfViewHeight, aspectWidth) <= 0);
            foreach (var (position, color, layer, layers, sweepEnd) in _modelPoints)
            {
                if (Hidden(layers)) continue;
                var viewOffset = ProjectViewOffset(position);
                if (sweepEnd is { } end)
                {
                    longestPiece = 0;
                    AddModelSegment(position, end, layer, color);
                    // The segment replaces the mark only where it has length on the sheet. An end-on sweep
                    // leaves a rounding residue, and one leaving the window at its anchor at most a sliver.
                    if (longestPiece > 1e-9 * halfViewHeight * vpScale
                        && (ProjectViewOffset(end) - viewOffset).Length > 1e-9 * (end - position).Length) continue;
                }
                var offset = viewOffset * vpScale;
                if (!ContainsAnchor(viewOffset, offset)) continue;
                var point = centerPaper + offset;
                if (IsFinite(point))
                    GetBatch(layer, color, SceneTopology.Points).Add(point);
            }

            Span<Vector3d> polygon = stackalloc Vector3d[7];
            // Put flat fills behind the sheet linework, as with existing solid HATCH output.
            var fillOrigin = centerPaper - Vector3d.UnitZ * HatchFillOffset;
            bool keepFillLocal = clip?.KeepFillLocal == true;
            var clippedFill = clip is not null ? new List<Vector3d>() : null;
            foreach (var (fill, color, layer, layers, planeNormal, isHatch) in _modelPlanarFills)
            {
                if (Hidden(layers) || IsEdgeOn(planeNormal, viewNormal, preserveSmallAreas: isHatch)) continue;
                List<Vector3d>? list = null;
                for (int i = 0; i < fill.Indices.Count; i += 3)
                {
                    polygon[0] = ProjectClipOffset(fill.Vertices[fill.Indices[i]]);
                    polygon[1] = ProjectClipOffset(fill.Vertices[fill.Indices[i + 1]]);
                    polygon[2] = ProjectClipOffset(fill.Vertices[fill.Indices[i + 2]]);
                    if (!IsFinite(polygon[0]) || !IsFinite(polygon[1]) || !IsFinite(polygon[2])) continue;
                    int count = ClipTriangleToViewport(polygon, localMin.X, localMin.Y, localMax.X, localMax.Y);
                    if (clip is not null)
                    {
                        clippedFill!.Clear();
                        if (keepFillLocal)
                            clip.ClipConvexPolygon(polygon[..count], clippedFill);
                        else
                            for (int j = 1; j + 1 < count; j++)
                                clip.ClipTriangle(polygon[0], polygon[j], polygon[j + 1], clippedFill);
                        if (clippedFill.Count > 0)
                        {
                            list ??= GetBatch(layer, color, SceneTopology.Triangles);
                            foreach (var vertex in clippedFill)
                                list.Add(keepFillLocal ? vertex : fillOrigin + vertex);
                        }
                        continue;
                    }
                    for (int j = 1; j + 1 < count; j++)
                    {
                        var a = fillOrigin + polygon[0] * vpScale;
                        var b = fillOrigin + polygon[j] * vpScale;
                        var c = fillOrigin + polygon[j + 1] * vpScale;
                        // Test the emitted vertices: translating to a distant sheet can collapse a clipped triangle.
                        double area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                        if (area == 0 || !double.IsFinite(area)) continue;

                        list ??= GetBatch(layer, color, SceneTopology.Triangles);
                        list.Add(a);
                        list.Add(area > 0 ? b : c);
                        list.Add(area > 0 ? c : b);
                    }
                }
            }

            foreach (var ((layer, color, topology), verts) in batches)
            {
                if (verts.Count < (topology == SceneTopology.Points ? 1 : 2))
                {
                    continue;
                }

                ElementCount++;
                ElementsWithGeometry++;
                var el = new SceneElement
                {
                    Id = ElementCount,
                    ModelId = 1,
                    SourceId = $"VP-{sheetKey}-{ElementCount}",
                    Name = $"{layer} (Viewport)",
                    Category = layer,
                    TypeName = "VIEWPORT_CONTENT",
                };
                Scene.Elements.Add(el);
                sheetElementIds.Add(el.Id);

                _geometryId++;
                var geom = new SceneGeometry
                {
                    Id = _geometryId,
                    Topology = topology,
                    Vertices = verts.ToArray(),
                    Indices = topology == SceneTopology.Triangles ? Enumerable.Range(0, verts.Count).ToArray() : [],
                };
                Scene.Geometries.Add(geom);
                Scene.Instances.Add(new SceneInstance
                {
                    ElementId = el.Id,
                    GeometryId = geom.Id,
                    Color = color,
                    // A translation keeps newly clipped vertices at viewport precision.
                    Transform = keepFillLocal && topology == SceneTopology.Triangles ? Transform3d.Translate(fillOrigin) : null,
                });
            }

            foreach (var (ann, baseline, layers) in _modelAnnotations)
            {
                if (Hidden(layers)) continue;
                var viewOffset = ProjectViewOffset(ann.Position);
                var offset = viewOffset * vpScale;
                if (!ContainsAnchor(viewOffset, offset)) continue;
                var p = centerPaper + offset;
                if (!IsFinite(p)) continue;

                double h = ann.Height * vpScale;
                if (h <= 0 || !double.IsFinite(h))
                {
                    continue;
                }

                double magnitude = Math.Max(Math.Abs(baseline.X), Math.Max(Math.Abs(baseline.Y), Math.Abs(baseline.Z)));
                if (!(magnitude > 0) || !double.IsFinite(magnitude)) continue;
                var direction = baseline / magnitude;
                // As for construction lines, project through the cross product so that
                // roundoff in the paper axes cannot give a parallel baseline a direction.
                var transverse = new Vector3d(
                    BaselineCrossComponent(viewNormal.Y, direction.Z, viewNormal.Z, direction.Y),
                    BaselineCrossComponent(viewNormal.Z, direction.X, viewNormal.X, direction.Z),
                    BaselineCrossComponent(viewNormal.X, direction.Y, viewNormal.Y, direction.X));
                if (transverse == Vector3d.Zero) continue;
                double px = Vector3d.Dot(transverse, vy), py = -Vector3d.Dot(transverse, vx);

                double rotation = vz == Vector3d.UnitZ
                    ? ann.RotationRadians - vp.TwistAngleRadians // Retain the existing top-view angles.
                    : Math.Atan2(py, px);
                Annotations.Add(ann with
                {
                    Position = p,
                    Height = h,
                    RotationRadians = rotation,
                    Width = ann.Width * vpScale,
                    ElementId = null,
                    SheetKey = sheetKey,
                });
            }
        }

        private void AddAnnotation(DwgSceneAnnotation annotation, Vector3d baseline, bool recordForViewports, ViewportLayer? layers)
        {
            Annotations.Add(annotation);
            if (recordForViewports)
            {
                _modelAnnotations.Add((annotation, baseline, layers));
            }
        }

        // Model annotations are keyed "model" before the sheets are known. Clear the key when no Model sheet is returned.
        private void ClearUnresolvedModelAnnotationKeys()
        {
            if (Sheets.Any(sheet => sheet.Key == "model")) return;
            for (int i = 0; i < Annotations.Count; i++)
            {
                if (Annotations[i].SheetKey == "model")
                {
                    Annotations[i] = Annotations[i] with { SheetKey = null };
                }
            }
        }

        private SceneElement CreateElement(DwgDocument doc, DwgEntity entity)
        {
            _ = doc;
            return new SceneElement
            {
                Id = ElementCount,
                ModelId = 1,
                SourceId = entity.Handle.ToString("X", CultureInfo.InvariantCulture),
                Name = $"{entity.TypeName} {entity.Handle:X}",
                Category = !string.IsNullOrEmpty(entity.LayerName) ? entity.LayerName : entity.TypeName,
                TypeName = entity.TypeName,
            };
        }

        private BoundingBox3d? ComputeElementBounds(List<long> elementIds)
        {
            var idSet = new HashSet<long>(elementIds);
            var geomById = new Dictionary<int, SceneGeometry>(Scene.Geometries.Count);
            foreach (var g in Scene.Geometries) geomById[g.Id] = g;

            var box = BoundingBox3d.Empty;
            foreach (var inst in Scene.Instances)
            {
                if (!idSet.Contains(inst.ElementId) || !geomById.TryGetValue(inst.GeometryId, out var g))
                {
                    continue;
                }

                var t = inst.Transform ?? Transform3d.Identity;
                foreach (var v in g.Vertices)
                {
                    box = box.Encapsulate(t.Apply(v));
                }
            }

            return box.IsEmpty ? null : box;
        }
    }

    private sealed record DocIndex(
        DwgDocument Document,
        ulong? ModelBlockHandle,
        Dictionary<ulong, DwgBlockInfo> Blocks,
        Dictionary<ulong, DwgEntity> EntitiesByHandle,
        Dictionary<ulong, List<DwgEntity>> EntitiesByBlock,
        List<(DwgLayoutInfo Layout, ulong BlockHandle, List<DwgViewportData> Viewports)> PaperLayouts);

    private static DocIndex IndexDocument(DwgDocument doc)
    {
        var blocks = new Dictionary<ulong, DwgBlockInfo>(doc.Blocks.Count);
        ulong? modelHandle = null;
        ulong? defaultPaperHandle = null;
        var entityOwnerFromBlock = new Dictionary<ulong, ulong>();

        foreach (var b in doc.Blocks)
        {
            blocks[b.Handle] = b;
            if (doc.Version.Year < 2000 ? b.Space == DwgSpace.Model : b.Name.Equals("*Model_Space", StringComparison.OrdinalIgnoreCase))
            {
                modelHandle = b.Handle;
            }
            else if (defaultPaperHandle is null && b.Name.Equals("*Paper_Space", StringComparison.OrdinalIgnoreCase))
            {
                defaultPaperHandle = b.Handle;
            }

            foreach (ulong eh in b.OwnedEntityHandles)
            {
                entityOwnerFromBlock.TryAdd(eh, b.Handle);
            }
        }

        var entityByHandle = IndexEntities(doc);
        var byBlock = new Dictionary<ulong, List<DwgEntity>>();
        void AddToBlock(ulong blkHandle, DwgEntity e)
        {
            if (!byBlock.TryGetValue(blkHandle, out var list))
            {
                list = [];
                byBlock[blkHandle] = list;
            }

            list.Add(e);
        }

        foreach (var e in doc.Entities)
        {
            // ATTRIB coordinates are already in the insertion's containing space.
            var placement = FindOwningInsert(e, entityByHandle) ?? e;
            if (placement.IsModelSpace && modelHandle is ulong mh)
            {
                AddToBlock(mh, e);
            }
            else if (placement.OwnerHandle is ulong oh && blocks.ContainsKey(oh))
            {
                AddToBlock(oh, e);
            }
            else if (entityOwnerFromBlock.TryGetValue(placement.Handle, out ulong bh))
            {
                AddToBlock(bh, e);
            }
            else if (!placement.IsModelSpace && defaultPaperHandle is ulong ph)
            {
                AddToBlock(ph, e);
            }
        }

        var paperLayouts = new List<(DwgLayoutInfo Layout, ulong BlockHandle, List<DwgViewportData> Viewports)>();
        foreach (var l in doc.Layouts)
        {
            if (l.IsModelSpace || l.BlockHeaderHandle is not ulong bh)
            {
                continue;
            }

            var vps = new List<DwgViewportData>();
            foreach (ulong vh in l.ViewportHandles)
            {
                // A viewport's layer controls the frame, not whether its model view is active.
                // With the sheet viewport unknown every one counts: the last active one may be floating.
                if (vh != l.SheetViewportHandle
                    && entityByHandle.TryGetValue(vh, out var ve)
                    && ve.Viewport is { IsActive: true } vpd)
                {
                    vps.Add(vpd);
                }
            }

            bool hasEntities = byBlock.TryGetValue(bh, out var list) && list.Any(e => !IsStructuralRecord(e));
            if (hasEntities || vps.Count > 0)
            {
                paperLayouts.Add((l, bh, vps));
            }
        }

        return new DocIndex(doc, modelHandle, blocks, entityByHandle, byBlock, paperLayouts);
    }

    // BLOCK, ENDBLK, SEQEND, the vertex records of polylines and meshes, VIEWPORT: they draw nothing of their own.
    private static bool IsStructuralRecord(DwgEntity entity) => entity.TypeCode is 0x04 or 0x05 or 0x06 or (>= 0x0A and <= 0x0E) or 0x22;

    private static Dictionary<ulong, DwgEntity> IndexEntities(DwgDocument document)
    {
        var entitiesByHandle = new Dictionary<ulong, DwgEntity>(document.Entities.Count);
        foreach (var entity in document.Entities)
        {
            entitiesByHandle.TryAdd(entity.Handle, entity);
        }

        return entitiesByHandle;
    }

    private static Dictionary<ulong, DwgEntity>? IndexAttributeOwners(DwgDocument document)
    {
        HashSet<ulong>? handles = null;
        foreach (var entity in document.Entities)
        {
            if (entity.Kind == DwgEntityKind.Attrib && entity.OwnerHandle is ulong handle)
            {
                (handles ??= []).Add(handle);
            }
        }

        if (handles is null)
        {
            return null;
        }

        var owners = new Dictionary<ulong, DwgEntity>();
        foreach (var entity in document.Entities)
        {
            // Match IndexEntities' first-record semantics even when that record is not an INSERT.
            if (handles.Remove(entity.Handle))
            {
                if (entity.Kind == DwgEntityKind.Insert)
                {
                    owners.Add(entity.Handle, entity);
                }

                if (handles.Count == 0)
                {
                    break;
                }
            }
        }

        return owners;
    }

    private static DwgEntity? FindOwningInsert(DwgEntity entity, Dictionary<ulong, DwgEntity> entities) =>
        entity.Kind == DwgEntityKind.Attrib && entity.OwnerHandle is ulong handle
            && entities.TryGetValue(handle, out var owner) && owner.Kind == DwgEntityKind.Insert
                ? owner : null;

    private static DwgSceneAnnotation? DimensionLabel(DwgDocument doc, DwgEntity entity, DwgDimensionData dim,
        long elementId, string? sheetKey, Affine3d transform, double scale, RgbaColor? color, out Vector3d baseline)
    {
        baseline = Vector3d.Zero;
        string text = entity.PlainText ?? dim.UserText;
        if (text.Length > 0 && string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (text.Length == 0 || text.Contains("<>", StringComparison.Ordinal))
        {
            if (!double.IsFinite(dim.ActualMeasurement))
            {
                return null;
            }

            bool angular = entity.TypeCode is 0x17 or 0x18;
            double value = angular ? double.RadiansToDegrees(dim.ActualMeasurement) : dim.ActualMeasurement;
            string measurement = value.ToString("G", CultureInfo.InvariantCulture) + (angular ? "°" : "");
            text = text.Length == 0 ? measurement : text.Replace("<>", measurement, StringComparison.Ordinal);
        }

        var (x, y, z) = OcsAxes.Basis(new Vector3d(dim.Extrusion.X, dim.Extrusion.Y, dim.Extrusion.Z), 0);
        var pos = transform.Apply(x * dim.TextMidPoint.X + y * dim.TextMidPoint.Y + z * dim.Elevation) * scale;
        double textHeight = doc.HeaderVariables?.TextSize ?? 0;
        if (!double.IsFinite(textHeight) || textHeight <= 0)
        {
            textHeight = 2.5;
        }

        textHeight *= scale * transform.UniformScaleXY;
        baseline = transform.ApplyVector(x);
        double rotation = Math.Atan2(baseline.Y, baseline.X);
        return IsFinite(pos) && double.IsFinite(textHeight) && textHeight > 0 && double.IsFinite(rotation)
            ? new DwgSceneAnnotation(text, pos, textHeight, rotation, 0, 5, color, elementId, sheetKey)
            : null;
    }

    private static (int Aci, uint? Rgb) LayerColor(DwgEntity entity, (int Aci, uint? Rgb)? insertionLayer) =>
        entity.LayerName == "0" && insertionLayer is { } inherited
            ? inherited
            : (entity.LayerColorIndex ?? 256, entity.LayerTrueColorRgb);

    private static (int Aci, uint? Rgb) ResolveColor(
        DwgEntity entity, int byBlockAci, uint? byBlockRgb, (int Aci, uint? Rgb)? insertionLayer)
    {
        // BYLAYER on layer 0 uses the insertion layer, not an explicit colour on the INSERT.
        if (entity.ColorIndex == 256 && entity.TrueColorRgb is null)
        {
            return LayerColor(entity, insertionLayer);
        }

        if (entity.ColorIndex == 0 && entity.TrueColorRgb is null)
        {
            return (byBlockAci, byBlockRgb);
        }

        return (entity.ColorIndex, entity.TrueColorRgb);
    }

    // BYBLOCK opacity is independent of BYBLOCK colour. An absent owner passes through
    // the current block context; an actual BYLAYER insert resets it to opaque.
    private static byte ResolveOpacity(DwgEntity? entity, byte inherited = byte.MaxValue)
    {
        if (entity is null || entity.Transparency == 0x01000000) return inherited;
        var word = entity.Transparency;
        return word is >= 0x02000000 and <= 0x020000FF or >= 0x03000000 and <= 0x030000FF
            ? (byte)(word.Value & 0xFF)
            : byte.MaxValue;
    }

    private static RgbaColor? ColourOf(
        DwgEntity entity, int byBlockAci, uint? byBlockRgb, byte byBlockOpacity, (int Aci, uint? Rgb)? insertionLayer)
    {
        var (colorIndex, trueColor) = ResolveColor(entity, byBlockAci, byBlockRgb, insertionLayer);
        byte opacity = ResolveOpacity(entity, byBlockOpacity);
        if (trueColor is { } rgb)
        {
            return new RgbaColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, opacity);
        }

        if (colorIndex is <= 0 or >= 256)
        {
            return null;
        }

        (byte r, byte g, byte b) = DwgAciPalette.RgbOf(colorIndex);
        return new RgbaColor(r, g, b, opacity);
    }

    private static int MapAttachment(DwgEntity entity, double[] g)
    {
        if (entity.Kind == DwgEntityKind.MText && g.Length >= 7)
        {
            return Math.Clamp((int)Math.Round(g[6]), 1, 9);
        }

        if (entity.Kind is DwgEntityKind.Text or DwgEntityKind.Attrib or DwgEntityKind.AttDef && g.Length >= 9)
        {
            int h = (int)Math.Round(g[7]); // 0=L,1=C,2=R
            int v = (int)Math.Round(g[8]); // 0=Base,1=B,2=M,3=T
            int col = h == 1 ? 2 : h == 2 ? 3 : 1;
            int row = v == 3 ? 0 : v == 2 ? 3 : 6;
            return row + col;
        }

        return 1;
    }

    private static bool TryClipViewportLine(Vector3d origin, Vector3d direction, Vector3d min, Vector3d max,
        out Vector3d from, out Vector3d to, Vector3d? segmentEnd = null, bool isRay = false)
    {
        from = to = default;
        if (!IsFinite(direction) || !IsFinite(origin) || !(min.X < max.X) || !(min.Y < max.Y)) return false;
        if (segmentEnd is { } endpoint)
        {
            if (!IsFinite(endpoint)) return false;
            if (Inside(origin) && Inside(endpoint))
            {
                from = origin;
                to = endpoint;
                return from != to;
            }
        }

        double dx = direction.X, dy = direction.Y;
        double minX = min.X, minY = min.Y, maxX = max.X, maxY = max.Y;

        // Use the dominant paper coordinate as the parameter so the clipping
        // interval stays in the viewport even when the line starts far away.
        bool swap = Math.Abs(dy) > Math.Abs(dx);
        if (swap)
        {
            (dx, dy) = (dy, dx);
            (minX, minY) = (minY, minX);
            (maxX, maxY) = (maxY, maxX);
        }

        if (dx == 0) return false;
        double originX = swap ? origin.Y : origin.X;
        double originY = swap ? origin.X : origin.Y;
        double enter = minX, leave = maxX;
        if (segmentEnd is { } end)
        {
            double endX = swap ? end.Y : end.X;
            enter = Math.Max(enter, Math.Min(originX, endX));
            leave = Math.Min(leave, Math.Max(originX, endX));
            // Anchor the intercept at the nearer endpoint to preserve its offset
            // when the direction loses low bits in the difference of endpoints.
            if (Math.Abs(endX) < Math.Abs(originX))
            {
                originX = endX;
                originY = swap ? end.X : end.Y;
            }
        }
        else if (isRay)
        {
            if (dx > 0) enter = Math.Max(enter, originX);
            else leave = Math.Min(leave, originX);
        }
        if (!(enter < leave)) return false;

        // Scale by a power of two, then compute the intercept with the product's
        // rounding error restored. A rounded slope alone can move a distant line.
        int exponent = -Math.ILogB(Math.Abs(dx)) - 1;
        dx = Math.ScaleB(dx, exponent);
        dy = Math.ScaleB(dy, exponent);
        double intercept = DifferenceOfProducts(originY, dx, originX, dy) / dx;
        double slope = dy / dx;
        if (!double.IsFinite(intercept)) return false;
        if (slope == 0)
        {
            if (intercept < minY || intercept > maxY) return false;
        }
        else
        {
            double near = (minY - intercept) / slope;
            double far = (maxY - intercept) / slope;
            if (near > far) (near, far) = (far, near);
            enter = Math.Max(enter, near);
            leave = Math.Min(leave, far);
            if (!(enter < leave)) return false;
        }

        from = At(dx > 0 ? enter : leave, origin);
        to = At(dx > 0 ? leave : enter, segmentEnd);
        return IsFinite(from) && IsFinite(to) && from != to;

        bool Inside(Vector3d point) => point.X >= min.X && point.X <= max.X && point.Y >= min.Y && point.Y <= max.Y;

        Vector3d At(double x, Vector3d? endpoint)
        {
            if (endpoint is { } point && x == (swap ? point.Y : point.X) && Inside(point)) return point;
            double y = Math.Clamp(Math.FusedMultiplyAdd(x, slope, intercept), minY, maxY);
            return swap ? new(y, x, 0) : new(x, y, 0);
        }
    }

    private static int ClipTriangleToViewport(Span<Vector3d> polygon, double minX, double minY, double maxX, double maxY)
    {
        // A triangle clipped by a rectangle has at most seven vertices.
        Span<Vector3d> scratch = stackalloc Vector3d[7];
        int count = ClipPolygonEdge(polygon[..3], scratch, xAxis: true, minX, keepGreater: true);
        count = ClipPolygonEdge(scratch[..count], polygon, xAxis: true, maxX, keepGreater: false);
        count = ClipPolygonEdge(polygon[..count], scratch, xAxis: false, minY, keepGreater: true);
        return ClipPolygonEdge(scratch[..count], polygon, xAxis: false, maxY, keepGreater: false);
    }

    private static int ClipPolygonEdge(ReadOnlySpan<Vector3d> input, Span<Vector3d> output,
        bool xAxis, double limit, bool keepGreater)
    {
        if (input.IsEmpty) return 0;

        double Distance(Vector3d point)
        {
            double value = xAxis ? point.X : point.Y;
            return keepGreater ? value - limit : limit - value;
        }

        int count = 0;
        var previous = input[^1];
        double previousDistance = Distance(previous);
        foreach (var current in input)
        {
            double distance = Distance(current);
            if ((previousDistance < 0 && distance > 0) || (previousDistance > 0 && distance < 0))
            {
                output[count++] = IntersectViewportBoundary(previous, current, xAxis, limit);
            }

            if (distance >= 0)
            {
                output[count++] = current;
            }

            previous = current;
            previousDistance = distance;
        }

        return count;
    }

    private static Vector3d IntersectViewportBoundary(Vector3d a, Vector3d b, bool xAxis, double limit)
    {
        double first = xAxis ? a.X : a.Y;
        double second = xAxis ? b.X : b.Y;
        double firstOther = xAxis ? a.Y : a.X;
        double secondOther = xAxis ? b.Y : b.X;
        double other = firstOther;
        if (firstOther != secondOther)
        {
            // Scale the axis distances before taking products. Retain the subtraction errors
            // so a small clipping limit survives cancellation between distant endpoints.
            int exponent = -Math.ILogB(Math.Max(Math.Abs(first), Math.Abs(second))) - 2;
            first = Math.ScaleB(first, exponent);
            second = Math.ScaleB(second, exponent);
            double boundary = Math.ScaleB(limit, exponent);
            double firstWeight = second - boundary;
            double secondWeight = boundary - first;
            double numerator = DifferenceOfProducts(firstOther, firstWeight, -secondOther, secondWeight);
            double correction = Math.FusedMultiplyAdd(firstOther, SubtractionError(second, boundary, firstWeight),
                secondOther * SubtractionError(boundary, first, secondWeight));
            other = Math.Clamp((numerator + correction) / (second - first),
                Math.Min(firstOther, secondOther), Math.Max(firstOther, secondOther));
        }

        return xAxis ? new(limit, other, a.Z) : new(other, limit, a.Z);
    }

    private static double SubtractionError(double left, double right, double difference)
    {
        double recoveredRight = left - difference;
        return (left - (difference + recoveredRight)) + (recoveredRight - right);
    }

    private static double DifferenceOfProducts(double a, double b, double c, double d)
    {
        double product = c * d;
        double error = Math.FusedMultiplyAdd(c, d, -product);
        return Math.FusedMultiplyAdd(a, b, -product) - error;
    }

    private static double BaselineCrossComponent(double a, double b, double c, double d)
    {
        double difference = DifferenceOfProducts(a, b, c, d);
        // Bound the cancellation error relative to the products, allowing a tiny
        // component to survive when it is supported by the input directions.
        const double productRoundoff = 4.440892098500626e-16;
        return Math.Abs(difference) <= productRoundoff * (Math.Abs(a * b) + Math.Abs(c * d))
            ? 0 : difference;
    }

    private static Vector3d? TransformMTextBaseline(DwgPoint3D axis, Affine3d transform)
    {
        double magnitude = Math.Max(Math.Abs(axis.X), Math.Max(Math.Abs(axis.Y), Math.Abs(axis.Z)));
        if (!(magnitude > 0) || !double.IsFinite(magnitude)) return null;

        // Only the direction matters. Scale by a power of two before the block
        // transform so a large stored axis cannot overflow while being rotated.
        int exponent = -Math.ILogB(magnitude) - 1;
        var direction = new Vector3d(Math.ScaleB(axis.X, exponent), Math.ScaleB(axis.Y, exponent), Math.ScaleB(axis.Z, exponent));
        var baseline = transform.ApplyVector(direction);
        return IsFinite(baseline) ? baseline : null;
    }

    private static Vector3d ViewportTextBaseline(Affine3d transform, double rotation, Vector3d baseline)
    {
        // Exact quarter turns keep trig residuals out of the viewport parallelism test.
        const double quarterTurn = Math.PI / 2;
        const double threeQuarterTurns = 3 * quarterTurn;
        const double negativeQuarterTurn = -quarterTurn;
        const double negativeHalfTurn = -Math.PI;
        const double negativeThreeQuarterTurns = -threeQuarterTurns;
        return (rotation % Math.Tau) switch
        {
            0 => transform.XAxis,
            quarterTurn or negativeThreeQuarterTurns => transform.YAxis,
            Math.PI or negativeHalfTurn => -transform.XAxis,
            negativeQuarterTurn or threeQuarterTurns => -transform.YAxis,
            _ => baseline,
        };
    }

    private static Vector3d[] TransformVertices(Vector3d[] local, Affine3d transform, double scale)
    {
        var result = new Vector3d[local.Length];
        for (int i = 0; i < local.Length; i++)
        {
            result[i] = transform.Apply(local[i]) * scale;
        }

        return result;
    }

    private static Affine3d WithOcs(Affine3d parent, DwgPoint3D? extrusion)
    {
        if (extrusion is not { } normal || normal == new DwgPoint3D(0, 0, 1))
            return parent;

        var (ax, ay, az) = OcsAxes.Basis(new Vector3d(normal.X, normal.Y, normal.Z), 0);
        return Affine3d.Multiply(parent, new Affine3d(ax, ay, az, Vector3d.Zero));
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildLinePoint(
        Vector3d[] local, DwgEntity entity, Affine3d transform, double scale, out bool usedOutline)
    {
        usedOutline = false;
        var vertices = TransformVertices(local, transform, scale);
        var baseTopology = local.Length == 1 ? SceneTopology.Points : SceneTopology.Lines;
        if (entity.LinePointThickness == 0)
            return (baseTopology, vertices, Array.Empty<int>());

        // LINE/POINT coordinates are WCS even with a non-default extrusion. The stored normal is only
        // a direction; the signed thickness is a displacement, which is a vector under INSERT.
        var stored = entity.LinePointExtrusion ?? new DwgPoint3D(0, 0, 1);
        if (!TryNormalization(stored, out var normalExponent, out var inverseLength))
            return (baseTopology, vertices, Array.Empty<int>());

        // Exact arithmetic is only defined for a finite INSERT transform. A non-finite one leaves the shared
        // placement non-finite as well, and the caller reports it as for any other entity.
        if (!(IsFinite(transform.XAxis) && IsFinite(transform.YAxis) && IsFinite(transform.ZAxis) && IsFinite(transform.Translation)))
            return (baseTopology, vertices, Array.Empty<int>());

        // Thickness times the unit normal, kept as exact factors: no component is rounded, or lost below
        // the binary64 range, before the INSERT transform has scaled it.
        var thickness = ExactDyadic.Of(entity.LinePointThickness);
        var displacement = stored switch
        {
            // A rounded reciprocal can overshoot even on a single axis. Its unit direction is exactly ±1.
            { X: not 0, Y: 0, Z: 0 } => new[] { SignedThickness(stored.X), default, default },
            { X: 0, Y: not 0, Z: 0 } => new[] { default, SignedThickness(stored.Y), default },
            { X: 0, Y: 0, Z: not 0 } => new[] { default, default, SignedThickness(stored.Z) },
            _ => ObliqueDisplacement(),
        };
        ExactDyadic SignedThickness(double axis) => axis < 0 ? -thickness : thickness;
        ExactDyadic[] ObliqueDisplacement()
        {
            var factor = thickness * ExactDyadic.Of(inverseLength) * new ExactDyadic(BigInteger.One, normalExponent);
            return [ExactDyadic.Of(stored.X) * factor, ExactDyadic.Of(stored.Y) * factor, ExactDyadic.Of(stored.Z) * factor];
        }

        var (a, topA) = PlaceSweep(transform, local[0], displacement, scale, vertices[0]);
        if (local.Length == 1)
            return a == topA ? (baseTopology, [a], Array.Empty<int>())
                : (SceneTopology.Lines, [a, topA], Array.Empty<int>());

        var (b, topB) = PlaceSweep(transform, local[1], displacement, scale, vertices[1]);
        if (a == topA && b == topB)
            return (baseTopology, [a, b], Array.Empty<int>());

        // Corners in order: base start, base end, top end, top start.
        // The caller reports non-finite positions without attempting exact arithmetic.
        Vector3d[] corners = [a, b, topB, topA];
        if (!corners.All(IsFinite))
            return (SceneTopology.Triangles, corners, [0, 1, 2, 0, 2, 3]);

        // The sweep's orientation comes from the source endpoints and the signed stored direction, not
        // from the rounded corners, so neither a distant endpoint nor unit normalisation can change it.
        var reference = SweepReference(local[0], local[1], transform, displacement);
        // A line parallel to the thickness direction (or flattened by a block) sweeps a segment, not a surface.
        if (reference.IsZero)
            return ParallelSweep(transform, local, displacement, corners);

        int exponent = ExactMeshVector.CommonExponent(corners);
        ExactMeshVector Normal(int i, int j, int k) => ExactMeshVector.Normal(
            ExactMeshVector.From(corners[i], exponent),
            ExactMeshVector.From(corners[j], exponent),
            ExactMeshVector.From(corners[k], exponent));

        // A triangle is usable only if it winds the same way as the source sweep. Exact arithmetic
        // decides this, so rounding of the placed corners cannot flip a triangle unnoticed.
        bool Winds(ExactMeshVector normal) => ExactMeshVector.Dot(normal, reference).Sign > 0;

        var first = Normal(0, 1, 2);  // base start, base end, top end
        var second = Normal(0, 2, 3); // base start, top end, top start
        if (Winds(first) && Winds(second))
            return (SceneTopology.Triangles, corners, [0, 1, 2, 0, 2, 3]);

        // The other diagonal gives a valid split when rounding has folded the first one.
        var alternateFirst = Normal(0, 1, 3);  // base start, base end, top start
        var alternateSecond = Normal(1, 2, 3); // base end, top end, top start
        if (Winds(alternateFirst) && Winds(alternateSecond))
            return (SceneTopology.Triangles, corners, [0, 1, 3, 1, 2, 3]);

        if (first.IsZero && second.IsZero && alternateFirst.IsZero && alternateSecond.IsZero)
            return ExtendedSegment(corners);

        usedOutline = true;
        return OutlineLinePoint(corners);
    }

    // The base stays where the entity without thickness puts it (`shared`), so joined endpoints stay joined.
    // The swept end is scale * (M(p + d) + T), exact and rounded once. Where the shared placement differs from
    // that rounding of the base, it is moved by the exact displacement instead, so the sweep keeps its shape.
    private static (Vector3d Base, Vector3d Top) PlaceSweep(
        Affine3d transform, Vector3d p, ExactDyadic[] displacement, double scale, Vector3d shared)
    {
        var exactBase = PlaceExact(transform, Exact(p), scale);
        var exactTop = PlaceExact(transform, Add(Exact(p), displacement), scale);
        // The shared placement can overflow although the exact result is finite.
        var placed = IsFinite(shared) ? shared
            : new Vector3d(exactBase[0].ToDouble(), exactBase[1].ToDouble(), exactBase[2].ToDouble());

        double Top(int i, double coordinate) => coordinate.Equals(exactBase[i].ToDouble())
            ? exactTop[i].ToDouble()
            : (ExactDyadic.Of(coordinate) + (exactTop[i] - exactBase[i])).ToDouble();

        return (placed, new Vector3d(Top(0, placed.X), Top(1, placed.Y), Top(2, placed.Z)));
    }

    private static ExactDyadic[] Exact(Vector3d v) => [ExactDyadic.Of(v.X), ExactDyadic.Of(v.Y), ExactDyadic.Of(v.Z)];

    private static ExactDyadic[] Add(ExactDyadic[] a, ExactDyadic[] b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];

    // scale * (M(p) + T), with the sum and products exact.
    private static ExactDyadic[] PlaceExact(Affine3d transform, ExactDyadic[] p, double scale)
    {
        var placed = Add(ApplyLinearExact(transform, p), Exact(transform.Translation));
        var factor = ExactDyadic.Of(scale);
        return [placed[0] * factor, placed[1] * factor, placed[2] * factor];
    }

    // The INSERT linear part M applied to an exact vector (no translation).
    private static ExactDyadic[] ApplyLinearExact(Affine3d transform, ExactDyadic[] v) =>
    [
        ExactDyadic.Of(transform.XAxis.X) * v[0] + ExactDyadic.Of(transform.YAxis.X) * v[1] + ExactDyadic.Of(transform.ZAxis.X) * v[2],
        ExactDyadic.Of(transform.XAxis.Y) * v[0] + ExactDyadic.Of(transform.YAxis.Y) * v[1] + ExactDyadic.Of(transform.ZAxis.Y) * v[2],
        ExactDyadic.Of(transform.XAxis.Z) * v[0] + ExactDyadic.Of(transform.YAxis.Z) * v[1] + ExactDyadic.Of(transform.ZAxis.Z) * v[2],
    ];

    // Orientation of the sweep: cross(M(p1 - p0), M(d)). Neither the endpoint difference nor the displacement
    // is rounded, so this is zero exactly when the sweep is a segment.
    private static ExactMeshVector SweepReference(Vector3d p0, Vector3d p1, Affine3d transform, ExactDyadic[] displacement)
    {
        var difference = new[]
        {
            ExactDyadic.Of(p1.X) - ExactDyadic.Of(p0.X),
            ExactDyadic.Of(p1.Y) - ExactDyadic.Of(p0.Y),
            ExactDyadic.Of(p1.Z) - ExactDyadic.Of(p0.Z),
        };
        var u = ApplyLinearExact(transform, difference);
        var n = ApplyLinearExact(transform, displacement);
        return ExactDyadic.ToMeshVector(
        [
            u[1] * n[2] - u[2] * n[1],
            u[2] * n[0] - u[0] * n[2],
            u[0] * n[1] - u[1] * n[0],
        ]);
    }

    // The source sweep is a segment. Its ends are chosen along the exact transformed line: rounded corners
    // can tie on one axis although the segment goes on along another.
    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) ParallelSweep(
        Affine3d transform, Vector3d[] local, ExactDyadic[] displacement, Vector3d[] corners)
    {
        // Not zero here: a block that flattens the thickness leaves the tops on the base, which returns earlier.
        var direction = ApplyLinearExact(transform, displacement);

        // Point the direction up its first varying axis, so the segment runs in increasing order.
        if (Array.Find(direction, c => !c.IsZero).Mantissa.Sign < 0)
            direction = [-direction[0], -direction[1], -direction[2]];

        ExactDyadic Along(ExactDyadic[] point)
        {
            var m = ApplyLinearExact(transform, point);
            return m[0] * direction[0] + m[1] * direction[1] + m[2] * direction[2];
        }

        // Positions along the line, in corner order: base start, base end, top end, top start.
        var start = Exact(local[0]);
        var end = Exact(local[1]);
        ExactDyadic[] positions = [Along(start), Along(end), Along(Add(end, displacement)), Along(Add(start, displacement))];
        int low = 0, high = 0;
        for (int i = 1; i < positions.Length; i++)
        {
            if ((positions[i] - positions[low]).Mantissa.Sign < 0) low = i;
            if ((positions[i] - positions[high]).Mantissa.Sign > 0) high = i;
        }

        var first = corners[low];
        var last = corners[high];
        int exponent = ExactMeshVector.CommonExponent(corners);
        var origin = ExactMeshVector.From(first, exponent);
        var span = ExactMeshVector.From(last, exponent) - origin;
        bool Contains(Vector3d point)
        {
            if (point == first || point == last) return true;
            if (span.IsZero) return false;
            var offset = ExactMeshVector.From(point, exponent) - origin;
            var along = ExactMeshVector.Dot(offset, span);
            return along.Sign >= 0 && along <= ExactMeshVector.Dot(span, span)
                && ExactMeshVector.Cross(span, offset).IsZero;
        }

        if (Contains(corners[0]) && Contains(corners[1]))
            return first == last
                ? (SceneTopology.Points, [first], Array.Empty<int>())
                : (SceneTopology.Lines, [first, last], Array.Empty<int>());

        // Rounding can bend the exact segment. Keep the shared base edge and attach each
        // selected top extreme to its own base endpoint instead of bypassing the join.
        var indices = new List<int>(6);
        void AddEdge(int a, int b)
        {
            if (corners[a] != corners[b]) indices.AddRange([a, b]);
        }
        AddEdge(0, 1);
        if (low >= 2) AddEdge(low, 3 - low);
        if (high >= 2) AddEdge(3 - high, high);
        return (SceneTopology.Lines, corners, indices);
    }

    // Exact binary64 value Mantissa * 2^Exponent. Sums and products stay exact until ToDouble rounds once.
    private readonly record struct ExactDyadic(BigInteger Mantissa, int Exponent)
    {
        public bool IsZero => Mantissa.IsZero;

        public static ExactDyadic Of(double value)
        {
            if (value == 0) return new ExactDyadic(BigInteger.Zero, 0);
            var (mantissa, exponent) = ExactMeshVector.Parts(value);
            return new ExactDyadic(mantissa, exponent);
        }

        public static ExactDyadic operator -(ExactDyadic a) => new(-a.Mantissa, a.Exponent);

        public static ExactDyadic operator +(ExactDyadic a, ExactDyadic b)
        {
            if (a.IsZero) return b;
            if (b.IsZero) return a;
            int exponent = Math.Min(a.Exponent, b.Exponent);
            return new ExactDyadic((a.Mantissa << (a.Exponent - exponent)) + (b.Mantissa << (b.Exponent - exponent)), exponent);
        }

        public static ExactDyadic operator -(ExactDyadic a, ExactDyadic b) => a + -b;

        public static ExactDyadic operator *(ExactDyadic a, ExactDyadic b) =>
            new(a.Mantissa * b.Mantissa, a.Exponent + b.Exponent);

        // Round to nearest, ties to even, as one binary64 rounding; values beyond the range become infinite.
        public double ToDouble()
        {
            if (IsZero) return 0;
            var magnitude = BigInteger.Abs(Mantissa);
            long bits = (long)magnitude.GetBitLength();
            // Keep 53 significant bits, but never finer than the subnormal quantum 2^-1074.
            long drop = Math.Max(bits - 53, -1074L - Exponent);
            BigInteger q;
            if (drop > 0)
            {
                q = magnitude >> (int)drop;
                var remainder = magnitude - (q << (int)drop);
                var half = BigInteger.One << (int)(drop - 1);
                if (remainder > half || (remainder == half && !q.IsEven)) q += 1;
            }
            else
            {
                q = magnitude << (int)-drop;
            }

            double result = Math.ScaleB((double)q, (int)(drop + Exponent));
            return Mantissa.Sign < 0 ? -result : result;
        }

        // Integer vector in one common power-of-two unit; the zero vector if every component is zero.
        public static ExactMeshVector ToMeshVector(ExactDyadic[] v)
        {
            int exponent = int.MaxValue;
            foreach (var c in v)
                if (!c.IsZero) exponent = Math.Min(exponent, c.Exponent);
            if (exponent == int.MaxValue) return default;

            BigInteger Scaled(ExactDyadic c) => c.IsZero ? BigInteger.Zero : c.Mantissa << (c.Exponent - exponent);
            return new ExactMeshVector(Scaled(v[0]), Scaled(v[1]), Scaled(v[2]));
        }
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) ExtendedSegment(Vector3d[] corners)
    {
        // Pick the extrema of the collinear corners on a varying axis.
        foreach (var axis in new Func<Vector3d, double>[] { p => p.X, p => p.Y, p => p.Z })
        {
            var min = corners.MinBy(axis);
            var max = corners.MaxBy(axis);
            if (min != max) return (SceneTopology.Lines, [min, max], Array.Empty<int>());
        }

        return (SceneTopology.Points, [corners[0]], Array.Empty<int>());
    }

    // No triangulation of the placed corners keeps the sweep's winding, so draw its outline instead.
    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) OutlineLinePoint(Vector3d[] corners)
    {
        var indices = new List<int>(8);
        for (int i = 0; i < corners.Length; i++)
        {
            int j = (i + 1) % corners.Length;
            if (corners[i] != corners[j]) indices.AddRange([i, j]);
        }

        return (SceneTopology.Lines, corners, indices);
    }

    // Thickness normals are directions. Measure them after a power-of-two scale so finite tiny or huge
    // components keep their direction; zero and non-finite normals are rejected. The unit direction is
    // normal * 2^exponent * inverseLength, returned as factors so that no component is rounded away.
    private static bool TryNormalization(DwgPoint3D normal, out int exponent, out double inverseLength)
    {
        exponent = 0;
        inverseLength = 0;
        double magnitude = Math.Max(Math.Abs(normal.X), Math.Max(Math.Abs(normal.Y), Math.Abs(normal.Z)));
        if (!(magnitude > 0) || !double.IsFinite(magnitude)) return false;

        exponent = -Math.ILogB(magnitude) - 1;
        var scaled = new Vector3d(Math.ScaleB(normal.X, exponent), Math.ScaleB(normal.Y, exponent), Math.ScaleB(normal.Z, exponent));
        inverseLength = 1 / scaled.Length;
        return true;
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildArc(double[] g, Affine3d t, double scale)
    {
        var vertices = TransformVertices(ArcVertices(g), t, scale);
        return (SceneTopology.Lines, vertices, SharedIndices(vertices.Length, closed: false));
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildPolyline(double[] g, DwgPoint3D? extrusion, Affine3d t, double scale)
    {
        // LWPOLYLINE coordinates, bulges and elevation are in OCS. Lift the complete
        // curve into the parent coordinate system before applying an INSERT transform.
        t = WithOcs(t, extrusion);

        int count = (g.Length - 2) / 3;
        if (count < 2) return null;

        bool closed = g[0] != 0.0;
        double z = g[1];
        var vertices = new List<Vector3d>(count);
        var indices = new List<int>(count * 2);

        int segments = closed ? count : count - 1;
        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % count;
            double x1 = g[2 + i * 3], y1 = g[2 + i * 3 + 1], bulge = g[2 + i * 3 + 2];
            double x2 = g[2 + next * 3], y2 = g[2 + next * 3 + 1];

            if (Math.Abs(bulge) < 1e-12)
            {
                int a = vertices.Count;
                vertices.Add(t.Apply(new Vector3d(x1, y1, z)) * scale);
                vertices.Add(t.Apply(new Vector3d(x2, y2, z)) * scale);
                indices.Add(a);
                indices.Add(a + 1);
            }
            else
            {
                AppendBulgeSegments(vertices, indices, x1, y1, x2, y2, z, bulge, t, scale);
            }
        }

        return vertices.Count >= 2 ? (SceneTopology.Lines, vertices.ToArray(), indices) : null;
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildVertexStrip(
        double[] g, Affine3d t, double scale, bool allowClosed)
    {
        int count = (g.Length - 1) / 3;
        if (count < 2) return null;

        bool closed = allowClosed && g[0] != 0.0;
        var vertices = new Vector3d[count];
        for (int i = 0; i < count; i++)
        {
            vertices[i] = t.Apply(new Vector3d(g[1 + i * 3], g[1 + i * 3 + 1], g[1 + i * 3 + 2])) * scale;
        }

        return (SceneTopology.Lines, vertices, SharedIndices(count, closed));
    }

    private static Vector3d LiftHatchPoint(DwgPoint2D pt, double elevation, Vector3d ax, Vector3d ay, Vector3d az, Affine3d t, double scale)
    {
        var wcs = ax * pt.X + ay * pt.Y + az * elevation;
        return t.Apply(wcs) * scale;
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildHatchOutline(DwgHatchData hatch, Affine3d t, double scale)
    {
        var (ax, ay, az) = OcsAxes.Basis(new Vector3d(hatch.Extrusion.X, hatch.Extrusion.Y, hatch.Extrusion.Z), 0);
        var vertices = new List<Vector3d>();
        var indices = new List<int>();
        foreach (var loop in hatch.Loops)
        {
            if (loop.Points.Count < 2) continue;

            int first = vertices.Count;
            foreach (var p in loop.Points)
            {
                vertices.Add(LiftHatchPoint(p, hatch.Elevation, ax, ay, az, t, scale));
            }

            int segs = loop.IsClosed ? loop.Points.Count : loop.Points.Count - 1;
            for (int i = 0; i < segs; i++)
            {
                indices.Add(first + i);
                indices.Add(first + ((i + 1) % loop.Points.Count));
            }
        }

        return indices.Count >= 2 ? (SceneTopology.Lines, vertices.ToArray(), indices) : null;
    }

    private static (SceneTopology topology, Vector3d[] vertices, IReadOnlyList<int> indices)? BuildHatchSolidFill(
        DwgHatchData hatch, Affine3d t, double scale)
    {
        if (HatchFill.Triangulate(hatch) is not { } fill) return null;

        var (ax, ay, az) = OcsAxes.Basis(new Vector3d(hatch.Extrusion.X, hatch.Extrusion.Y, hatch.Extrusion.Z), 0);
        var worldNormal = t.ApplyVector(az);
        double normalLen = worldNormal.Length;
        var offset = (normalLen > 1e-12 ? worldNormal / normalLen : Vector3d.UnitZ) * HatchFillOffset;
        var vertices = fill.Vertices.Select(p => LiftHatchPoint(p, hatch.Elevation, ax, ay, az, t, scale) - offset).ToArray();
        return (SceneTopology.Triangles, vertices, fill.Indices);
    }

    private static void AppendBulgeSegments(
        List<Vector3d> vertices,
        List<int> indices,
        double x1, double y1, double x2, double y2, double z, double bulge,
        Affine3d t, double scale)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double chord = double.Hypot(dx, dy);
        if (chord <= 1e-15) return;

        double theta = 4.0 * Math.Atan(bulge);
        double radius = chord * (1.0 + bulge * bulge) / (4.0 * Math.Abs(bulge));
        double h = chord * (1.0 - bulge * bulge) / (4.0 * bulge);
        double cx = (x1 + x2) * 0.5 - h * (dy / chord);
        double cy = (y1 + y2) * 0.5 + h * (dx / chord);
        double start = Math.Atan2(y1 - cy, x1 - cx);

        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(theta) / ArcRadiansPerSegment), MinArcSegments, CircleSegments * 4);
        int first = vertices.Count;
        vertices.Add(t.Apply(new Vector3d(x1, y1, z)) * scale);
        for (int s = 1; s < steps; s++)
        {
            double angle = start + theta * s / steps;
            vertices.Add(t.Apply(new Vector3d(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle), z)) * scale);
        }

        vertices.Add(t.Apply(new Vector3d(x2, y2, z)) * scale);
        for (int s = 0; s < steps; s++)
        {
            indices.Add(first + s);
            indices.Add(first + s + 1);
        }
    }

    internal static Vector3d[]? PaperBulgedPolylineOutline(double[] geometry, DwgPoint3D? extrusion, double scale)
    {
        if (geometry.Any(value => !double.IsFinite(value))) return null;
        for (int i = 2; i < geometry.Length; i += 3)
        {
            int next = i + 3 < geometry.Length ? i + 3 : 2;
            if (Math.Abs(geometry[i + 2]) >= 1e-12 &&
                double.Hypot(geometry[next] - geometry[i], geometry[next + 1] - geometry[i + 1]) <= 1e-15)
                return null;
        }
        return BuildPolyline(geometry, extrusion, Affine3d.Identity, scale)?.Item2;
    }

    internal static Vector3d[]? PaperEllipseOutline(double[] g, double scale)
    {
        // A viewport boundary is a full, planar ellipse, not an elliptical arc or a tilted projection.
        if (g[5] != 0 || g[9] != 0 || g[10] != 0 || !double.IsFinite(g[11]) || g[11] == 0 ||
            g[3] == 0 && g[4] == 0 || !(g[6] > 0 && g[6] <= 1) ||
            !double.IsFinite(g[7]) || !double.IsFinite(g[8]))
            return null;
        return ArcAngles.PositiveAngle(g[7]) == ArcAngles.PositiveAngle(g[8])
            ? BuildEllipse(g, Affine3d.Identity, scale)?.Item2
            : null;
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildEllipse(double[] g, Affine3d t, double scale)
    {
        double cx = g[0], cy = g[1], cz = g[2];
        double mx = g[3], my = g[4], mz = g[5];
        if (!EllipseAxes.TryGetMinor(g, out var minor)) return null;

        double nx = minor.X, ny = minor.Y, nz = minor.Z;
        var (start, span) = ArcAngles.Normalize(g[7], g[8]);
        bool closed = span >= Math.Tau - 1e-9;
        int steps = closed ? CircleSegments : Math.Clamp((int)Math.Ceiling(span / ArcRadiansPerSegment), MinArcSegments, CircleSegments * 4);
        var vertices = new Vector3d[closed ? steps : steps + 1];
        for (int i = 0; i < vertices.Length; i++)
        {
            double angle = start + span * i / steps;
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            vertices[i] = t.Apply(new Vector3d(cx + mx * cos + nx * sin, cy + my * cos + ny * sin, cz + mz * cos + nz * sin)) * scale;
        }

        return (SceneTopology.Lines, vertices, SharedIndices(vertices.Length, closed));
    }

    // Corner pairs of the visible 3DFACE edges, indexed by the four-bit invisible-edge mask.
    // Triangles repeat corner 3, so their closing edge joins corner 2 to corner 0 and the repeated corner edge is dropped.
    private static readonly int[][] QuadFaceEdgePairs = BuildFaceEdgePairs(4);
    private static readonly int[][] TriangleFaceEdgePairs = BuildFaceEdgePairs(3);

    private static int[][] BuildFaceEdgePairs(int corners)
    {
        var tables = new int[16][];
        for (int mask = 0; mask < tables.Length; mask++)
        {
            var pairs = new List<int>();
            for (int edge = 0; edge < 4; edge++)
            {
                if ((mask & (1 << edge)) != 0) continue;
                int from = Math.Min(edge, corners - 1);
                int to = Math.Min((edge + 1) % 4, corners - 1);
                if (from != to) pairs.AddRange([from, to]);
            }

            tables[mask] = [.. pairs];
        }

        return tables;
    }

    // Shares the precomputed pairs unless an edge joins two equal points; only those faces allocate a filtered list.
    private static IReadOnlyList<int> FaceEdgePairs(Vector3d[] vertices, byte invisibleEdges)
    {
        int[] pairs = (vertices.Length == 3 ? TriangleFaceEdgePairs : QuadFaceEdgePairs)[invisibleEdges & 0x0F];
        bool degenerate = false;
        for (int i = 0; i < pairs.Length && !degenerate; i += 2)
        {
            degenerate = vertices[pairs[i]] == vertices[pairs[i + 1]];
        }

        if (!degenerate) return pairs;

        var kept = new List<int>(pairs.Length);
        for (int i = 0; i < pairs.Length; i += 2)
        {
            if (vertices[pairs[i]] != vertices[pairs[i + 1]]) kept.AddRange([pairs[i], pairs[i + 1]]);
        }

        return kept;
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildQuad(double[] g, Affine3d t, double scale, bool bowtieOrder)
    {
        var p0 = t.Apply(new Vector3d(g[0], g[1], g[2])) * scale;
        var p1 = t.Apply(new Vector3d(g[3], g[4], g[5])) * scale;
        var p2 = t.Apply(new Vector3d(g[6], g[7], g[8])) * scale;
        // SOLID and 3DFACE encode a triangle by repeating its third corner.
        // Preserve the stored entity but do not emit a duplicate vertex or a zero-area second triangle.
        if (g[6] == g[9] && g[7] == g[10] && g[8] == g[11])
        {
            return (SceneTopology.Triangles, [p0, p1, p2], [0, 1, 2]);
        }

        var p3 = t.Apply(new Vector3d(g[9], g[10], g[11])) * scale;
        Vector3d[] vertices = bowtieOrder ? [p0, p1, p3, p2] : [p0, p1, p2, p3];
        int[] indices = [0, 1, 2, 0, 2, 3];
        return (SceneTopology.Triangles, vertices, indices);
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildPolyface(
        DwgPolyfaceMeshData mesh, Affine3d transform, double scale, List<(int From, int To)>? edges)
        => mesh.Faces.Count == 0 ? null : BuildMesh(mesh.Vertices, PolyfaceFaces(mesh.Faces), transform, scale, edges);

    private static IEnumerable<(int Vertex1, int Vertex2, int Vertex3, int Vertex4)> PolyfaceFaces(
        IReadOnlyList<DwgPolyfaceFace> faces)
    {
        foreach (var face in faces)
        {
            // Writers also store a triangle like a 3DFACE, with its third vertex repeated.
            // The edge between the two is a point, so the fourth index holds the flag of the closing edge.
            yield return Math.Abs((int)face.Vertex3) == Math.Abs((int)face.Vertex4)
                ? (face.Vertex1, face.Vertex2, face.Vertex4, 0)
                : (face.Vertex1, face.Vertex2, face.Vertex3, face.Vertex4);
        }
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildPolygonMesh(
        DwgPolygonMeshData mesh, Affine3d transform, double scale, List<(int From, int To)>? edges)
    {
        int m = mesh.MVertexCount, n = mesh.NVertexCount;
        // Only the stored, unsmoothed rectangular grid is reconstructible. Other
        // vertex roles may describe a fitted surface rather than its control grid.
        if (mesh.CurveType != 0 || (mesh.Flags & ~(1 | 16 | 32 | 128)) != 0
            || m < 2 || n < 2 || (long)m * n != mesh.Vertices.Count
            || mesh.VertexFlags.Count != mesh.Vertices.Count || mesh.VertexFlags.Any(flag => flag != 64))
            return null;
        bool closedM = (mesh.Flags & 1) != 0, closedN = (mesh.Flags & 32) != 0;
        // A closed axis with two stored rows visits the same cell in both windings.
        // Draw that cell once; the reverse wrap would add a second, opposing surface.
        int cellsM = closedM ? (m == 2 ? 1 : m) : m - 1;
        int cellsN = closedN ? (n == 2 ? 1 : n) : n - 1;
        if ((long)cellsM * cellsN > int.MaxValue / 6)
            return null;
        return BuildMesh(mesh.Vertices, PolygonCells(mesh.Vertices, m, n, cellsM, cellsN),
            transform, scale, edges, polygonGrid: true);
    }

    private static IEnumerable<(int Vertex1, int Vertex2, int Vertex3, int Vertex4)> PolygonCells(
        IReadOnlyList<DwgPoint3D> vertices, int mCount, int nCount, int cellsM, int cellsN)
        => PolygonFaces(mCount, nCount, cellsM, cellsN).Where(face => !CollapsesToLineOrPoint(vertices, face));

    // A repeated seam vertex can make a stored cell span only one line or point.
    // It has no surface and must not reject the rest of the grid.
    private static bool CollapsesToLineOrPoint(
        IReadOnlyList<DwgPoint3D> vertices, (int Vertex1, int Vertex2, int Vertex3, int Vertex4) face)
    {
        var a = Source(face.Vertex1);
        var b = Source(face.Vertex2);
        var c = Source(face.Vertex3);
        var d = Source(face.Vertex4);
        if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c) || !IsFinite(d))
            return false;
        if (CertifiedArea(a, b, c) || CertifiedArea(a, c, d)
            || CertifiedArea(a, b, d) || CertifiedArea(b, c, d))
            return false;
        int exponent = ExactMeshVector.CommonExponent(a, b, c, d);
        var ea = ExactMeshVector.From(a, exponent);
        var eb = ExactMeshVector.From(b, exponent);
        var ec = ExactMeshVector.From(c, exponent);
        var ed = ExactMeshVector.From(d, exponent);
        return ExactMeshVector.Normal(ea, eb, ec).IsZero && ExactMeshVector.Normal(ea, ec, ed).IsZero
            && ExactMeshVector.Normal(ea, eb, ed).IsZero && ExactMeshVector.Normal(eb, ec, ed).IsZero;

        Vector3d Source(int index)
        {
            var p = vertices[index - 1];
            return new Vector3d(p.X, p.Y, p.Z);
        }

        static bool CertifiedArea(Vector3d u, Vector3d v, Vector3d w)
        {
            var normal = MeshIntervalVector.Normal(u, v, w);
            return normal.X.Positive || normal.X.Negative
                || normal.Y.Positive || normal.Y.Negative
                || normal.Z.Positive || normal.Z.Negative;
        }
    }

    // The implicit grid uses int indices: unlike DWG polyface indices it need not
    // fit in signed 16 bits. Compute one cell on demand, without a face array.
    private static IEnumerable<(int Vertex1, int Vertex2, int Vertex3, int Vertex4)> PolygonFaces(
        int mCount, int nCount, int cellsM, int cellsN)
    {
        for (int m = 0; m < cellsM; m++)
        {
            int nextM = (m + 1) % mCount;
            for (int n = 0; n < cellsN; n++)
            {
                int nextN = (n + 1) % nCount;
                int a = m * nCount + n + 1, b = nextM * nCount + n + 1;
                int c = nextM * nCount + nextN + 1, d = m * nCount + nextN + 1;
                yield return (a, b, c, d);
            }
        }
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildMesh(
        IReadOnlyList<DwgPoint3D> sourceVertices, IEnumerable<(int Vertex1, int Vertex2, int Vertex3, int Vertex4)> faces,
        Affine3d transform, double scale, List<(int From, int To)>? edges, bool polygonGrid = false)
    {
        if (sourceVertices.Count == 0)
            return null;

        // Compact to referenced vertices; unused control points must not enlarge the scene bounds.
        var remap = new Dictionary<int, int>();
        var vertices = new List<Vector3d>();
        var localVertices = new List<Vector3d>();
        var indices = new List<int>();
        // Let each retained grid cell offer all its edges: a neighbour may have been skipped.
        var drawnEdges = polygonGrid && edges is not null
            ? new HashSet<(int From, int To)>(new MeshWireComparer(vertices))
            : null;
        if (!IsFinite(transform.XAxis) || !IsFinite(transform.YAxis) || !IsFinite(transform.ZAxis))
            return null;
        bool identity = transform == Affine3d.Identity;
        bool unchanged = identity && scale == 1;
        bool translationOnly = transform.XAxis == Vector3d.UnitX && transform.YAxis == Vector3d.UnitY
            && transform.ZAxis == Vector3d.UnitZ;
        int axisExponent = ExactMeshVector.CommonExponent(transform.XAxis, transform.YAxis, transform.ZAxis);
        var xAxis = ExactMeshVector.From(transform.XAxis, axisExponent);
        var yAxis = ExactMeshVector.From(transform.YAxis, axisExponent);
        var zAxis = ExactMeshVector.From(transform.ZAxis, axisExponent);
        var cofactorX = ExactMeshVector.Cross(yAxis, zAxis);
        var cofactorY = ExactMeshVector.Cross(zAxis, xAxis);
        var cofactorZ = ExactMeshVector.Cross(xAxis, yAxis);
        var cofactorXSigns = MeshAxisSigns.From(cofactorX);
        var cofactorYSigns = MeshAxisSigns.From(cofactorY);
        var cofactorZSigns = MeshAxisSigns.From(cofactorZ);
        var intervalFrame = translationOnly ? default : MeshIntervalFrame.From(transform);
        foreach (var face in faces)
        {
            int a = Map(face.Vertex1), b = Map(face.Vertex2), c = Map(face.Vertex3);
            bool triangle = face.Vertex4 == 0;
            int d = triangle ? c : Map(face.Vertex4);
            if (a < 0 || b < 0 || c < 0 || d < 0 || a == b || a == c || b == c
                || !triangle && (d == a || d == b || d == c))
                return null;

            int cellA = a, cellB = b, cellC = c, cellD = d;
            int edge1 = face.Vertex1, edge2 = face.Vertex2, edge3 = face.Vertex3;
            if (!triangle)
            {
                // A quad with adjacent corners at the same source position is a triangle:
                // either quad split would contain a zero-area half. Keep the cyclic order
                // and outgoing edge signs of the remaining triangle.
                bool ab = Coincident(a, b), bc = Coincident(b, c), cd = Coincident(c, d), da = Coincident(d, a);
                if (ab || bc || cd || da)
                {
                    int x, y, z;
                    if (ab)
                    {
                        (x, y, z) = (a, c, d);
                        (edge1, edge2, edge3) = (face.Vertex2, face.Vertex3, face.Vertex4);
                    }
                    else if (bc)
                    {
                        (x, y, z) = (a, b, d);
                        (edge1, edge2, edge3) = (face.Vertex1, face.Vertex3, face.Vertex4);
                    }
                    else if (cd)
                    {
                        (x, y, z) = (a, b, c);
                        (edge1, edge2, edge3) = (face.Vertex1, face.Vertex2, face.Vertex4);
                    }
                    else
                    {
                        (x, y, z) = (a, b, c);
                        (edge1, edge2, edge3) = (face.Vertex1, face.Vertex2, face.Vertex3);
                    }

                    int exponent = ExactMeshVector.CommonExponent(
                        localVertices[x], localVertices[y], localVertices[z]);
                    if (!ExactMeshVector.Normal(
                            ExactMeshVector.From(localVertices[x], exponent),
                            ExactMeshVector.From(localVertices[y], exponent),
                            ExactMeshVector.From(localVertices[z], exponent)).IsZero)
                    {
                        triangle = true;
                        (a, b, c, d) = (x, y, z, z);
                    }
                }
            }

            bool alternate = false;
            int localAxis = LocalPlaneAxis(localVertices[a], localVertices[b], localVertices[c], localVertices[d]);
            bool fast;
            if (translationOnly)
                fast = TryFastPolyfaceSplit(localVertices[a], localVertices[b], localVertices[c], localVertices[d],
                    vertices[a], vertices[b], vertices[c], vertices[d], triangle, unchanged, out alternate);
            else if (localAxis >= 0)
                fast = TryAxisAlignedPolyfaceSplit(localAxis,
                    localAxis == 0 ? cofactorXSigns : localAxis == 1 ? cofactorYSigns : cofactorZSigns,
                    localAxis == 0 ? intervalFrame.X : localAxis == 1 ? intervalFrame.Y : intervalFrame.Z,
                    localVertices[a], localVertices[b], localVertices[c], localVertices[d],
                    vertices[a], vertices[b], vertices[c], vertices[d], triangle, out alternate);
            else
                fast = TryFilteredSpatialSplit(localVertices[a], localVertices[b], localVertices[c], localVertices[d],
                    vertices[a], vertices[b], vertices[c], vertices[d], triangle, unchanged, out alternate, intervalFrame);
            if (fast)
            {
                // The filters prove the local split and winding of the placed triangles.
                if (triangle)
                    indices.AddRange([a, b, c]);
                else if (alternate)
                    indices.AddRange([a, b, d, b, c, d]);
                else
                    indices.AddRange([a, b, c, a, c, d]);
            }
            else
            {
                var local = ExactCorners(localVertices, a, b, c, d);
                var placed = unchanged ? local : ExactCorners(vertices, a, b, c, d);
                var abc = ExactMeshVector.Normal(local.A, local.B, local.C);
                if (triangle)
                {
                    if (!PreservesWinding(abc, ExactMeshVector.Normal(placed.A, placed.B, placed.C)))
                        return null;
                    indices.AddRange([a, b, c]);
                }
                else
                {
                    var acd = ExactMeshVector.Normal(local.A, local.C, local.D);
                    // Project onto the dominant coordinate plane of the oriented boundary.
                    // Folded faces can have obtuse triangle normals and still have valid winding.
                    var abd = ExactMeshVector.Normal(local.A, local.B, local.D);
                    var bcd = ExactMeshVector.Normal(local.B, local.C, local.D);
                    int axis = (abc + acd).DominantAxis;
                    // A folded boundary can cross in one projection but not another.
                    // Prefer the dominant projection; only search others if neither split
                    // works locally. Never choose a new projection just to repair placement.
                    if (!SameWinding(abc, acd, axis) && !SameWinding(abd, bcd, axis))
                    {
                        int secondAxis = (axis + 1) % 3, thirdAxis = (axis + 2) % 3;
                        if (SameWinding(abc, acd, secondAxis) || SameWinding(abd, bcd, secondAxis))
                            axis = secondAxis;
                        else if (SameWinding(abc, acd, thirdAxis) || SameWinding(abd, bcd, thirdAxis))
                            axis = thirdAxis;
                    }
                    // Even if all coordinate projections fail, a sharply folded A-C
                    // split is a surface when its triangles span different planes.
                    // They meet only along their common edge. Coplanar crossing faces
                    // still have no valid split, and placement must preserve the fold.
                    bool firstValid = SameWinding(abc, acd, axis)
                        || (!SameWinding(abd, bcd, axis) && !ExactMeshVector.Cross(abc, acd).IsZero);
                    if (firstValid && PreservesPair(abc, acd,
                            ExactMeshVector.Normal(placed.A, placed.B, placed.C),
                            ExactMeshVector.Normal(placed.A, placed.C, placed.D)))
                    {
                        indices.AddRange([a, b, c, a, c, d]);
                    }
                    // Only a planar face can change a previously selected diagonal without
                    // changing its source surface.
                    else if ((!firstValid || ExactMeshVector.Dot(abc, local.D - local.A).IsZero)
                        && SameWinding(abd, bcd, axis) && PreservesPair(abd, bcd,
                            ExactMeshVector.Normal(placed.A, placed.B, placed.D),
                            ExactMeshVector.Normal(placed.B, placed.C, placed.D)))
                    {
                        indices.AddRange([a, b, d, b, c, d]);
                    }
                    // Neither split survives. A grid cell with a valid stored boundary may
                    // still have lost only a pole side to placement.
                    else if (!polygonGrid || !(firstValid || SameWinding(abd, bcd, axis))
                        || !TryAddPoleTriangle([a, b, c, d], local, placed))
                    {
                        return null;
                    }
                }
            }

            // Signs control only the outgoing wire edges, not the filled surface.
            if (polygonGrid)
            {
                // Keep every original cell edge for paper viewports: a pole side is only
                // negligible for the surface, not for wire output when it lies in view.
                AddEdge(cellA, cellB, face.Vertex1);
                AddEdge(cellB, cellC, face.Vertex2);
                AddEdge(cellC, cellD, face.Vertex3);
                AddEdge(cellD, cellA, face.Vertex4);
            }
            else if (triangle)
            {
                AddEdge(a, b, edge1);
                AddEdge(b, c, edge2);
                AddEdge(c, a, edge3);
            }
            else
            {
                AddEdge(a, b, face.Vertex1);
                AddEdge(b, c, face.Vertex2);
                AddEdge(c, d, face.Vertex3);
                AddEdge(d, a, face.Vertex4);
            }
        }

        // Every cell of a polygon grid may collapse to a line or point, which leaves no surface.
        if (indices.Count == 0)
            return null;
        return (SceneTopology.Triangles, vertices.ToArray(), indices);

        int Map(int index)
        {
            int source = Math.Abs(index) - 1;
            if ((uint)source >= (uint)sourceVertices.Count)
                return -1;
            if (remap.TryGetValue(source, out int mapped))
                return mapped;

            var p = sourceVertices[source];
            var local = new Vector3d(p.X, p.Y, p.Z);
            var vertex = transform.Apply(local) * scale;
            if (!IsFinite(local) || !IsFinite(vertex))
                return -1;
            remap.Add(source, mapped = vertices.Count);
            vertices.Add(vertex);
            localVertices.Add(local);
            return mapped;
        }

        bool Coincident(int first, int second) =>
            localVertices[first].X == localVertices[second].X
            && localVertices[first].Y == localVertices[second].Y
            && localVertices[first].Z == localVertices[second].Z;

        // Placement may round a pole side away on one axis and leave a remainder on another.
        // Allow one interval at the ends' largest coordinate: each endpoint can round by
        // half an interval in opposite directions when the side straddles a midpoint.
        static bool PlacedTogether(Vector3d first, Vector3d second)
        {
            double largest = Math.Max(Extent(first), Extent(second));
            return Extent(second - first) <= largest - Math.BitDecrement(largest);

            static double Extent(Vector3d v) => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        }

        // Draws the triangle that remains when two adjacent corners are placed together,
        // provided the triangles lost with that side held no material area after scaling.
        bool TryAddPoleTriangle(int[] corners,
            (ExactMeshVector A, ExactMeshVector B, ExactMeshVector C, ExactMeshVector D) local,
            (ExactMeshVector A, ExactMeshVector B, ExactMeshVector C, ExactMeshVector D) placed)
        {
            ExactMeshVector[] source = [local.A, local.B, local.C, local.D];
            ExactMeshVector[] target = [placed.A, placed.B, placed.C, placed.D];
            for (int first = 0; first < 4; first++)
            {
                int second = (first + 1) % 4;
                if (!PlacedTogether(vertices[corners[first]], vertices[corners[second]]))
                    continue;

                // Keep the same corners as for a side that coincides in the source.
                int dropped = Math.Max(first, second);
                int y = dropped == 1 ? 2 : 1, z = dropped == 3 ? 2 : 3;
                var kept = TransformNormal(ExactMeshVector.Normal(source[0], source[y], source[z]));
                if (ExactMeshVector.Dot(kept, ExactMeshVector.Normal(target[0], target[y], target[z])).Sign <= 0)
                    continue;

                // A source split puts the lost side in a triangle with either other corner.
                // Compare unrounded placed areas; a nonuniform INSERT can enlarge a sliver.
                var area = ExactMeshVector.Dot(kept, kept);
                if (!Negligible((first + 2) % 4) || !Negligible((first + 3) % 4))
                    continue;
                indices.AddRange([corners[0], corners[y], corners[z]]);
                return true;

                bool Negligible(int third)
                {
                    var lost = TransformNormal(ExactMeshVector.Normal(source[first], source[second], source[third]));
                    // Squared normals: an area ratio of at most 2^-40.
                    return ExactMeshVector.Dot(lost, lost) << 80 <= area;
                }
            }

            return false;
        }

        static (ExactMeshVector A, ExactMeshVector B, ExactMeshVector C, ExactMeshVector D) ExactCorners(
            List<Vector3d> points, int a, int b, int c, int d)
        {
            int exponent = ExactMeshVector.CommonExponent(points[a], points[b], points[c], points[d]);
            return (ExactMeshVector.From(points[a], exponent), ExactMeshVector.From(points[b], exponent),
                ExactMeshVector.From(points[c], exponent), ExactMeshVector.From(points[d], exponent));
        }

        static bool SameWinding(ExactMeshVector first, ExactMeshVector second, int axis)
        {
            int sign = first.Component(axis).Sign;
            return sign != 0 && sign == second.Component(axis).Sign;
        }

        // Exact cofactor transform, without translation or rounding of placed vertices.
        // Positive unit scaling does not alter the direction or relative area.
        ExactMeshVector TransformNormal(ExactMeshVector local)
            => cofactorX * local.X + cofactorY * local.Y + cofactorZ * local.Z;

        bool PreservesWinding(ExactMeshVector local, ExactMeshVector placed)
            => ExactMeshVector.Dot(TransformNormal(local), placed).Sign > 0;

        bool PreservesPair(ExactMeshVector first, ExactMeshVector second,
            ExactMeshVector placedFirst, ExactMeshVector placedSecond)
        {
            if (!PreservesWinding(first, placedFirst) || !PreservesWinding(second, placedSecond))
                return false;

            // Each triangle can face its expected normal yet rounding can flatten the fold.
            // Coplanar triangles sharing a diagonal overlap if their oriented normals oppose.
            return ExactMeshVector.Dot(placedFirst, placedSecond).Sign >= 0
                || !ExactMeshVector.Cross(placedFirst, placedSecond).IsZero;
        }

        void AddEdge(int from, int to, int signed)
        {
            if (edges is not null && signed > 0 && from != to && (drawnEdges?.Add((from, to)) ?? true))
                edges.Add((from, to));
        }
    }

    // Store only vertex indices in the set. Compare placed positions so distinct
    // records along a repeated seam still share a wire. Positions never change after insertion.
    private sealed class MeshWireComparer(List<Vector3d> vertices) : IEqualityComparer<(int From, int To)>
    {
        public bool Equals((int From, int To) x, (int From, int To) y)
            => (SamePosition(x.From, y.From) && SamePosition(x.To, y.To))
                || (SamePosition(x.From, y.To) && SamePosition(x.To, y.From));

        public int GetHashCode((int From, int To) edge)
        {
            int from = vertices[edge.From].GetHashCode(), to = vertices[edge.To].GetHashCode();
            return from < to ? HashCode.Combine(from, to) : HashCode.Combine(to, from);
        }

        private bool SamePosition(int a, int b) => a == b || vertices[a].Equals(vertices[b]);
    }

    // For translation-only placement, ordinary well-conditioned faces can be decided
    // by conservative sign filters, including ordinary conversion to metres.
    // Other placements use the spatial interval filter. Uncertain signs use exact arithmetic.
    private static bool TryFastPolyfaceSplit(Vector3d a, Vector3d b, Vector3d c, Vector3d d,
        Vector3d pa, Vector3d pb, Vector3d pc, Vector3d pd, bool triangle, bool unchanged, out bool alternate)
    {
        alternate = false;
        if (triangle && unchanged)
            return Orient(a.X, a.Y, b.X, b.Y, c.X, c.Y) != 0
                || Orient(a.Y, a.Z, b.Y, b.Z, c.Y, c.Z) != 0
                || Orient(a.Z, a.X, b.Z, b.X, c.Z, c.X) != 0;

        int axis = LocalPlaneAxis(a, b, c, d);
        if (axis < 0)
            return TryFilteredSpatialSplit(a, b, c, d, pa, pb, pc, pd, triangle, unchanged, out alternate);

        int first = ProjectedOrient(axis, a, b, c);
        if (triangle)
            return first != 0 && first == ProjectedOrient(axis, pa, pb, pc);
        int second = ProjectedOrient(axis, a, c, d);
        // An uncertain preferred split must fall back even when the alternate is reliable:
        // the exact preferred split might be valid.
        if (first == 0 || second == 0)
            return false;
        if (first == second)
            return unchanged || first == ProjectedOrient(axis, pa, pb, pc) && second == ProjectedOrient(axis, pa, pc, pd);
        first = ProjectedOrient(axis, a, b, d);
        second = ProjectedOrient(axis, b, c, d);
        alternate = first != 0 && first == second
            && (unchanged || first == ProjectedOrient(axis, pa, pb, pd) && second == ProjectedOrient(axis, pb, pc, pd));
        return alternate;
    }

    private static int LocalPlaneAxis(Vector3d a, Vector3d b, Vector3d c, Vector3d d)
    {
        if (a.X == b.X && a.X == c.X && a.X == d.X) return 0;
        if (a.Y == b.Y && a.Y == c.Y && a.Y == d.Y) return 1;
        if (a.Z == b.Z && a.Z == c.Z && a.Z == d.Z) return 2;
        return -1;
    }

    private static int ProjectedOrient(int axis, Vector3d u, Vector3d v, Vector3d w) => axis switch
    {
        0 => Orient(u.Y, u.Z, v.Y, v.Z, w.Y, w.Z),
        1 => Orient(u.Z, u.X, v.Z, v.X, w.Z, w.X),
        _ => Orient(u.X, u.Y, v.X, v.Y, w.X, w.Y),
    };

    // A face in a coordinate plane has a single local normal component, so its split
    // orientation is decided by 2D projected signs. Placement maps that component along
    // one exact cofactor axis; matching every nonzero placed component sign certifies
    // the placed winding and excludes coplanar opposition without interval normals.
    private static bool TryAxisAlignedPolyfaceSplit(int axis, MeshAxisSigns cofactor,
        MeshIntervalVector cofactorBounds,
        Vector3d a, Vector3d b, Vector3d c, Vector3d d,
        Vector3d pa, Vector3d pb, Vector3d pc, Vector3d pd, bool triangle, out bool alternate)
    {
        alternate = false;
        if (cofactor.IsZero)
            return false;
        int first = ProjectedOrient(axis, a, b, c);
        if (triangle)
            return first != 0 && Certifies(pa, pb, pc, first, cofactor, cofactorBounds);
        int second = ProjectedOrient(axis, a, c, d);
        if (first == 0 || second == 0)
            return false;
        if (first == second)
            return Certifies(pa, pb, pc, first, cofactor, cofactorBounds)
                && Certifies(pa, pc, pd, second, cofactor, cofactorBounds);
        int alternateFirst = ProjectedOrient(axis, a, b, d);
        int alternateSecond = ProjectedOrient(axis, b, c, d);
        if (alternateFirst == 0 || alternateFirst != alternateSecond
            || !Certifies(pa, pb, pd, alternateFirst, cofactor, cofactorBounds)
            || !Certifies(pb, pc, pd, alternateSecond, cofactor, cofactorBounds))
            return false;
        alternate = true;
        return true;

        static bool Certifies(Vector3d u, Vector3d v, Vector3d w, int localSign, MeshAxisSigns cofactor,
            MeshIntervalVector cofactorBounds)
        {
            for (int component = 0; component < 3; component++)
            {
                int sign = cofactor.Component(component);
                if (sign == 0)
                    continue;
                int placed = ProjectedOrient(component, u, v, w);
                if (placed == 0)
                {
                    // A tiny component can round away while the dot product is clear.
                    // The local magnitude is irrelevant; both triangles of the chosen
                    // split face the same signed cofactor and so cannot oppose each other.
                    var dot = MeshIntervalVector.Dot(cofactorBounds, MeshIntervalVector.Normal(u, v, w));
                    return localSign > 0 ? dot.Positive : dot.Negative;
                }
                if (placed != localSign * sign)
                    return false;
            }
            return true;
        }
    }

    private static int Orient(double ax, double ay, double bx, double by, double cx, double cy)
    {
        double ux = bx - ax, uy = by - ay, vx = cx - ax, vy = cy - ay;
        double p = ux * vy, q = uy * vx, det = p - q;
        // Exclude underflow/overflow before bounding the rounding error of two
        // differences and a multiplication per product, then the final subtraction.
        const double minNormal = 2.2250738585072014e-308;
        if (!Safe(ux) || !Safe(uy) || !Safe(vx) || !Safe(vy) ||
            !Safe(p) || !Safe(q) || !Safe(det) ||
            p == 0 && ux != 0 && vy != 0 || q == 0 && uy != 0 && vx != 0)
            return 0;
        double sum = Math.Abs(p) + Math.Abs(q);
        // 32 times binary64 unit roundoff is conservative for these operations.
        return Math.Abs(det) > 3.552713678800501e-15 * sum ? Math.Sign(det) : 0;

        static bool Safe(double value) =>
            double.IsFinite(value) && (value == 0 || Math.Abs(value) >= minNormal);
    }

    // Enclose cross products and dot products using outward-rounded intervals.
    // A tied dominant axis is harmless if every possible dominant axis agrees.
    // This admits tilted planar grids without accepting uncertain winding.
    private static bool TryFilteredSpatialSplit(Vector3d a, Vector3d b, Vector3d c, Vector3d d,
        Vector3d pa, Vector3d pb, Vector3d pc, Vector3d pd, bool triangle, bool unchanged,
        out bool alternate, MeshIntervalFrame? intervalFrame = null)
    {
        alternate = false;
        var first = MeshIntervalVector.Normal(a, b, c);
        if (triangle)
        {
            var placedTriangle = unchanged ? first : MeshIntervalVector.Normal(pa, pb, pc);
            return MeshIntervalVector.Dot(intervalFrame?.ApplyNormal(first) ?? first, placedTriangle).Positive;
        }
        var second = MeshIntervalVector.Normal(a, c, d);
        // Certify the local preferred split before computing placed normals: an invalid
        // diagonal such as a crossing concave quad needs exact arithmetic either way.
        var boundary = first + second;
        double largest = LargestBoundary(boundary);
        if (largest > 0 && Agrees(first, second, boundary, largest))
        {
            var placedFirst = unchanged ? first : MeshIntervalVector.Normal(pa, pb, pc);
            var placedSecond = unchanged ? second : MeshIntervalVector.Normal(pa, pc, pd);
            return CertifiesPlacedPair(first, second, placedFirst, placedSecond);
        }
        // A preferred diagonal crossing in every possible dominant projection cannot
        // be the local split, so an alternate diagonal agreeing in those projections
        // can use the placed checks without repeating the local work exactly.
        if (!RulesOut(first, second, boundary, largest))
            return false;
        var third = MeshIntervalVector.Normal(a, b, d);
        var fourth = MeshIntervalVector.Normal(b, c, d);
        if (!Agrees(third, fourth, boundary, largest))
            return false;
        var placedThird = unchanged ? third : MeshIntervalVector.Normal(pa, pb, pd);
        var placedFourth = unchanged ? fourth : MeshIntervalVector.Normal(pb, pc, pd);
        if (!CertifiesPlacedPair(third, fourth, placedThird, placedFourth))
            return false;
        alternate = true;
        return true;

        bool CertifiesPlacedPair(MeshIntervalVector localFirst, MeshIntervalVector localSecond,
            MeshIntervalVector placedFirst, MeshIntervalVector placedSecond)
        {
            // A common certified component sign, a positive dot product, or a certified
            // nonzero cross product rules out coplanar opposing triangles. Inconclusive
            // signs use exact arithmetic.
            if (!NonOpposing(placedFirst, placedSecond))
                return false;
            if (!MeshIntervalVector.Dot(intervalFrame?.ApplyNormal(localFirst) ?? localFirst, placedFirst).Positive)
                return false;
            return MeshIntervalVector.Dot(intervalFrame?.ApplyNormal(localSecond) ?? localSecond, placedSecond).Positive;
        }

        static double LargestBoundary(MeshIntervalVector value) =>
            Math.Max(value.X.MinAbs, Math.Max(value.Y.MinAbs, value.Z.MinAbs));

        static bool NonOpposing(MeshIntervalVector u, MeshIntervalVector v)
        {
            if (CommonSign(u, v) || MeshIntervalVector.Dot(u, v).Positive)
                return true;
            var cross = MeshIntervalVector.Cross(u, v);
            return cross.X.Positive || cross.X.Negative || cross.Y.Positive || cross.Y.Negative
                || cross.Z.Positive || cross.Z.Negative;
        }

        static bool CommonSign(MeshIntervalVector u, MeshIntervalVector v) =>
            u.X.Positive && v.X.Positive || u.X.Negative && v.X.Negative ||
            u.Y.Positive && v.Y.Positive || u.Y.Negative && v.Y.Negative ||
            u.Z.Positive && v.Z.Positive || u.Z.Negative && v.Z.Negative;

        static bool Agrees(MeshIntervalVector u, MeshIntervalVector v, MeshIntervalVector boundary, double largest) =>
            AgreesComponent(u.X, v.X, boundary.X, largest)
            && AgreesComponent(u.Y, v.Y, boundary.Y, largest)
            && AgreesComponent(u.Z, v.Z, boundary.Z, largest);

        static bool AgreesComponent(MeshInterval u, MeshInterval v, MeshInterval boundary, double largest) =>
            boundary.MaxAbs < largest || u.Positive && v.Positive || u.Negative && v.Negative;

        static bool RulesOut(MeshIntervalVector u, MeshIntervalVector v, MeshIntervalVector boundary, double largest) =>
            RulesOutComponent(u.X, v.X, boundary.X, largest)
            && RulesOutComponent(u.Y, v.Y, boundary.Y, largest)
            && RulesOutComponent(u.Z, v.Z, boundary.Z, largest);

        static bool RulesOutComponent(MeshInterval u, MeshInterval v, MeshInterval boundary, double largest) =>
            boundary.MaxAbs < largest || u.Positive && v.Negative || u.Negative && v.Positive;
    }

    private readonly record struct MeshInterval(double Low, double High)
    {
        public bool Positive => double.IsFinite(Low) && double.IsFinite(High) && Low > 0;
        public bool Negative => double.IsFinite(Low) && double.IsFinite(High) && High < 0;
        public double MinAbs => Positive ? Low : Negative ? -High : 0;
        public double MaxAbs => Math.Max(Math.Abs(Low), Math.Abs(High));
        private bool IsZero => Low == 0 && High == 0;
        private bool IsFinite => double.IsFinite(Low) && double.IsFinite(High);

        private static MeshInterval Enclose(double low, double high) =>
            new(Math.BitDecrement(low), Math.BitIncrement(high));

        // Outward rounding never yields a single point, so [0, 0] is always an exact zero.
        // Most edge offsets and INSERT cofactors vanish exactly and need no widening.
        // A product that only rounds to zero may have underflowed and is still widened.
        public static MeshInterval operator +(MeshInterval a, MeshInterval b) =>
            a.IsZero ? b : b.IsZero ? a : Enclose(a.Low + b.Low, a.High + b.High);

        public static MeshInterval operator -(MeshInterval a, MeshInterval b)
        {
            if (b.IsZero)
                return a;
            if (a.IsZero)
                return new(-b.High, -b.Low);
            // Equal finite coordinates differ by exactly zero.
            if (a.Low == a.High && b.Low == b.High && a.Low == b.Low && a.IsFinite)
                return new(0, 0);
            return Enclose(a.Low - b.High, a.High - b.Low);
        }

        public static MeshInterval operator *(MeshInterval a, MeshInterval b)
        {
            if (a.IsZero && b.IsFinite || b.IsZero && a.IsFinite)
                return new(0, 0);
            double p = a.Low * b.Low, q = a.Low * b.High, r = a.High * b.Low, s = a.High * b.High;
            return Enclose(Math.Min(Math.Min(p, q), Math.Min(r, s)), Math.Max(Math.Max(p, q), Math.Max(r, s)));
        }
    }

    private readonly record struct MeshIntervalVector(MeshInterval X, MeshInterval Y, MeshInterval Z)
    {
        public static MeshIntervalVector Point(Vector3d p) => new(new(p.X, p.X), new(p.Y, p.Y), new(p.Z, p.Z));
        public static MeshIntervalVector operator +(MeshIntervalVector a, MeshIntervalVector b) =>
            new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static MeshIntervalVector operator -(MeshIntervalVector a, MeshIntervalVector b) =>
            new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static MeshIntervalVector operator *(MeshIntervalVector a, MeshInterval b) =>
            new(a.X * b, a.Y * b, a.Z * b);
        public static MeshIntervalVector Cross(MeshIntervalVector u, MeshIntervalVector v) =>
            new(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
        public static MeshIntervalVector Normal(Vector3d a, Vector3d b, Vector3d c) =>
            Cross(Point(b) - Point(a), Point(c) - Point(a));
        public static MeshInterval Dot(MeshIntervalVector a, MeshIntervalVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    }

    // Form the same cofactor matrix as the exact normal comparison, once per mesh.
    // Cofactors, rather than the linear map itself, also preserve reflected winding.
    private readonly record struct MeshIntervalFrame(MeshIntervalVector X, MeshIntervalVector Y, MeshIntervalVector Z)
    {
        public static MeshIntervalFrame From(Affine3d frame)
        {
            var x = MeshIntervalVector.Point(frame.XAxis);
            var y = MeshIntervalVector.Point(frame.YAxis);
            var z = MeshIntervalVector.Point(frame.ZAxis);
            return new(MeshIntervalVector.Cross(y, z), MeshIntervalVector.Cross(z, x), MeshIntervalVector.Cross(x, y));
        }

        public MeshIntervalVector ApplyNormal(MeshIntervalVector normal) => X * normal.X + Y * normal.Y + Z * normal.Z;
    }

    // Signs of the exact cofactor columns, enough to compare placed components of an
    // axis-aligned face without exact products.
    private readonly record struct MeshAxisSigns(int X, int Y, int Z)
    {
        public static MeshAxisSigns From(ExactMeshVector value) => new(value.X.Sign, value.Y.Sign, value.Z.Sign);
        public bool IsZero => X == 0 && Y == 0 && Z == 0;
        public int Component(int component) => component == 0 ? X : component == 1 ? Y : Z;
    }

    // Binary64 coordinates are exact dyadic rationals. Express each group in a common
    // power-of-two unit so cross products and winding comparisons use integer arithmetic,
    // including when subtracting a distant corner would round away a short edge.
    private readonly record struct ExactMeshVector(BigInteger X, BigInteger Y, BigInteger Z)
    {
        public static int CommonExponent(params Vector3d[] points)
        {
            int exponent = int.MaxValue;
            foreach (var p in points)
            {
                if (p.X != 0) exponent = Math.Min(exponent, Parts(p.X).Exponent);
                if (p.Y != 0) exponent = Math.Min(exponent, Parts(p.Y).Exponent);
                if (p.Z != 0) exponent = Math.Min(exponent, Parts(p.Z).Exponent);
            }
            return exponent == int.MaxValue ? 0 : exponent;
        }

        public static ExactMeshVector From(Vector3d point, int exponent) =>
            new(Integer(point.X, exponent), Integer(point.Y, exponent), Integer(point.Z, exponent));

        internal static (long Mantissa, int Exponent) Parts(double value)
        {
            int exponent = Math.Max(-1074, Math.ILogB(value) - 52);
            long mantissa = (long)Math.ScaleB(value, -exponent);
            int trailing = BitOperations.TrailingZeroCount((ulong)mantissa);
            return (mantissa >> trailing, exponent + trailing);
        }

        private static BigInteger Integer(double value, int exponent)
        {
            if (value == 0) return BigInteger.Zero;
            var (mantissa, power) = Parts(value);
            return new BigInteger(mantissa) << (power - exponent);
        }

        public bool IsZero => X.IsZero && Y.IsZero && Z.IsZero;

        public BigInteger Component(int axis) => axis == 0 ? X : axis == 1 ? Y : Z;

        public int DominantAxis =>
            BigInteger.Abs(X) >= BigInteger.Abs(Y) && BigInteger.Abs(X) >= BigInteger.Abs(Z) ? 0
                : BigInteger.Abs(Y) >= BigInteger.Abs(Z) ? 1 : 2;

        public static ExactMeshVector operator +(ExactMeshVector a, ExactMeshVector b) =>
            new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static ExactMeshVector operator -(ExactMeshVector a, ExactMeshVector b) =>
            new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static ExactMeshVector operator *(ExactMeshVector a, BigInteger b) =>
            new(a.X * b, a.Y * b, a.Z * b);

        public static ExactMeshVector Cross(ExactMeshVector a, ExactMeshVector b) =>
            new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public static BigInteger Dot(ExactMeshVector a, ExactMeshVector b) =>
            a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static ExactMeshVector Normal(ExactMeshVector a, ExactMeshVector b, ExactMeshVector c) =>
            Cross(b - a, c - a);
    }

    private static Vector3d[] LineVertices(double[] g) => [new(g[0], g[1], g[2]), new(g[3], g[4], g[5])];

    internal static Vector3d[] PaperCircleOutline(double[] geometry, DwgPoint3D? extrusion, double scale)
        => TransformVertices(CircleVertices(geometry), WithOcs(Affine3d.Identity, extrusion), scale);

    private static Vector3d[] CircleVertices(double[] g)
    {
        double cx = g[0], cy = g[1], cz = g[2], radius = g[3];
        var vertices = new Vector3d[CircleSegments];
        for (int i = 0; i < CircleSegments; i++)
        {
            double angle = 2.0 * Math.PI * i / CircleSegments;
            vertices[i] = new Vector3d(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle), cz);
        }

        return vertices;
    }

    private static Vector3d[] ArcVertices(double[] g)
    {
        double cx = g[0], cy = g[1], cz = g[2], radius = g[3];
        var (start, span) = ArcAngles.Normalize(g[4], g[5]);
        int segments = Math.Clamp((int)Math.Ceiling(span / ArcRadiansPerSegment), MinArcSegments, CircleSegments * 4);
        var vertices = new Vector3d[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            double angle = start + span * i / segments;
            vertices[i] = new Vector3d(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle), cz);
        }

        return vertices;
    }

    private static Vector3d[] PointVertices(double[] g) => [new(g[0], g[1], g[2])];

    private static List<int> SharedIndices(int vertexCount, bool closed)
    {
        var indices = new List<int>((vertexCount - (closed ? 0 : 1)) * 2);
        for (int i = 0; i < vertexCount - 1; i++)
        {
            indices.Add(i);
            indices.Add(i + 1);
        }

        if (closed)
        {
            indices.Add(vertexCount - 1);
            indices.Add(0);
        }

        return indices;
    }

    private static bool IsEdgeOn(Vector3d normal, Vector3d viewDirection, bool preserveSmallAreas)
    {
        double x = normal.X * viewDirection.X;
        double y = normal.Y * viewDirection.Y;
        double z = normal.Z * viewDirection.Z;
        double magnitude = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
        double xy = x + y;
        double sum = xy + z;
        const double dotRoundoff = 4.440892098500626e-16;
        if (normal == Vector3d.Zero || !double.IsFinite(magnitude) || Math.Abs(sum) > dotRoundoff * magnitude)
            return false;
        if (!preserveSmallAreas) return true;

        // For HATCH, resolve cancellation near zero using the product and
        // addition errors. A small nonzero dot product still has projected area.
        double error = SubtractionError(x, -y, xy) + SubtractionError(xy, -z, sum)
            + Math.FusedMultiplyAdd(normal.X, viewDirection.X, -x)
            + Math.FusedMultiplyAdd(normal.Y, viewDirection.Y, -y)
            + Math.FusedMultiplyAdd(normal.Z, viewDirection.Z, -z);
        return sum + error == 0;
    }

    private static bool IsFinite(Vector3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private readonly record struct Affine3d(Vector3d XAxis, Vector3d YAxis, Vector3d ZAxis, Vector3d Translation)
    {
        public static readonly Affine3d Identity = new(Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, Vector3d.Zero);

        public double UniformScaleXY => Math.Max(XAxis.Length, YAxis.Length);

        public Vector3d Apply(Vector3d p) => XAxis * p.X + YAxis * p.Y + ZAxis * p.Z + Translation;

        public Vector3d ApplyVector(Vector3d v) => XAxis * v.X + YAxis * v.Y + ZAxis * v.Z;

        // Applies the metre scale to the point and translation before the linear part, so a
        // large point cannot overflow in the product. With scale 1 this matches Apply exactly.
        public Vector3d ApplyScaled(Vector3d p, double scale) =>
            XAxis * (p.X * scale) + YAxis * (p.Y * scale) + ZAxis * (p.Z * scale) + Translation * scale;

        // The cofactor matrix transforms area normals under nonuniform INSERT scales.
        public Vector3d ApplyAreaNormal(Vector3d normal) =>
            Vector3d.Cross(YAxis, ZAxis) * normal.X
            + Vector3d.Cross(ZAxis, XAxis) * normal.Y
            + Vector3d.Cross(XAxis, YAxis) * normal.Z;

        public static Affine3d Multiply(Affine3d a, Affine3d b) => new(
            a.ApplyVector(b.XAxis),
            a.ApplyVector(b.YAxis),
            a.ApplyVector(b.ZAxis),
            a.Apply(b.Translation));

        public static Affine3d FromInsert(double[] ig, DwgPoint3D basePoint, double gridX, double gridY)
        {
            double ix = ig[0], iy = ig[1], iz = ig[2];
            double sx = ig[3], sy = ig[4], sz = ig[5];
            double rot = ig[6];
            var (ocsX, ocsY, ocsZ) = OcsAxes.Basis(new Vector3d(ig[7], ig[8], ig[9]), 0);

            double c = Math.Cos(rot), s = Math.Sin(rot);
            // The array rotates with the block in OCS, but only the block geometry is scaled.
            var rx = new Vector3d(c * sx, s * sx, 0);
            var ry = new Vector3d(-s * sy, c * sy, 0);
            var rz = new Vector3d(0, 0, sz);
            double offsetX = c * gridX - s * gridY;
            double offsetY = s * gridX + c * gridY;
            var rTrans = new Vector3d(
                offsetX - (rx.X * basePoint.X + ry.X * basePoint.Y),
                offsetY - (rx.Y * basePoint.X + ry.Y * basePoint.Y),
                -sz * basePoint.Z);

            Vector3d ToWcs(Vector3d v) => ocsX * v.X + ocsY * v.Y + ocsZ * v.Z;
            var insWcs = ToWcs(new Vector3d(ix, iy, iz)) + ToWcs(rTrans);
            return new Affine3d(ToWcs(rx), ToWcs(ry), ToWcs(rz), insWcs);
        }
    }
}
