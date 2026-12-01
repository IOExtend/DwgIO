using System.Globalization;
using System.Reflection;
using DwgIO.Model;
using IOScene;
using RgbaColor = IOScene.RgbaColor;
using Vector3d = IOScene.Vector3d;

namespace DwgIO.Scene;

/// <summary>Converts an AutoCAD drawing, or a <see cref="DwgDocument"/> read by DwgIO, into a <see cref="SceneDocument"/>.</summary>
/// <remarks>
/// The scene has one <see cref="SceneModel"/>: <c>Key</c> and <c>Name</c> are <see cref="DwgSceneOptions.ModelKey"/>,
/// else the file name; <c>SourceFormat</c> is <c>dwg</c>; <c>Application</c> is the producer from
/// <c>AcDb:AppInfo</c>; <c>CreatedAt</c> is the summary-info creation time in UTC. The drawing's entities become
/// flat scene elements with the handle as <see cref="SceneElement.SourceId"/>; LINE, CIRCLE, ARC and POINT become
/// line and point geometries, tessellated for the round kinds. Every coordinate is scaled to metres by
/// <see cref="DwgSceneOptions.LengthUnit"/>; the drawing itself names no unit, so the scene records the choice.
/// </remarks>
public static class DwgSceneReader
{
    private static readonly string Producer = "DwgIO.Scene "
        + typeof(DwgSceneReader).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    // A full circle tessellated into 64 segments (5.6 degrees); an arc gets one segment per 5 degrees, at least 8.
    private const int CircleSegments = 64;
    private const double ArcRadiansPerSegment = 5.0 * Math.PI / 180.0;
    private const int MinArcSegments = 8;

