using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// HATCH bodies.
internal static partial class EntityDecoder
{
    // Smallest encodings: a packed number or count takes 2 bits, a raw 2D point 128.
    private const int MinRawPointBits = 2 * 64;
    private const int MinGradientStopBits = 3 * 2 + 8;
    private const int MinHatchPathBits = 3 * 2;
    private const int MinHatchEdgeBits = 8 + 3 * 2 + 2; // a spline without knots and points
    private const int MinPatternLineBits = 6 * 2;
    private const int MaxHatchPaths = 10_000;
    private const int MaxHatchEdges = 100_000;
    private const int MaxGradientStops = 1000;

    /// <summary>Hatch path flags (DXF 92).</summary>
    private const uint PolylinePath = 2, DerivedPath = 4;

    /// <summary>
    /// Decodes a HATCH. The boundary is required. When the fields after it cannot be read, <paramref name="report"/>
    /// receives a message and the hatch is returned with the fields that precede the damage.
    /// </summary>
    internal static (DwgEntityKind, double[]?, string?) DecodeHatch(
        BitReaderMsb reader,
        RecordStringStream strings,
        int year,
        Action<string>? report,
        out DwgHatchData hatch)
    {
        int bodyEndBit = strings.BodyEndBit;
        var gradient = year >= 2004 ? ReadHatchGradient(reader, strings, year) : null;
        double elevation = reader.ReadPackedDouble();
        var extrusion = ReadPackedPoint3d(reader);
        string patternName = strings.Read(reader, "HATCH.name", year);
        bool isSolidFill = reader.ReadBit();
        bool isAssociative = reader.ReadBit();

        var loops = new DwgHatchLoop[ReadCount(reader, "HATCH path", MinHatchPathBits, MaxHatchPaths, bodyEndBit)];
        for (int i = 0; i < loops.Length; i++)
        {
            loops[i] = ReadHatchPath(reader, year, bodyEndBit);
        }

        EnsureWithinBody(reader, bodyEndBit, "HATCH boundary");

        var tail = new HatchTail();
        try
        {
            tail.Read(reader, isSolidFill, hasPixelSize: loops.Any(loop => (loop.Flags & DerivedPath) != 0), bodyEndBit);
        }
        catch (DwgException ex)
        {
            report?.Invoke($"HATCH fields after the boundary were not read completely: {ex.Message}");
        }

        hatch = new DwgHatchData
        {
            PatternName = string.IsNullOrEmpty(patternName) && isSolidFill ? "SOLID" : patternName,
            IsSolidFill = isSolidFill,
            IsGradient = gradient is not null,
            Gradient = gradient,
            IsAssociative = isAssociative,
            Style = tail.Style,
            Elevation = elevation,
            Extrusion = extrusion,
            PatternType = tail.PatternType,
            AngleRadians = tail.AngleRadians,
            ScaleSpacing = tail.ScaleSpacing,
            IsDouble = tail.IsDouble,
            PatternLines = tail.PatternLines,
            PixelSize = tail.PixelSize,
            SeedPoints = tail.SeedPoints,
            Loops = loops,
        };
        return (DwgEntityKind.Hatch, null, null);
    }

    /// <summary>Reads the gradient fields, which every hatch stores, and returns null when it has no gradient.</summary>
    private static DwgHatchGradient? ReadHatchGradient(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        bool isGradient = reader.ReadPackedInt() != 0;
        _ = reader.ReadPackedInt(); // reserved
        double angle = reader.ReadPackedDouble();
        double shift = reader.ReadPackedDouble();
        bool isSingleColor = reader.ReadPackedInt() != 0;
        double tint = reader.ReadPackedDouble();
        var stops = new DwgHatchGradientStop[ReadCount(
            reader, "HATCH gradient color", MinGradientStopBits, MaxGradientStops, strings.BodyEndBit)];
        for (int i = 0; i < stops.Length; i++)
        {
            double position = reader.ReadPackedDouble();
            // ODA 20.4.75: the gradient stop uses a CMC-style colour,
            // not the common entity ENC flags. RGB and the colour byte
            // are present even when the index is zero.
            ushort index = (ushort)reader.ReadPackedShort();
            uint rgb = reader.ReadPackedInt();
            byte colorByte = reader.ReadRawByte();
            stops[i] = new(position, index, rgb, colorByte);
        }

        string name = strings.Read(reader, "HATCH.gradientName", year);
        return isGradient
            ? new DwgHatchGradient
            {
                Name = name,
                AngleRadians = angle,
                Shift = shift,
                IsSingleColor = isSingleColor,
                Tint = tint,
                Stops = stops,
            }
            : null;
    }

