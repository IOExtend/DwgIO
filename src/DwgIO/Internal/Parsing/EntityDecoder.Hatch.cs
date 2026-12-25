using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// HATCH bodies.
internal static partial class EntityDecoder
{
    private static (DwgEntityKind, double[]?, string?) DecodeHatch(
        BitReaderMsb reader,
        RecordStringStream strings,
        int year,
        out DwgHatchData hatch)
    {
        bool isGradient = false;
        DwgHatchGradient? gradient = null;
        if (year >= 2004)
        {
            isGradient = reader.ReadPackedInt() != 0;
            _ = reader.ReadPackedInt(); // reserved
            double gradientAngle = reader.ReadPackedDouble();
            double gradientShift = reader.ReadPackedDouble();
            bool singleColor = reader.ReadPackedInt() != 0;
            double tint = reader.ReadPackedDouble();
            uint numColors = reader.ReadPackedInt();
            if (isGradient && numColors > 1000)
            {
                throw new DwgException($"HATCH gradient color count ({numColors}) exceeds safety cap.");
            }

            List<DwgHatchGradientStop>? stops = isGradient ? [] : null;
            for (uint c = 0; c < numColors && c <= 1000; c++)
            {
                double position = reader.ReadPackedDouble();
                // ODA 20.4.75: the gradient stop uses a CMC-style colour,
                // not the common entity ENC flags. RGB and the colour byte
                // are present even when the index is zero.
                ushort index = (ushort)reader.ReadPackedShort();
                uint rgb = reader.ReadPackedInt();
                byte colorByte = reader.ReadRawByte();
                stops?.Add(new(position, index, rgb, colorByte));
            }

            string gradientName = strings.Read(reader, "HATCH.gradientName", year);
            if (isGradient)
            {
                gradient = new DwgHatchGradient
                {
                    Name = gradientName,
                    AngleRadians = gradientAngle,
                    Shift = gradientShift,
                    IsSingleColor = singleColor,
                    Tint = tint,
                    Stops = stops!,
                };
            }
        }

        double elevation = reader.ReadPackedDouble();
        var extrusion = ReadPackedPoint3d(reader);
        string patternName = strings.Read(reader, "HATCH.name", year);
        bool isSolidFill = reader.ReadBit();
        bool isAssociative = reader.ReadBit();
        uint numPaths = reader.ReadPackedInt();
        if (numPaths > 10_000)
        {
            throw new DwgException($"HATCH path count ({numPaths}) exceeds safety cap.");
        }

        var loops = new List<DwgHatchLoop>((int)numPaths);
        for (uint p = 0; p < numPaths; p++)
        {
            uint pathFlag = reader.ReadPackedInt();
            var pts = new List<DwgPoint2D>();
            bool isClosed = true;

            if ((pathFlag & 2) == 0)
            {
                uint numEdges = reader.ReadPackedInt();
                if (numEdges > 100_000)
                {
                    throw new DwgException($"HATCH boundary edge count ({numEdges}) exceeds safety cap.");
                }

                for (uint e = 0; e < numEdges; e++)
                {
                    byte curveType = reader.ReadRawByte();
                    switch (curveType)
                    {
                        case 1: // LINE
                            AddEdgePoint(pts, new DwgPoint2D(reader.ReadRawDouble(), reader.ReadRawDouble()));
                            AddEdgePoint(pts, new DwgPoint2D(reader.ReadRawDouble(), reader.ReadRawDouble()));
                            break;
                        case 2: // CIRCULAR ARC
                        {
                            double cx = reader.ReadRawDouble();
                            double cy = reader.ReadRawDouble();
                            double r = reader.ReadPackedDouble();
                            double start = reader.ReadPackedDouble();
                            double end = reader.ReadPackedDouble();
                            bool ccw = reader.ReadBit();
                            AppendHatchCircularArc(pts, cx, cy, r, start, end, ccw);
                            break;
                        }
                        case 3: // ELLIPTICAL ARC
                        {
                            double cx = reader.ReadRawDouble();
                            double cy = reader.ReadRawDouble();
                            double mx = reader.ReadRawDouble();
                            double my = reader.ReadRawDouble();
                            double ratio = reader.ReadPackedDouble();
                            double start = reader.ReadPackedDouble();
                            double end = reader.ReadPackedDouble();
                            bool ccw = reader.ReadBit();
                            AppendHatchEllipticArc(pts, cx, cy, mx, my, ratio, start, end, ccw);
                            break;
                        }
                        case 4: // SPLINE
                        {
                            int degree = (int)reader.ReadPackedInt();
                            bool isRational = reader.ReadBit();
                            _ = reader.ReadBit(); // periodic
                            uint numKnots = reader.ReadPackedInt();
                            uint numCtrl = reader.ReadPackedInt();
                            if (numKnots > MaxPolylineVertices || numCtrl > MaxPolylineVertices)
                            {
                                throw new DwgException($"HATCH spline count ({numCtrl}) exceeds safety cap.");
                            }

                            var knots = new double[numKnots];
                            for (uint k = 0; k < numKnots; k++)
                            {
                                knots[k] = reader.ReadPackedDouble();
                            }

                            var ctrls = new (double X, double Y, double Z, double W)[numCtrl];
                            for (uint c = 0; c < numCtrl; c++)
                            {
                                double x = reader.ReadRawDouble();
                                double y = reader.ReadRawDouble();
                                double w = isRational ? reader.ReadPackedDouble() : 1.0;
                                ctrls[c] = (x, y, 0, w);
                            }

                            if (year >= 2010)
                            {
                                uint numFit = reader.ReadPackedInt();
                                for (uint f = 0; f < numFit && f < MaxPolylineVertices; f++)
                                {
                                    _ = reader.ReadRawDouble();
                                    _ = reader.ReadRawDouble();
                                }

                                if (numFit > 0)
                                {
                                    for (int t = 0; t < 4; t++)
                                    {
                                        _ = reader.ReadRawDouble();
                                    }
                                }
                            }

                            foreach (var sp in SplineEvaluator.Evaluate(degree, knots, ctrls, closed: false))
                            {
                                AddEdgePoint(pts, new DwgPoint2D(sp.X, sp.Y));
                            }

                            break;
                        }
                    }
                }
            }
            else
            {
                bool hasBulges = reader.ReadBit();
                isClosed = reader.ReadBit();
                uint numVerts = reader.ReadPackedInt();
                if (numVerts > MaxPolylineVertices)
                {
                    throw new DwgException($"HATCH polyline vertex count ({numVerts}) exceeds safety cap.");
                }

                var raw = new (double X, double Y, double Bulge)[numVerts];
                for (uint v = 0; v < numVerts; v++)
                {
                    double x = reader.ReadRawDouble();
                    double y = reader.ReadRawDouble();
                    double b = hasBulges ? reader.ReadPackedDouble() : 0.0;
                    raw[v] = (x, y, b);
                }

                int segs = isClosed ? (int)numVerts : Math.Max(0, (int)numVerts - 1);
                for (int i = 0; i < segs; i++)
                {
                    var a = raw[i];
                    var b = raw[(i + 1) % (int)numVerts];
                    AddEdgePoint(pts, new DwgPoint2D(a.X, a.Y));
                    if (Math.Abs(a.Bulge) >= BulgeArc.MinimumSampledBulge)
                    {
                        foreach (var point in BulgeArc.SampleInterior(new(a.X, a.Y), new(b.X, b.Y), a.Bulge))
                        {
                            AddEdgePoint(pts, point);
                        }
                    }
                }

                if (!isClosed && raw.Length > 0)
                {
                    AddEdgePoint(pts, new DwgPoint2D(raw[^1].X, raw[^1].Y));
                }
            }

            _ = reader.ReadPackedInt(); // num_boundary_handles (in handle stream)
            if (pts.Count >= 2)
            {
                loops.Add(new DwgHatchLoop { Flags = pathFlag, IsClosed = isClosed, Points = pts });
            }
        }

        int style = (int)reader.ReadPackedShort();
        _ = reader.ReadPackedShort(); // pattern_type
        double angle = 0;
        double scaleSpacing = 1.0;
        if (!isSolidFill)
        {
            angle = reader.ReadPackedDouble();
            scaleSpacing = reader.ReadPackedDouble();
        }

        hatch = new DwgHatchData
        {
            PatternName = string.IsNullOrEmpty(patternName) && isSolidFill ? "SOLID" : patternName,
            IsSolidFill = isSolidFill,
            IsGradient = isGradient,
            Gradient = gradient,
            IsAssociative = isAssociative,
            Style = style,
            Elevation = elevation,
            Extrusion = extrusion,
            AngleRadians = angle,
            ScaleSpacing = scaleSpacing,
            Loops = loops,
        };
        return (DwgEntityKind.Hatch, null, null);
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
        var (a0, span) = NormalizeHatchArc(ccw ? start : -start, ccw ? end : -end, ccw);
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

        start %= Math.Tau;
        end %= Math.Tau;
        double span = (ccw ? end - start : start - end) % Math.Tau;
        return (start, span <= 0 ? span + Math.Tau : span);
    }

    /// <summary>Boundary object references of all paths; not decoded yet (#28).</summary>
    private static void ReadHatchHandles(HandleStreamReader handles, DwgHatchData hatch)
    {
    }
}
