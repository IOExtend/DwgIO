using System.Globalization;
using System.Xml;
using DwgIO.Model;
using DwgIO.Output;
using Vector3d = IOScene.Vector3d;

namespace DwgIO.Scene;

/// <summary>
/// Draws the model space of a drawing as SVG: LINE, CIRCLE, ARC and POINT entities in the top view, with the
/// drawing's X to the right and Y up, in the entities' ACI colours. The <c>viewBox</c> is the bounding box of
/// everything drawn plus a margin, in drawing units with y flipped, so the output contains every exported entity.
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
        (double minX, double minY, double width, double height) = ViewBox(shapes);
        double margin = Math.Max(0.02 * Math.Max(width, height), 8.0);
        if (!IsUsable(minX - margin, minY - margin, width + 2 * margin, height + 2 * margin))
        {
            throw new ArgumentException("Drawing extents at this scale exceed the SVG coordinate range.", nameof(options));
        }

        double markerRadius = Math.Max(0.015 * Math.Max(width, height), 3.0);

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
        writer.WriteAttributeString("fill", options.Background);
        writer.WriteEndElement();

        writer.WriteStartElement("g");
        writer.WriteAttributeString("fill", "none");
        writer.WriteAttributeString("stroke", "#000000");
        writer.WriteAttributeString("stroke-width", Num(options.StrokeWidth));
        writer.WriteAttributeString("stroke-linecap", "round");

        int gradientId = 0;
        foreach (var shape in shapes)
        {
            string stroke = ColourOf(shape.ColorIndex, shape.TrueColorRgb);
            switch (shape)
            {
                case SvgLine line:
                    writer.WriteStartElement("line");
                    writer.WriteAttributeString("x1", Num(line.X1));
                    writer.WriteAttributeString("y1", Num(line.Y1));
                    writer.WriteAttributeString("x2", Num(line.X2));
                    writer.WriteAttributeString("y2", Num(line.Y2));
                    writer.WriteAttributeString("stroke", stroke);
                    writer.WriteEndElement();
                    break;
                case SvgCircle circle:
                    writer.WriteStartElement("circle");
                    writer.WriteAttributeString("cx", Num(circle.Cx));
                    writer.WriteAttributeString("cy", Num(circle.Cy));
                    writer.WriteAttributeString("r", Num(circle.Radius));
                    writer.WriteAttributeString("stroke", stroke);
                    writer.WriteEndElement();
                    break;
                case SvgArc arc:
                    (double x1, double y1, double x2, double y2) = ArcEndpoints(arc);
                    writer.WriteStartElement("path");
                    writer.WriteAttributeString(
                        "d",
                        FormattableString.Invariant(
                            $"M {Num(x1)} {Num(y1)} A {Num(arc.Radius)} {Num(arc.Radius)} 0 {(arc.Span > Math.PI ? 1 : 0):D} 0 {Num(x2)} {Num(y2)}"));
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
                    writer.WriteStartElement("path");
                    writer.WriteAttributeString("d", path.Data);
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
                    writer.WriteStartElement("circle");
                    writer.WriteAttributeString("cx", Num(point.X));
                    writer.WriteAttributeString("cy", Num(point.Y));
                    writer.WriteAttributeString("r", Num(markerRadius));
                    writer.WriteAttributeString("fill", stroke);
                    writer.WriteAttributeString("stroke", "none");
                    writer.WriteEndElement();
                    break;
                case SvgText label:
                    writer.WriteStartElement("text");
                    string textX = Num(label.Projection is null ? label.X : 0);
                    writer.WriteAttributeString("x", textX);
                    writer.WriteAttributeString("y", Num(label.Projection is null ? label.Y : 0));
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
                        writer.WriteAttributeString("transform", FormattableString.Invariant($"matrix({Num(projection.A)} {Num(projection.B)} {Num(projection.C)} {Num(projection.D)} {Num(label.X)} {Num(label.Y)})"));
                    }
                    else if (Math.Abs(label.RotationRad) > 1e-6)
                    {
                        double deg = -label.RotationRad * 180.0 / Math.PI;
                        writer.WriteAttributeString("transform", FormattableString.Invariant($"rotate({Num(deg)} {Num(label.X)} {Num(label.Y)})"));
                    }

                    string[] lines = label.Text.Split('\n');
                    if (label.Row > 0 && lines.Length > 1)
                    {
                        writer.WriteAttributeString("dy", Num(-(lines.Length - 1) * label.Height * 1.25 * label.Row / 2));
                    }

                    if (lines.Length == 1)
                    {
                        writer.WriteString(lines[0]);
                    }
                    else
                    {
                        for (int li = 0; li < lines.Length; li++)
                        {
                            writer.WriteStartElement("tspan");
                            writer.WriteAttributeString("x", textX);
                            if (li > 0)
                            {
                                writer.WriteAttributeString("dy", Num(label.Height * 1.25));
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

    private abstract record SvgShape(int ColorIndex, uint? TrueColorRgb);

    private sealed record SvgLine(double X1, double Y1, double X2, double Y2, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgCircle(double Cx, double Cy, double Radius, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgArc(double Cx, double Cy, double Radius, double Start, double Span, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgPoint(double X, double Y, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb);

    private sealed record SvgPath(string Data, IReadOnlyList<(double X, double Y)> BoundsPoints, bool Fill, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb)
    {
        public bool EvenOdd { get; init; }
        public SvgGradient? Gradient { get; init; }
    }

    private sealed record SvgText(
        double X, double Y, double Height, double RotationRad, string Text, int Column, int Row, int ColorIndex, uint? TrueColorRgb)
        : SvgShape(ColorIndex, TrueColorRgb)
    {
        public (double A, double B, double C, double D)? Projection { get; init; }
    }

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

        public (double X, double Y) Project(DwgPoint2D point)
        {
            var world = X * point.X + Y * point.Y + Offset;
            return (world.X * Scale, -world.Y * Scale);
        }
    }

    private static List<SvgShape> Collect(DwgDocument document, DwgSvgOptions options)
    {
        double scale = options.Scale;
        var shapes = new List<SvgShape>();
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
            var insert = entity.Kind == DwgEntityKind.Attrib && entity.OwnerHandle is ulong owner
                ? inserts.GetValueOrDefault(owner)
                : null;
            if (!(insert?.IsModelSpace ?? entity.IsModelSpace))
            {
                continue;
            }

            switch (entity.Kind, entity.Geometry)
            {
                case (DwgEntityKind.Line, [var x1, var y1, _, var x2, var y2, _]):
                    if (IsUsable(x1 * scale, y1 * scale, x2 * scale, y2 * scale))
                    {
                        shapes.Add(new SvgLine(x1 * scale, -y1 * scale, x2 * scale, -y2 * scale, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite coordinates");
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
                        shapes.Add(new SvgCircle(cx * scale, -cy * scale, r * scale, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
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
                        shapes.Add(span == Math.Tau
                            ? new SvgCircle(cx * scale, -cy * scale, r * scale, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb)
                            : new SvgArc(cx * scale, -cy * scale, r * scale, arcStart, span, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
                    }
                    else
                    {
                        Skip(options.ReportDiagnostic, entity, "non-finite or non-positive radius");
                    }

                    break;
                case (DwgEntityKind.Point, [var x, var y, _]):
                    if (IsUsable(x * scale, y * scale))
                    {
                        shapes.Add(new SvgPoint(x * scale, -y * scale, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb));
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
                        bool byBlock = insert is not null && entity.EffectiveColorIndex == 0 && entity.EffectiveTrueColorRgb is null;
                        double x = g[0] * scale, y = -g[1] * scale;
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
                            x = anchor.X * scale;
                            y = -anchor.Y * scale;
                            var (u, v, _) = OcsAxes.Basis(vector, g[4]);
                            projection = (u.X, -u.Y, -v.X, v.Y);
                        }

                        if (!IsUsable(x, y))
                        {
                            Skip(options.ReportDiagnostic, entity, "non-finite text position");
                            break;
                        }

                        shapes.Add(new SvgText(
                            x,
                            y,
                            g[3] * scale,
                            g[4],
                            plain,
                            column,
                            row,
                            byBlock ? insert!.EffectiveColorIndex : entity.EffectiveColorIndex,
                            byBlock ? insert!.EffectiveTrueColorRgb : entity.EffectiveTrueColorRgb)
                        { Projection = projection });
                    }

                    break;
                case (DwgEntityKind.Polyline3d or DwgEntityKind.Spline or DwgEntityKind.Leader, { Length: >= 7 } g):
                    if (TryBuildVertexStrip(g, scale, entity, allowClosed: entity.Kind != DwgEntityKind.Leader, out var strip))
                    {
                        shapes.Add(strip);
                    }

                    break;
                case (DwgEntityKind.Hatch, _) when entity.Hatch is { Loops.Count: > 0 } hatch:
                    if (TryBuildHatch(hatch, scale, entity, options.ReportDiagnostic, out var hatchPath))
                    {
                        shapes.Add(hatchPath);
                    }

                    break;
            }
        }

        return shapes;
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
            bounds.Add((x, y));
            sb.Append(FormattableString.Invariant($"{(i == 0 ? 'M' : 'L')} {Num(x)} {Num(y)} "));
        }

        if (closed) sb.Append('Z');
        path = new SvgPath(sb.ToString().TrimEnd(), bounds, false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        return true;
    }

    private static bool TryBuildHatch(
        DwgHatchData hatch, double scale, DwgEntity entity, Action<string>? reportDiagnostic, out SvgPath path)
    {
        path = null!;
        if (OcsProjection.Create(hatch.Extrusion, hatch.Elevation, scale) is not { } projection)
        {
            Skip(reportDiagnostic, entity, "invalid plane");
            return false;
        }

        var sb = new System.Text.StringBuilder();
        var bounds = new List<(double X, double Y)>();
        var gradient = hatch.IsGradient ? TryBuildLinearGradient(hatch, projection) : null;
        bool fill = gradient is not null ||
            (hatch.IsSolidFill && !hatch.IsGradient && hatch.Loops.Any(loop => HatchBoundaries.Fills(hatch, loop)));
        foreach (var loop in hatch.Loops)
        {
            if (loop.Points.Count < 2 || (fill && !HatchBoundaries.Fills(hatch, loop))) continue;
            for (int i = 0; i < loop.Points.Count; i++)
            {
                var (x, y) = projection.Project(loop.Points[i]);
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

        path = new SvgPath(sb.ToString().TrimEnd(), bounds, fill, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb)
        {
            EvenOdd = fill,
            Gradient = gradient,
        };
        return true;
    }

    private static SvgGradient? TryBuildLinearGradient(DwgHatchData hatch, OcsProjection projection)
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
                double along = cos * point.X + sin * point.Y;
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
        double x0 = g[2] * scale;
        double y0 = -g[3] * scale;
        path = null!;
        if (!IsUsable(x0, y0)) return false;
        sb.Append(FormattableString.Invariant($"M {PathNumber(x0)} {PathNumber(y0)}"));
        bounds.Add((x0, y0));

        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % count;
            double x1 = g[2 + i * 3] * scale;
            double y1 = -g[2 + i * 3 + 1] * scale;
            double bulge = g[2 + i * 3 + 2];
            double x2 = g[2 + next * 3] * scale;
            double y2 = -g[2 + next * 3 + 1] * scale;
            if (!IsUsable(x2, y2)) return false;
            bounds.Add((x2, y2));

            if (Math.Abs(bulge) < minimumBulge || (x1 == x2 && y1 == y2))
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

        path = new SvgPath(sb.ToString(), bounds, Fill: false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        return true;
    }

    private static bool TryBuildProjectedPolyline(
        double[] g, int count, double scale, DwgPoint3D normal, DwgEntity entity, out SvgPath path)
    {
        path = null!;
        if (OcsProjection.Create(normal, g[1], scale) is not { } projection) return false;

        bool closed = g[0] != 0.0;
        var points = new List<(double X, double Y)>(count);
        for (int i = 0; i < count; i++)
        {
            int offset = 2 + i * 3;
            var start = new DwgPoint2D(g[offset], g[offset + 1]);
            points.Add(projection.Project(start));
            double bulge = g[offset + 2];
            if (Math.Abs(bulge) >= BulgeArc.MinimumSampledBulge && (closed || i + 1 < count))
            {
                int next = 2 + ((i + 1) % count) * 3;
                var end = new DwgPoint2D(g[next], g[next + 1]);
                // Use the same OCS samples as a HATCH polyline loop before projecting the arc.
                foreach (var point in BulgeArc.SampleInterior(start, end, bulge))
                {
                    points.Add(projection.Project(point));
                }
            }
        }

        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < points.Count; i++)
        {
            var (x, y) = points[i];
            if (!double.IsFinite(x) || !double.IsFinite(y)) return false;
            sb.Append(FormattableString.Invariant($"{(i == 0 ? 'M' : 'L')} {Num(x)} {Num(y)} "));
        }

        if (closed) sb.Append('Z');
        path = new SvgPath(sb.ToString().TrimEnd(), points, Fill: false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        return true;
    }

    private static bool TryBuildProjectedCircular(double[] g, double scale, DwgPoint3D normal, DwgEntity entity, out SvgShape shape)
    {
        shape = null!;
        if (g.Length != (entity.Kind == DwgEntityKind.Arc ? 6 : 4) || !IsUsable(g) || g[3] <= 0)
            return false;

        if (OcsProjection.Create(normal, g[2], scale) is not { } projection)
            return false;

        if (g.Length == 4 && normal is { X: 0, Y: 0 })
        {
            var (cx, cy) = projection.Project(new DwgPoint2D(g[0], g[1]));
            double radius = g[3] * scale;
            if (!IsUsable(Math.Abs(cx) + radius, Math.Abs(cy) + radius))
                return false;

            shape = new SvgCircle(cx, cy, radius, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
            return true;
        }

        var (start, span) = g.Length == 6 ? ArcAngles.Normalize(g[4], g[5]) : (0.0, Math.Tau);
        bool closed = span >= Math.Tau - 1e-9;
        int steps = Math.Clamp((int)Math.Ceiling(span / (5.0 * Math.PI / 180.0)), 16, 256);
        var points = new List<(double X, double Y)>(steps + 1);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i <= steps; i++)
        {
            double angle = start + span * i / steps;
            var point = projection.Project(new DwgPoint2D(g[0] + g[3] * Math.Cos(angle), g[1] + g[3] * Math.Sin(angle)));
            if (!IsUsable(point.X, point.Y)) return false;
            points.Add(point);
            sb.Append(FormattableString.Invariant($"{(i == 0 ? 'M' : 'L')} {Num(point.X)} {Num(point.Y)} "));
        }

        if (closed) sb.Append('Z');
        shape = new SvgPath(sb.ToString().TrimEnd(), points, Fill: false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        return true;
    }

    private static bool TryBuildEllipse(double[] g, double scale, DwgEntity entity, out SvgPath path)
    {
        if (!IsUsable(g) || !EllipseAxes.TryGetMinor(g, out var minor))
        {
            path = null!;
            return false;
        }

        double cx = g[0] * scale, cy = -g[1] * scale;
        double ux = g[3] * scale, uy = -g[4] * scale;
        double vx = minor.X * scale, vy = -minor.Y * scale;
        if (!IsUsable(cx, cy, ux, uy, vx, vy))
        {
            path = null!;
            return false;
        }

        var (start, span) = ArcAngles.Normalize(g[7], g[8]);
        bool closed = span >= Math.Tau - 1e-9;
        if (closed) span = Math.Tau;

        // For each screen axis, extrema occur where the derivative of u*cos(t)+v*sin(t) is zero.
        double tx = Math.Atan2(vx, ux), ty = Math.Atan2(vy, uy);
        var extrema = new[] { tx, tx + Math.PI, ty, ty + Math.PI }
            .Select(t => ArcAngles.PositiveAngle(t - start)).Where(t => t > 0 && t < span)
            .Order().ToArray();
        var first = Project(0);
        var last = Project(span);
        var bounds = new List<(double X, double Y)>(extrema.Length + 2) { first, last };
        bounds.AddRange(extrema.Select(Project));
        if (bounds.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
        {
            path = null!;
            return false;
        }

        var data = new System.Text.StringBuilder();
        data.Append(CultureInfo.InvariantCulture, $"M {first.X:R} {first.Y:R}");

        // The projected basis need not be orthogonal. The eigenvalues of M*M^T are
        // the squared SVG radii; its principal eigenvector gives the SVG axis angle.
        double norm = Math.Max(Math.Max(Math.Abs(ux), Math.Abs(uy)), Math.Max(Math.Abs(vx), Math.Abs(vy)));
        if (norm == 0)
        {
            path = null!;
            return false;
        }

        double ax = ux / norm, ay = uy / norm, bx = vx / norm, by = vy / norm;
        double xx = ax * ax + bx * bx, xy = ax * ay + bx * by, yy = ay * ay + by * by;
        double determinant = ax * by - ay * bx;
        double major = Math.Sqrt((xx + yy + double.Hypot(xx - yy, 2 * xy)) * 0.5);
        double radius1 = major * norm, radius2 = Math.Abs(determinant) / major * norm;
        if (!IsUsable(radius1, radius2))
        {
            path = null!;
            return false;
        }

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
                var end = closed && i == count ? first : Project(offset);
                if (!IsUsable(end.X, end.Y))
                {
                    path = null!;
                    return false;
                }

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
        path = new SvgPath(data.ToString(), bounds, Fill: false, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        return true;

        (double X, double Y) Project(double offset)
        {
            (double sin, double cos) = Math.SinCos(start + offset);
            return (cx + ux * cos + vx * sin, cy + uy * cos + vy * sin);
        }

        void AppendLineSpan(double from, double to, (double X, double Y) end)
        {
            foreach (var point in extrema.Where(t => t > from && t < to).Select(Project).Append(end))
            {
                data.Append(CultureInfo.InvariantCulture, $" L {point.X:R} {point.Y:R}");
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
        var (x0, y0) = Project(0);
        var (x1, y1) = Project(3);
        var (x2, y2) = Project(bowtie ? 9 : 6);
        var (x3, y3) = Project(bowtie ? 6 : 9);
        if (projection is not null && !IsUsable(x0, y0, x1, y1, x2, y2, x3, y3))
        {
            path = null!;
            return false;
        }

        (double X, double Y)[] corners = [(x0, y0), (x1, y1), (x2, y2), (x3, y3)];
        int invisibleEdges = bowtie ? 0 : entity.FaceInvisibleEdges & 0x0F;
        (string data, IReadOnlyList<(double X, double Y)> bounds) = invisibleEdges == 0
            ? (FormattableString.Invariant($"M {Num(x0)} {Num(y0)} L {Num(x1)} {Num(y1)} L {Num(x2)} {Num(y2)} L {Num(x3)} {Num(y3)} Z"), corners)
            : VisibleFaceEdges(corners, invisibleEdges);
        path = new SvgPath(data, bounds, Fill: bowtie, entity.EffectiveColorIndex, entity.EffectiveTrueColorRgb);
        return true;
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
            arc.Cx + arc.Radius * Math.Cos(arc.Start),
            arc.Cy - arc.Radius * Math.Sin(arc.Start),
            arc.Cx + arc.Radius * Math.Cos(arc.Start + arc.Span),
            arc.Cy - arc.Radius * Math.Sin(arc.Start + arc.Span)
        );

    private static (double MinX, double MinY, double Width, double Height) ViewBox(List<SvgShape> shapes)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var shape in shapes)
        {
            switch (shape)
            {
                case SvgLine line:
                    Expand(line.X1, line.Y1);
                    Expand(line.X2, line.Y2);
                    break;
                case SvgCircle circle:
                    Expand(circle.Cx - circle.Radius, circle.Cy - circle.Radius);
                    Expand(circle.Cx + circle.Radius, circle.Cy + circle.Radius);
                    break;
                case SvgArc arc:
                    (double x1, double y1, double x2, double y2) = ArcEndpoints(arc);
                    Expand(x1, y1);
                    Expand(x2, y2);
                    for (int k = 0; k < 4; k++)
                    {
                        double angle = k * Math.PI / 2.0;
                        if (ArcAngles.PositiveAngle(angle - arc.Start) <= arc.Span)
                        {
                            Expand(arc.Cx + arc.Radius * Math.Cos(angle), -Math.Sin(angle) * arc.Radius + arc.Cy);
                        }
                    }

                    break;
                case SvgPath path:
                    foreach ((double px, double py) in path.BoundsPoints)
                    {
                        Expand(px, py);
                    }

                    break;
                case SvgPoint point:
                    Expand(point.X, point.Y);
                    break;
                case SvgText label:
                    var textBounds = TextPlacement.EstimateBounds(
                        label.X, label.Y, label.Height, label.Projection is null ? label.RotationRad : 0, label.Text, label.Column, label.Row);
                    if (label.Projection is { } m)
                    {
                        foreach (double x in new[] { textBounds.MinX, textBounds.MaxX })
                            foreach (double y in new[] { textBounds.MinY, textBounds.MaxY })
                            {
                                double dx = x - label.X, dy = y - label.Y;
                                Expand(label.X + m.A * dx + m.C * dy, label.Y + m.B * dx + m.D * dy);
                            }
                    }
                    else
                    {
                        Expand(textBounds.MinX, textBounds.MinY);
                        Expand(textBounds.MaxX, textBounds.MaxY);
                    }
                    break;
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

    private static string Num(double value)
    {
        if (value == 0.0)
        {
            value = 0.0;
        }

        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