    /// <summary>Reads the drawing at <paramref name="path"/> with <see cref="DwgDocument.Open(string, DwgReaderOptions?)"/> and converts it.</summary>
    /// <param name="path">The drawing file.</param>
    /// <param name="options">Conversion options; null uses the defaults.</param>
    /// <returns>The scene with a report of the conversion.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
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
        return Convert(DwgDocument.Open(path, readerOptions), key, path, resolved);
    }

    /// <summary>Reads a drawing from <paramref name="stream"/> without closing it and converts it.</summary>
    /// <param name="stream">Readable stream positioned at the start of the DWG bytes.</param>
    /// <param name="documentName">Optional fallback document name when <see cref="DwgSceneOptions.ModelKey"/> is not set.</param>
    /// <param name="options">Conversion options with <see cref="DwgSceneOptions.ModelKey"/> (or non-empty <paramref name="documentName"/>).</param>
    /// <returns>The scene with a report of the conversion.</returns>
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

    /// <summary>
    /// Converts <paramref name="document"/>, which has no file name, so <see cref="DwgSceneOptions.ModelKey"/> is
    /// required. Give a document opened with the default <see cref="DwgReaderOptions"/>; a document read with
    /// <see cref="DwgReaderOptions.ReadEntities"/> off has no entities, and the scene holds the drawing without geometry.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="options">Conversion options with <see cref="DwgSceneOptions.ModelKey"/>.</param>
    /// <returns>The scene with a report of the conversion.</returns>
    /// <exception cref="ArgumentException"><see cref="DwgSceneOptions.ModelKey"/> is null or empty.</exception>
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

    private static DwgSceneResult Convert(DwgDocument document, string key, string? path, DwgSceneOptions options)
    {
        string effectiveUnit = options.LengthUnit;
        bool unitAssumed = true;
        if (options.UseDrawingUnits &&
            document.HeaderVariables is { } header &&
            header.TryGetSceneUnit(out string headerUnit))
        {
            effectiveUnit = headerUnit;
            unitAssumed = false;
        }

        double metresPerUnit = MetresPerUnit(effectiveUnit);
        var scene = new SceneDocument { Title = key };
        var diagnostics = new List<SceneDiagnostic>();

        scene.Models.Add(new SceneModel
        {
            Id = 1,
            Key = key,
            Name = key,
            Path = path,
            SourceFormat = "dwg",
            Producer = Producer,
            SourceLengthUnit = effectiveUnit,
            Application = document.AppInfo is { Name.Length: > 0 } appInfo ? appInfo.Name : null,
            CreatedAt = document.SummaryInfo?.CreatedUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        });

        foreach (string message in document.Diagnostics)
        {
            // Findings from the read: the scene is usable but something in the drawing was skipped.
            diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "document", $"{key}: {message}"));
        }

        int elementCount = 0;
        int elementsWithGeometry = 0;
        var withoutGeometry = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int nonFinite = 0;
        int geometryId = 0;

        foreach (var entity in document.Entities)
        {
            elementCount++;
            var element = new SceneElement
            {
                Id = elementCount,
                ModelId = 1,
                SourceId = entity.Handle.ToString("X", CultureInfo.InvariantCulture),
                Name = $"{entity.TypeName} {entity.Handle:X}",
                Category = entity.TypeName,
                TypeName = entity.TypeName,
            };
            scene.Elements.Add(element);

            if (entity.Geometry is { } coordinates && !coordinates.All(double.IsFinite))
            {
                nonFinite++;
                continue;
            }

            (SceneTopology topology, Vector3d[] vertices, IReadOnlyList<int> indices)? built = entity.Kind switch
            {
                DwgEntityKind.Line when entity.Geometry is { Length: 6 } g =>
                    (SceneTopology.Lines, LineVertices(g, metresPerUnit), Array.Empty<int>()),
                DwgEntityKind.Circle when entity.Geometry is { Length: 4 } g =>
                    BuildCircle(g, metresPerUnit),
                DwgEntityKind.Arc when entity.Geometry is { Length: 6 } g =>
                    BuildArc(g, metresPerUnit),
                DwgEntityKind.Point when entity.Geometry is { Length: 3 } g =>
                    (SceneTopology.Points, PointVertices(g, metresPerUnit), Array.Empty<int>()),
                DwgEntityKind.Polyline when entity.Geometry is { Length: >= 5 } g =>
                    BuildPolyline(g, metresPerUnit),
                DwgEntityKind.Ellipse when entity.Geometry is { Length: 9 } g =>
                    BuildEllipse(g, metresPerUnit),
                DwgEntityKind.Solid when entity.Geometry is { Length: 12 } g =>
                    BuildQuad(g, metresPerUnit, bowtieOrder: true),
                DwgEntityKind.Face3d when entity.Geometry is { Length: 12 } g =>
                    BuildQuad(g, metresPerUnit, bowtieOrder: false),
                _ => null,
            };
            if (built is null)
            {
                if (entity.Kind == DwgEntityKind.Unknown || entity.Geometry is null)
                {
                    withoutGeometry[entity.TypeName] = withoutGeometry.TryGetValue(entity.TypeName, out int n) ? n + 1 : 1;
                }

                continue;
            }

            if (!built.Value.vertices.All(IsFinite))
            {
                // The IOScene contract forbids non-finite coordinates; the core JSON export writes them as null,
                // the scene drops the geometry and reports it.
                nonFinite++;
                continue;
            }

            elementsWithGeometry++;
            geometryId++;
            var geometry = new SceneGeometry
            {
                Id = geometryId,
                Topology = built.Value.topology,
                Vertices = built.Value.vertices,
                Indices = built.Value.indices,
            };
            scene.Geometries.Add(geometry);
            scene.Instances.Add(new SceneInstance
            {
                ElementId = element.Id,
                GeometryId = geometry.Id,
                Color = ColourOf(entity),
            });
        }

        if (withoutGeometry.Count > 0)
        {
            string kinds = string.Join(", ", withoutGeometry.Select(kvp => $"{kvp.Key} {kvp.Value}"));
            diagnostics.Add(new SceneDiagnostic(SceneSeverity.Info, "entities-without-geometry",
                $"{withoutGeometry.Values.Sum()} entities have no geometry the scene places yet ({kinds})."));
        }

        if (nonFinite > 0)
        {
            diagnostics.Add(new SceneDiagnostic(SceneSeverity.Warning, "non-finite-geometry",
                $"{nonFinite} entities had non-finite coordinates and are placed without geometry."));
        }

        return new DwgSceneResult
        {
            Document = scene,
            Diagnostics = diagnostics,
            ElementCount = elementCount,
            ElementsWithGeometry = elementsWithGeometry,
            EntitiesWithoutGeometry = withoutGeometry.Values.Sum(),
            LengthUnit = effectiveUnit,
            MetresPerUnit = metresPerUnit,
            UnitAssumed = unitAssumed,
        };
    }

    /// <summary>Tells whether <see cref="DwgSceneOptions.LengthUnit"/> accepts <paramref name="unit"/>.</summary>
    public static bool IsSupportedUnit(string unit) => unit is "mm" or "cm" or "m" or "ft" or "in";

    private static double MetresPerUnit(string unit) => unit switch
    {
        "mm" => 0.001,
        "cm" => 0.01,
        "m" => 1.0,
        "ft" => 0.3048,
        "in" => 0.0254,
        _ => throw new ArgumentException($"DwgSceneOptions.LengthUnit '{unit}' is not supported; use mm, cm, m, ft or in.", nameof(unit)),
    };

    private static RgbaColor? ColourOf(DwgEntity entity)
    {
        if (entity.TrueColorRgb is { } rgb)
        {
            return new RgbaColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        if (entity.ColorIndex is <= 0 or >= 256)
        {
            // BYBLOCK (0) and BYLAYER (256) have no colour of their own; the scene leaves the choice to the
            // consumer until layers and blocks are decoded.
            return null;
        }

        (byte r, byte g, byte b) = DwgAciPalette.RgbOf(entity.ColorIndex);
        return new RgbaColor(r, g, b);
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildCircle(double[] g, double scale)
    {
        var vertices = CircleVertices(g, scale);
        return (SceneTopology.Lines, vertices, SharedIndices(CircleSegments, closed: true));
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildArc(double[] g, double scale)
    {
        var vertices = ArcVertices(g, scale);
        return (SceneTopology.Lines, vertices, SharedIndices(vertices.Length, closed: false));
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildPolyline(double[] g, double scale)
    {
        int count = (g.Length - 2) / 3;
        if (count < 2)
        {
            return null;
        }

        bool closed = g[0] != 0.0;
        double z = g[1] * scale;
        var vertices = new List<Vector3d>(count);
        var indices = new List<int>(count * 2);

        int segments = closed ? count : count - 1;
        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % count;
            double x1 = g[2 + i * 3] * scale;
            double y1 = g[2 + i * 3 + 1] * scale;
            double bulge = g[2 + i * 3 + 2];
            double x2 = g[2 + next * 3] * scale;
            double y2 = g[2 + next * 3 + 1] * scale;

            if (Math.Abs(bulge) < 1e-12)
            {
                int a = vertices.Count;
                vertices.Add(new Vector3d(x1, y1, z));
                vertices.Add(new Vector3d(x2, y2, z));
                indices.Add(a);
                indices.Add(a + 1);
            }
            else
            {
                AppendBulgeSegments(vertices, indices, x1, y1, x2, y2, z, bulge);
            }
        }

        return vertices.Count >= 2 ? (SceneTopology.Lines, vertices.ToArray(), indices) : null;
    }

    private static void AppendBulgeSegments(
        List<Vector3d> vertices,
        List<int> indices,
        double x1,
        double y1,
        double x2,
        double y2,
        double z,
        double bulge)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double chord = double.Hypot(dx, dy);
        if (chord <= 1e-15)
        {
            return;
        }

        double theta = 4.0 * Math.Atan(bulge);
        double radius = chord * (1.0 + bulge * bulge) / (4.0 * Math.Abs(bulge));
        double h = chord * (1.0 - bulge * bulge) / (4.0 * bulge);
        double cx = (x1 + x2) * 0.5 - h * (dy / chord);
        double cy = (y1 + y2) * 0.5 + h * (dx / chord);
        double start = Math.Atan2(y1 - cy, x1 - cx);

        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(theta) / ArcRadiansPerSegment), MinArcSegments, CircleSegments * 4);
        int first = vertices.Count;
        vertices.Add(new Vector3d(x1, y1, z));
        for (int s = 1; s < steps; s++)
        {
            double angle = start + theta * s / steps;
            vertices.Add(new Vector3d(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle), z));
        }

        vertices.Add(new Vector3d(x2, y2, z));
        for (int s = 0; s < steps; s++)
        {
            indices.Add(first + s);
            indices.Add(first + s + 1);
        }
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>)? BuildEllipse(double[] g, double scale)
    {
        double cx = g[0] * scale, cy = g[1] * scale, cz = g[2] * scale;
        double mx = g[3] * scale, my = g[4] * scale, mz = g[5] * scale;
        double ratio = g[6];
        if (!double.IsFinite(ratio) || ratio <= 0)
        {
            return null;
        }

        double nx = -my * ratio, ny = mx * ratio, nz = mz * ratio;
        var (start, span) = ArcAngles.Normalize(g[7], g[8]);
        bool closed = span >= Math.Tau - 1e-9;
        int steps = closed ? CircleSegments : Math.Clamp((int)Math.Ceiling(span / ArcRadiansPerSegment), MinArcSegments, CircleSegments * 4);
        var vertices = new Vector3d[closed ? steps : steps + 1];
        for (int i = 0; i < vertices.Length; i++)
        {
            double angle = start + span * i / steps;
            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            vertices[i] = new Vector3d(cx + mx * cos + nx * sin, cy + my * cos + ny * sin, cz + mz * cos + nz * sin);
        }

        return (SceneTopology.Lines, vertices, SharedIndices(vertices.Length, closed));
    }

    private static (SceneTopology, Vector3d[], IReadOnlyList<int>) BuildQuad(double[] g, double scale, bool bowtieOrder)
    {
        var p0 = new Vector3d(g[0] * scale, g[1] * scale, g[2] * scale);
        var p1 = new Vector3d(g[3] * scale, g[4] * scale, g[5] * scale);
        var p2 = new Vector3d(g[6] * scale, g[7] * scale, g[8] * scale);
        var p3 = new Vector3d(g[9] * scale, g[10] * scale, g[11] * scale);
        // SOLID/TRACE store corners in bowtie order (0, 1, 2, 3 -> quad perimeter 0-1-3-2).
        Vector3d[] vertices = bowtieOrder ? [p0, p1, p3, p2] : [p0, p1, p2, p3];
        int[] indices = [0, 1, 2, 0, 2, 3];
        return (SceneTopology.Triangles, vertices, indices);
    }

    private static Vector3d[] LineVertices(double[] g, double scale) =>
    [
        new(g[0] * scale, g[1] * scale, g[2] * scale),
        new(g[3] * scale, g[4] * scale, g[5] * scale),
    ];

    private static Vector3d[] CircleVertices(double[] g, double scale)
    {
        double cx = g[0] * scale, cy = g[1] * scale, cz = g[2] * scale;
        double radius = g[3] * scale;
        var vertices = new Vector3d[CircleSegments];
        for (int i = 0; i < CircleSegments; i++)
        {
            double angle = 2.0 * Math.PI * i / CircleSegments;
            vertices[i] = new Vector3d(cx + radius * Math.Cos(angle), cy + radius * Math.Sin(angle), cz);
        }

        return vertices;
    }

    private static Vector3d[] ArcVertices(double[] g, double scale)
    {
        double cx = g[0] * scale, cy = g[1] * scale, cz = g[2] * scale;
        double radius = g[3] * scale;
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

    private static Vector3d[] PointVertices(double[] g, double scale) => [new(g[0] * scale, g[1] * scale, g[2] * scale)];

    /// <summary>Line indices of a tessellated circle (closed ring) or arc (open chain), sharing the joints.</summary>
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
}