    private static DwgHatchLoop ReadHatchPath(BitReaderMsb reader, int year, int bodyEndBit)
    {
        uint flags = reader.ReadPackedInt();
        var points = new List<DwgPoint2D>();
        bool isClosed = true;
        DwgHatchEdge[]? edges = null;
        DwgHatchVertex[]? vertices = null;
        if ((flags & PolylinePath) == 0)
        {
            edges = new DwgHatchEdge[ReadCount(reader, "HATCH boundary edge", MinHatchEdgeBits, MaxHatchEdges, bodyEndBit)];
            for (int i = 0; i < edges.Length; i++)
            {
                edges[i] = ReadHatchEdge(reader, year, bodyEndBit);
                AppendHatchEdge(points, edges[i]);
            }
        }
        else
        {
            bool hasBulges = reader.ReadBit();
            isClosed = reader.ReadBit();
            vertices = new DwgHatchVertex[ReadCount(
                reader, "HATCH polyline vertex", MinRawPointBits + (hasBulges ? 2 : 0), MaxPolylineVertices, bodyEndBit)];
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = new(reader.ReadRawDouble(), reader.ReadRawDouble(), hasBulges ? reader.ReadPackedDouble() : 0.0);
            }

            AppendHatchPolyline(points, vertices, isClosed);
        }

