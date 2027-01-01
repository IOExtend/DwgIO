using System.Globalization;
using System.Xml;
using DwgIO.Model;
using DwgIO.Output;
using Vector3d = IOScene.Vector3d;

namespace DwgIO.Scene;

/// <summary>
/// Draws the model space of a drawing as SVG: LINE, CIRCLE, ARC and POINT entities in the top view, with the
/// drawing's X to the right and Y up, in the entities' ACI colours. Single-line TEXT and ATTRIB labels keep
/// their stored oblique angle as a shear about the anchor before plane projection; MTEXT, HTML and scene
/// export do not apply oblique text shear. The <c>viewBox</c> is the bounding box of
/// everything drawn plus a margin, in drawing units with y flipped. Hidden entities do not affect the bounds.
/// </summary>
public static class DwgSvgExporter
{
    /// <summary>Writes the model space of <paramref name="document"/> to a new SVG file at <paramref name="path"/>.</summary>
    public static void WriteFile(DwgDocument document, string path, DwgSvgOptions? options = null)
    {
        AtomicOutput.Write(path, stream => Write(document, stream, options));
    }

    /// <summary>Writes the model space of <paramref name="document"/> to a stream. The stream stays open.</summary>
    public static void Write(DwgDocument document, Stream output, DwgSvgOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        using var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            Indent = true,
            Encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        });
        Write(document, writer, options);
    }

    /// <summary>Writes the model space of <paramref name="document"/> to an XML writer.</summary>
    public static void Write(DwgDocument document, XmlWriter writer, DwgSvgOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(writer);
        options ??= new DwgSvgOptions();
        if (!double.IsFinite(options.Scale) || options.Scale <= 0)
        {
            throw new ArgumentException("DwgSvgOptions.Scale must be finite and positive.", nameof(options));
        }

        if (!double.IsFinite(options.StrokeWidth) || options.StrokeWidth <= 0)
        {
            throw new ArgumentException("DwgSvgOptions.StrokeWidth must be finite and positive.", nameof(options));
        }

        var shapes = Collect(document, options);
        double strokePadding = StrokePadding(shapes, options.StrokeWidth);
        // The stored width is a glyph transform, not a reason to move the shared
        // drawing origin. Choose the same frame as the unscaled drawing so text
        // width cannot change the coordinate precision of other geometry
        // (including short line lengths, arc chords, and translated paths).
        var unscaled = shapes.Any(s => s is SvgText { HasWidthScale: true })
            ? shapes.Select(s => s is SvgText { Unscaled: { } label } ? label : s).ToList()
            : shapes;
        var original = SelectViewport(unscaled, strokePadding);
        var (frame, minX, minY, width, height, margin) = original;
        if (!ReferenceEquals(shapes, unscaled))
        {
            // The label's real anchor in this frame also has to be representable.
            for (int i = 0; i < shapes.Count; i++)
                if (shapes[i] is SvgText { HasWidthScale: true } label && !HasUsableTextBounds(label, frame))
                    shapes[i] = unscaled[i];

            (minX, minY, width, height) = ViewBox(shapes, frame);
            margin = Margin(width, height, strokePadding);
            if (!PaddedViewportRenderable(minX, minY, width, height, margin))
            {
                // Individually usable labels may still overflow the combined padded
                // viewport. Reserve the original drawing's bounds, then spend the
                // remaining numeric range on the smallest expansions first.
                var bounds = (MinX: original.MinX, MinY: original.MinY,
                    MaxX: original.MinX + original.Width, MaxY: original.MinY + original.Height);
                var candidates = shapes.Select((shape, index) => (shape, index))
                    .Where(pair => pair.shape is SvgText { HasWidthScale: true })
                    .Select(pair => (pair.index, Bounds: TextBounds((SvgText)pair.shape, frame)))
                    .OrderBy(pair => Math.Max(
                        Math.Max(bounds.MinX - pair.Bounds.MinX, pair.Bounds.MaxX - bounds.MaxX),
                        Math.Max(bounds.MinY - pair.Bounds.MinY, pair.Bounds.MaxY - bounds.MaxY)))
                    .ToArray();
                var accepted = unscaled.ToList();
                foreach (var candidate in candidates)
                {
                    var box = candidate.Bounds;
                    var union = (MinX: Math.Min(bounds.MinX, box.MinX), MinY: Math.Min(bounds.MinY, box.MinY),
                        MaxX: Math.Max(bounds.MaxX, box.MaxX), MaxY: Math.Max(bounds.MaxY, box.MaxY));
                    double w = union.MaxX - union.MinX, h = union.MaxY - union.MinY;
                    if (!PaddedViewportRenderable(union.MinX, union.MinY, w, h, Margin(w, h, strokePadding)))
                        continue;
                    accepted[candidate.index] = shapes[candidate.index];
                    bounds = union;
                }

                shapes = accepted;
                (minX, minY, width, height) = ViewBox(shapes, frame);
                margin = Margin(width, height, strokePadding);
                if (!PaddedViewportRenderable(minX, minY, width, height, margin))
                {
                    shapes = unscaled;
                    (frame, minX, minY, width, height, margin) = original;
                }
            }
        }

        if (!PaddedViewportUsable(minX, minY, width, height, margin))
        {
            throw new ArgumentException("Drawing extents at this scale exceed the SVG coordinate range.", nameof(options));
        }

        double markerRadius = PointMarkerRadius(width, height);
        var roundedView = (X: Rounded(minX - margin), Y: Rounded(minY - margin),
            Width: Rounded(width + 2 * margin), Height: Rounded(height + 2 * margin));

        writer.WriteStartDocument();
        writer.WriteStartElement("svg", "http://www.w3.org/2000/svg");
        writer.WriteAttributeString("viewBox", $"{Num(minX - margin)} {Num(minY - margin)} {Num(width + 2 * margin)} {Num(height + 2 * margin)}");
        writer.WriteAttributeString("width", Num(width + 2 * margin));
        writer.WriteAttributeString("height", Num(height + 2 * margin));

        writer.WriteStartElement("rect");
        writer.WriteAttributeString("x", Num(minX - margin));
        writer.WriteAttributeString("y", Num(minY - margin));
        writer.WriteAttributeString("width", Num(width + 2 * margin));
        writer.WriteAttributeString("height", Num(height + 2 * margin));
        string? background = options.Background;
        if (background is not null)
        {
            string sanitized = XmlOutputText.ReplaceInvalidCharacters(background);
            if (!ReferenceEquals(background, sanitized))
                options.ReportDiagnostic?.Invoke("svg: replaced invalid XML characters in the background option");
            background = sanitized;
        }
        writer.WriteAttributeString("fill", background);
        writer.WriteEndElement();

        writer.WriteStartElement("g");
        writer.WriteAttributeString("fill", "none");
        writer.WriteAttributeString("stroke", "#000000");
        writer.WriteAttributeString("stroke-width", Num(options.StrokeWidth));
        writer.WriteAttributeString("stroke-linecap", "round");

        int gradientId = 0;
        bool hasArcs = shapes.Any(s => s is SvgArc);
        foreach (var shape in shapes)
        {
            string stroke = ColourOf(shape.ColorIndex, shape.TrueColorRgb);
            switch (shape)
            {
                case SvgLine line:
                    var start = line.Start.RelativeTo(frame);
                    var end = line.End.RelativeTo(frame);
                    // The legacy shared frame can lose a short distant line in a mixed
                    // drawing. Keep its original position but serialize its extent locally.
                    var lineTokens = FormatEndpoints((start.X, start.Y, end.X, end.Y));
                    if (hasArcs && !ClearlySeparated(start.X, end.X) && !ClearlySeparated(start.Y, end.Y)
                        && (double)ParseSvgFloat(lineTokens.X2) - ParseSvgFloat(lineTokens.X1) is 0
                        && (double)ParseSvgFloat(lineTokens.Y2) - ParseSvgFloat(lineTokens.Y1) is 0
                        && line.End.RelativeTo(line.Start) is var delta
                        && IsUsable(delta.X, delta.Y) && (SvgDelta(0, delta.X) is not 0 || SvgDelta(0, delta.Y) is not 0))
                        WriteLine(shape, FormatEndpoints((0, 0, delta.X, delta.Y)), stroke, start);
                    else
                        WriteLine(shape, lineTokens, stroke);
                    break;
                case SvgConstructionLine construction:
                    if (ClipConstructionLine(construction, frame, minX - margin, minY - margin,
                        minX + width + margin, minY + height + margin) is { } clipped)
                    {
                        WriteLine(shape, FormatEndpoints(clipped), stroke);
                    }

                    break;
                case SvgCircle circle:
                    var center = circle.Center.RelativeTo(frame);
                    StartShape("circle", shape);
                    writer.WriteAttributeString("cx", Num(center.X));
                    writer.WriteAttributeString("cy", Num(center.Y));
                    writer.WriteAttributeString("r", Num(circle.Radius));
                    writer.WriteAttributeString("stroke", stroke);
                    writer.WriteEndElement();
                    break;
                case SvgArc worldArc:
                    var arc = InViewport(worldArc, frame);
                    var localView = roundedView;
                    var translation = (X: 0.0, Y: 0.0);
                    var endpoints = ArcEndpoints(arc);
                    (string X1, string Y1, string X2, string Y2)? tokens = null;
                    if (ArcChordCollapsed(endpoints, ref tokens))
                    {
                        var local = arc with { Center = new SvgPosition(0, 0) };
                        var localEndpoints = ArcEndpoints(local);
                        (string X1, string Y1, string X2, string Y2)? localTokens = null;
                        if (!ArcChordCollapsed(localEndpoints, ref localTokens))
                        {
                            translation = arc.Center.Scaled;
                            localView = (roundedView.X - translation.X, roundedView.Y - translation.Y,
                                roundedView.Width, roundedView.Height);
                            arc = local;
                            endpoints = localEndpoints;
                            tokens = localTokens;
                        }
                    }
                    var (x1, y1, x2, y2) = endpoints;
                    var pathData = SplitNearFullArc(arc, x1, y1, x2, y2, localView);
                    if (pathData is null)
                    {
                        var (sx1, sy1, sx2, sy2) = tokens ?? FormatEndpoints(endpoints);
                        string radius = Num(arc.Radius);
                        pathData = FormattableString.Invariant(
                            $"M {sx1} {sy1} A {radius} {radius} 0 {(arc.Span > Math.PI ? 1 : 0):D} 0 {sx2} {sy2}");
                    }
                    StartShape("path", shape);
                    writer.WriteAttributeString("d", pathData);
                    WriteTranslation(translation);
                    writer.WriteAttributeString("stroke", stroke);
                    writer.WriteEndElement();
                    break;
                case SvgPath path:
                    string fillColor = stroke;
                    if (path.Gradient is { } gradient)
                    {
                        string id = FormattableString.Invariant($"hatch-gradient-{++gradientId}");
                        WriteHatchGradient(writer, id, gradient);
                        fillColor = $"url(#{id})";
                    }
                    StartShape("path", shape);
                    writer.WriteAttributeString("d", path.Data);
                    var (tx, ty) = path.Position.RelativeTo(frame);
                    if (tx != 0 || ty != 0)
                    {
                        // Compose the offsets here to avoid cancellation in the renderer.
                        // A matrix avoids the limits some browsers apply to translate() lengths.
                        writer.WriteAttributeString("transform", FormattableString.Invariant($"matrix(1 0 0 1 {tx:R} {ty:R})"));
                    }

                    if (path.Fill)
                    {
                        writer.WriteAttributeString("fill", fillColor);
                        if (path.EvenOdd)
                        {
                            writer.WriteAttributeString("fill-rule", "evenodd");
                        }
                    }

                    writer.WriteAttributeString("stroke", stroke);
                    writer.WriteEndElement();
                    break;
                case SvgPoint point:
                    var marker = point.Position.RelativeTo(frame);
                    StartShape("circle", shape);
                    writer.WriteAttributeString("cx", Num(marker.X));
                    writer.WriteAttributeString("cy", Num(marker.Y));
                    writer.WriteAttributeString("r", Num(markerRadius));
                    writer.WriteAttributeString("fill", stroke);
                    writer.WriteAttributeString("stroke", "none");
                    writer.WriteEndElement();
                    break;
                case SvgText label:
                    StartShape("text", shape);
                    var (labelX, labelY) = label.Position.RelativeTo(frame);
                    string textX = Num(label.Projection is null ? labelX : 0);
                    writer.WriteAttributeString("x", textX);
                    writer.WriteAttributeString("y", Num(label.Projection is null ? labelY : 0));
                    writer.WriteAttributeString("font-size", Num(label.Height));
                    writer.WriteAttributeString("font-family", "sans-serif");
                    writer.WriteAttributeString("text-anchor", label.Column switch { 1 => "middle", 2 => "end", _ => "start" });
                    writer.WriteAttributeString("dominant-baseline", label.Row switch
                    {
                        0 => "text-before-edge",
                        1 => "central",
                        2 => "text-after-edge",
                        _ => "alphabetic",
                    });
                    writer.WriteAttributeString("fill", stroke);
                    writer.WriteAttributeString("stroke", "none");
                    if (label.Projection is { } projection)
                    {
                        // Apply the plane axes at the local origin so rounding them cannot shift the anchor.
                        // A narrow glyph scale must not round its horizontal axis to zero.
                        string a = label.HasWidthScale && projection.A != 0 ? projection.A.ToString("R", CultureInfo.InvariantCulture) : Num(projection.A);
                        string b = label.HasWidthScale && projection.B != 0 ? projection.B.ToString("R", CultureInfo.InvariantCulture) : Num(projection.B);
                        writer.WriteAttributeString("transform", FormattableString.Invariant($"matrix({a} {b} {Num(projection.C)} {Num(projection.D)} {Num(labelX)} {Num(labelY)})"));
                    }
                    else if (Math.Abs(label.RotationRad) > 1e-6)
                    {
                        double deg = -label.RotationRad * 180.0 / Math.PI;
                        writer.WriteAttributeString("transform", FormattableString.Invariant($"rotate({Num(deg)} {Num(labelX)} {Num(labelY)})"));
                    }

                    string[] lines = label.Text.Split('\n');
                    bool hasBlankRows = lines.Length > 1 && lines.Any(string.IsNullOrWhiteSpace);
                    double firstRowShift = label.Row > 0 && lines.Length > 1
                        ? -(lines.Length - 1) * label.Height * label.LineSpacing * label.Row / 2 : 0;
                    if (!hasBlankRows && label.Row > 0 && lines.Length > 1)
                    {
                        writer.WriteAttributeString("dy", Num(firstRowShift));
                    }

                    if (lines.Length == 1)
                    {
                        writer.WriteString(lines[0]);
                    }
                    else
                    {
                        for (int li = 0; li < lines.Length; li++)
                        {
                            if (hasBlankRows && string.IsNullOrWhiteSpace(lines[li])) continue;

                            writer.WriteStartElement("tspan");
                            writer.WriteAttributeString("x", textX);
                            // Empty tspans do not advance the current text position in SVG renderers.
                            if (hasBlankRows)
                            {
                                double textY = label.Projection is null ? labelY : 0;
                                writer.WriteAttributeString("y", Num(textY + firstRowShift + li * label.Height * label.LineSpacing));
                            }
                            else if (li > 0)
                            {
                                writer.WriteAttributeString("dy", Num(label.Height * label.LineSpacing));
                            }

                            writer.WriteString(lines[li]);
                            writer.WriteEndElement();
                        }
                    }

                    writer.WriteEndElement();
                    break;
            }
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();

        void WriteTranslation((double X, double Y) shift)
        {
            if (shift != default)
                writer.WriteAttributeString("transform", FormattableString.Invariant($"matrix(1 0 0 1 {shift.X:R} {shift.Y:R})"));
        }

        void StartShape(string name, SvgShape shape)
        {
            writer.WriteStartElement(name);
            // Composite fill and stroke together, including the outline of a filled hatch.
            if (shape.Opacity != byte.MaxValue)
                writer.WriteAttributeString("opacity", XmlConvert.ToString(shape.Opacity / 255d));
        }

        void WriteLine(SvgShape shape, (string X1, string Y1, string X2, string Y2) endpoints, string stroke,
            (double X, double Y) shift = default)
        {
            StartShape("line", shape);
            writer.WriteAttributeString("x1", endpoints.X1);
            writer.WriteAttributeString("y1", endpoints.Y1);
            writer.WriteAttributeString("x2", endpoints.X2);
            writer.WriteAttributeString("y2", endpoints.Y2);
            WriteTranslation(shift);
            writer.WriteAttributeString("stroke", stroke);
            writer.WriteEndElement();
        }
    }

    private static void WriteHatchGradient(XmlWriter writer, string id, SvgGradient gradient)
    {
        writer.WriteStartElement("defs");
        writer.WriteStartElement("linearGradient");
        writer.WriteAttributeString("id", id);
        writer.WriteAttributeString("gradientUnits", "userSpaceOnUse");
        writer.WriteAttributeString("gradientTransform", gradient.Transform);
        writer.WriteAttributeString("x1", GradientNumber(gradient.Start));
        writer.WriteAttributeString("y1", "0");
        writer.WriteAttributeString("x2", GradientNumber(gradient.End));
        writer.WriteAttributeString("y2", "0");
        WriteStop("0", gradient.StartRgb);
        WriteStop("1", gradient.EndRgb);
        writer.WriteEndElement();
        writer.WriteEndElement();

        void WriteStop(string offset, uint rgb)
        {
            writer.WriteStartElement("stop");
            writer.WriteAttributeString("offset", offset);
            writer.WriteAttributeString("stop-color", ColourOf(0, rgb));
            writer.WriteEndElement();
        }

    }

    private sealed record SvgGradient(double Start, double End, uint StartRgb, uint EndRgb, string Transform);

    private abstract record SvgShape(int ColorIndex, uint? TrueColorRgb)
    {
        public byte Opacity { get; init; } = byte.MaxValue;
    }

    private readonly record struct SvgPosition(double X, double Y, double Scale = 1)
    {
        public (double X, double Y) Scaled => (X * Scale, Y * Scale);

        // Subtract in drawing units when both positions still have their original coordinates.
        public (double X, double Y) RelativeTo(SvgPosition origin) => Scale == origin.Scale
            ? ((X - origin.X) * Scale, (Y - origin.Y) * Scale)
            : (Scaled.X - origin.Scaled.X, Scaled.Y - origin.Scaled.Y);
    }

    private sealed record SvgLine(SvgPosition Start, SvgPosition End, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgConstructionLine(
        SvgPosition Anchor, double Dx, double Dy,
        bool IsRay, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgCircle(SvgPosition Center, double Radius, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgArc(SvgPosition Center, double Radius, double Start, double Span, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgPoint(SvgPosition Position, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgPath(string Data, IReadOnlyList<(double X, double Y)> BoundsPoints, bool Fill, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb)
    {
        public bool PreferLocalOrigin { get; init; }
        public bool GuardViewportOrigin { get; init; }
        public bool ScoreViewportOrigin { get; init; }
        public bool EvenOdd { get; init; }
        public SvgGradient? Gradient { get; init; }
        public SvgPosition Position { get; init; }
        public (double X, double Y) Translation => Position.Scaled;
    }

    private sealed record SvgText(
        SvgPosition Position, double Height, double RotationRad, string Text, int Column, int Row, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb)
    {
        public (double A, double B, double C, double D)? Projection { get; init; }
        public bool HasObliqueShear { get; init; }
        public SvgText? Unscaled { get; init; }
        public bool HasWidthScale => Unscaled is not null;
        public double LineSpacing { get; init; } = 1.25;
    }

    // Conservative depth of ink that can extend past an alignment-resolved text box,
    // as a fraction of text height.
    private const double TextInkOverhang = 0.25;

    private readonly record struct OcsProjection(Vector3d X, Vector3d Y, Vector3d Offset, double Scale)
    {
        public static OcsProjection? Create(DwgPoint3D normal, double elevation, double scale)
        {
            var vector = new Vector3d(normal.X, normal.Y, normal.Z);
            if (!double.IsFinite(elevation) || !OcsAxes.IsValidNormal(vector))
            {
                return null;
            }

            var (x, y, z) = OcsAxes.Basis(vector, 0);
            return new OcsProjection(x, y, z * elevation, scale);
        }

        public SvgPosition Position(DwgPoint2D point)
        {
            var world = X * point.X + Y * point.Y + Offset;
            return new(world.X, -world.Y, Scale);
        }

        public (double X, double Y) Project(DwgPoint2D point) => Position(point).Scaled;
    }

    private static List<SvgShape> Collect(DwgDocument document, DwgSvgOptions options)
    {
        double scale = options.Scale;
        var shapes = new List<SvgShape>();
        var hatchAnchors = new Dictionary<OcsProjection, DwgPoint2D>();
        var hiddenLayers = new Dictionary<ulong, DwgLayerInfo>();
        ulong? layerZeroHandle = null;
        foreach (var layer in document.Layers)
        {
            if (layer.Name == "0")
                layerZeroHandle ??= layer.Handle;

            if (!layer.IsVisible)
                hiddenLayers.TryAdd(layer.Handle, layer);
        }

        var inserts = new Dictionary<ulong, DwgEntity>();
        foreach (var entity in document.Entities)
        {
            if (entity.Kind == DwgEntityKind.Insert)
            {
                inserts.TryAdd(entity.Handle, entity);
            }
        }

        foreach (var entity in document.Entities)
        {
            // Unverified legacy surface or polyline layers are not equivalent to stored null layers.
            if (document.Version.Year < 2000 && (entity.Kind == DwgEntityKind.Face3d || entity.TypeCode == 0x0F)
                && (entity.LayerUnread || (entity.LayerHandle is not (null or 0) && entity.Layer is null)))
            {
                Skip(options.ReportDiagnostic, entity, "unverified layer reference");
                continue;
            }

            var insert = entity.Kind == DwgEntityKind.Attrib && entity.OwnerHandle is ulong owner
                ? inserts.GetValueOrDefault(owner)
                : null;
            ulong? insertLayerHandle = insert?.LayerHandle;
            // An owned attribute on layer 0 follows its INSERT. Freezing the INSERT hides every owned attribute.
            bool followsInsertLayer = insert is not null && layerZeroHandle is ulong zero && entity.LayerHandle == zero;
            ulong? effectiveLayerHandle = followsInsertLayer ? insertLayerHandle : entity.LayerHandle;
            var placement = insert ?? entity;
            // A verified R13/R14 model-block member need not carry the direct model-space mode.
            bool isModelSpace = placement.IsModelSpace || (document.Version.Year < 2000 && placement.Space == DwgSpace.Model);
            if (!isModelSpace
                || (effectiveLayerHandle is ulong layer && hiddenLayers.ContainsKey(layer))
                || (insertLayerHandle is ulong insertLayer && hiddenLayers.GetValueOrDefault(insertLayer)?.IsFrozen == true))
            {
                continue;
            }

            if (entity.IsInvisible || insert?.IsInvisible == true)
            {
                continue;
            }

            // Resolve opacity before building shapes so a width-scaled text label and its
            // Unscaled fallback copy carry the same value.
            byte opacity = ResolveOpacity(entity, insert);
            int firstShape = shapes.Count;
            switch (entity.Kind, entity.Geometry)
            {
                case (DwgEntityKind.Line, [var x1, var y1, _, var x2, var y2, _]):
                    if (IsUsable(x1 * scale, y1 * scale, x2 * scale, y2 * scale))
                    {
                        shapes.Add(new SvgLine(new(x1, -y1, scale), new(x2, -y2, scale), entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite coordinates");
                    }

                    break;
                case (DwgEntityKind.Ray or DwgEntityKind.XLine, [var x, var y, _, var dx, var dy, _]):
                    double screenX = x * scale, screenY = -y * scale;
                    if (IsUsable(screenX, screenY, dx, dy) && (dx != 0 || dy != 0))
                    {
                        shapes.Add(new SvgConstructionLine(new(x, -y, scale), dx, -dy,
                            entity.Kind == DwgEntityKind.Ray, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
                    }

                    break;
                case (DwgEntityKind.Circle or DwgEntityKind.Arc, { } g)
                    when entity.CircularExtrusion is { } normal && normal != new DwgPoint3D(0, 0, 1):
                    if (TryBuildProjectedCircular(g, scale, normal, entity, out var projected))
                        shapes.Add(projected);
                    else
                        Skip(options.ReportDiagnostic, entity, "invalid circular geometry");

                    break;
                case (DwgEntityKind.Circle, [var cx, var cy, _, var r]):
                    if (IsUsable((Math.Abs(cx) + r) * scale, (Math.Abs(cy) + r) * scale) && r > 0)
                    {
                        shapes.Add(new SvgCircle(new(cx, -cy, scale), r * scale, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite or non-positive radius");
                    }

                    break;
                case (DwgEntityKind.Arc, [var cx, var cy, _, var r, var start, var end]):
                    if (IsUsable((Math.Abs(cx) + r) * scale, (Math.Abs(cy) + r) * scale, start, end) && r > 0)
                    {
                        var (arcStart, span) = ArcAngles.Normalize(start, end);
                        if (span == Math.Tau)
                            shapes.Add(new SvgCircle(new(cx, -cy, scale), r * scale, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
                        else if (TryBuildFlatArc(new(cx, -cy, scale), r * scale, arcStart, span, entity, out var arc))
                            shapes.Add(arc);
                        else
                            Skip(options.ReportDiagnostic, entity, "scaled arc has no usable radius");
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite or non-positive radius");
                    }

                    break;
                case (DwgEntityKind.Point, [var x, var y, _]):
                    if (IsUsable(x * scale, y * scale))
                    {
                        shapes.Add(new SvgPoint(new(x, -y, scale), entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite coordinates");
                    }

                    break;
                case (DwgEntityKind.Polyline, { Length: >= 5 } g):
                    if (TryBuildPolyline(g, scale, entity, out var poly))
                    {
                        shapes.Add(poly);
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite or insufficient vertices");
                    }

                    break;
                case (DwgEntityKind.Ellipse, { Length: 12 } g):
                    if (TryBuildEllipse(g, scale, entity, out var ellipse))
                    {
                        shapes.Add(ellipse);
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite or invalid ellipse");
                    }

                    break;
                case (DwgEntityKind.Solid or DwgEntityKind.Face3d, { Length: 12 } g):
                    if (TryBuildQuad(g, scale, entity, out var quad))
                    {
                        if (quad.Data.Length > 0) shapes.Add(quad);
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite coordinates");
                    }

                    break;
                case (DwgEntityKind.Text or DwgEntityKind.MText or DwgEntityKind.Attrib, { Length: >= 5 } g)
                    when entity.Kind != DwgEntityKind.Attrib || entity.Attrib?.IsInvisible != true:
                    if (IsUsable(g[0] * scale, g[1] * scale, g[3] * scale, g[4]) && g[3] > 0 && entity.PlainText is { Length: > 0 } plain)
                    {
                        var (column, row) = TextPlacement.Alignment(entity.Kind, g);
                        int colorIndex = entity.EffectiveColorIndex;
                        uint? trueColor = entity.EffectiveTrueColorRgb;
                        if (insert is not null && entity.TrueColorRgb is null)
                        {
                            if (entity.ColorIndex == 0)
                            {
                                (colorIndex, trueColor) = (insert.EffectiveColorIndex, insert.EffectiveTrueColorRgb);
                            }
                            else if (entity.ColorIndex == 256 && followsInsertLayer && insert.LayerColorIndex is int layerColor)
                            {
                                // BYLAYER uses the owning INSERT's layer, not the INSERT's own colour.
                                (colorIndex, trueColor) = (layerColor, insert.LayerTrueColorRgb);
                            }
                        }
                        double x = g[0], y = -g[1];
                        (double A, double B, double C, double D)? projection = null;
                        if (entity.TextExtrusion is { } textNormal)
                        {
                            var vector = new Vector3d(textNormal.X, textNormal.Y, textNormal.Z);
                            if (!OcsAxes.IsValidNormal(vector) || !double.IsFinite(g[2]))
                            {
                                Skip(options.ReportDiagnostic, entity, "invalid text extrusion or elevation");
                                break;
                            }

                            var (ax, ay, az) = OcsAxes.Basis(vector, 0);
                            var anchor = ax * g[0] + ay * g[1] + az * g[2];
                            x = anchor.X;
                            y = -anchor.Y;
                            var (u, v, _) = OcsAxes.Basis(vector, g[4]);
                            projection = (u.X, -u.Y, -v.X, v.Y);
                        }

                        if (entity.Kind == DwgEntityKind.MText && entity.MTextExtrusion is { } mtextNormal)
                        {
                            // The MTEXT anchor and baseline are already in WCS. Its up axis is normal × baseline.
                            var n = new Vector3d(mtextNormal.X, mtextNormal.Y, mtextNormal.Z);
                            var u = entity.MTextXAxis is { } axis
                                ? new Vector3d(axis.X, axis.Y, axis.Z)
                                : new Vector3d(Math.Cos(g[4]), Math.Sin(g[4]), 0);
                            var v = Vector3d.Cross(n, u);
                            if (!OcsAxes.IsValidNormal(n) || !OcsAxes.IsValidNormal(v))
                            {
                                Skip(options.ReportDiagnostic, entity, "invalid MTEXT plane");
                                break;
                            }

                            // With an orthographic top view an edge-on plane has no glyph area.
                            n = n.Normalized();
                            if (n.Z == 0) break;

                            v = v.Normalized();
                            u = Vector3d.Cross(v, n);
                            projection = (u.X, -u.Y, -v.X, v.Y);
                        }

                        bool sheared = false;
                        if (entity.Kind is DwgEntityKind.Text or DwgEntityKind.Attrib && g.Length >= 7 &&
                            TextObliqueShear(g[6]) is double shear)
                        {
                            // Shear about the text anchor, then rotate/project the text plane. SVG local Y
                            // increases downward, so the glyph top moves forward for a positive DWG angle.
                            var (a, b, c, d) = projection ??
                                (Math.Cos(g[4]), -Math.Sin(g[4]), Math.Sin(g[4]), Math.Cos(g[4]));
                            projection = (a, b, c - shear * a, d - shear * b);
                            sheared = true;
                        }

                        if (!IsUsable(x * scale, y * scale))
                        {
                            Skip(options.ReportDiagnostic, entity, "non-finite text position");
                            break;
                        }

                        // Sanitize after DWG formatting is decoded and before measuring or splitting the label.
                        string sanitized = XmlOutputText.ReplaceInvalidCharacters(plain);
                        if (!ReferenceEquals(plain, sanitized))
                            options.ReportDiagnostic?.Invoke($"svg: entity {entity.Handle:X} ({entity.TypeName}): replaced invalid XML characters in text");

                        var label = new SvgText(
                            new(x, y, scale),
                            g[3] * scale,
                            g[4],
                            sanitized,
                            column,
                            row,
                            colorIndex,
                            trueColor)
                        {
                            Projection = projection,
                            HasObliqueShear = sheared,
                            Opacity = opacity,
                            // DXF group 44 scales the nominal 5/3-height baseline distance.
                            // Variable-height AtLeast and non-horizontal flow still use the preview approximation.
                            LineSpacing = entity.Kind == DwgEntityKind.MText &&
                                entity.MTextLayout is { DrawingDirection: 1, LineSpacingStyle: 2, LineSpacingFactor: >= 0.25 and <= 4 } layout
                                ? layout.LineSpacingFactor * (5.0 / 3.0) : 1.25,
                        };
                        // TEXT and ATTRIB store a relative glyph width, unlike MTEXT's box width.
                        // Scale the local baseline axis before the oblique shear and rotation.
                        // Aligned/Fit modes instead depend on their two-point placement.
                        if (entity.Kind is DwgEntityKind.Text or DwgEntityKind.Attrib && g.Length >= 6 &&
                            (g.Length < 8 || g[7] is not (3 or 5)) &&
                            g[5] > 0 && g[5] != 1 && double.IsFinite(g[5]) &&
                            double.IsFinite(g[3] * scale * Math.Max(1, sanitized.Length) * g[5]))
                        {
                            var (a, b, c, d) = projection ??
                                (Math.Cos(g[4]), -Math.Sin(g[4]), Math.Sin(g[4]), Math.Cos(g[4]));
                            if (IsUsable(a * g[5], b * g[5]))
                            {
                                var candidate = label with
                                {
                                    Projection = (a * g[5], b * g[5], c, d),
                                    Unscaled = label,
                                };
                                // Matrix baseline coefficients are serialized in round-trip form,
                                // but an SVG renderer may read them as floats. Do not scale a
                                // readable label into a zero or infinite baseline. Check its
                                // padded ink box at the anchor; the selected frame is checked later.
                                double svgA = RoundedMatrix(a * g[5]), svgB = RoundedMatrix(b * g[5]);
                                if (IsUsable(svgA, svgB) && (svgA != 0 || svgB != 0) &&
                                    HasUsableTextBounds(candidate, candidate.Position))
                                    label = candidate;
                            }
                        }

                        shapes.Add(label);
                    }

                    break;
                case (DwgEntityKind.Polyline3d or DwgEntityKind.Spline or DwgEntityKind.Leader, { Length: >= 7 } g):
                    if (TryBuildVertexStrip(g, scale, entity, allowClosed: entity.Kind != DwgEntityKind.Leader, out var strip))
                    {
                        shapes.Add(strip);
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite or insufficient vertices");
                    }

                    break;
                case (DwgEntityKind.Hatch, _) when entity.Hatch is { } hatch && hatch.Loops.Any(loop => loop.Points.Count >= 2):
                    if (TryBuildHatch(hatch, scale, entity, hatchAnchors, options.ReportDiagnostic, out var hatchPath))
                    {
                        shapes.Add(hatchPath);
                    }

                    break;
            }

            if (opacity != byte.MaxValue)
                for (int i = firstShape; i < shapes.Count; i++)
                    shapes[i] = shapes[i] with { Opacity = opacity };
        }

        return shapes;
    }

    // Only a BYBLOCK attribute takes its owning INSERT's transparency. A missing
    // or BYLAYER value has no decoded layer opacity to resolve here.
    private static byte ResolveOpacity(DwgEntity entity, DwgEntity? insert)
    {
        var word = entity.Transparency == 0x01000000 ? insert?.Transparency : entity.Transparency;
        return word is >= 0x02000000 and <= 0x020000FF or >= 0x03000000 and <= 0x030000FF
            ? (byte)(word!.Value & 0xFF)
            : byte.MaxValue;
    }

    private static bool TryBuildVertexStrip(double[] g, double scale, DwgEntity entity, bool allowClosed, out SvgPath path)
    {
        int count = (g.Length - 1) / 3;
        if (count < 2 || !IsUsable(g))
        {
            path = null!;
            return false;
        }

        bool closed = allowClosed && g[0] != 0.0;
        var sb = new System.Text.StringBuilder();
        var bounds = new List<(double X, double Y)>(count);
        for (int i = 0; i < count; i++)
        {
            double x = g[1 + i * 3] * scale;
            double y = -g[1 + i * 3 + 1] * scale;
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                path = null!;
                return false;
            }

            bounds.Add((x, y));
            sb.Append(FormattableString.Invariant($"{(i == 0 ? 'M' : 'L')} {Num(x)} {Num(y)} "));
        }

        if (closed) sb.Append('Z');
        path = new SvgPath(sb.ToString().TrimEnd(), bounds, false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        return true;
    }

    private static bool TryBuildHatch(
        DwgHatchData hatch, double scale, DwgEntity entity, Dictionary<OcsProjection, DwgPoint2D> hatchAnchors,
        Action<string>? reportDiagnostic, out SvgPath path)
    {
        path = null!;
        if (OcsProjection.Create(hatch.Extrusion, hatch.Elevation, scale) is not { } projection)
        {
            Skip(reportDiagnostic, entity, "invalid plane");
            return false;
        }

        // Elevation along the view direction does not change the projected plane.
        var plane = projection with { Offset = new(projection.Offset.X, projection.Offset.Y, 0) };
        var sb = new System.Text.StringBuilder();
        var bounds = new List<(double X, double Y)>();
        bool wantsFill = hatch.IsSolidFill || hatch.IsGradient;
        bool hasFill = wantsFill && hatch.Loops.Any(loop => HatchBoundaries.Fills(hatch, loop));
        var localProjection = plane with { Offset = default };

        DwgPoint2D? FindAnchor(bool fillOnly)
        {
            foreach (var loop in hatch.Loops)
            {
                if (loop.Points.Count < 2 || (fillOnly && !HatchBoundaries.Fills(hatch, loop))) continue;
                foreach (var point in loop.Points)
                {
                    var (x, y) = plane.Project(point);
                    if (!double.IsFinite(x) || !double.IsFinite(y) || (!LosesSvgPixel(x) && !LosesSvgPixel(y))) continue;

                    // Share a local frame unless the offset is itself distant.
                    if (hatchAnchors.TryGetValue(plane, out var shared))
                    {
                        var (dx, dy) = localProjection.Project(new(point.X - shared.X, point.Y - shared.Y));
                        if (IsUsable(dx, dy) && !LosesSvgPixel(dx) && !LosesSvgPixel(dy)
                            && FitsLocalPrecision(shared, fillOnly))
                            return shared;
                    }

                    return FitsLocalPrecision(point, fillOnly) ? point : null;
                }
            }

            return null;
        }

        bool FitsLocalPrecision(DwgPoint2D candidate, bool fillOnly)
        {
            // Even a loop with no collapsed edges can fold when non-adjacent
            // vertices round together. Keep the world frame for wide hatches.
            foreach (var loop in hatch.Loops)
            {
                if (loop.Points.Count < 2 || (fillOnly && !HatchBoundaries.Fills(hatch, loop))) continue;
                foreach (var point in loop.Points)
                {
                    var (x, y) = localProjection.Project(new(point.X - candidate.X, point.Y - candidate.Y));
                    if (!double.IsFinite(x) || !double.IsFinite(y) || LosesSvgPixel(x) || LosesSvgPixel(y))
                        return false;
                }
            }

            return true;
        }

        var anchor = FindAnchor(hasFill);
        var gradient = hatch.IsGradient ? TryBuildLinearGradient(hatch, anchor is null ? plane : localProjection, anchor) : null;
        bool fill = gradient is not null || (hatch.IsSolidFill && !hatch.IsGradient && hasFill);
        // Unsupported gradients draw outlines, including loops excluded from the fill.
        if (!fill && hasFill) anchor = FindAnchor(false);
        if (anchor is not null) projection = localProjection;
        SvgPosition translation = anchor is { } start ? plane.Position(start) : default;
        foreach (var loop in hatch.Loops)
        {
            if (loop.Points.Count < 2 || (fill && !HatchBoundaries.Fills(hatch, loop))) continue;
            for (int i = 0; i < loop.Points.Count; i++)
            {
                var point = loop.Points[i];
                var (x, y) = projection.Project(anchor is { } local
                    ? new DwgPoint2D(point.X - local.X, point.Y - local.Y) : point);
                if (!IsUsable(x, y))
                {
                    Skip(reportDiagnostic, entity, "non-finite coordinates");
                    return false;
                }

                bounds.Add((x, y));
                sb.Append(FormattableString.Invariant($"{(i == 0 ? 'M' : 'L')} {Num(x)} {Num(y)} "));
            }

            if (loop.IsClosed) sb.Append("Z ");
        }

        if (bounds.Count < 2)
        {
            Skip(reportDiagnostic, entity, "insufficient vertices");
            return false;
        }

        if (anchor is { } origin) hatchAnchors[plane] = origin;
        path = new SvgPath(sb.ToString().TrimEnd(), bounds, fill, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb)
        {
            EvenOdd = fill,
            Gradient = gradient,
            Position = translation,
            PreferLocalOrigin = anchor is not null,
        };
        return true;
    }

    private static SvgGradient? TryBuildLinearGradient(
        DwgHatchData hatch, OcsProjection projection, DwgPoint2D? anchor)
    {
        if (hatch.Gradient is not { IsSingleColor: false, Shift: 0, Stops: [var start, var end] } data ||
            !data.Name.Equals("LINEAR", StringComparison.OrdinalIgnoreCase) || !double.IsFinite(data.AngleRadians) ||
            start.Position != 0 || end.Position != 1 ||
            (start.PackedColor >> 24) != 0xC2 || (end.PackedColor >> 24) != 0xC2)
        {
            return null;
        }

        double cos = Math.Cos(data.AngleRadians), sin = Math.Sin(data.AngleRadians);
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var loop in hatch.Loops)
        {
            if (!HatchBoundaries.Fills(hatch, loop)) continue;
            foreach (var point in loop.Points)
            {
                double along = cos * (point.X - (anchor?.X ?? 0)) + sin * (point.Y - (anchor?.Y ?? 0));
                min = Math.Min(min, along);
                max = Math.Max(max, along);
            }
        }

        if (!IsUsable(min, max) || max <= min) return null;

        // Determine the endpoints in OCS. Transform the whole gradient, not just its endpoints:
        // a tilted hatch foreshortens one axis, so projecting only the vector changes the colour bands.
        var x = projection.X * cos + projection.Y * sin;
        var y = projection.Y * cos - projection.X * sin;
        if (Math.Abs(x.X * y.Y - x.Y * y.X) <= 1e-12) return null; // Edge-on plane.
        double scale = projection.Scale;
        double a = x.X * scale, b = -x.Y * scale, c = y.X * scale, d = -y.Y * scale;
        double e = projection.Offset.X * scale, f = -projection.Offset.Y * scale;
        if (!IsUsable(a, b, c, d, e, f)) return null;
        string matrix = $"matrix({GradientNumber(a)} {GradientNumber(b)} {GradientNumber(c)} {GradientNumber(d)} {GradientNumber(e)} {GradientNumber(f)})";
        return new SvgGradient(min, max, start.Rgb, end.Rgb, matrix);
    }

    private static string GradientNumber(double value) => value.ToString("G17", CultureInfo.InvariantCulture);

    private static bool TryBuildPolyline(double[] g, double scale, DwgEntity entity, out SvgPath path)
    {
        int count = (g.Length - 2) / 3;
        if (count < 2 || !IsUsable(g))
        {
            path = null!;
            return false;
        }

        if (entity.PolylineExtrusion is { } normal && normal != new DwgPoint3D(0, 0, 1))
        {
            return TryBuildProjectedPolyline(g, count, scale, normal, entity, out path);
        }

        // Shifting an already precise axis can round a short arc chord to zero.
        double x = 0, y = 0;
        for (int i = 0; i < count && (x == 0 || y == 0); i++)
        {
            double vx = g[2 + i * 3], vy = -g[3 + i * 3];
            if (x == 0 && LosesSvgPixel(vx * scale)) x = vx;
            if (y == 0 && LosesSvgPixel(vy * scale)) y = vy;
        }

        var origin = new SvgPosition(x, y, scale);
        var (worldX, worldY) = origin.Scaled;
        // Subtract the origin before scaling so compact paths retain their chords at large
        // offsets. Keep wide paths in world coordinates if the local frame would lose detail.
        if ((x != 0 || y != 0) && IsUsable(worldX, worldY)
            && TryBuildFlatPolyline(g, count, scale, entity, origin, out path))
            return true;

        return TryBuildFlatPolyline(g, count, scale, entity, default, out path);
    }

    private static bool TryBuildFlatPolyline(
        double[] g, int count, double scale, DwgEntity entity, SvgPosition origin, out SvgPath path)
    {
        const double minimumBulge = 1e-12;
        bool closed = g[0] != 0.0;
        int segments = closed ? count : count - 1;

        // SVG derives an arc's centre from the serialized chord and radius. Keep their full
        // precision, including a start vertex written by an earlier move or line command.
        bool hasBulges = false;
        for (int i = 0; i < segments; i++)
        {
            if (Math.Abs(g[4 + i * 3]) >= minimumBulge)
            {
                hasBulges = true;
                break;
            }
        }

        string PathNumber(double value) =>
            hasBulges && value != 0.0 ? value.ToString("R", CultureInfo.InvariantCulture) : Num(value);

        var sb = new System.Text.StringBuilder();
        var bounds = new List<(double X, double Y)>(count);
        double x0 = X(0);
        double y0 = Y(0);
        path = null!;
        if (!IsUsable(x0, y0)) return false;
        sb.Append(FormattableString.Invariant($"M {PathNumber(x0)} {PathNumber(y0)}"));
        bounds.Add((x0, y0));

        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % count;
            double x1 = X(i);
            double y1 = Y(i);
            double bulge = g[2 + i * 3 + 2];
            double x2 = X(next);
            double y2 = Y(next);
            if (!IsUsable(x2, y2)) return false;
            bool isArc = Math.Abs(bulge) >= minimumBulge;
            if ((origin.X != 0 && LosesSegmentAxis(x1, x2, g[2 + i * 3], g[2 + next * 3], isArc)) ||
                (origin.Y != 0 && LosesSegmentAxis(y1, y2, -g[3 + i * 3], -g[3 + next * 3], isArc)))
                return false;
            bounds.Add((x2, y2));

            if (!isArc || (x1 == x2 && y1 == y2))
            {
                sb.Append(FormattableString.Invariant($" L {PathNumber(x2)} {PathNumber(y2)}"));
            }
            else
            {
                double dx = x2 - x1, dy = y2 - y1;
                double chord = double.Hypot(dx, dy);
                double absBulge = Math.Abs(bulge);
                double r = (chord / 4) * (absBulge + 1 / absBulge);
                double h = (chord / 4) * (bulge - 1 / bulge);
                double cx = x1 * 0.5 + x2 * 0.5 - h * (dy / chord);
                double cy = y1 * 0.5 + y2 * 0.5 + h * (dx / chord);
                if (!IsUsable(r, cx, cy)) return false;

                int largeArc = absBulge > 1.0 ? 1 : 0;
                // In SVG y-down space, positive world bulge (CCW) sweeps with flag 0, negative with flag 1.
                int sweep = bulge > 0 ? 0 : 1;
                string radius = PathNumber(r);
                sb.Append(FormattableString.Invariant($" A {radius} {radius} 0 {largeArc} {sweep} {PathNumber(x2)} {PathNumber(y2)}"));

                // The vertex list alone does not enclose the curved path. Add only the
                // cardinal points inside this signed sweep, not the whole circle.
                double start = Math.Atan2(y1 - cy, x1 - cx);
                double span = 4 * Math.Atan(absBulge);
                for (int k = 0; k < 4; k++)
                {
                    double angle = k * Math.PI / 2;
                    double offset = ArcAngles.PositiveAngle(sweep == 0 ? start - angle : angle - start);
                    if (offset > span) continue;
                    var (x, y) = k switch
                    {
                        0 => (cx + r, cy),
                        1 => (cx, cy + r),
                        2 => (cx - r, cy),
                        _ => (cx, cy - r),
                    };
                    if (!IsUsable(x, y)) return false;
                    bounds.Add((x, y));
                }
            }
        }

        if (closed)
        {
            sb.Append(" Z");
        }

        if (origin != default)
        {
            var (tx, ty) = origin.Scaled;
            if (bounds.Any(p => LosesSvgPixel(p.X) || LosesSvgPixel(p.Y) || !IsUsable(p.X + tx, p.Y + ty)))
                return false;
        }

        path = new SvgPath(sb.ToString(), bounds, Fill: false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb)
        {
            Position = origin,
            PreferLocalOrigin = origin != default,
            GuardViewportOrigin = true,
        };
        return true;

        double X(int index) => (g[2 + index * 3] - origin.X) * scale;
        double Y(int index) => (-g[3 + index * 3] - origin.Y) * scale;

        bool LosesSegmentAxis(double a, double b, double from, double to, bool isArc)
        {
            if (from == to) return false;
            if (a == b && from * scale != to * scale) return true;
            double local = (double)ParseSvgFloat(PathNumber(b)) - ParseSvgFloat(PathNumber(a));
            if (!isArc && local != 0) return false;
            double world = (double)ParseSvgFloat(PathNumber(to * scale)) - ParseSvgFloat(PathNumber(from * scale));
            if (local == 0 && world != 0) return true;
            // Even a nonzero chord can rotate a large arc outside its computed bounds.
            double expected = (to - from) * scale;
            return isArc && Math.Abs(local - expected) > Math.Abs(world - expected);
        }
    }

    private static bool TryBuildProjectedPolyline(
        double[] g, int count, double scale, DwgPoint3D normal, DwgEntity entity, out SvgPath path)
    {
        path = null!;
        if (OcsProjection.Create(normal, g[1], scale) is not { } projection) return false;

        bool closed = g[0] != 0.0;
        int segments = closed ? count : count - 1;
        bool hasArcs = Enumerable.Range(0, segments).Any(i => IsArc(i, (i + 1) % count));
        // SVG reconstructs each arc from its endpoints. Apply the drawing offset after
        // that reconstruction so rounding at large coordinates cannot distort a thin ellipse.
        DwgPoint2D origin = hasArcs ? ReadVertex(0) : default;
        // Keep the OCS origin if moving it to a distant vertex would lose coordinate precision.
        if (origin != default && !Enumerable.Range(0, count).All(PreservesVertex)) origin = default;
        var position = hasArcs ? projection.Position(origin) : default;
        var translation = position.Scaled;
        if (!IsUsable(translation.X, translation.Y)) return false;
        if (hasArcs) projection = projection with { Offset = default };

        var data = new System.Text.StringBuilder();
        var bounds = new List<(double X, double Y)>(count);
        var first = projection.Project(Vertex(0));
        if (!IsUsable(first.X, first.Y)) return false;
        data.Append(CultureInfo.InvariantCulture, $"M {Coordinate(first.X)} {Coordinate(first.Y)}");
        bounds.Add(first);

        for (int i = 0; i < segments; i++)
        {
            int j = (i + 1) % count;
            var end = projection.Project(Vertex(j));
            if (!IsUsable(end.X, end.Y)) return false;
            if (!IsArc(i, j))
            {
                // Z alone draws a straight closing segment.
                if ((!closed || j != 0) && (!hasArcs || end != projection.Project(Vertex(i))))
                    data.Append(CultureInfo.InvariantCulture, $" L {Coordinate(end.X)} {Coordinate(end.Y)}");
                bounds.Add(end);
                continue;
            }

            var start = Vertex(i);
            var last = Vertex(j);
            double dx = last.X - start.X, dy = last.Y - start.Y;
            double chord = double.Hypot(dx, dy);
            double bulge = g[4 + i * 3], magnitude = Math.Abs(bulge);
            double radius = (chord / 4) * (magnitude + 1 / magnitude);
            double height = (chord / 4) * (1 / bulge - bulge);
            double cx = start.X * 0.5 + last.X * 0.5 - height * (dy / chord);
            double cy = start.Y * 0.5 + last.Y * 0.5 + height * (dx / chord);
            double angle = Math.Atan2(start.Y - cy, start.X - cx);
            double scaledRadius = radius * scale;
            double signedRadius = Math.CopySign(scaledRadius, bulge);

            // Reverse the sine axis and start parameter together for a clockwise OCS bulge.
            // Supply the actual polyline vertices so both neighbours meet the arc exactly.
            if (!TryAppendProjectedConic(data, bounds, projection.Project(new DwgPoint2D(cx, cy)),
                (projection.X.X * scaledRadius, -projection.X.Y * scaledRadius),
                (projection.Y.X * signedRadius, -projection.Y.Y * signedRadius),
                bulge > 0 ? angle : -angle, 4 * Math.Atan(magnitude), (projection.Project(start), end)))
                return false;
        }

        if (closed) data.Append(" Z");

        if (translation != default && bounds.Any(p => !IsUsable(p.X + translation.X, p.Y + translation.Y)))
            return false;

        path = new SvgPath(data.ToString(), bounds, Fill: false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb)
        {
            Position = position,
        };
        return true;

        DwgPoint2D ReadVertex(int i) => new(g[2 + i * 3], g[3 + i * 3]);
        DwgPoint2D Vertex(int i) => new(g[2 + i * 3] - origin.X, g[3 + i * 3] - origin.Y);
        bool IsArc(int i, int j) => Math.Abs(g[4 + i * 3]) >= BulgeArc.MinimumSampledBulge && ReadVertex(i) != ReadVertex(j);
        string Coordinate(double value) => hasArcs ? value.ToString("R", CultureInfo.InvariantCulture) : Num(value);

        bool PreservesVertex(int i)
        {
            var local = Vertex(i);
            return new DwgPoint2D(local.X + origin.X, local.Y + origin.Y) == ReadVertex(i);
        }
    }

    private static bool TryBuildFlatArc(SvgPosition center, double radius, double start, double span,
        DwgEntity entity, out SvgShape shape)
    {
        shape = null!;
        if (radius <= 0) return false;
        var arc = new SvgArc(center, radius, start, span, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        var (x1, y1, x2, y2) = ArcEndpoints(arc);
        // Compare the serialized numbers at the precision a renderer may use. This treats
        // signed zeros as equal and catches short chords lost to single-precision rounding.
        float svgRadius = ParseSvgFloat(Num(radius));
        var svgStart = (X: ParseSvgFloat(Num(x1)), Y: ParseSvgFloat(Num(y1)));
        var svgEnd = (X: ParseSvgFloat(Num(x2)), Y: ParseSvgFloat(Num(y2)));
        if (svgRadius > 0 && svgStart != svgEnd && IsUsable(svgRadius, svgStart.X, svgStart.Y, svgEnd.X, svgEnd.Y))
        {
            shape = arc;
            return true;
        }

        if (!TryBuildProjectedConic(center, (radius, 0), (0, -radius), start, span, entity, out var path))
            return false;
        shape = path;
        return true;
    }

    private static bool TryBuildProjectedCircular(double[] g, double scale, DwgPoint3D normal, DwgEntity entity, out SvgShape shape)
    {
        shape = null!;
        if (g.Length != (entity.Kind == DwgEntityKind.Arc ? 6 : 4) || !IsUsable(g) || g[3] <= 0)
            return false;

        if (OcsProjection.Create(normal, g[2], scale) is not { } projection)
            return false;

        var center = projection.Position(new DwgPoint2D(g[0], g[1]));
        double radius = g[3] * scale;
        if (g.Length == 4 && normal is { X: 0, Y: 0 })
        {
            if (!IsUsable(Math.Abs(center.Scaled.X) + radius, Math.Abs(center.Scaled.Y) + radius))
                return false;

            shape = new SvgCircle(center, radius, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
            return true;
        }

        // Project the radius vectors independently of the center to preserve small
        // curves at large world coordinates.
        var cosineAxis = (projection.X.X * radius, -projection.X.Y * radius);
        var sineAxis = (projection.Y.X * radius, -projection.Y.Y * radius);
        var (start, span) = g.Length == 6 ? ArcAngles.Normalize(g[4], g[5]) : (0.0, Math.Tau);
        if (!TryBuildProjectedConic(center, cosineAxis, sineAxis, start, span, entity, out var path))
            return false;

        shape = path;
        return true;
    }

    private static bool TryBuildEllipse(double[] g, double scale, DwgEntity entity, out SvgPath path)
    {
        if (!IsUsable(g) || !EllipseAxes.TryGetMinor(g, out var minor))
        {
            path = null!;
            return false;
        }

        var (start, span) = ArcAngles.Normalize(g[7], g[8]);
        return TryBuildProjectedConic(new(g[0], -g[1], scale),
            (g[3] * scale, -g[4] * scale), (minor.X * scale, -minor.Y * scale),
            start, span, entity, out path);
    }

    private static bool TryBuildProjectedConic(
        SvgPosition position, (double X, double Y) cosineAxis, (double X, double Y) sineAxis,
        double start, double span, DwgEntity entity, out SvgPath path)
    {
        path = null!;
        var center = position.Scaled;
        if (!IsUsable(center.X, center.Y)) return false;
        var data = new System.Text.StringBuilder();
        var bounds = new List<(double X, double Y)>(6);
        // Let the SVG renderer reconstruct the curve before adding the world offset.
        // Otherwise a thin ellipse can acquire coincident endpoints after that addition.
        if (!TryAppendProjectedConic(data, bounds, (0, 0), cosineAxis, sineAxis, start, span)) return false;
        if (bounds.Any(p => !IsUsable(p.X + center.X, p.Y + center.Y))) return false;
        path = new SvgPath(data.ToString(), bounds, Fill: false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb)
        {
            Position = position,
            ScoreViewportOrigin = true,
        };
        return true;
    }

    private static bool TryAppendProjectedConic(
        System.Text.StringBuilder data, List<(double X, double Y)> bounds,
        (double X, double Y) center, (double X, double Y) cosineAxis, (double X, double Y) sineAxis,
        double start, double span, ((double X, double Y) Start, (double X, double Y) End)? vertices = null)
    {
        var (cx, cy) = center;
        var (ux, uy) = cosineAxis;
        var (vx, vy) = sineAxis;
        if (!IsUsable(cx, cy, ux, uy, vx, vy)) return false;

        bool closed = vertices is null && span >= Math.Tau - 1e-9;
        if (closed) span = Math.Tau;

        // For each screen axis, extrema occur where the derivative of u*cos(t)+v*sin(t) is zero.
        double tx = Math.Atan2(vx, ux), ty = Math.Atan2(vy, uy);
        var extrema = new[] { tx, tx + Math.PI, ty, ty + Math.PI }
            .Select(t => ArcAngles.PositiveAngle(t - start)).Where(t => t > 0 && t < span)
            .Order().ToArray();
        var first = vertices?.Start ?? Project(0);
        var last = vertices?.End ?? Project(span);
        if (!IsUsable(first.X, first.Y, last.X, last.Y)) return false;
        foreach (var point in extrema.Select(Project))
        {
            if (!IsUsable(point.X, point.Y)) return false;
            bounds.Add(point);
        }
        bounds.Add(first);
        bounds.Add(last);
        if (vertices is null) data.Append(CultureInfo.InvariantCulture, $"M {first.X:R} {first.Y:R}");

        // The projected basis need not be orthogonal. The eigenvalues of M*M^T are
        // the squared SVG radii; its principal eigenvector gives the SVG axis angle.
        double norm = Math.Max(Math.Max(Math.Abs(ux), Math.Abs(uy)), Math.Max(Math.Abs(vx), Math.Abs(vy)));
        if (norm == 0) return false;

        double ax = ux / norm, ay = uy / norm, bx = vx / norm, by = vy / norm;
        double xx = ax * ax + bx * bx, xy = ax * ay + bx * by, yy = ay * ay + by * by;
        double determinant = ax * by - ay * bx;
        double major = Math.Sqrt((xx + yy + double.Hypot(xx - yy, 2 * xy)) * 0.5);
        double radius1 = major * norm, radius2 = Math.Abs(determinant) / major * norm;
        if (!IsUsable(radius1, radius2)) return false;

        if (radius2 <= radius1 * 1e-12)
        {
            // An edge-on ellipse traces a line and can reverse direction within an arc.
            // Include the interior turning points even when the endpoints coincide.
            AppendLineSpan(0, span, last);
        }
        else
        {
            double rotation = Math.Atan2(2 * xy, xx - yy) * (90.0 / Math.PI);
            int sweep = determinant > 0 ? 1 : 0;
            // Subdivide into quarter turns or less: coincident endpoints cannot encode a
            // full ellipse, and avoiding half turns keeps the selected centre unambiguous.
            int count = (int)Math.Ceiling(span / (Math.PI / 2));
            var current = first;
            double previousOffset = 0;
            for (int i = 1; i <= count; i++)
            {
                double offset = span * i / count;
                var end = i == count ? (closed ? first : last) : Project(offset);
                if (!IsUsable(end.X, end.Y)) return false;

                if (end == current)
                {
                    // SVG omits arcs whose endpoints project to the same coordinates.
                    AppendLineSpan(previousOffset, offset, end);
                }
                else
                {
                    data.Append(CultureInfo.InvariantCulture, $" A {radius1:R} {radius2:R} {rotation:R} 0 {sweep} {end.X:R} {end.Y:R}");
                }

                current = end;
                previousOffset = offset;
            }
        }

        if (closed) data.Append(" Z");
        return true;

        (double X, double Y) Project(double offset)
        {
            (double sin, double cos) = Math.SinCos(start + offset);
            return (cx + ux * cos + vx * sin, cy + uy * cos + vy * sin);
        }

        void AppendLineSpan(double from, double to, (double X, double Y) end)
        {
            var previous = from == 0 ? first : Project(from);
            foreach (var point in extrema.Where(t => t > from && t < to).Select(Project).Append(end))
            {
                if (vertices is not null && point == previous) continue;
                data.Append(CultureInfo.InvariantCulture, $" L {point.X:R} {point.Y:R}");
                previous = point;
            }
        }
    }

    private static bool TryBuildQuad(double[] g, double scale, DwgEntity entity, out SvgPath path)
    {
        if (!IsUsable(g))
        {
            path = null!;
            return false;
        }

        bool bowtie = entity.Kind == DwgEntityKind.Solid;
        OcsProjection? projection = null;
        if (bowtie && entity.SolidExtrusion is { } normal && normal != new DwgPoint3D(0, 0, 1))
        {
            projection = OcsProjection.Create(normal, g[2], scale);
            if (projection is null)
            {
                path = null!;
                return false;
            }
        }

        (double X, double Y) Project(int i) => projection is { } p
            ? p.Project(new DwgPoint2D(g[i], g[i + 1]))
            : (g[i] * scale, -g[i + 1] * scale);
        ReadOnlySpan<int> offsets = [0, 3, bowtie ? 9 : 6, bowtie ? 6 : 9];
        (double X, double Y)[] corners = [Project(offsets[0]), Project(offsets[1]), Project(offsets[2]), Project(offsets[3])];
        int invisibleEdges = bowtie ? 0 : entity.FaceInvisibleEdges & 0x0F;

        bool IsVisible(int corner)
        {
            // Only vertices incident to a visible edge are written into the path.
            int incidentEdges = (1 << corner) | (1 << ((corner + 3) % 4));
            return (invisibleEdges & incidentEdges) != incidentEdges;
        }

        double originX = 0, originY = 0;
        for (int corner = 0; corner < corners.Length; corner++)
        {
            if (!IsVisible(corner)) continue;
            var (x, y) = corners[corner];
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                path = null!;
                return false;
            }

            if (projection is null)
            {
                if (originX == 0 && LosesSvgPixel(x)) originX = g[offsets[corner]];
                if (originY == 0 && LosesSvgPixel(y)) originY = -g[offsets[corner] + 1];
            }
        }

        SvgPosition position = default;
        if (originX != 0 || originY != 0)
        {
            // Subtract in drawing units before scaling, just as for compact flat polylines.
            var local = new (double X, double Y)[4];
            bool fits = true;
            for (int corner = 0; corner < corners.Length; corner++)
            {
                int i = offsets[corner];
                var point = ((g[i] - originX) * scale, (-g[i + 1] - originY) * scale);
                local[corner] = point;
                if (IsVisible(corner) && (LosesSvgPixel(point.Item1) || LosesSvgPixel(point.Item2)))
                    fits = false;
            }

            for (int edge = 0; fits && edge < corners.Length; edge++)
            {
                if ((invisibleEdges & (1 << edge)) != 0) continue;
                int next = (edge + 1) % corners.Length;
                var expected = DrawingDelta(offsets[edge], offsets[next]);
                fits = !Worsens(expected.X, SvgDelta(corners[edge].X, corners[next].X), SvgDelta(local[edge].X, local[next].X))
                    && !Worsens(expected.Y, SvgDelta(corners[edge].Y, corners[next].Y), SvgDelta(local[edge].Y, local[next].Y));
            }

            // Edge errors can cancel differently in the two diagonals of a thin SOLID.
            if (fits && bowtie)
            {
                var a = DrawingDelta(offsets[0], offsets[2]);
                var b = DrawingDelta(offsets[1], offsets[3]);
                fits = !Worsens(a.X * b.Y - a.Y * b.X, TwiceSvgArea(corners), TwiceSvgArea(local));
            }

            (double X, double Y) DrawingDelta(int from, int to) =>
                ((g[to] - g[from]) * scale, (g[from + 1] - g[to + 1]) * scale);

            static bool Worsens(double expected, double world, double moved) =>
                (expected != 0 && world != 0 && moved == 0) || Math.Abs(moved - expected) > Math.Abs(world - expected);

            if (fits)
            {
                corners = local;
                position = new(originX, originY, scale);
            }
        }

        var (x0, y0) = corners[0];
        var (x1, y1) = corners[1];
        var (x2, y2) = corners[2];
        var (x3, y3) = corners[3];
        (string data, IReadOnlyList<(double X, double Y)> bounds) = invisibleEdges == 0
            ? (FormattableString.Invariant($"M {Num(x0)} {Num(y0)} L {Num(x1)} {Num(y1)} L {Num(x2)} {Num(y2)} L {Num(x3)} {Num(y3)} Z"), corners)
            : VisibleFaceEdges(corners, invisibleEdges);
        path = new SvgPath(data, bounds, Fill: bowtie, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb)
        {
            Position = position,
            PreferLocalOrigin = position != default,
            GuardViewportOrigin = true,
        };
        return true;
    }

    private static double TwiceSvgArea((double X, double Y)[] corners)
    {
        // The cross product of the two diagonals gives twice the signed area.
        double dx1 = SvgDelta(corners[0].X, corners[2].X);
        double dy1 = SvgDelta(corners[0].Y, corners[2].Y);
        double dx2 = SvgDelta(corners[1].X, corners[3].X);
        double dy2 = SvgDelta(corners[1].Y, corners[3].Y);
        return dx1 * dy2 - dy1 * dx2;
    }

    private static (string Data, IReadOnlyList<(double X, double Y)> Bounds) VisibleFaceEdges(
        (double X, double Y)[] corners, int invisibleEdges)
    {
        // Start after a hidden edge so a visible run can cross vertex 1 without breaking its stroke join.
        int first = 0;
        while ((invisibleEdges & (1 << first)) == 0) first++;
        var data = new System.Text.StringBuilder();
        var bounds = new List<(double X, double Y)>(4);
        bool run = false;
        for (int i = 1; i <= 4; i++)
        {
            int edge = (first + i) % 4;
            if ((invisibleEdges & (1 << edge)) != 0)
            {
                run = false;
                continue;
            }

            var from = corners[edge];
            var to = corners[(edge + 1) % 4];
            // A triangle repeats vertex 3 as vertex 4; the next edge still has the fourth flag.
            if (from == to) continue;
            if (!run)
            {
                data.Append(CultureInfo.InvariantCulture, $" M {Num(from.X)} {Num(from.Y)}");
                bounds.Add(from);
            }

            data.Append(CultureInfo.InvariantCulture, $" L {Num(to.X)} {Num(to.Y)}");
            bounds.Add(to);
            run = true;
        }

        return (data.ToString().TrimStart(), bounds);
    }

    private static void Skip(Action<string>? reportDiagnostic, DwgEntity entity, string reason) =>
        reportDiagnostic?.Invoke($"svg: entity {entity.Handle:X} ({entity.TypeName}) skipped: {reason}");

    private static bool IsUsable(params double[] values) => values.All(double.IsFinite);

    private static (double X1, double Y1, double X2, double Y2) ArcEndpoints(SvgArc arc) =>
        (
            arc.Center.Scaled.X + arc.Radius * Math.Cos(arc.Start),
            arc.Center.Scaled.Y - arc.Radius * Math.Sin(arc.Start),
            arc.Center.Scaled.X + arc.Radius * Math.Cos(arc.Start + arc.Span),
            arc.Center.Scaled.Y - arc.Radius * Math.Sin(arc.Start + arc.Span)
        );

    // Preserve the viewport and exact path endpoints chosen above. A nearly closed arc can
    // have a well-separated rounded chord yet reconstruct around a substantially wrong center.
    // Three shorter spans avoid that sensitivity without using two near-semicircles.
    private static string? SplitNearFullArc(SvgArc arc, double x1, double y1, double x2, double y2,
        (double X, double Y, double Width, double Height) view)
    {
        if (Math.Tau - arc.Span > 0.01) return null;
        var (cx, cy) = arc.Center.Scaled;
        double r = Rounded(arc.Radius), a = Rounded(x1), b = Rounded(y1), c = Rounded(x2), d = Rounded(y2);
        if (!(r > 0) || !double.IsFinite(r) || !IsUsable(a, b, c, d, view.X, view.Y, view.Width, view.Height))
            return null;

        // The center error shrinks only as the chord grows past the coordinate spacing, so no chord
        // length is safe on its own. Keep the single command only when its center is already within a pixel.
        bool large = arc.Span > Math.PI;
        double originalError = CenterError(a, b, c, d, r, large, cx, cy);
        if (originalError <= 1) return null;

        var first = Point(1);
        var second = Point(2);
        double splitError = 0;
        var p = (X: a, Y: b);
        foreach (var q in new[] { (Rounded(first.X), Rounded(first.Y)), (Rounded(second.X), Rounded(second.Y)), (c, d) })
        {
            if (p == q) return null;
            var segment = ReconstructedArc(p.X, p.Y, q.Item1, q.Item2, r, large: false);
            if (!IsUsable(segment.MinX, segment.MinY, segment.MaxX, segment.MaxY, segment.CenterX, segment.CenterY)
                || segment.MinX < view.X || segment.MinY < view.Y
                || segment.MaxX > view.X + view.Width || segment.MaxY > view.Y + view.Height
                || segment.Radius != r
                || double.Hypot(segment.CenterX - cx, segment.CenterY - cy) > r / 100)
                return null;
            double error = CenterError(p.X, p.Y, q.Item1, q.Item2, r, large: false, cx, cy);
            if (!IsUsable(error)) return null;
            splitError = Math.Max(splitError, error);
            p = q;
        }

        // Keep the single command when splitting does not reconstruct its center more accurately.
        if (IsUsable(originalError) && splitError >= originalError)
            return null;

        string radius = Num(arc.Radius);
        return $"M {Num(x1)} {Num(y1)} A {radius} {radius} 0 0 0 {Num(first.X)} {Num(first.Y)}"
            + $" A {radius} {radius} 0 0 0 {Num(second.X)} {Num(second.Y)} A {radius} {radius} 0 0 0 {Num(x2)} {Num(y2)}";

        (double X, double Y) Point(int part)
        {
            var (sin, cos) = Math.SinCos(arc.Start + part * (arc.Span / 3));
            return (cx + arc.Radius * cos, cy - arc.Radius * sin);
        }
    }

    // The renderer's arithmetic is not known exactly, so a center counts as reconstructed only as
    // well as the worse of its single-precision result and the exact center of the rounded chord.
    private static double CenterError(
        double x1, double y1, double x2, double y2, double radius, bool large, double cx, double cy)
    {
        var exact = ReconstructedArc(x1, y1, x2, y2, radius, large);
        return Math.Max(RendererArcCenterError(x1, y1, x2, y2, radius, large, cx, cy),
            double.Hypot(exact.CenterX - cx, exact.CenterY - cy));
    }

    // Rebuild the arc center as a renderer does. It scales the endpoints by the radius in single
    // precision first, so a chord that survives serialization can still lose its direction there.
    private static double RendererArcCenterError(
        double x1, double y1, double x2, double y2, double radius, bool large, double cx, double cy)
    {
        float rx = (float)radius, ry = rx;
        float p1x = (float)x1, p1y = (float)y1, p2x = (float)x2, p2y = (float)y2;
        float midX = (p1x - p2x) * 0.5f, midY = (p1y - p2y) * 0.5f;
        float radiiScale = midX * midX / (rx * rx) + midY * midY / (ry * ry);
        if (radiiScale > 1)
        {
            float scale = MathF.Sqrt(radiiScale);
            rx *= scale;
            ry *= scale;
        }

        float inverseX = 1f / rx, inverseY = 1f / ry;
        float u1x = p1x * inverseX, u1y = p1y * inverseY;
        float u2x = p2x * inverseX, u2y = p2y * inverseY;
        float dx = u2x - u1x, dy = u2y - u1y;
        float d = dx * dx + dy * dy;
        float factor = MathF.Sqrt(MathF.Max(1f / d - 0.25f, 0f));
        if (!large) factor = -factor;
        float centerX = (u1x + u2x) * 0.5f - dy * factor;
        float centerY = (u1y + u2y) * 0.5f + dx * factor;
        double error = double.Hypot((double)centerX * rx - cx, (double)centerY * ry - cy);
        return double.IsFinite(error) ? error : double.PositiveInfinity;
    }

    private static SvgArc InViewport(SvgArc arc, SvgPosition frame)
    {
        var (x, y) = arc.Center.RelativeTo(frame);
        return arc with { Center = new(x, y) };
    }

    private static double PointMarkerRadius(double width, double height)
        => Math.Max(0.015 * Math.Max(width, height), 3.0);

    private static bool CollapsesMarkerAxis(double center, double radius)
    {
        float svgCenter = MathF.Abs(ParseSvgFloat(Num(center)));
        // The marker can be clipped even when its rounded diameter is nonzero.
        return MathF.BitIncrement(svgCenter) - svgCenter > 1
            || (float)(svgCenter - radius) == (float)(svgCenter + radius);
    }

    private static double Margin(double width, double height, double strokePadding)
        => Math.Max(Math.Max(0.02 * Math.Max(width, height), 8.0), strokePadding);

    private static double StrokePadding(List<SvgShape> shapes, double strokeWidth)
    {
        if (strokeWidth <= 4.0) return 0; // Already covered by the minimum 8 px margin.
        // SVG defaults to a miter limit of 4. The outside corner can extend by
        // up to four half-widths. Unjoined paths, circles, and round caps need one.
        if (shapes.Any(s => s is SvgPath)) return 2 * strokeWidth;
        return shapes.Any(s => s is SvgLine or SvgCircle or SvgArc) ? 0.5 * strokeWidth : 0;
    }

    private static bool HasStrokePadding(double min, double size, double margin, double padding)
    {
        // Check the serialized coordinates, including the precision available to SVG renderers.
        double viewMin = ParseSvgFloat(Num(min - margin));
        double viewSize = ParseSvgFloat(Num(size + 2 * margin));
        double first = ParseSvgFloat(Num(min)) - viewMin;
        double last = ParseSvgFloat(Num(min + size)) - viewMin;
        return first >= padding && viewSize - last >= padding;
    }

    private static bool PaddedViewportUsable(double minX, double minY, double width, double height, double margin)
        => IsUsable(minX - margin, minY - margin, width + 2 * margin, height + 2 * margin);

    // A finite double viewBox can still be discarded by a renderer reading floats.
    // Apply this stricter check only to the new width-scale operation.
    private static bool PaddedViewportRenderable(double minX, double minY, double width, double height, double margin)
    {
        double svgWidth = Rounded(width + 2 * margin), svgHeight = Rounded(height + 2 * margin);
        return svgWidth > 0 && svgHeight > 0 &&
            IsUsable(Rounded(minX - margin), Rounded(minY - margin), svgWidth, svgHeight,
                Rounded(minX + width + margin), Rounded(minY + height + margin));
    }

    private static (SvgPosition Frame, double MinX, double MinY, double Width, double Height, double Margin) SelectViewport(
        List<SvgShape> shapes, double strokePadding)
    {
        var (frame, width, height, margin) = UnscoredViewport(shapes, strokePadding, wideInk: false);
        // A moved frame can also drop the chord of an ARC; score origins when the
        // frame changed so a line or text anchor does not erase it.
        if (shapes.Any(s => s is SvgPath { ScoreViewportOrigin: true })
            || (frame.Scaled != default && shapes.Any(s => s is SvgArc)))
        {
            var scored = ScoredViewportOrigin(shapes, frame, width, height, margin, strokePadding);
            frame = KeepArcChords(shapes, scored ?? frame, strokePadding, searchSkipped: scored is null);
        }

        (double minX, double minY, width, height) = ViewBox(shapes, frame);
        margin = Margin(width, height, strokePadding);
        return (frame, minX, minY, width, height, margin);
    }

    // The frame chosen from the drawing's bounds alone, before any scored search.
    private static (SvgPosition Frame, double Width, double Height, double Margin) UnscoredViewport(
        List<SvgShape> shapes, double strokePadding, bool wideInk, bool firstLineOrigin = false)
    {
        var (minX, minY, width, height) = ViewBox(shapes, default, wideInk);
        double margin = Margin(width, height, strokePadding);
        var frame = ViewportOrigin(shapes, minX - margin, minY - margin, width, height, margin, strokePadding, firstLineOrigin);
        if (frame.Scaled == default)
            frame = FallbackOrigin(shapes, minX, minY, width, height, margin, strokePadding);
        return (frame, width, height, margin);
    }

    // The scorer protects the frame it starts from, which may already have lost an ARC.
    // Keep the former origin available, and try just two extra candidates when the
    // full search was skipped. Neither needs the scorer's joins or overlap checks.
    private static SvgPosition KeepArcChords(List<SvgShape> shapes, SvgPosition frame, double strokePadding, bool searchSkipped)
    {
        var collapsed = shapes.OfType<SvgArc>().FirstOrDefault(arc => Collapsed(arc, frame));
        if (collapsed is null) return frame;

        var original = UnscoredViewport(shapes, strokePadding, wideInk: true, firstLineOrigin: true).Frame;
        if (searchSkipped)
        {
            if (RecoversArcs(collapsed.Center) && KeepsLines(collapsed.Center)) return collapsed.Center;
            var full = UnscoredViewport(shapes, strokePadding, wideInk: true).Frame;
            if (RecoversArcs(full) && KeepsLines(full)) return full;
        }

        // Don't keep a newly collapsed chord just because the scorer didn't find
        // a candidate that improves the chosen frame without worsening anything else.
        return original != frame && shapes.OfType<SvgArc>().Any(arc => Collapsed(arc, frame) && !Collapsed(arc, original))
            && HasUsableBounds(original) ? original : frame;

        bool RecoversArcs(SvgPosition candidate)
        {
            if (candidate == frame) return false;
            bool recovers = false;
            foreach (var arc in shapes.OfType<SvgArc>())
            {
                bool before = Collapsed(arc, frame), after = Collapsed(arc, candidate);
                if (after && (!before || !Collapsed(arc, original))) return false;
                recovers |= before && !after;
            }
            return recovers && HasUsableBounds(candidate);
        }

        bool HasUsableBounds(SvgPosition candidate)
        {
            var (x, y, width, height) = ViewBox(shapes, candidate);
            return PaddedViewportUsable(x, y, width, height, Margin(width, height, strokePadding));
        }

        bool KeepsLines(SvgPosition candidate) => !shapes.OfType<SvgLine>().Any(line => LosesExtent(
            line.Start.RelativeTo(frame), line.End.RelativeTo(frame),
            line.Start.RelativeTo(candidate), line.End.RelativeTo(candidate)));

        static bool Collapsed(SvgArc arc, SvgPosition at)
        {
            var (x1, y1, x2, y2) = ArcEndpoints(InViewport(arc, at));
            return SvgDelta(x1, x2) is 0 && SvgDelta(y1, y2) is 0;
        }
    }

    // Path parsing can round the integral part before adding the fraction.
    // Test both readback routes before using the shared frame for an ARC.
    private static bool ArcChordCollapsed(SvgArc arc)
    {
        (string X1, string Y1, string X2, string Y2)? tokens = null;
        return ArcChordCollapsed(ArcEndpoints(arc), ref tokens);
    }

    private static (string X1, string Y1, string X2, string Y2) FormatEndpoints(
        (double X1, double Y1, double X2, double Y2) ends) =>
        (Num(ends.X1), Num(ends.Y1), Num(ends.X2), Num(ends.Y2));

    private static bool ArcChordCollapsed((double X1, double Y1, double X2, double Y2) ends,
        ref (string X1, string Y1, string X2, string Y2)? tokens)
    {
        // If either axis is well separated at float precision, neither parser can
        // collapse the chord. Allow two float spacings for separate rounding of the
        // integral and fractional parts and additional room for six decimal places.
        if (ClearlySeparated(ends.X1, ends.X2) || ClearlySeparated(ends.Y1, ends.Y2))
            return false;
        var (x1, y1, x2, y2) = tokens ??= FormatEndpoints(ends);
        return (ParseSvgFloat(x1) == ParseSvgFloat(x2) && ParseSvgFloat(y1) == ParseSvgFloat(y2))
            || (ReadPathCoordinate(x1) == ReadPathCoordinate(x2) && ReadPathCoordinate(y1) == ReadPathCoordinate(y2));
    }

    private static bool ClearlySeparated(double a, double b)
    {
        float magnitude = (float)Math.Max(Math.Abs(a), Math.Abs(b));
        double spacing = (double)MathF.BitIncrement(magnitude) - magnitude;
        return Math.Abs(b - a) > 2 * spacing + 2e-6;
    }

    // A path number as a renderer reads it when it rounds the integer and the fraction separately.
    private static float ReadPathCoordinate(string token)
    {
        int point = token.IndexOf('.');
        if (point < 0 || token.Contains('E') || token.Contains('e')) return ParseSvgFloat(token);
        float integral = float.Parse(token.AsSpan(0, point), CultureInfo.InvariantCulture);
        float fraction = float.Parse(token.AsSpan(point), CultureInfo.InvariantCulture);
        return integral + (token[0] == '-' ? -fraction : fraction);
    }

    private static SvgPosition FallbackOrigin(
        List<SvgShape> shapes, double minX, double minY, double width, double height, double margin, double strokePadding)
    {
        var frame = CircleOrigin(shapes, width, height);
        if (frame.Scaled != default) return frame;

        bool losesStrokePadding = strokePadding > 0
            && (!HasStrokePadding(minX, width, margin, strokePadding) || !HasStrokePadding(minY, height, margin, strokePadding));
        bool losesConstructionPadding = shapes.Any(s => s is SvgConstructionLine)
            && (LosesConstructionPadding(minX, width, margin) || LosesConstructionPadding(minY, height, margin));
        // A renderer can round both edges of a small point marker to its center.
        double radius = PointMarkerRadius(width, height);
        bool losesPointMarker = shapes.OfType<SvgPoint>().Any(p =>
            CollapsesMarkerAxis(p.Position.Scaled.X, radius) || CollapsesMarkerAxis(p.Position.Scaled.Y, radius));
        if (losesStrokePadding || losesConstructionPadding || losesPointMarker)
            frame = new(minX, minY);
        if (frame.Scaled != default) return frame;

        // Recompute glyph bounds in the same local frame used to write the text.
        bool losesTextPadding = LosesConstructionPadding(minX, width, margin) || LosesConstructionPadding(minY, height, margin);
        var label = shapes.OfType<SvgText>().FirstOrDefault(text =>
            losesTextPadding || LosesSvgPixel(text.Position.Scaled.X) || LosesSvgPixel(text.Position.Scaled.Y));
        return label?.Position ?? frame;
    }

    private static SvgPosition ViewportOrigin(
        List<SvgShape> shapes, double minX, double minY, double drawingWidth, double drawingHeight, double margin, double strokePadding,
        bool firstLineOrigin = false)
    {
        double width = drawingWidth + 2 * margin, height = drawingHeight + 2 * margin;
        double svgMinX = ParseSvgFloat(Num(minX)), svgMinY = ParseSvgFloat(Num(minY));
        double svgWidth = ParseSvgFloat(Num(width)), svgHeight = ParseSvgFloat(Num(height));
        foreach (var path in shapes.OfType<SvgPath>())
        {
            if (path.Translation == default) continue;
            var (tx, ty) = path.Translation;
            // In a wide drawing, moving the viewport to this path can erase unrelated
            // geometry near zero. Leave its translation on the path matrix instead.
            if (path.GuardViewportOrigin && ((tx != 0 && LosesSvgPixel(width)) || (ty != 0 && LosesSvgPixel(height))))
                continue;
            bool needsLocalOrigin = path.PreferLocalOrigin
                && ((LosesSvgPixel(tx) && (float)width != (float)(width + 1))
                    || (LosesSvgPixel(ty) && (float)height != (float)(height + 1)));
            if (needsLocalOrigin || HasCollapsedWorldBounds(path))
                return PathOrigin(path);

            // Compare in the path's frame, with room for rounding of the serialized viewport
            // and translation. Adding the translation to the bounds here can erase the curve.
            double left = Math.BitIncrement(minX) - Math.BitDecrement(tx);
            double top = Math.BitIncrement(minY) - Math.BitDecrement(ty);
            double right = Math.BitDecrement(minX) - Math.BitIncrement(tx) + Math.BitDecrement(width);
            double bottom = Math.BitDecrement(minY) - Math.BitIncrement(ty) + Math.BitDecrement(height);
            // A renderer can also store the viewport and matrix translation in single precision.
            // The rounded viewport may lose its padding before the local path is drawn.
            double svgLeft = svgMinX - ParseSvgFloat(tx.ToString("R", CultureInfo.InvariantCulture));
            double svgTop = svgMinY - ParseSvgFloat(ty.ToString("R", CultureInfo.InvariantCulture));
            double svgRight = svgLeft + svgWidth, svgBottom = svgTop + svgHeight;
            if (path.BoundsPoints.Any(p =>
                p.X < left || p.Y < top || p.X > right || p.Y > bottom ||
                p.X < svgLeft || p.Y < svgTop || p.X > svgRight || p.Y > svgBottom))
                return PathOrigin(path);
        }

        return WithLineOrigin(default);

        SvgPosition PathOrigin(SvgPath path)
        {
            if (!path.GuardViewportOrigin) return path.Position;
            var frame = WithLineOrigin(path.Position);
            if (frame.X == 0 || frame.Y == 0)
                frame = CircleOrigin(shapes, drawingWidth, drawingHeight, frame);
            (double MinX, double MinY, double Width, double Height)? localBounds = null;
            // A flat path can keep its own matrix. Do not move the shared viewport
            // if that would coarsen the float coordinates of any other shape.
            foreach (var shape in shapes)
            {
                if (ReferenceEquals(shape, path)) continue;
                bool losesPrecision = shape switch
                {
                    SvgLine line => Coarsens(line.Start) || Coarsens(line.End)
                        || LosesExtent(line.Start.Scaled, line.End.Scaled, line.Start.RelativeTo(frame), line.End.RelativeTo(frame)),
                    SvgConstructionLine line => line.IsRay && Coarsens(line.Anchor) && KeepsEndpoint(line),
                    SvgCircle circle => Coarsens(circle.Center),
                    SvgArc arc => CoarsensArc(arc),
                    SvgPoint point => Coarsens(point.Position),
                    SvgText label => Coarsens(label.Position),
                    SvgPath other => CoarsensPath(other),
                    _ => false,
                };
                if (losesPrecision) return WithLineOrigin(default);
            }

            return frame;

            bool Coarsens(SvgPosition position) => CoarsensPair(position.Scaled, position.RelativeTo(frame));

            bool KeepsEndpoint(SvgConstructionLine line)
            {
                // An off-screen anchor is replaced by the clip boundary in the candidate frame.
                var (x, y, w, h) = localBounds ??= ViewBox(shapes, frame, wideInk: false);
                double pad = Margin(w, h, strokePadding);
                var (ax, ay) = line.Anchor.RelativeTo(frame);
                return ax >= x - pad && ax <= x + w + pad && ay >= y - pad && ay <= y + h + pad
                    && ClipConstructionLine(line, frame, x - pad, y - pad, x + w + pad, y + h + pad) is not null;
            }

            bool CoarsensArc(SvgArc arc)
            {
                if (Coarsens(arc.Center)) return true;
                var a = ArcEndpoints(arc);
                var b = ArcEndpoints(InViewport(arc, frame));
                return CoarsensPair((a.X1, a.Y1), (b.X1, b.Y1))
                    || CoarsensPair((a.X2, a.Y2), (b.X2, b.Y2))
                    || LosesExtent((a.X1, a.Y1), (a.X2, a.Y2), (b.X1, b.Y1), (b.X2, b.Y2))
                    || DirectionError(b) > DirectionError(a);

                // The chord is parallel to the midpoint tangent. Even at equal float
                // spacing a rotated chord can push a major arc outside the viewBox.
                double DirectionError((double X1, double Y1, double X2, double Y2) endpoints)
                {
                    double dx = SvgDelta(endpoints.X1, endpoints.X2);
                    double dy = SvgDelta(endpoints.Y1, endpoints.Y2);
                    var (sin, cos) = Math.SinCos(arc.Start + arc.Span / 2);
                    return Math.Atan2(Math.Abs(cos * dx - sin * dy), -sin * dx - cos * dy);
                }
            }

            bool CoarsensPath(SvgPath other)
            {
                var (x, y) = other.Translation;
                var (px, py) = other.Position.RelativeTo(frame);
                return other.BoundsPoints.Any(pt => CoarsensPair((x + pt.X, y + pt.Y), (px + pt.X, py + pt.Y)));
            }

            static bool CoarsensPair((double X, double Y) original, (double X, double Y) moved) =>
                Spacing(moved.X) > Spacing(original.X) || Spacing(moved.Y) > Spacing(original.Y);

            static float Spacing(double value)
            {
                float coordinate = MathF.Abs(ParseSvgFloat(Num(value)));
                return float.IsFinite(coordinate) ? MathF.BitIncrement(coordinate) - coordinate : float.PositiveInfinity;
            }
        }

        SvgPosition WithLineOrigin(SvgPosition frame) => LineOrigin(shapes, frame, width, height, strokePadding, firstLineOrigin);
    }

    // A flat path may need only one axis. Leave the other available for
    // line endpoints that would round together before viewport translation.
    private static SvgPosition LineOrigin(
        List<SvgShape> shapes, SvgPosition frame, double width, double height, double strokePadding, bool firstLineOrigin = false)
    {
        if (frame.X is not 0 && frame.Y is not 0) return frame;
        SvgLine? losing = null;
        foreach (var line in shapes.OfType<SvgLine>())
        {
            var start = line.Start.Scaled;
            var end = line.End.Scaled;
            if ((frame.X is 0 && LosesLineAxis(start.X, end.X, width)) ||
                (frame.Y is 0 && LosesLineAxis(start.Y, end.Y, height)))
            {
                losing = line;
                break;
            }
        }

        if (losing is null) return frame;
        double x = frame.X, y = frame.Y, scale = losing.Start.Scale;
        if (firstLineOrigin) return new(x is 0 ? losing.Start.X : x, y is 0 ? losing.Start.Y : y, scale);

        var runs = shapes.OfType<SvgLine>().Select(l => (X1: l.Start.X, Y1: l.Start.Y, X2: l.End.X, Y2: l.End.Y)).ToList();
        // Construction anchors need not be on screen. Compare the runs that will actually be
        // drawn, so rebasing does not trade a good finite line for a closed construction-line gap.
        int finiteCount = runs.Count;
        if (shapes.Any(s => s is SvgConstructionLine))
        {
            var (minX, minY, w, h) = ViewBox(shapes, default);
            double pad = Margin(w, h, strokePadding);
            foreach (var line in shapes.OfType<SvgConstructionLine>())
            {
                if (ClipConstructionLine(line, default, minX - pad, minY - pad, minX + w + pad, minY + h + pad) is { } clip
                    && IsUsable(clip.X1 / scale, clip.Y1 / scale, clip.X2 / scale, clip.Y2 / scale))
                    runs.Add((clip.X1 / scale, clip.Y1 / scale, clip.X2 / scale, clip.Y2 / scale));
            }
        }
        // A renderer rounds X and Y separately, so each free axis gets its own origin.
        double legacyX = x, legacyY = y;
        if (x is 0) x = AxisOrigin(runs.Select(l => (l.X1, l.X2)).ToArray(), losing.Start.X, scale, finiteCount, out legacyX);
        if (y is 0) y = AxisOrigin(runs.Select(l => (l.Y1, l.Y2)).ToArray(), losing.Start.Y, scale, finiteCount, out legacyY);
        var legacy = new SvgPosition(legacyX, legacyY, scale);
        var rescued = new SvgPosition(x, y, scale);
        // Gap recovery must not lose or redraw a curve before the scorer sees it.
        if (rescued != legacy && shapes.OfType<SvgArc>().Any(arc => HarmsArc(arc, legacy, rescued)))
            return legacy;
        return rescued;
    }

    private static bool HarmsArc(SvgArc arc, SvgPosition legacy, SvgPosition rescued)
    {
        bool lostBefore = ArcChordCollapsed(InViewport(arc, legacy));
        if (ArcChordCollapsed(InViewport(arc, rescued))) return !lostBefore;
        // The writer draws a collapsed chord in the ARC's own frame, where nothing is rounded away.
        var before = lostBefore ? default : ArcShapeErrors(arc, legacy);
        var after = ArcShapeErrors(arc, rescued);
        // Changes below a hundredth of a pixel are rounding noise.
        return after.Chord > before.Chord + .01 || after.Center > before.Center + .01;
    }

    // How far the drawn ARC's chord, and its center as seen from the start point, are from the true ones,
    // wherever the ARC is placed. The worse of the two ways of reading a path number counts.
    private static (double Chord, double Center) ArcShapeErrors(SvgArc arc, SvgPosition frame)
    {
        var (x1, y1, x2, y2) = FormatEndpoints(ArcEndpoints(InViewport(arc, frame)));
        var exact = ArcEndpoints(arc with { Center = new SvgPosition(0, 0) });
        bool large = arc.Span > Math.PI;
        var actual = ReconstructedArc(exact.X1, exact.Y1, exact.X2, exact.Y2, arc.Radius, large);
        var whole = Errors(ParseSvgFloat(x1), ParseSvgFloat(y1), ParseSvgFloat(x2), ParseSvgFloat(y2));
        var split = Errors(ReadPathCoordinate(x1), ReadPathCoordinate(y1), ReadPathCoordinate(x2), ReadPathCoordinate(y2));
        return (Math.Max(whole.Chord, split.Chord), Math.Max(whole.Center, split.Center));

        (double Chord, double Center) Errors(double ax, double ay, double bx, double by)
        {
            double radius = Rounded(arc.Radius);
            var drawn = ReconstructedArc(ax, ay, bx, by, radius, large);
            double centerX = actual.CenterX - exact.X1, centerY = actual.CenterY - exact.Y1;
            // Renderers rebuild the center in single precision, where a distant chord can
            // lose the center direction even though the rounded chord itself looks intact.
            double renderer = RendererArcCenterError(ax, ay, bx, by, radius, large, ax + centerX, ay + centerY);
            return (double.Hypot(bx - ax - (exact.X2 - exact.X1), by - ay - (exact.Y2 - exact.Y1)),
                Math.Max(double.Hypot(drawn.CenterX - ax - centerX, drawn.CenterY - ay - centerY), renderer));
        }
    }

    // The origin of one axis: the losing line's start, the drawing origin, or the middle of the lines.
    private static double AxisOrigin((double From, double To)[] lines, double lineStart, double scale, int finiteCount, out double legacy)
    {
        var ends = new double[2 * lines.Length];
        for (int i = 0; i < lines.Length; i++)
            (ends[2 * i], ends[2 * i + 1]) = lines[i];
        Array.Sort(ends);

        var best = Measure(lineStart);
        double origin = lineStart;
        double middle = (float)((ends[0] / 2 + ends[^1] / 2) * scale) / scale;
        if (!best.WithinPixel)
        {
            var unmoved = Measure(0);
            if (Wins(unmoved)) (origin, best) = (0, unmoved);
            // Halve the largest coordinate when neither end is accurate enough.
            if (double.IsFinite(middle))
            {
                var measured = Measure(middle);
                if (Wins(measured)) (origin, best) = (middle, measured);
            }
        }

        // Protect every already visible construction gap in the legacy frame.
        // Score small construction gaps separately from unrelated finite endpoints.
        legacy = origin;
        if (lines.Length - finiteCount < 2) return origin;
        var constructionEnds = lines.Skip(finiteCount)
            .SelectMany(l => new[] { l.From, l.To }).Distinct().Order().ToArray();
        double reference = origin;
        int remaining = ConstructionLosses(reference);
        if (remaining == 0) return origin;
        var referenceScore = best;
        // A construction-line rescue must not erase a finite endpoint gap, even
        // when the two finite runs are individually preserved. Sorted endpoints
        // also cover overlapping runs without a quadratic pair search.
        var finiteEnds = new double[2 * finiteCount];
        for (int i = 0; i < finiteCount; i++)
            (finiteEnds[2 * i], finiteEnds[2 * i + 1]) = lines[i];
        Array.Sort(finiteEnds);

        double halfPixel = .5 / scale;
        foreach (var candidate in new[] { lineStart, 0, middle,
            lineStart + halfPixel, lineStart - halfPixel, middle + halfPixel, middle - halfPixel,
            reference + halfPixel, reference - halfPixel })
        {
            if (!double.IsFinite(candidate)) continue;
            int lost = ConstructionLosses(candidate);
            if (lost < 0 || lost > remaining || LosesFiniteGeometry(candidate)) continue;
            var score = Measure(candidate);
            if (score.Collapsed > referenceScore.Collapsed || score.Closed > referenceScore.Closed
                || lines.Any(l => Math.Abs(l.To - l.From) * scale >= 1e-6
                    && ReadAt(l.From, reference) != ReadAt(l.To, reference)
                    && ReadAt(l.From, candidate) == ReadAt(l.To, candidate))) continue;
            if (lost < remaining || (score.WithinPixel && !best.WithinPixel))
                (origin, best, remaining) = (candidate, score, lost);
        }
        return origin;

        bool LosesFiniteGeometry(double at)
        {
            // Compare each finite run's size with the same run in the reference,
            // not the total number of nonzero runs. Allow only serialization-scale noise.
            for (int i = 0; i < finiteCount; i++)
            {
                var (from, to) = lines[i];
                double extent = (to - from) * scale;
                double beforeError = Math.Abs((double)ReadAt(to, reference) - ReadAt(from, reference) - extent);
                double afterError = Math.Abs((double)ReadAt(to, at) - ReadAt(from, at) - extent);
                if (afterError > beforeError + 1e-6) return true;
            }

            // Float readback is monotone along an axis. Each equal-coordinate group
            // therefore contains every pair that this origin merges on that axis.
            double first = finiteEnds[0];
            float shown = ReadAt(first, at);
            for (int i = 1; i < finiteEnds.Length; i++)
            {
                double value = finiteEnds[i];
                float read = ReadAt(value, at);
                if (read != shown)
                    (first, shown) = (value, read);
                else if ((value - first) * scale >= 1e-6 && ReadAt(first, reference) != ReadAt(value, reference))
                    return true;
            }
            return false;
        }

        int ConstructionLosses(double at)
        {
            int lost = 0;
            for (int i = 1; i < constructionEnds.Length; i++)
            {
                double a = constructionEnds[i - 1], b = constructionEnds[i];
                if (Math.Abs(b - a) * scale < 1e-6 || ReadAt(a, at) != ReadAt(b, at)) continue;
                if (ReadAt(a, reference) != ReadAt(b, reference)) return -1;
                lost++;
            }
            return lost;
        }

        float ReadAt(double value, double at) => (float)((value - at) * scale);

        // Move only to save lines or gaps, or to lose nothing at all; other trades stay where they are.
        bool Wins((int Collapsed, int Closed, bool WithinPixel) candidate) =>
            candidate.Collapsed < best.Collapsed
            || (candidate.Collapsed == 0 && candidate.Closed < best.Closed)
            || (candidate.WithinPixel && !best.WithinPixel);

        // What a renderer reading floats loses in this origin.
        (int Collapsed, int Closed, bool WithinPixel) Measure(double at)
        {
            int collapsed = 0, closed = 0;
            bool stretched = false;
            foreach (var (from, to) in lines)
            {
                if (Math.Abs(to - from) * scale >= 1e-6 && Read(from).Equals(Read(to))) collapsed++;
                stretched |= Off(from, to);
            }

            // Neighbouring coordinates: a pixel apart must stay apart.
            double first = ends[0];
            float shown = Read(first);
            for (int i = 1; i < ends.Length; i++)
            {
                stretched |= Off(ends[i - 1], ends[i]);
                float read = Read(ends[i]);
                if (!read.Equals(shown))
                {
                    (first, shown) = (ends[i], read);
                }
                else if (Math.Abs((ends[i] - first) * scale) >= 1)
                {
                    closed++;
                    first = ends[i];
                }
            }

            return (collapsed, closed, collapsed == 0 && closed == 0 && !stretched);

            float Read(double value) => (float)((value - at) * scale);

            // A length or a gap drawn a pixel or more from its size, or not finite at all.
            bool Off(double from, double to) => Math.Abs((double)Read(to) - Read(from) - (to - from) * scale) is not < 1;
        }
    }

    // Comparing candidate frames costs a pass over every shape each, so very large drawings are not searched.
    private const int ScoredShapeLimit = 20_000;

    // A distant projected conic can pull the shared viewport away from an ARC: SVG rebuilds the arc's
    // center from the rounded chord, so a chord rotated by rounding moves the whole arc. The frame
    // chosen above stays unless another one fixes an ARC. Every candidate is judged with one measure,
    // the single-precision output a renderer reads back, and may not make any kind of defect worse
    // in any shape, so drawings without an ARC are written exactly as before.
    // Returns null when the drawing is over a scoring budget and the baseline was not judged.
    private static SvgPosition? ScoredViewportOrigin(
        List<SvgShape> shapes, SvgPosition baseline, double drawingWidth, double drawingHeight,
        double margin, double strokePadding)
    {
        if (!shapes.Any(s => s is SvgArc)) return baseline;
        if (shapes.Count > ScoredShapeLimit) return null;
        if (MeasureFrame(shapes, baseline, strokePadding) is not { } baselineBox) return null;
        // Construction lines have no outline of their own: compare them where the chosen frame clips them.
        var (shiftX, shiftY) = baseline.Scaled;
        var reference = new ScoreReference(ClipConstructionLines(shapes, baseline, baselineBox)
            .Select(c => c is { } clip ? ((double, double, double, double)?)(clip.X1 + shiftX, clip.Y1 + shiftY, clip.X2 + shiftX, clip.Y2 + shiftY) : null)
            .ToArray());
        var baselineScore = ScoreFrame(shapes, baseline, strokePadding, null, reference);
        if (baselineScore is null) return null;
        int baselineArcs = ArcDefects(baselineScore);
        if (baselineArcs == 0) return baseline;

        var best = baseline;
        int bestTotal = baselineScore.Sum();
        // The frames tried share a work limit, so a drawing with many shapes tries fewer of them.
        int frames = Math.Max(MinFrames, FrameWorkLimit / shapes.Count);
        foreach (var candidate in CandidateOrigins(shapes, baseline, drawingWidth, drawingHeight, margin, strokePadding).Take(frames))
        {
            if (ScoreFrame(shapes, candidate, strokePadding, baselineScore, reference) is not { } score) continue;
            int total = score.Sum();
            if (total >= bestTotal || ArcDefects(score) >= baselineArcs) continue;
            best = candidate;
            bestTotal = total;
        }

        return best;

        // What is wrong with the ARCs alone.
        int ArcDefects(int[] score)
        {
            int sum = 0;
            for (int i = 0; i < shapes.Count; i++)
            {
                if (shapes[i] is not SvgArc) continue;
                for (int kind = 0; kind < Kinds; kind++) sum += score[i * Kinds + kind];
            }

            return sum;
        }
    }

    // The shapes times the frames scored, and the fewest frames tried however many shapes there are.
    private const int FrameWorkLimit = 100_000;
    private const int MinFrames = 4;

    // A shape that disappears outweighs any amount of drift in another.
    private const int Vanished = 32;

    // The distinct origins worth trying, after the frame already chosen and the world origin.
    private const int MaxCandidateOrigins = 12;

    private static IEnumerable<SvgPosition> CandidateOrigins(
        List<SvgShape> shapes, SvgPosition baseline, double drawingWidth, double drawingHeight, double margin, double strokePadding)
    {
        double width = drawingWidth + 2 * margin, height = drawingHeight + 2 * margin;
        var seen = new HashSet<SvgPosition> { Normalize(baseline) };
        var knownOrigins = new HashSet<SvgPosition> { Normalize(baseline), default };
        var origins = new List<SvgPosition> { baseline, default };
        // Each projected conic's own origin, then each ARC's center: a chord that rounds well
        // in the frame of its own center keeps the arc where it was drawn.
        var own = shapes.OfType<SvgPath>().Where(p => p.ScoreViewportOrigin).Select(p => p.Position)
            .Concat(shapes.OfType<SvgArc>().Select(a => a.Center));
        foreach (var origin in own)
        {
            if (origins.Count >= MaxCandidateOrigins + 2) break;
            if (knownOrigins.Add(Normalize(origin))) origins.Add(origin);
        }

        foreach (var origin in origins)
        {
            foreach (var axes in new[] { origin, origin with { Y = 0 }, origin with { X = 0 } })
            {
                // A line or circle can claim an axis the origin leaves free.
                var filled = CircleOrigin(shapes, drawingWidth, drawingHeight, LineOrigin(shapes, axes, width, height, strokePadding));
                foreach (var candidate in new[] { Normalize(axes), Normalize(filled) })
                {
                    if (seen.Add(candidate)) yield return candidate;
                }
            }
        }

        static SvgPosition Normalize(SvgPosition position) => position.Scaled == default ? default : position;
    }

    // The kinds of defect counted for each shape. A candidate frame may not make any kind worse
    // in any shape, so a gain in one kind never pays for a loss in another.
    private const int Lost = 0, Distorted = 1, Grown = 2, Clipped = 3, Moved = 4, Merged = 5, Split = 6, Kinds = 7;

    // A point of a shape that is written on its own: where it is in the drawing and where it lands.
    private readonly record struct Anchor(int Shape, int Slot, double OriginalX, double OriginalY, double WrittenX, double WrittenY);

    // A straight run of a shape, as drawn and as written.
    private readonly record struct Segment(
        int Shape, (double X, double Y) From, (double X, double Y) To,
        (double X, double Y) WrittenFrom, (double X, double Y) WrittenTo);

    // A straight run as written: its place across its direction and its extent along it.
    private readonly record struct Run(int Segment, double Offset, double From, double To);

    // Two shapes that met in the drawing: an end on another end, on a straight run or on a circle,
    // and how far apart the frame chosen without scoring writes them.
    private enum JoinKind { Ends, EndOnRun, EndOnCircle }

    private readonly record struct Join(JoinKind Kind, int ShapeA, int SlotA, int ShapeB, int SlotB, double Error);

    // A point of a path outline as drawn and as written, and whether a straight run leads to it.
    private readonly record struct PathPoint(double X, double Y, double WrittenX, double WrittenY, bool Straight);

    // The work one frame may cost. A drawing that needs more is left in the frame chosen without scoring.
    private const int MaxAnchors = 500_000;
    private const int MaxJoinChecks = 20_000_000;
    private const int MaxJoins = 2_000_000;
    private const int MaxOverlapChecks = 2_000_000;

    // What the frame chosen without scoring shows: where it clips each construction line, which shapes
    // met and how far apart it writes them, how large each graded error is, and the outline of each path.
    private sealed class ScoreReference((double X1, double Y1, double X2, double Y2)?[] clips)
    {
        public (double X1, double Y1, double X2, double Y2)?[] Clips { get; } = clips;
        public List<Join> Joins { get; } = [];
        public Dictionary<(int Shape, int Measure), double> Errors { get; } = [];
        public Dictionary<int, List<PathPoint>?> Paths { get; } = [];
    }

    private readonly record struct FrameBox(double MinX, double MinY, double Width, double Height, double Margin);

    private static FrameBox? MeasureFrame(List<SvgShape> shapes, SvgPosition frame, double strokePadding)
    {
        var (minX, minY, width, height) = ViewBox(shapes, frame, wideInk: false);
        double margin = Margin(width, height, strokePadding);
        return IsUsable(minX - margin, minY - margin, width + 2 * margin, height + 2 * margin)
            ? new FrameBox(minX, minY, width, height, margin) : null;
    }

    private static (double X1, double Y1, double X2, double Y2)?[] ClipConstructionLines(
        List<SvgShape> shapes, SvgPosition frame, FrameBox box)
    {
        var clips = new (double X1, double Y1, double X2, double Y2)?[shapes.Count];
        for (int i = 0; i < clips.Length; i++)
        {
            if (shapes[i] is SvgConstructionLine construction)
                clips[i] = ClipConstructionLine(construction, frame, box.MinX - box.Margin, box.MinY - box.Margin,
                    box.MinX + box.Width + box.Margin, box.MinY + box.Height + box.Margin);
        }

        return clips;
    }

    // Counts, for each shape and kind, what a renderer would get wrong from the single-precision
    // numbers written in this frame: geometry that collapses, stretches, drifts, leaves the rounded
    // viewBox, lands on another shape or comes apart from the shape it joined. `reference` holds the
    // drawing as the frame chosen without scoring shows it. Scoring that frame (no `limits`) fills it in.
    // Null when any count is above the one in `limits`, or when the drawing cannot be checked in full:
    // too big, a value that is not a finite number, or a path whose data is not understood.
    private static int[]? ScoreFrame(
        List<SvgShape> shapes, SvgPosition frame, double strokePadding, int[]? limits, ScoreReference reference)
    {
        if (MeasureFrame(shapes, frame, strokePadding) is not { } box) return null;
        bool unscorable = false;
        var (minX, minY, width, height, margin) = box;
        double left = Rounded(minX - margin), top = Rounded(minY - margin);
        double right = left + Rounded(width + 2 * margin), bottom = top + Rounded(height + 2 * margin);
        double markerRadius = PointMarkerRadius(width, height);
        var scores = new int[shapes.Count * Kinds];
        var clips = ClipConstructionLines(shapes, frame, box);
        for (int i = 0; i < shapes.Count; i++) Defects(shapes[i], i);
        if (unscorable || Exceeds()) return null;

        var anchors = new List<Anchor>();
        var segments = new List<Segment>();
        var circles = new (double X, double Y, double Radius)?[shapes.Count];
        var firstAnchor = new int[shapes.Count + 1];
        var firstSegment = new int[shapes.Count + 1];
        for (int i = 0; i < shapes.Count; i++)
        {
            firstAnchor[i] = anchors.Count;
            firstSegment[i] = segments.Count;
            Describe(shapes[i], i);
            if (anchors.Count > MaxAnchors) return null;
        }

        firstAnchor[shapes.Count] = anchors.Count;
        firstSegment[shapes.Count] = segments.Count;
        if (unscorable) return null;
        MergedPositions();
        if (Exceeds() || !SplitPositions() || !OverlappingRuns() || unscorable || Exceeds()) return null;
        return scores;

        // Written coordinates must be finite; a value that rounds to infinity cannot be judged.
        double Rounded(double value)
        {
            double rounded = DwgSvgExporter.Rounded(value);
            if (!double.IsFinite(rounded)) unscorable = true;
            return rounded;
        }

        double RoundedMatrix(double value)
        {
            double rounded = DwgSvgExporter.RoundedMatrix(value);
            if (!double.IsFinite(rounded)) unscorable = true;
            return rounded;
        }

        bool Exceeds()
        {
            if (limits is null) return false;
            for (int slot = 0; slot < scores.Length; slot++)
            {
                if (scores[slot] > limits[slot]) return true;
            }

            return false;
        }

        (double X, double Y) Written(SvgPosition position)
        {
            var (x, y) = position.RelativeTo(frame);
            return (Rounded(x), Rounded(y));
        }

        void AddAnchor(int index, (double X, double Y) original, double writtenX, double writtenY) =>
            anchors.Add(new Anchor(index, anchors.Count - firstAnchor[index], original.X, original.Y, writtenX, writtenY));

        void AddSegment(
            int index, (double X, double Y) from, (double X, double Y) to,
            (double X, double Y) writtenFrom, (double X, double Y) writtenTo) =>
            segments.Add(new Segment(index, from, to, writtenFrom, writtenTo));

        // The points and straight runs of a shape that are written on their own.
        void Describe(SvgShape shape, int index)
        {
            switch (shape)
            {
                case SvgLine line:
                {
                    var start = Written(line.Start);
                    var end = Written(line.End);
                    AddAnchor(index, line.Start.Scaled, start.X, start.Y);
                    AddAnchor(index, line.End.Scaled, end.X, end.Y);
                    AddSegment(index, line.Start.Scaled, line.End.Scaled, start, end);
                    break;
                }
                case SvgConstructionLine when clips[index] is { } clipped && reference.Clips[index] is { } shown:
                {
                    // The ends sit where the line meets the viewBox, so they are compared at the reference frame.
                    (double X, double Y) from = (shown.X1, shown.Y1), to = (shown.X2, shown.Y2);
                    (double X, double Y) writtenFrom = (Rounded(clipped.X1), Rounded(clipped.Y1));
                    (double X, double Y) writtenTo = (Rounded(clipped.X2), Rounded(clipped.Y2));
                    AddAnchor(index, from, writtenFrom.X, writtenFrom.Y);
                    AddAnchor(index, to, writtenTo.X, writtenTo.Y);
                    AddSegment(index, from, to, writtenFrom, writtenTo);
                    break;
                }
                case SvgCircle circle:
                {
                    // The center and the radius are read separately; joins on the circumference use both.
                    var center = Written(circle.Center);
                    circles[index] = (center.X, center.Y, Rounded(circle.Radius));
                    AddAnchor(index, circle.Center.Scaled, center.X, center.Y);
                    break;
                }
                case SvgPoint marker:
                {
                    var written = Written(marker.Position);
                    AddAnchor(index, marker.Position.Scaled, written.X, written.Y);
                    break;
                }
                case SvgText label:
                {
                    var written = Written(label.Position);
                    AddAnchor(index, label.Position.Scaled, written.X, written.Y);
                    break;
                }
                case SvgPath path:
                {
                    // The matrix offset is rounded, then each vertex as written is added to it.
                    var (ox, oy) = path.Position.RelativeTo(frame);
                    double offsetX = RoundedMatrix(ox), offsetY = RoundedMatrix(oy);
                    var (translationX, translationY) = path.Translation;
                    if (!reference.Paths.TryGetValue(index, out var points)) reference.Paths[index] = points = ReadPathPoints(path.Data);
                    if (points is null)
                    {
                        unscorable = true;
                        break;
                    }

                    if (path.ScoreViewportOrigin)
                    {
                        // A projected conic is written as arcs; its center and the tips of its outline are what others join.
                        AddAnchor(index, (translationX, translationY), offsetX, offsetY);
                        foreach (var (bx, by) in path.BoundsPoints)
                            AddAnchor(index, (translationX + bx, translationY + by), offsetX + Rounded(bx), offsetY + Rounded(by));
                    }

                    for (int k = 0; k < points.Count; k++)
                    {
                        var vertex = points[k];
                        double writtenX = offsetX + vertex.WrittenX, writtenY = offsetY + vertex.WrittenY;
                        if (!double.IsFinite(writtenX) || !double.IsFinite(writtenY)) unscorable = true;
                        AddAnchor(index, (translationX + vertex.X, translationY + vertex.Y), writtenX, writtenY);
                        if (!vertex.Straight || k == 0) continue;
                        var before = points[k - 1];
                        AddSegment(index, (translationX + before.X, translationY + before.Y), (translationX + vertex.X, translationY + vertex.Y),
                            (offsetX + before.WrittenX, offsetY + before.WrittenY), (writtenX, writtenY));
                    }

                    break;
                }
                case SvgArc arc:
                {
                    var (ox1, oy1, ox2, oy2) = ArcEndpoints(arc);
                    var (mx1, my1, mx2, my2) = ArcEndpoints(InViewport(arc, frame));
                    AddAnchor(index, (ox1, oy1), Rounded(mx1), Rounded(my1));
                    AddAnchor(index, (ox2, oy2), Rounded(mx2), Rounded(my2));
                    break;
                }
            }
        }

        // Shapes that were apart in the drawing must not land on one written position. Every end
        // counts, so the result does not depend on which way a line was drawn.
        void MergedPositions()
        {
            var byWritten = new Dictionary<(double, double), List<Anchor>>();
            foreach (var anchor in anchors)
            {
                var written = (anchor.WrittenX, anchor.WrittenY);
                if (!byWritten.TryGetValue(written, out var members)) byWritten[written] = members = [];
                members.Add(anchor);
            }

            foreach (var members in byWritten.Values)
            {
                if (members.Count < 2 || members.All(m => m.Shape == members[0].Shape)) continue;
                double lowX = members.Min(m => m.OriginalX), highX = members.Max(m => m.OriginalX);
                double lowY = members.Min(m => m.OriginalY), highY = members.Max(m => m.OriginalY);
                var counted = new HashSet<int>();
                foreach (var member in members)
                {
                    // A pixel apart or more in the drawing, one point in the output.
                    if (Math.Max(member.OriginalX - lowX, highX - member.OriginalX) < 1
                        && Math.Max(member.OriginalY - lowY, highY - member.OriginalY) < 1) continue;
                    if (counted.Add(member.Shape)) scores[member.Shape * Kinds + Merged]++;
                }
            }
        }

        // Shapes that met in the drawing must not come apart: an end that sat on another shape's end,
        // on the middle of a straight run, on a vertex, on the tip of an outline or on the circumference
        // of a circle stays as close as the frame chosen without scoring kept it. That frame finds the
        // joins; the others are held to them.
        bool SplitPositions()
        {
            if (limits is not null)
            {
                foreach (var join in reference.Joins)
                {
                    if (JoinError(join) is not { } error || !Worse(error, join.Error)) continue;
                    scores[join.ShapeA * Kinds + Split]++;
                    scores[join.ShapeB * Kinds + Split]++;
                }

                return true;
            }

            long checks = 0;
            var cells = new Dictionary<(double, double), List<int>>();
            for (int a = 0; a < anchors.Count; a++)
            {
                var cell = (Math.Floor(anchors[a].OriginalX), Math.Floor(anchors[a].OriginalY));
                if (!cells.TryGetValue(cell, out var members)) cells[cell] = members = [];
                members.Add(a);
            }

            for (int a = 0; a < anchors.Count; a++)
            {
                var first = anchors[a];
                double cellX = Math.Floor(first.OriginalX), cellY = Math.Floor(first.OriginalY);
                for (int stepX = -1; stepX <= 1; stepX++)
                {
                    for (int stepY = -1; stepY <= 1; stepY++)
                    {
                        // Far from the origin the neighbouring cell is the same cell.
                        if ((stepX != 0 && cellX + stepX == cellX) || (stepY != 0 && cellY + stepY == cellY)) continue;
                        if (!cells.TryGetValue((cellX + stepX, cellY + stepY), out var members)) continue;
                        foreach (int b in members)
                        {
                            if (b <= a) continue;
                            if (++checks > MaxJoinChecks) return false;
                            var second = anchors[b];
                            if (second.Shape == first.Shape) continue;
                            if (Math.Abs(first.OriginalX - second.OriginalX) >= 1
                                || Math.Abs(first.OriginalY - second.OriginalY) >= 1) continue;
                            if (reference.Joins.Count >= MaxJoins) return false;
                            reference.Joins.Add(new Join(JoinKind.Ends, first.Shape, first.Slot, second.Shape, second.Slot,
                                Math.Max(Math.Abs(first.WrittenX - second.WrittenX), Math.Abs(first.WrittenY - second.WrittenY))));
                        }
                    }
                }
            }

            // Ends on the middle of a straight run or on a circle: sweep the ends along X over the runs
            // and circles whose extent they fall in. Every pair looked at is charged.
            var targets = new List<(double Min, double Max, int Index)>();
            for (int s = 0; s < segments.Count; s++)
                targets.Add((Math.Min(segments[s].From.X, segments[s].To.X), Math.Max(segments[s].From.X, segments[s].To.X), s));
            for (int i = 0; i < shapes.Count; i++)
            {
                if (shapes[i] is SvgCircle round) targets.Add((round.Center.Scaled.X - round.Radius, round.Center.Scaled.X + round.Radius, ~i));
            }

            targets.Sort((p, q) => p.Min.CompareTo(q.Min));
            var order = Enumerable.Range(0, anchors.Count).OrderBy(a => anchors[a].OriginalX).ToArray();
            var active = new List<int>();
            int next = 0;
            foreach (int a in order)
            {
                var end = anchors[a];
                if (!double.IsFinite(end.OriginalX) || !double.IsFinite(end.OriginalY)) continue;
                while (next < targets.Count && targets[next].Min - 1 <= end.OriginalX) active.Add(next++);
                active.RemoveAll(t => targets[t].Max + 1 < end.OriginalX);
                foreach (int t in active)
                {
                    if (++checks > MaxJoinChecks) return false;
                    int target = targets[t].Index;
                    if (target >= 0)
                    {
                        var run = segments[target];
                        if (run.Shape == end.Shape) continue;
                        // An end on an end of the run is already a join of ends.
                        if (Near(end, run.From) || Near(end, run.To)) continue;
                        if (DistanceToSegment(end.OriginalX, end.OriginalY, run.From, run.To) >= 1) continue;
                        if (reference.Joins.Count >= MaxJoins) return false;
                        reference.Joins.Add(new Join(JoinKind.EndOnRun, end.Shape, end.Slot, run.Shape, target - firstSegment[run.Shape],
                            DistanceToSegment(end.WrittenX, end.WrittenY, run.WrittenFrom, run.WrittenTo)));
                    }
                    else
                    {
                        int shape = ~target;
                        if (shape == end.Shape || shapes[shape] is not SvgCircle drawn || circles[shape] is not { } written) continue;
                        var (centerX, centerY) = drawn.Center.Scaled;
                        if (Math.Abs(double.Hypot(end.OriginalX - centerX, end.OriginalY - centerY) - drawn.Radius) >= 1) continue;
                        if (reference.Joins.Count >= MaxJoins) return false;
                        reference.Joins.Add(new Join(JoinKind.EndOnCircle, end.Shape, end.Slot, shape, 0,
                            Math.Abs(double.Hypot(end.WrittenX - written.X, end.WrittenY - written.Y) - written.Radius)));
                    }
                }
            }

            return true;

            static bool Near(Anchor end, (double X, double Y) point) =>
                Math.Abs(end.OriginalX - point.X) < 1 && Math.Abs(end.OriginalY - point.Y) < 1;
        }

        // How far apart this frame writes the two sides of a join, or null when a side is not written.
        double? JoinError(Join join)
        {
            if (AnchorAt(join.ShapeA, join.SlotA) is not { } end) return null;
            switch (join.Kind)
            {
                case JoinKind.Ends:
                    return AnchorAt(join.ShapeB, join.SlotB) is { } other
                        ? Math.Max(Math.Abs(end.WrittenX - other.WrittenX), Math.Abs(end.WrittenY - other.WrittenY)) : null;
                case JoinKind.EndOnRun:
                    return firstSegment[join.ShapeB] + join.SlotB < firstSegment[join.ShapeB + 1]
                        ? DistanceToSegment(end.WrittenX, end.WrittenY,
                            segments[firstSegment[join.ShapeB] + join.SlotB].WrittenFrom, segments[firstSegment[join.ShapeB] + join.SlotB].WrittenTo)
                        : null;
                default:
                    return circles[join.ShapeB] is { } round
                        ? Math.Abs(double.Hypot(end.WrittenX - round.X, end.WrittenY - round.Y) - round.Radius) : null;
            }
        }

        Anchor? AnchorAt(int shape, int slot) =>
            firstAnchor[shape] + slot < firstAnchor[shape + 1] ? anchors[firstAnchor[shape] + slot] : null;

        // Straight runs that lie on one another in the output but were a pixel or more apart in the
        // drawing: a shorter run can vanish under a longer one without any end coinciding. Runs are
        // grouped by direction and by their place across it, then swept along it.
        bool OverlappingRuns()
        {
            var byDirection = new Dictionary<double, List<Run>>();
            for (int i = 0; i < segments.Count; i++)
            {
                var (x1, y1) = segments[i].WrittenFrom;
                var (x2, y2) = segments[i].WrittenTo;
                double dx = x2 - x1, dy = y2 - y1;
                if (dx == 0 && dy == 0) continue;
                if (dx < 0 || (dx == 0 && dy < 0))
                {
                    (x1, y1, x2, y2) = (x2, y2, x1, y1);
                    dx = -dx;
                    dy = -dy;
                }

                double key = dx == 0 ? double.PositiveInfinity : dy / dx;
                if (!byDirection.TryGetValue(key, out var runs)) byDirection[key] = runs = [];
                runs.Add(new Run(i, (x1 * dy - y1 * dx) / double.Hypot(dx, dy), dx == 0 ? y1 : x1, dx == 0 ? y2 : x2));
            }

            long checks = 0;
            foreach (var runs in byDirection.Values)
            {
                if (runs.Count < 2) continue;
                runs.Sort((p, q) => p.Offset.CompareTo(q.Offset));
                int start = 0;
                for (int end = 1; end <= runs.Count; end++)
                {
                    // Runs less than a fiftieth of a pixel apart across their direction lie on one line.
                    if (end < runs.Count && runs[end].Offset - runs[end - 1].Offset <= 0.02 + Math.Abs(runs[end].Offset) * 1e-14) continue;
                    if (end - start > 1 && !Sweep(runs.GetRange(start, end - start))) return false;
                    start = end;
                }
            }

            return true;

            bool Sweep(List<Run> line)
            {
                line.Sort((p, q) => p.From.CompareTo(q.From));
                var active = new List<Run>();
                var counted = new HashSet<int>();
                foreach (var run in line)
                {
                    active.RemoveAll(other => other.To <= run.From);
                    foreach (var other in active)
                    {
                        if (++checks > MaxOverlapChecks) return false;
                        var first = segments[other.Segment];
                        var second = segments[run.Segment];
                        if (first.Shape == second.Shape) continue;
                        if (counted.Contains(first.Shape) && counted.Contains(second.Shape)) continue;
                        if (SegmentDistance((first.From.X, first.From.Y, first.To.X, first.To.Y),
                            (second.From.X, second.From.Y, second.To.X, second.To.Y)) < 1) continue;
                        if (counted.Add(first.Shape)) scores[first.Shape * Kinds + Merged]++;
                        if (counted.Add(second.Shape)) scores[second.Shape * Kinds + Merged]++;
                    }

                    active.Add(run);
                }

                return true;
            }
        }

        void Add(int index, int kind, int amount) => scores[index * Kinds + kind] += amount;

        // Adds the grade of a measured error. A candidate frame whose error stays in the same grade but
        // grew by more than a pixel over the frame chosen without scoring counts one more.
        void Graded(int index, int kind, int measure, double error)
        {
            if (!double.IsFinite(error)) unscorable = true;
            Add(index, kind, Grade(error));
            var key = (index, kind * 4 + measure);
            if (limits is null) reference.Errors[key] = error;
            else if (reference.Errors.TryGetValue(key, out double before) && Grade(error) == Grade(before) && Worse(error, before))
                Add(index, kind, 1);
        }

        bool Outside(double x, double y) => x < left || x > right || y < top || y > bottom;

        // Length of the part of a segment inside the rounded viewBox (Liang-Barsky).
        double VisibleLength(double x1, double y1, double x2, double y2)
        {
            double dx = x2 - x1, dy = y2 - y1, t0 = 0, t1 = 1;
            return Clip(-dx, x1 - left) && Clip(dx, right - x1) && Clip(-dy, y1 - top) && Clip(dy, bottom - y1)
                ? (t1 - t0) * double.Hypot(dx, dy) : 0;

            bool Clip(double p, double q)
            {
                if (p == 0) return q >= 0;
                double t = q / p;
                if (p < 0) { if (t > t1) return false; t0 = Math.Max(t0, t); }
                else { if (t < t0) return false; t1 = Math.Min(t1, t); }
                return true;
            }
        }

        void Defects(SvgShape shape, int index)
        {
            switch (shape)
            {
                case SvgLine line:
                    var (lx1, ly1) = line.Start.RelativeTo(frame);
                    var (lx2, ly2) = line.End.RelativeTo(frame);
                    // The run comes from the original endpoints: the frame offset can erase it in doubles too.
                    var (ldx, ldy) = line.End.RelativeTo(line.Start);
                    double rx1 = Rounded(lx1), ry1 = Rounded(ly1), rx2 = Rounded(lx2), ry2 = Rounded(ly2);
                    // Count each axis that loses its extent and the whole segment when both do, grade how far
                    // each axis's run is off, and count an end outside the viewBox.
                    Add(index, Lost, (ldx != 0 && rx1 == rx2 ? 1 : 0) + (ldy != 0 && ry1 == ry2 ? 1 : 0)
                        + ((ldx != 0 || ldy != 0) && rx1 == rx2 && ry1 == ry2 ? Vanished : 0));
                    Graded(index, Distorted, 0, Math.Abs(rx2 - rx1 - ldx));
                    Graded(index, Distorted, 1, Math.Abs(ry2 - ry1 - ldy));
                    Add(index, Clipped, Outside(rx1, ry1) || Outside(rx2, ry2) ? 1 : 0);
                    break;
                case SvgConstructionLine:
                    // Judge the segment that is written, after clipping.
                    if (clips[index] is not { } clipped)
                    {
                        Add(index, Lost, 1);
                        break;
                    }

                    double runX = clipped.X2 - clipped.X1, runY = clipped.Y2 - clipped.Y1;
                    double cx1 = Rounded(clipped.X1), cy1 = Rounded(clipped.Y1), cx2 = Rounded(clipped.X2), cy2 = Rounded(clipped.Y2);
                    Add(index, Lost, (runX != 0 && cx1 == cx2 ? 1 : 0) + (runY != 0 && cy1 == cy2 ? 1 : 0)
                        + ((runX != 0 || runY != 0) && cx1 == cx2 && cy1 == cy2 ? Vanished : 0));
                    // Rounding can move the segment out of the rounded viewBox or stretch it: what a
                    // renderer shows of it should be as long as the clipped run.
                    double length = double.Hypot(runX, runY), visible = VisibleLength(cx1, cy1, cx2, cy2);
                    Add(index, Lost, length >= 1 && visible < 1 ? Vanished : 0);
                    Graded(index, Distorted, 0, Math.Abs(visible - length));
                    break;
                case SvgCircle circle:
                    var (cx, cy) = circle.Center.RelativeTo(frame);
                    double centerX = Rounded(cx), centerY = Rounded(cy), radius = Rounded(circle.Radius);
                    // Renderers read the center and the radius separately.
                    Add(index, Lost, circle.Radius > 0 && ((float)(centerX - radius) == (float)(centerX + radius)
                        || (float)(centerY - radius) == (float)(centerY + radius)) ? 1 : 0);
                    Add(index, Clipped, Outside(centerX - radius, centerY - radius) || Outside(centerX + radius, centerY + radius) ? 1 : 0);
                    break;
                case SvgArc arc:
                    ArcDefects(arc, index);
                    break;
                case SvgPoint point:
                    var (px, py) = point.Position.RelativeTo(frame);
                    Add(index, Lost, CollapsesMarkerAxis(px, markerRadius) || CollapsesMarkerAxis(py, markerRadius) ? 1 : 0);
                    Add(index, Clipped, Outside(Rounded(px), Rounded(py)) ? 1 : 0);
                    break;
                case SvgText label:
                    var (tx, ty) = label.Position.RelativeTo(frame);
                    double textX = Rounded(tx), textY = Rounded(ty);
                    Add(index, Clipped, Outside(textX, textY) ? 1 : 0);
                    Add(index, Distorted, FloatSpacing(textX) > 1 || FloatSpacing(textY) > 1 ? 1 : 0);
                    break;
                case SvgPath path:
                    // The matrix offset is rounded, then added to the local outline.
                    var (ox, oy) = path.Position.RelativeTo(frame);
                    double offsetX = RoundedMatrix(ox), offsetY = RoundedMatrix(oy);
                    Add(index, Clipped, path.BoundsPoints.Any(b => Outside(offsetX + Rounded(b.X), offsetY + Rounded(b.Y))) ? 1 : 0);
                    break;
            }
        }

        void ArcDefects(SvgArc worldArc, int index)
        {
            var arc = InViewport(worldArc, frame);
            var (x1, y1, x2, y2) = ArcEndpoints(arc);
            double rx1 = Rounded(x1), ry1 = Rounded(y1), rx2 = Rounded(x2), ry2 = Rounded(y2);
            // The chord comes from the arc alone: far from the center the frame offset can erase it in doubles.
            var (ox1, oy1, ox2, oy2) = ArcEndpoints(worldArc with { Center = default });
            if (rx1 == rx2 && ry1 == ry2)
            {
                Add(index, Lost, ox1 != ox2 || oy1 != oy2 ? Vanished : 0);
                return;
            }

            // A chord that grew or shrank is a different arc.
            Graded(index, Distorted, 0, Math.Abs(rx2 - rx1 - (ox2 - ox1)));
            Graded(index, Distorted, 1, Math.Abs(ry2 - ry1 - (oy2 - oy1)));
            // An SVG renderer rebuilds the center from the rounded chord, so a rotated chord moves the
            // whole arc. Grade how far it moved, by decades of pixels, and whether it left the viewBox.
            double radius = Rounded(arc.Radius);
            var (bx1, by1, bx2, by2, cx, cy, effective) = ReconstructedArc(rx1, ry1, rx2, ry2, radius, arc.Span > Math.PI);
            Graded(index, Moved, 0, double.Hypot(cx - arc.Center.Scaled.X, cy - arc.Center.Scaled.Y));
            // A chord longer than the diameter makes the renderer enlarge the radius.
            Graded(index, Grown, 0, effective - radius);
            Add(index, Clipped, Outside(bx1, by1) || Outside(bx2, by2) ? 1 : 0);
        }
    }

    // A pixel of error is fine; the margin keeps rounding noise in a chord of exactly one pixel from counting.
    // An error that is not a finite number is as bad as any.
    private static int Grade(double pixels) =>
        !double.IsFinite(pixels) ? 1000 : pixels <= 1.000001 ? 0 : 1 + (int)Math.Floor(Math.Log10(pixels));

    // An error is worse when it spans more decades of pixels, or when it spans as many and is more than a pixel larger.
    private static bool Worse(double now, double before) =>
        Grade(now) > Grade(before) || (Grade(now) > 0 && now > before + 1);

    // Reads the points a path's data writes: absolute M, L, A and Z only. Null for anything else.
    private static List<PathPoint>? ReadPathPoints(string data)
    {
        var points = new List<PathPoint>();
        var tokens = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        PathPoint? start = null;
        for (int i = 0; i < tokens.Length;)
        {
            string command = tokens[i];
            int count = command switch { "M" or "L" => 2, "A" => 7, "Z" => 0, _ => -1 };
            if (count < 0 || i + 1 + count > tokens.Length) return null;
            i += 1 + count;
            if (command == "Z")
            {
                if (start is { } first) points.Add(first with { Straight = true });
                continue;
            }

            string xText = tokens[i - 2], yText = tokens[i - 1];
            if (!double.TryParse(xText, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(yText, NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || !float.TryParse(xText, NumberStyles.Float, CultureInfo.InvariantCulture, out float writtenX)
                || !float.TryParse(yText, NumberStyles.Float, CultureInfo.InvariantCulture, out float writtenY)) return null;
            var point = new PathPoint(x, y, writtenX, writtenY, command == "L");
            if (command == "M") start = point;
            points.Add(point);
        }

        return points;
    }

    private static double DistanceToSegment(double px, double py, (double X, double Y) from, (double X, double Y) to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = dx * dx + dy * dy;
        double t = length == 0 ? 0 : Math.Clamp(((px - from.X) * dx + (py - from.Y) * dy) / length, 0, 1);
        return double.Hypot(px - (from.X + t * dx), py - (from.Y + t * dy));
    }

    private static double SegmentDistance(
        (double X1, double Y1, double X2, double Y2) a, (double X1, double Y1, double X2, double Y2) b)
    {
        double d1 = Cross(b.X1, b.Y1, b.X2, b.Y2, a.X1, a.Y1), d2 = Cross(b.X1, b.Y1, b.X2, b.Y2, a.X2, a.Y2);
        double d3 = Cross(a.X1, a.Y1, a.X2, a.Y2, b.X1, b.Y1), d4 = Cross(a.X1, a.Y1, a.X2, a.Y2, b.X2, b.Y2);
        if (d1 * d2 < 0 && d3 * d4 < 0) return 0;
        return Math.Min(
            Math.Min(PointToSegment(a.X1, a.Y1, b), PointToSegment(a.X2, a.Y2, b)),
            Math.Min(PointToSegment(b.X1, b.Y1, a), PointToSegment(b.X2, b.Y2, a)));

        static double Cross(double x1, double y1, double x2, double y2, double px, double py) =>
            (x2 - x1) * (py - y1) - (y2 - y1) * (px - x1);

        static double PointToSegment(double px, double py, (double X1, double Y1, double X2, double Y2) s)
        {
            double dx = s.X2 - s.X1, dy = s.Y2 - s.Y1, length = dx * dx + dy * dy;
            double t = length == 0 ? 0 : Math.Clamp(((px - s.X1) * dx + (py - s.Y1) * dy) / length, 0, 1);
            return double.Hypot(px - (s.X1 + t * dx), py - (s.Y1 + t * dy));
        }
    }

    // Bounding box and center of the arc a renderer draws from the endpoints and radius written for a
    // counterclockwise ARC (sweep flag 0). Returns the minimum and maximum corners, the center and the radius.
    private static (double MinX, double MinY, double MaxX, double MaxY, double CenterX, double CenterY, double Radius) ReconstructedArc(
        double x1, double y1, double x2, double y2, double radius, bool large)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double chord = double.Hypot(dx, dy);
        // A radius that is too small for the chord is scaled up until it fits.
        double r = Math.Max(radius, chord / 2);
        double offset = Math.Sqrt(Math.Max(0, r * r - chord * chord / 4)) / chord;
        double sign = large ? 1 : -1;
        double cx = (x1 + x2) / 2 - sign * dy * offset, cy = (y1 + y2) / 2 + sign * dx * offset;
        double minX = Math.Min(x1, x2), maxX = Math.Max(x1, x2), minY = Math.Min(y1, y2), maxY = Math.Max(y1, y2);
        double sweep = ArcAngles.PositiveAngle(Math.Atan2(y1 - cy, x1 - cx) - Math.Atan2(y2 - cy, x2 - cx));
        double from = Math.Atan2(y1 - cy, x1 - cx);
        for (int k = 0; k < 4; k++)
        {
            double angle = k * Math.PI / 2;
            if (ArcAngles.PositiveAngle(from - angle) > sweep) continue;
            double x = cx + r * Math.Cos(angle), y = cy + r * Math.Sin(angle);
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        return (minX, minY, maxX, maxY, cx, cy, r);
    }

    private static double Rounded(double value) =>
        // A whole number is written in full, so reading it back is the single-precision value itself.
        value == Math.Floor(value) && Math.Abs(value) < 1e15 ? (value == 0 ? 0 : (float)value) : ParseSvgFloat(Num(value));

    // A matrix offset is written in full, unlike the other coordinates.
    private static double RoundedMatrix(double value) =>
        ParseSvgFloat(value.ToString("R", CultureInfo.InvariantCulture));

    private static double FloatSpacing(double rounded)
    {
        float coordinate = MathF.Abs((float)rounded);
        return float.IsFinite(coordinate) ? MathF.BitIncrement(coordinate) - coordinate : double.PositiveInfinity;
    }

    private static double SvgDelta(double from, double to) =>
        (double)ParseSvgFloat(Num(to)) - ParseSvgFloat(Num(from));

    // Even at a finer spacing, moving a pair can put both coordinates
    // on the same side of a rounding boundary.
    private static bool LosesExtent(
        (double X, double Y) start, (double X, double Y) end,
        (double X, double Y) movedStart, (double X, double Y) movedEnd)
    {
        return Merges(start.X, end.X, movedStart.X, movedEnd.X)
            || Merges(start.Y, end.Y, movedStart.Y, movedEnd.Y);

        static bool Merges(double from, double to, double movedFrom, double movedTo) =>
            from != to && ParseSvgFloat(Num(movedFrom)) == ParseSvgFloat(Num(movedTo))
            && ParseSvgFloat(Num(from)) != ParseSvgFloat(Num(to));
    }

    private static bool LosesLineAxis(double from, double to, double span)
    {
        double delta = Math.Abs(to - from);
        float coordinate = MathF.Max(MathF.Abs(ParseSvgFloat(Num(from))), MathF.Abs(ParseSvgFloat(Num(to))));
        // Preserve a device pixel even when rounding distorts the run instead of collapsing it.
        bool losesPixel = MathF.BitIncrement(coordinate) - coordinate > 1 && (float)span != (float)(span + 1);
        // A wide viewport may not resolve a subpixel run even after rebasing.
        return losesPixel || (delta >= 1e-6 && (float)from == (float)to && (float)span != (float)(span + delta));
    }

    private static bool HasCollapsedWorldBounds(SvgPath path)
    {
        // Some renderers round translated geometry again when painting. A local viewport
        // keeps curves visible when their entire bounding box would round to a single point.
        var (tx, ty) = path.Translation;
        var first = path.BoundsPoints[0];
        var rounded = ((float)(tx + first.X), (float)(ty + first.Y));
        bool hasLocalExtent = false;
        foreach (var point in path.BoundsPoints)
        {
            if (((float)(tx + point.X), (float)(ty + point.Y)) != rounded)
                return false;
            hasLocalExtent |= point != first;
        }

        return hasLocalExtent;
    }

    private static SvgPosition CircleOrigin(List<SvgShape> shapes, double width, double height, SvgPosition frame = default)
    {
        foreach (var circle in shapes.OfType<SvgCircle>())
        {
            // The radius is stored independently, but a renderer can round both
            // painted edges to the center before applying the viewport offset.
            if ((frame.X == 0 && LosesRadius(circle.Center.Scaled.X, circle.Radius, width)) ||
                (frame.Y == 0 && LosesRadius(circle.Center.Scaled.Y, circle.Radius, height)))
                return new(frame.X == 0 ? circle.Center.X : frame.X,
                    frame.Y == 0 ? circle.Center.Y : frame.Y, circle.Center.Scale);
        }

        return frame;

        static bool LosesRadius(double center, double radius, double span)
        {
            float svgCenter = MathF.Abs(ParseSvgFloat(Num(center)));
            // Renderers read the center separately before applying the radius.
            return (float)span != (float)(span + radius)
                && (MathF.BitIncrement(svgCenter) - svgCenter > 1
                    || (float)(svgCenter - radius) == (float)(svgCenter + radius));
        }
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) TextBounds(
        SvgText label, SvgPosition frame, bool wideInk = true)
    {
        var (labelX, labelY) = label.Position.RelativeTo(frame);
        // Estimate projected glyphs in their local coordinates: adding a small
        // glyph advance to a distant anchor before scaling can round the advance away.
        bool projected = label.Projection is not null;
        var textBounds = TextPlacement.EstimateBounds(
            projected ? 0 : labelX, projected ? 0 : labelY, label.Height,
            projected ? 0 : label.RotationRad, label.Text, label.Column, label.Row, label.LineSpacing);
        if (label.HasObliqueShear || label.HasWidthScale)
        {
            // Ink can extend past the alignment-resolved box; shearing and width
            // scaling magnify that overhang. Frame selection keeps the smaller
            // one-em estimate for unit-width labels, then the fixed frame sizes
            // the viewport with the nominal multi-em dash advances. Actual
            // advances still depend on the renderer's selected font.
            double inkWidth = Math.Max(textBounds.MaxX - textBounds.MinX,
                label.Height * label.Text.Split('\n').Max(line => wideInk || label.HasWidthScale
                    ? line.Sum(c => c switch { '\u2E3A' => 2.0, '\u2E3B' => 3.0, _ => 1.0 })
                    : line.Length));
            double overhang = label.Height * TextInkOverhang;
            textBounds.MinX = -inkWidth * label.Column / 2 - overhang;
            textBounds.MaxX = inkWidth * (1 - label.Column / 2.0) + overhang;
            textBounds.MinY -= overhang;
            textBounds.MaxY += overhang;
        }

        if (label.Projection is not { } m)
            return textBounds;

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (double x in new[] { textBounds.MinX, textBounds.MaxX })
            foreach (double y in new[] { textBounds.MinY, textBounds.MaxY })
            {
                double px = labelX + (m.A * x + m.C * y), py = labelY + (m.B * x + m.D * y);
                minX = Math.Min(minX, px);
                minY = Math.Min(minY, py);
                maxX = Math.Max(maxX, px);
                maxY = Math.Max(maxY, py);
            }

        return (minX, minY, maxX, maxY);
    }

    private static bool HasUsableTextBounds(SvgText label, SvgPosition frame)
    {
        var (minX, minY, maxX, maxY) = TextBounds(label, frame);
        double width = maxX - minX, height = maxY - minY;
        double margin = Margin(width, height, 0);
        return PaddedViewportRenderable(minX, minY, width, height, margin)
            && IsUsable(Rounded(maxX + margin), Rounded(maxY + margin));
    }

    private static (double MinX, double MinY, double Width, double Height) ViewBox(
        List<SvgShape> shapes, SvgPosition frame, bool wideInk = true)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var shape in shapes)
        {
            switch (shape)
            {
                case SvgLine line:
                    var start = line.Start.RelativeTo(frame);
                    var end = line.End.RelativeTo(frame);
                    Expand(start.X, start.Y);
                    Expand(end.X, end.Y);
                    break;
                case SvgCircle circle:
                    var (cx, cy) = circle.Center.RelativeTo(frame);
                    Expand(cx - circle.Radius, cy - circle.Radius);
                    Expand(cx + circle.Radius, cy + circle.Radius);
                    break;
                case SvgArc worldArc:
                    var arc = InViewport(worldArc, frame);
                    (double x1, double y1, double x2, double y2) = ArcEndpoints(arc);
                    Expand(x1, y1);
                    Expand(x2, y2);
                    for (int k = 0; k < 4; k++)
                    {
                        double angle = k * Math.PI / 2.0;
                        if (ArcAngles.PositiveAngle(angle - arc.Start) <= arc.Span)
                        {
                            Expand(arc.Center.Scaled.X + arc.Radius * Math.Cos(angle), -Math.Sin(angle) * arc.Radius + arc.Center.Scaled.Y);
                        }
                    }

                    break;
                case SvgPath path:
                    var (tx, ty) = path.Position.RelativeTo(frame);
                    foreach ((double px, double py) in path.BoundsPoints)
                    {
                        Expand(px + tx, py + ty);
                    }

                    break;
                case SvgPoint point:
                    var marker = point.Position.RelativeTo(frame);
                    Expand(marker.X, marker.Y);
                    break;
                case SvgText label:
                    var textBounds = TextBounds(label, frame, wideInk);
                    Expand(textBounds.MinX, textBounds.MinY);
                    Expand(textBounds.MaxX, textBounds.MaxY);
                    break;
            }
        }

        if (minX > maxX)
        {
            foreach (var line in shapes.OfType<SvgConstructionLine>())
            {
                var anchor = line.Anchor.RelativeTo(frame);
                Expand(anchor.X, anchor.Y);
            }
        }

        if (minX > maxX)
        {
            return (0, 0, 0, 0);
        }

        return (minX, minY, maxX - minX, maxY - minY);

        void Expand(double x, double y)
        {
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
    }

    private static bool LosesSvgPixel(double anchor)
    {
        // Skip formatting and parsing vertices safely below the single-precision boundary.
        if (Math.Abs(anchor) <= 16_777_215) return false;
        float coordinate = MathF.Abs(ParseSvgFloat(Num(anchor)));
        return MathF.BitIncrement(coordinate) - coordinate > 1;
    }

    private static bool LosesConstructionPadding(double min, double size, double margin)
    {
        // Test whether the renderer can still distinguish the framing margin from the geometry.
        double start = ParseSvgFloat(Num(min - margin));
        double span = ParseSvgFloat(Num(size + 2 * margin));
        return !(start < ParseSvgFloat(Num(min)) && ParseSvgFloat(Num(min + size)) - start < span);
    }

    private static (double X1, double Y1, double X2, double Y2)? ClipConstructionLine(
        SvgConstructionLine line, SvgPosition frame, double left, double top, double right, double bottom)
    {
        // Parameterize by the dominant screen coordinate, rather than by distance
        // from the entity's anchor, to retain the clip span for distant anchors.
        bool swap = Math.Abs(line.Dy) > Math.Abs(line.Dx);
        var (x, y) = line.Anchor.RelativeTo(frame);
        double xError = RelativeError(line.Anchor.X, line.Anchor.Scale, frame.X, frame.Scale, x, frame.Scaled == default);
        double yError = RelativeError(line.Anchor.Y, line.Anchor.Scale, frame.Y, frame.Scale, y, frame.Scaled == default);
        double dx = line.Dx, dy = line.Dy;
        if (swap)
        {
            (x, y) = (y, x);
            (dx, dy) = (dy, dx);
            (xError, yError) = (yError, xError);
            (left, top) = (top, left);
            (right, bottom) = (bottom, right);
        }

        if (line.IsRay)
        {
            if (dx > 0) left = Math.Max(left, x);
            else right = Math.Min(right, x);
        }

        // Compute y*dx - x*dy before dividing. Rounding the slope first can
        // otherwise move a distant line completely outside a small viewport.
        int exponent = -Math.ILogB(Math.Abs(dx)) - 1;
        dx = Math.ScaleB(dx, exponent);
        dy = Math.ScaleB(dy, exponent);
        double product = x * dy;
        double error = Math.FusedMultiplyAdd(x, dy, -product);
        double numerator = Math.FusedMultiplyAdd(y, dx, -product) - error;
        numerator += Math.FusedMultiplyAdd(yError, dx, -xError * dy);

        double intercept = numerator / dx;
        if (!double.IsFinite(intercept)) return null;
        double slope = dy / dx;
        if (slope == 0)
        {
            if (intercept < top || intercept > bottom) return null;
        }
        else
        {
            double t0 = (top - intercept) / slope, t1 = (bottom - intercept) / slope;
            left = Math.Max(left, Math.Min(t0, t1));
            right = Math.Min(right, Math.Max(t0, t1));
        }

        if (!(left < right)) return null;
        double y0 = Math.Clamp(Math.FusedMultiplyAdd(slope, left, intercept), top, bottom);
        double y1 = Math.Clamp(Math.FusedMultiplyAdd(slope, right, intercept), top, bottom);
        if (!IsUsable(left, right, y0, y1)) return null;
        return swap ? (y0, left, y1, right) : (left, y0, right, y1);
    }

    private static double RelativeError(double from, double scale, double origin, double originScale, double relative, bool worldFrame)
    {
        // Keep the low part of the subtraction and multiplication when a faraway
        // anchor is used to find the intercept of a nearby line.
        if (scale == originScale)
        {
            double difference = from - origin;
            return Math.FusedMultiplyAdd(difference, scale, -relative)
                + SubtractionError(from, origin, difference) * scale;
        }

        // A post-scale bounds origin is already rounded, as is the anchor used
        // to frame it. Don't restore one side's residual and move a coincident line.
        return worldFrame ? Math.FusedMultiplyAdd(from, scale, -(from * scale)) : 0;

        static double SubtractionError(double left, double right, double difference)
        {
            double roundedRight = left - difference;
            return (left - (difference + roundedRight)) + (roundedRight - right);
        }
    }

    private static string ColourOf(int colorIndex, uint? trueColorRgb)
    {
        if (trueColorRgb is { } rgb)
        {
            return FormattableString.Invariant($"#{rgb:X6}");
        }

        int resolved = colorIndex is > 0 and < 256 ? colorIndex : 7;
        if (resolved == 7)
        {
            return "#000000";
        }

        (byte r, byte g, byte b) = DwgAciPalette.RgbOf(resolved);
        return FormattableString.Invariant($"#{r:X2}{g:X2}{b:X2}");
    }

    private static float ParseSvgFloat(string value) => float.Parse(value, CultureInfo.InvariantCulture);

    private static double? TextObliqueShear(double radians)
    {
        // AutoCAD permits -85 to +85 degrees, with negative angles also stored as their positive
        // equivalent. Invalid slants should leave a readable label, not blow up the viewport.
        if (!double.IsFinite(radians) || Math.Abs(radians) > Math.Tau) return null;
        double angle = Math.IEEERemainder(radians, Math.Tau);
        return angle != 0 && Math.Abs(angle) <= 85 * Math.PI / 180 + 1e-12 ? Math.Tan(angle) : null;
    }

    private static string Num(double value)
    {
        if (value == 0.0)
        {
            value = 0.0;
        }

        // The custom format can discard integer digits at large drawing coordinates.
        string format = Math.Abs(value) >= 1e15 ? "R" : "0.######";
        return value.ToString(format, CultureInfo.InvariantCulture);
    }
}
