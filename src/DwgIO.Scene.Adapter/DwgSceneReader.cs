using System.Globalization;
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
            EntitiesWithoutGeometry = ctx.WithoutGeometry.Values.Sum(),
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
        private readonly Dictionary<string, DwgDocument> _xrefCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _activeXrefPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(Vector3d A, Vector3d B, RgbaColor? Color, string? Layer, DwgEntity Source)> _modelSegments = [];
        private readonly List<(DwgSceneAnnotation Ann, Vector3d WorldPos, double WorldHeight)> _modelAnnotations = [];

        public SceneDocument Scene { get; }
        public List<SceneDiagnostic> Diagnostics { get; } = [];
        public SortedDictionary<string, int> WithoutGeometry { get; } = new(StringComparer.Ordinal);
        public List<DwgSceneAnnotation> Annotations { get; } = [];
        public List<DwgSceneSheet> Sheets { get; } = [];
        public string? InitialSheetKey { get; private set; }
        public int ElementCount { get; private set; }
        public int ElementsWithGeometry { get; private set; }
        private int _geometryId;
        private int _nonFiniteCount;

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
                foreach (var entity in _rootDoc.Entities)
                {
                    EmitEntity(_rootDoc, entity, Affine3d.Identity, _rootScale, 256, null, sheetKey: null, recordForViewports: false, ids);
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
        }

        private void BuildStructured()
        {
            var docIndex = IndexDocument(_rootDoc);
            bool hasPaperLayouts = _options.IncludePaperSpace && docIndex.PaperLayouts.Count > 0;
            bool needModelForViewports = hasPaperLayouts && docIndex.PaperLayouts.Any(l => l.Viewports.Count > 0);

            var modelElementIds = new List<long>();
            if (docIndex.ModelBlockHandle is ulong modelHandle)
            {
                FlattenBlock(docIndex, modelHandle, Affine3d.Identity, _rootScale, 256, null,
                    sheetKey: hasPaperLayouts ? "model" : null,
                    recordForViewports: needModelForViewports,
                    depth: 0,
                    visitedBlocks: [],
                    elementIds: modelElementIds);
            }

            if (_options.IncludePaperSpace && docIndex.PaperLayouts.Count > 0)
            {
                var paperSheets = new List<DwgSceneSheet>();
                foreach (var layout in docIndex.PaperLayouts)
                {
                    var sheetElementIds = new List<long>();
                    string sheetKey = $"sheet:{layout.Layout.Handle:X}";
                    string sheetName = layout.Layout.Name;

                    FlattenBlock(docIndex, layout.BlockHandle, Affine3d.Identity, _rootScale, 256, null,
                        sheetKey: sheetKey,
                        recordForViewports: false,
                        depth: 0,
                        visitedBlocks: [],
                        elementIds: sheetElementIds);

                    foreach (var vp in layout.Viewports)
                    {
                        EmitViewportContent(vp, sheetKey, sheetElementIds);
                    }

                    if (sheetElementIds.Count > 0)
                    {
                        var bounds = ComputeElementBounds(sheetElementIds);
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
                    else
                    {
                        // Tag un-sheeted model annotations cleanly if Model sheet isn't separate.
                    }
                }
            }
        }

        private void FlattenBlock(
            DocIndex index,
            ulong blockHandle,
            Affine3d transform,
            double scaleToMetres,
            int byBlockAci,
            uint? byBlockRgb,
            string? sheetKey,
            bool recordForViewports,
            int depth,
            HashSet<ulong> visitedBlocks,
            List<long> elementIds)
        {
            if (depth > MaxInsertDepth || !visitedBlocks.Add(blockHandle))
            {
                return;
            }

            try
            {
                if (!index.Blocks.TryGetValue(blockHandle, out var block))
                {
                    return;
                }

                if (block.IsXref)
                {
                    if (_options.ResolveXrefs && !string.IsNullOrWhiteSpace(block.XrefPath))
                    {
                        ResolveAndFlattenXref(block.XrefPath, index.Document.SourcePath ?? _rootPath, transform,
                            scaleToMetres, byBlockAci, byBlockRgb, sheetKey, recordForViewports, depth + 1, elementIds);
                    }

                    return;
                }

                if (!index.EntitiesByBlock.TryGetValue(blockHandle, out var entities))
                {
                    return;
                }

                foreach (var entity in entities)
                {
                    if (entity.Kind == DwgEntityKind.Insert && entity.Geometry is { Length: >= 14 } ig && _options.ExpandBlocks)
                    {
                        if (entity.BlockHeaderHandle is not ulong targetHandle)
                        {
                            continue;
                        }

                        var targetBase = index.Blocks.TryGetValue(targetHandle, out var tb) ? tb.BasePoint : default;
                        (int nextAci, uint? nextRgb) = ResolveByBlock(entity, byBlockAci, byBlockRgb);
                        int cols = Math.Clamp((int)Math.Round(ig[10]), 1, 256);
                        int rows = Math.Clamp((int)Math.Round(ig[11]), 1, 256);
                        double colSp = ig[12], rowSp = ig[13];

                        for (int r = 0; r < rows; r++)
                        {
                            for (int c = 0; c < cols; c++)
                            {
                                var local = Affine3d.FromInsert(ig, targetBase, c * colSp, r * rowSp);
                                var composed = Affine3d.Multiply(transform, local);
                                FlattenBlock(index, targetHandle, composed, scaleToMetres, nextAci, nextRgb,
                                    sheetKey, recordForViewports, depth + 1, visitedBlocks, elementIds);
                            }
                        }

                        continue;
                    }

                    if (entity.Kind == DwgEntityKind.Dimension && entity.BlockHeaderHandle is ulong dimBlockHandle && index.Blocks.ContainsKey(dimBlockHandle))
                    {
                        (int nextAci, uint? nextRgb) = ResolveByBlock(entity, byBlockAci, byBlockRgb);
                        FlattenBlock(index, dimBlockHandle, transform, scaleToMetres, nextAci, nextRgb,
                            sheetKey, recordForViewports, depth + 1, visitedBlocks, elementIds);
                        continue;
                    }

                    EmitEntity(index.Document, entity, transform, scaleToMetres, byBlockAci, byBlockRgb, sheetKey, recordForViewports, elementIds);
                }
            }
            finally
            {
                visitedBlocks.Remove(blockHandle);
            }
        }

        private void ResolveAndFlattenXref(
            string xrefRawPath,
            string? hostPath,
            Affine3d transform,
            double hostScaleToMetres,
            int byBlockAci,
            uint? byBlockRgb,
            string? sheetKey,
            bool recordForViewports,
            int depth,
            List<long> elementIds)
        {
            string? resolved = ResolveXrefFilePath(xrefRawPath, hostPath);
            if (resolved is null)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Info, "missing-xref",
                    $"External reference '{xrefRawPath}' could not be found next to the drawing."));
                return;
            }

            if (!_activeXrefPaths.Add(resolved))
            {
                return;
            }

            try
            {
                if (!_xrefCache.TryGetValue(resolved, out var xrefDoc))
                {
                    xrefDoc = DwgDocument.Open(resolved, new DwgReaderOptions { ReleaseSectionBuffers = true });
                    _xrefCache[resolved] = xrefDoc;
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
                    FlattenBlock(xIndex, modelHandle, scaledTransform, xrefScale, byBlockAci, byBlockRgb,
                        sheetKey, recordForViewports, depth, [], elementIds);
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "xref-load-failed",
                    $"Failed to load external reference '{resolved}': {ex.Message}"));
            }
            finally
            {
                _activeXrefPaths.Remove(resolved);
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

        private void EmitEntity(
            DwgDocument ownerDoc,
            DwgEntity entity,
            Affine3d transform,
            double scale,
            int byBlockAci,
            uint? byBlockRgb,
            string? sheetKey,
            bool recordForViewports,
            List<long> elementIds)
        {
            if (entity.Kind is DwgEntityKind.Block or DwgEntityKind.EndBlk or DwgEntityKind.SeqEnd or DwgEntityKind.Viewport
                || entity.TypeCode is 0x04 or 0x05 or 0x06 or 0x0A or 0x0B or 0x22)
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

                var pos = transform.Apply(new Vector3d(tg[0], tg[1], tg[2])) * scale;
                double textHeight = tg[3] * scale * transform.UniformScaleXY;
                if (!IsFinite(pos) || !double.IsFinite(textHeight) || textHeight <= 0)
                {
                    return;
                }

                var xDir = transform.ApplyVector(new Vector3d(Math.Cos(tg[4]), Math.Sin(tg[4]), 0));
                double rot = Math.Atan2(xDir.Y, xDir.X);
                double width = entity.Kind == DwgEntityKind.MText && tg.Length >= 6 ? tg[5] * scale * transform.UniformScaleXY : 0;
                int att = MapAttachment(entity, tg);
                RgbaColor? col = ColourOf(entity, byBlockAci, byBlockRgb);

                ElementCount++;
                var el = CreateElement(ownerDoc, entity);
                Scene.Elements.Add(el);
                elementIds.Add(el.Id);

                var ann = new DwgSceneAnnotation(plain, pos, textHeight, rot, width, att, col, el.Id, sheetKey);
                Annotations.Add(ann);
                if (recordForViewports)
                {
                    _modelAnnotations.Add((ann, pos, textHeight));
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

            (SceneTopology topology, Vector3d[] vertices, IReadOnlyList<int> indices)? built = entity.Kind switch
            {
                DwgEntityKind.Line when entity.Geometry is { Length: 6 } g =>
                    (SceneTopology.Lines, TransformVertices(LineVertices(g), transform, scale), Array.Empty<int>()),
                DwgEntityKind.Circle when entity.Geometry is { Length: 4 } g =>
                    (SceneTopology.Lines, TransformVertices(CircleVertices(g), transform, scale), SharedIndices(CircleSegments, closed: true)),
                DwgEntityKind.Arc when entity.Geometry is { Length: 6 } g =>
                    BuildArc(g, transform, scale),
                DwgEntityKind.Point when entity.Geometry is { Length: 3 } g =>
                    (SceneTopology.Points, TransformVertices(PointVertices(g), transform, scale), Array.Empty<int>()),
                DwgEntityKind.Polyline when entity.Geometry is { Length: >= 8 } g =>
                    BuildPolyline(g, transform, scale),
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
                    BuildQuad(g, transform, scale, bowtieOrder: true),
                DwgEntityKind.Face3d when entity.Geometry is { Length: 12 } g =>
                    BuildQuad(g, transform, scale, bowtieOrder: false),
                _ => null,
            };

            if (built is null)
            {
                if (entity.Kind == DwgEntityKind.Unknown || entity.Geometry is null)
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
            var instanceColor = ColourOf(entity, byBlockAci, byBlockRgb);
            Scene.Instances.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = geometry.Id,
                Color = instanceColor,
            });

            if (recordForViewports && built.Value.topology == SceneTopology.Lines)
            {
                var idx = built.Value.indices;
                var verts = built.Value.vertices;
                int segVerts = idx.Count > 0 ? idx.Count : verts.Length;
                for (int k = 0; k + 1 < segVerts; k += 2)
                {
                    var a = idx.Count > 0 ? verts[idx[k]] : verts[k];
                    var b = idx.Count > 0 ? verts[idx[k + 1]] : verts[k + 1];
                    _modelSegments.Add((a, b, instanceColor, entity.LayerName, entity));
                }
            }

            if (entity.Kind == DwgEntityKind.Hatch && entity.Hatch is { IsSolidFill: true, Loops.Count: > 0 } solidHatch)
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
                }
            }
        }

        private void EmitViewportContent(DwgViewportData vp, string sheetKey, List<long> sheetElementIds)
        {
            double paperScale = _rootScale;
            var centerPaper = new Vector3d(vp.Center.X * paperScale, vp.Center.Y * paperScale, vp.Center.Z * paperScale);
            double halfW = vp.Width * paperScale * 0.5;
            double halfH = vp.Height * paperScale * 0.5;
            double minX = centerPaper.X - halfW, maxX = centerPaper.X + halfW;
            double minY = centerPaper.Y - halfH, maxY = centerPaper.Y + halfH;
            double vpScale = vp.Height / vp.ViewHeight;

            var dir = new Vector3d(vp.ViewDirection.X, vp.ViewDirection.Y, vp.ViewDirection.Z);
            var (vx, vy, _) = ArbitraryAxisBasis(dir, vp.TwistAngleRadians);
            var targetM = new Vector3d(vp.ViewTarget.X * paperScale, vp.ViewTarget.Y * paperScale, vp.ViewTarget.Z * paperScale);
            double vcX = vp.ViewCenter.X * paperScale;
            double vcY = vp.ViewCenter.Y * paperScale;

            Vector3d Project(Vector3d worldM)
            {
                var d = worldM - targetM;
                double px = centerPaper.X + (Vector3d.Dot(d, vx) - vcX) * vpScale;
                double py = centerPaper.Y + (Vector3d.Dot(d, vy) - vcY) * vpScale;
                return new Vector3d(px, py, centerPaper.Z);
            }

            // Batch clipped viewport linework per (layer, color) to keep sheets lean and responsive.
            var batches = new Dictionary<(string Layer, RgbaColor? Color), List<Vector3d>>();
            foreach (var seg in _modelSegments)
            {
                var p0 = Project(seg.A);
                var p1 = Project(seg.B);
                if (!ClipSegment2D(ref p0, ref p1, minX, minY, maxX, maxY))
                {
                    continue;
                }

                string layer = seg.Layer ?? "0";
                var key = (layer, seg.Color);
                if (!batches.TryGetValue(key, out var list))
                {
                    list = [];
                    batches[key] = list;
                }

                list.Add(p0);
                list.Add(p1);
            }

            foreach (var ((layer, color), verts) in batches)
            {
                if (verts.Count < 2)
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
                    Topology = SceneTopology.Lines,
                    Vertices = verts.ToArray(),
                };
                Scene.Geometries.Add(geom);
                Scene.Instances.Add(new SceneInstance { ElementId = el.Id, GeometryId = geom.Id, Color = color });
            }

            foreach (var (ann, worldPos, worldHeight) in _modelAnnotations)
            {
                var p = Project(worldPos);
                if (p.X < minX || p.X > maxX || p.Y < minY || p.Y > maxY)
                {
                    continue;
                }

                double h = worldHeight * vpScale;
                if (h <= 0 || !double.IsFinite(h))
                {
                    continue;
                }

                Annotations.Add(ann with
                {
                    Position = p,
                    Height = h,
                    RotationRadians = ann.RotationRadians - vp.TwistAngleRadians,
                    Width = ann.Width * vpScale,
                    ElementId = null,
                    SheetKey = sheetKey,
                });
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
            if (b.Name.Equals("*Model_Space", StringComparison.OrdinalIgnoreCase))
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

        var entityByHandle = new Dictionary<ulong, DwgEntity>(doc.Entities.Count);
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
            entityByHandle.TryAdd(e.Handle, e);
            if (e.IsModelSpace && modelHandle is ulong mh)
            {
                AddToBlock(mh, e);
            }
            else if (e.OwnerHandle is ulong oh && blocks.ContainsKey(oh))
            {
                AddToBlock(oh, e);
            }
            else if (entityOwnerFromBlock.TryGetValue(e.Handle, out ulong bh))
            {
                AddToBlock(bh, e);
            }
            else if (!e.IsModelSpace && defaultPaperHandle is ulong ph)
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
                if (vh != l.OverallViewportHandle
                    && entityByHandle.TryGetValue(vh, out var ve)
                    && ve.Viewport is { IsActive: true } vpd)
                {
                    vps.Add(vpd);
                }
            }

            bool hasEntities = byBlock.TryGetValue(bh, out var list) && list.Any(e => e.TypeCode is not (0x04 or 0x05 or 0x22));
            if (hasEntities || vps.Count > 0)
            {
                paperLayouts.Add((l, bh, vps));
            }
        }

        return new DocIndex(doc, modelHandle, blocks, byBlock, paperLayouts);
    }

    private static (int Aci, uint? Rgb) ResolveByBlock(DwgEntity insert, int parentAci, uint? parentRgb)
    {
        int aci = insert.EffectiveColorIndex;
        uint? rgb = insert.EffectiveTrueColorRgb;
        if (aci == 0 && rgb is null)
        {
            return (parentAci, parentRgb);
        }

        return (aci, rgb);
    }

    private static RgbaColor? ColourOf(DwgEntity entity, int byBlockAci, uint? byBlockRgb)
    {
        if (entity.EffectiveTrueColorRgb is { } rgb)
        {
            return new RgbaColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        int colorIndex = entity.EffectiveColorIndex;
        if (colorIndex == 0)
        {
            if (byBlockRgb is { } brgb)
            {
                return new RgbaColor((byte)(brgb >> 16), (byte)(brgb >> 8), (byte)brgb);
            }

            colorIndex = byBlockAci;
        }

        if (colorIndex is <= 0 or >= 256)
        {
            return null;
        }

        (byte r, byte g, byte b) = DwgAciPalette.RgbOf(colorIndex);
        return new RgbaColor(r, g, b);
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

    private static bool ClipSegment2D(ref Vector3d a, ref Vector3d b, double minX, double minY, double maxX, double maxY)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double dz = b.Z - a.Z;
        double t0 = 0.0, t1 = 1.0;

        bool Clip(double p, double q)
        {
            if (Math.Abs(p) < 1e-12)
            {
                return q >= 0;
            }

            double r = q / p;
            if (p < 0)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }

            return true;
        }

        if (!Clip(-dx, a.X - minX) || !Clip(dx, maxX - a.X) || !Clip(-dy, a.Y - minY) || !Clip(dy, maxY - a.Y))
        {
            return false;
        }

        var na = new Vector3d(a.X + t0 * dx, a.Y + t0 * dy, a.Z + t0 * dz);
        var nb = new Vector3d(a.X + t1 * dx, a.Y + t1 * dy, a.Z + t1 * dz);
        a = na;
        b = nb;
        return true;
    }

    private static (Vector3d X, Vector3d Y, Vector3d Z) ArbitraryAxisBasis(Vector3d normal, double twistRad)
    {
        double len = normal.Length;
        Vector3d n = len > 1e-12 ? normal / len : Vector3d.UnitZ;
        Vector3d ax = Math.Abs(n.X) < 1.0 / 64.0 && Math.Abs(n.Y) < 1.0 / 64.0
            ? Vector3d.Cross(Vector3d.UnitY, n).Normalized()
            : Vector3d.Cross(Vector3d.UnitZ, n).Normalized();
        Vector3d ay = Vector3d.Cross(n, ax).Normalized();
        if (Math.Abs(twistRad) > 1e-12)
        {
            double c = Math.Cos(twistRad), s = Math.Sin(twistRad);
            return (ax * c + ay * s, -ax * s + ay * c, n);
        }

        return (ax, ay, n);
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

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildArc(double[] g, Affine3d t, double scale)
    {
        var vertices = TransformVertices(ArcVertices(g), t, scale);
        return (SceneTopology.Lines, vertices, SharedIndices(vertices.Length, closed: false));
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildPolyline(double[] g, Affine3d t, double scale)
    {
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
        var (ax, ay, az) = ArbitraryAxisBasis(new Vector3d(hatch.Extrusion.X, hatch.Extrusion.Y, hatch.Extrusion.Z), 0);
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
        // Triangulate simple outer/default boundary loops cleanly via 2D ear-clipping.
        var (ax, ay, az) = ArbitraryAxisBasis(new Vector3d(hatch.Extrusion.X, hatch.Extrusion.Y, hatch.Extrusion.Z), 0);
        var vertices = new List<Vector3d>();
        var indices = new List<int>();

        var worldNormal = t.ApplyVector(az);
        double normalLen = worldNormal.Length;
        var offset = (normalLen > 1e-12 ? worldNormal / normalLen : Vector3d.UnitZ) * 0.0005;

        foreach (var loop in hatch.Loops)
        {
            if (loop.Points.Count < 3) continue;
            var poly = CleanPolygon2D(loop.Points);
            if (poly.Count < 3) continue;

            var tris = EarClip2D(poly);
            if (tris.Count < 3) continue;

            int baseIdx = vertices.Count;
            foreach (var p in poly)
            {
                // Offset solid fill slightly behind coplanar CAD linework/furniture to prevent WebGL depth-fighting.
                vertices.Add(LiftHatchPoint(p, hatch.Elevation, ax, ay, az, t, scale) - offset);
            }

            foreach (int ti in tris)
            {
                indices.Add(baseIdx + ti);
            }
        }

        return indices.Count >= 3 ? (SceneTopology.Triangles, vertices.ToArray(), indices) : null;
    }

    private static List<DwgPoint2D> CleanPolygon2D(IReadOnlyList<DwgPoint2D> pts)
    {
        var result = new List<DwgPoint2D>(pts.Count);
        foreach (var p in pts)
        {
            if (result.Count == 0 || Math.Abs(result[^1].X - p.X) > 1e-9 || Math.Abs(result[^1].Y - p.Y) > 1e-9)
            {
                result.Add(p);
            }
        }

        if (result.Count > 1 && Math.Abs(result[^1].X - result[0].X) <= 1e-9 && Math.Abs(result[^1].Y - result[0].Y) <= 1e-9)
        {
            result.RemoveAt(result.Count - 1);
        }

        return result;
    }

    private static List<int> EarClip2D(List<DwgPoint2D> poly)
    {
        int n = poly.Count;
        var indices = new List<int>((n - 2) * 3);
        if (n < 3) return indices;

        double area2 = 0;
        for (int i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            area2 += a.X * b.Y - b.X * a.Y;
        }

        if (Math.Abs(area2) <= 1e-12) return indices;

        var rem = new List<int>(n);
        if (area2 > 0)
        {
            for (int i = 0; i < n; i++) rem.Add(i);
        }
        else
        {
            for (int i = n - 1; i >= 0; i--) rem.Add(i);
        }

        int guard = rem.Count * rem.Count + 4;
        while (rem.Count > 2 && guard-- > 0)
        {
            bool clipped = false;
            for (int i = 0; i < rem.Count; i++)
            {
                int prev = rem[(i - 1 + rem.Count) % rem.Count];
                int curr = rem[i];
                int next = rem[(i + 1) % rem.Count];
                var a = poly[prev];
                var b = poly[curr];
                var c = poly[next];

                double cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                if (cross <= 1e-12) continue;

                bool containsOther = false;
                for (int j = 0; j < rem.Count; j++)
                {
                    int vi = rem[j];
                    if (vi == prev || vi == curr || vi == next) continue;
                    if (PointInTriangle(poly[vi], a, b, c))
                    {
                        containsOther = true;
                        break;
                    }
                }

                if (containsOther) continue;

                indices.Add(prev);
                indices.Add(curr);
                indices.Add(next);
                rem.RemoveAt(i);
                clipped = true;
                break;
            }

            if (!clipped) break;
        }

        return indices;
    }

    private static bool PointInTriangle(DwgPoint2D p, DwgPoint2D a, DwgPoint2D b, DwgPoint2D c)
    {
        double c1 = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        double c2 = (c.X - b.X) * (p.Y - b.Y) - (c.Y - b.Y) * (p.X - b.X);
        double c3 = (a.X - c.X) * (p.Y - c.Y) - (a.Y - c.Y) * (p.X - c.X);
        return c1 >= -1e-12 && c2 >= -1e-12 && c3 >= -1e-12;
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

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildQuad(double[] g, Affine3d t, double scale, bool bowtieOrder)
    {
        var p0 = t.Apply(new Vector3d(g[0], g[1], g[2])) * scale;
        var p1 = t.Apply(new Vector3d(g[3], g[4], g[5])) * scale;
        var p2 = t.Apply(new Vector3d(g[6], g[7], g[8])) * scale;
        var p3 = t.Apply(new Vector3d(g[9], g[10], g[11])) * scale;
        Vector3d[] vertices = bowtieOrder ? [p0, p1, p3, p2] : [p0, p1, p2, p3];
        int[] indices = [0, 1, 2, 0, 2, 3];
        return (SceneTopology.Triangles, vertices, indices);
    }

    private static Vector3d[] LineVertices(double[] g) => [new(g[0], g[1], g[2]), new(g[3], g[4], g[5])];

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

    private static bool IsFinite(Vector3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private readonly record struct Affine3d(Vector3d XAxis, Vector3d YAxis, Vector3d ZAxis, Vector3d Translation)
    {
        public static readonly Affine3d Identity = new(Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ, Vector3d.Zero);

        public double UniformScaleXY => Math.Max(XAxis.Length, YAxis.Length);

        public Vector3d Apply(Vector3d p) => XAxis * p.X + YAxis * p.Y + ZAxis * p.Z + Translation;

        public Vector3d ApplyVector(Vector3d v) => XAxis * v.X + YAxis * v.Y + ZAxis * v.Z;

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
            var (ocsX, ocsY, ocsZ) = ArbitraryAxisBasis(new Vector3d(ig[7], ig[8], ig[9]), 0);

            double c = Math.Cos(rot), s = Math.Sin(rot);
            // Local point p -> p - base -> scale -> rotate(rot) -> gridOffset -> OCS->WCS -> + insPt
            var rx = new Vector3d(c * sx, s * sx, 0);
            var ry = new Vector3d(-s * sy, c * sy, 0);
            var rz = new Vector3d(0, 0, sz);
            var rTrans = new Vector3d(
                gridX - (rx.X * basePoint.X + ry.X * basePoint.Y),
                gridY - (rx.Y * basePoint.X + ry.Y * basePoint.Y),
                -sz * basePoint.Z);

            Vector3d ToWcs(Vector3d v) => ocsX * v.X + ocsY * v.Y + ocsZ * v.Z;
            var insWcs = ToWcs(new Vector3d(ix, iy, iz)) + ToWcs(rTrans);
            return new Affine3d(ToWcs(rx), ToWcs(ry), ToWcs(rz), insWcs);
        }
    }
}