        return new DwgHatchLoop
        {
            Flags = flags,
            IsClosed = isClosed,
            Points = points,
            Edges = edges,
            Vertices = vertices,
            BoundaryHandleCount = reader.ReadPackedInt(),
        };
    }

    private static DwgHatchEdge ReadHatchEdge(BitReaderMsb reader, int year, int bodyEndBit)
    {
        // Constructor arguments are evaluated in written order, which is the stored order.
        byte type = reader.ReadRawByte();
        return type switch
        {
            1 => new DwgHatchLineEdge(ReadRawPoint2d(reader), ReadRawPoint2d(reader)),
            2 => new DwgHatchArcEdge(
                ReadRawPoint2d(reader), reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadBit()),
            3 => new DwgHatchEllipseEdge(
                ReadRawPoint2d(reader), ReadRawPoint2d(reader), reader.ReadPackedDouble(), reader.ReadPackedDouble(),
                reader.ReadPackedDouble(), reader.ReadBit()),
            4 => ReadHatchSplineEdge(reader, year, bodyEndBit),
            // The size of an unknown edge is not known either, so nothing after it can be read.
            _ => throw new DwgException($"HATCH boundary edge type {type} is unknown."),
        };
    }

    private static DwgHatchSplineEdge ReadHatchSplineEdge(BitReaderMsb reader, int year, int bodyEndBit)
    {
        int degree = (int)reader.ReadPackedInt();
        bool isRational = reader.ReadBit();
        bool isPeriodic = reader.ReadBit();
        int knotCount = ReadCount(reader, "HATCH spline knot", 2, MaxPolylineVertices, bodyEndBit);
        int controlPointCount = ReadCount(
            reader, "HATCH spline control point", MinRawPointBits + (isRational ? 2 : 0), MaxPolylineVertices, bodyEndBit);
        double[] knots = ReadPackedDoubles(reader, knotCount);
        var controlPoints = new DwgPoint2D[controlPointCount];
        double[]? weights = isRational ? new double[controlPointCount] : null;
        for (int i = 0; i < controlPointCount; i++)
        {
            controlPoints[i] = ReadRawPoint2d(reader);
            if (weights is not null)
            {
                weights[i] = reader.ReadPackedDouble();
            }
        }

        DwgPoint2D[] fitPoints = [];
        DwgPoint2D? startTangent = null;
        DwgPoint2D? endTangent = null;
        if (year >= 2010)
        {
            fitPoints = ReadRawPoints(reader, "HATCH spline fit point", bodyEndBit);
            if (fitPoints.Length > 0)
            {
                startTangent = ReadRawPoint2d(reader);
                endTangent = ReadRawPoint2d(reader);
            }
        }

        return new DwgHatchSplineEdge(
            degree, isRational, isPeriodic, knots, controlPoints, weights, fitPoints, startTangent, endTangent);
    }

    private static double[] ReadPackedDoubles(BitReaderMsb reader, int count)
    {
        var values = new double[count];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadPackedDouble();
        }

        return values;
    }

    private static DwgPoint2D[] ReadRawPoints(BitReaderMsb reader, string what, int bodyEndBit)
    {
        var points = new DwgPoint2D[ReadCount(reader, what, MinRawPointBits, MaxPolylineVertices, bodyEndBit)];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = ReadRawPoint2d(reader);
        }

        return points;
    }

    /// <summary>
    /// The fields after the boundary paths. A field is set only once it has been read completely and within the
    /// record body, so what precedes the damage in a broken record stays available.
    /// </summary>
    private sealed class HatchTail
    {
        public int Style { get; private set; }
        public int? PatternType { get; private set; }
        public double AngleRadians { get; private set; }
        public double ScaleSpacing { get; private set; } = 1.0;
        public bool? IsDouble { get; private set; }
        public DwgHatchPatternLine[]? PatternLines { get; private set; }
        public double? PixelSize { get; private set; }
        public DwgPoint2D[]? SeedPoints { get; private set; }

        public void Read(BitReaderMsb reader, bool isSolidFill, bool hasPixelSize, int bodyEndBit)
        {
            int style = (int)reader.ReadPackedShort();
            EnsureWithinBody(reader, bodyEndBit, "HATCH style");
            Style = style;
            int patternType = (int)reader.ReadPackedShort();
            EnsureWithinBody(reader, bodyEndBit, "HATCH pattern type");
            PatternType = patternType;

            if (!isSolidFill)
            {
                double angle = reader.ReadPackedDouble();
                double scaleSpacing = reader.ReadPackedDouble();
                bool isDouble = reader.ReadBit();
                EnsureWithinBody(reader, bodyEndBit, "HATCH pattern");
                (AngleRadians, ScaleSpacing, IsDouble) = (angle, scaleSpacing, isDouble);

                var lines = ReadPatternLines(reader, bodyEndBit);
                EnsureWithinBody(reader, bodyEndBit, "HATCH pattern lines");
                PatternLines = lines;
            }

            if (hasPixelSize)
            {
                double pixelSize = reader.ReadPackedDouble();
                EnsureWithinBody(reader, bodyEndBit, "HATCH pixel size");
                PixelSize = pixelSize;
            }

            var seedPoints = ReadRawPoints(reader, "HATCH seed point", bodyEndBit);
            EnsureWithinBody(reader, bodyEndBit, "HATCH seed points");
            SeedPoints = seedPoints;
        }

        private static DwgHatchPatternLine[] ReadPatternLines(BitReaderMsb reader, int bodyEndBit)
        {
            // Both counts are BS, unlike the BL counts elsewhere in the record.
            var lines = new DwgHatchPatternLine[CheckCount(
                reader, reader.ReadPackedShort(), "HATCH pattern line", MinPatternLineBits, ushort.MaxValue, bodyEndBit)];
            for (int i = 0; i < lines.Length; i++)
            {
                lines[i] = new(
                    reader.ReadPackedDouble(),
                    ReadPackedPoint2d(reader),
                    ReadPackedPoint2d(reader),
                    ReadPackedDoubles(reader, CheckCount(
                        reader, reader.ReadPackedShort(), "HATCH pattern dash", 2, ushort.MaxValue, bodyEndBit)));
            }

            return lines;
        }
    }

    /// <summary>Appends the sampled points of an edge, leaving out one that repeats the previous point.</summary>
    private static void AppendHatchEdge(List<DwgPoint2D> pts, DwgHatchEdge edge)
    {
        switch (edge)
        {
            case DwgHatchLineEdge line:
                AddEdgePoint(pts, line.Start);
                AddEdgePoint(pts, line.End);
                break;
            case DwgHatchArcEdge arc:
                AppendHatchCircularArc(
                    pts, arc.Center.X, arc.Center.Y, arc.Radius, arc.StartAngleRadians, arc.EndAngleRadians, arc.IsCounterClockwise);
                break;
            case DwgHatchEllipseEdge ellipse:
                AppendHatchEllipticArc(
                    pts, ellipse.Center.X, ellipse.Center.Y, ellipse.MajorAxisEndPoint.X, ellipse.MajorAxisEndPoint.Y,
                    ellipse.AxisRatio, ellipse.StartAngleRadians, ellipse.EndAngleRadians, ellipse.IsCounterClockwise);
                break;
            case DwgHatchSplineEdge spline:
                var controls = new (double X, double Y, double Z, double W)[spline.ControlPoints.Count];
                for (int i = 0; i < controls.Length; i++)
                {
                    controls[i] = (spline.ControlPoints[i].X, spline.ControlPoints[i].Y, 0, spline.Weights?[i] ?? 1.0);
                }

                foreach (var point in SplineEvaluator.Evaluate(spline.Degree, spline.Knots, controls, closed: false))
                {
                    AddEdgePoint(pts, new DwgPoint2D(point.X, point.Y));
                }

                break;
        }
    }

    private static void AppendHatchPolyline(List<DwgPoint2D> pts, DwgHatchVertex[] vertices, bool isClosed)
    {
        int segments = isClosed ? vertices.Length : Math.Max(0, vertices.Length - 1);
        for (int i = 0; i < segments; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Length];
            AddEdgePoint(pts, new DwgPoint2D(a.X, a.Y));
            if (Math.Abs(a.Bulge) >= BulgeArc.MinimumSampledBulge)
            {
                foreach (var point in BulgeArc.SampleInterior(new(a.X, a.Y), new(b.X, b.Y), a.Bulge))
                {
                    AddEdgePoint(pts, point);
                }
            }
        }

        if (!isClosed && vertices.Length > 0)
        {
            AddEdgePoint(pts, new DwgPoint2D(vertices[^1].X, vertices[^1].Y));
        }
    }

    private static void AddEdgePoint(List<DwgPoint2D> pts, DwgPoint2D pt)
    {
        if (pts.Count == 0 || Math.Abs(pts[^1].X - pt.X) > 1e-9 || Math.Abs(pts[^1].Y - pt.Y) > 1e-9)
        {
            pts.Add(pt);
        }
    }

    private static void AppendHatchCircularArc(
        List<DwgPoint2D> pts,
        double cx,
        double cy,
        double radius,
        double start,
        double end,
        bool ccw)
    {
        var (a0, span) = NormalizeHatchArc(start, end, ccw);
        int steps = Math.Clamp((int)Math.Ceiling(span / (Math.PI / 18)), 4, 128);
        for (int i = 0; i <= steps; i++)
        {
            double a = ccw ? a0 + span * i / steps : a0 - span * i / steps;
            AddEdgePoint(pts, new DwgPoint2D(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
        }
    }

    private static void AppendHatchEllipticArc(
        List<DwgPoint2D> pts,
        double cx,
        double cy,
        double mx,
        double my,
        double ratio,
        double start,
        double end,
        bool ccw)
    {
        double nx = -my * ratio, ny = mx * ratio;
        var (a0, span) = NormalizeHatchArc(start, end, ccw);
        int steps = Math.Clamp((int)Math.Ceiling(span / (Math.PI / 18)), 6, 128);
        for (int i = 0; i <= steps; i++)
        {
            double t = a0 + (ccw ? span : -span) * i / steps;
            double c = Math.Cos(t), s = Math.Sin(t);
            AddEdgePoint(pts, new DwgPoint2D(cx + mx * c + nx * s, cy + my * c + ny * s));
        }
    }

    private static (double Start, double Span) NormalizeHatchArc(double start, double end, bool ccw)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end))
        {
            throw new DwgException("HATCH arc angles must be finite.");
        }

        // The angles of a clockwise circular or elliptical edge are stored mirrored.
        start = (ccw ? start : -start) % Math.Tau;
        end = (ccw ? end : -end) % Math.Tau;
        double span = (ccw ? end - start : start - end) % Math.Tau;
        return (start, span <= 0 ? span + Math.Tau : span);
    }

    /// <summary>Reads the boundary object references of all paths, in path order.</summary>
    private static void ReadHatchHandles(HandleStreamReader handles, DwgHatchData hatch)
    {
        foreach (var loop in hatch.Loops)
        {
            var references = handles.ReadMany(loop.BoundaryHandleCount);

            // An invalid reference has no target and would pass for a stored null, so its path gets no list.
            if (!Array.Exists(references, reference => reference.IsInvalid))
            {
                loop.BoundaryHandles = Array.ConvertAll(references, reference => reference.Target);
            }
        }
    }

    /// <summary>Reports a hatch that declares boundary object references which could not be read.</summary>
    private static void ReportMissingBoundaryHandles(DwgHatchData? hatch, Action<string>? report)
    {
        if (hatch is not null && hatch.Loops.Any(loop => loop.BoundaryHandles is null && loop.BoundaryHandleCount > 0))
        {
            report?.Invoke("HATCH boundary object references were not read completely.");
        }
    }
}
