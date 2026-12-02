using IOViewer.Exporters;
using IOViewer.Model;
using DwgIO.Output;
using IOScene;

namespace DwgIO.Scene;

/// <summary>
/// Exports a drawing as a standalone interactive HTML viewer powered by
/// <see href="https://github.com/IOExtend/IOViewer">IOViewer</see>, supporting both 3D navigation and
/// integrated 2D CAD sheets, vector lines and text annotations in one self-contained HTML file.
/// </summary>
public static class DwgViewerExport
{
    /// <summary>Converts the drawing and writes it to a standalone interactive HTML viewer file.</summary>
    public static DwgSceneResult SaveViewer(
        DwgDocument document,
        string htmlPath,
        DwgSceneOptions? options = null,
        HtmlViewerOptions? viewerOptions = null)
    {
        var result = DwgSceneReader.Read(document, ViewerOptionsFor(document, htmlPath, options));
        WriteViewer(result, htmlPath, viewerOptions);
        return result;
    }

    /// <summary>Writes a full <see cref="DwgSceneResult"/> (including sheets and text annotations) to an IOViewer HTML file.</summary>
    public static void WriteViewer(DwgSceneResult result, string htmlPath, HtmlViewerOptions? viewerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrEmpty(htmlPath);

        var resolved = NormalizeOptions(result.Document, viewerOptions);
        if (viewerOptions is null && (result.Sheets.Count > 0 || IsFlatScene(result.Document)))
        {
            resolved.Initial2DMode = true;
        }

        var viewerDoc = ToViewerDocument(result, resolved);
        AtomicOutput.Write(htmlPath, stream => HtmlViewerExporter.Export(viewerDoc, stream, resolved));
    }

    /// <summary>Writes a scene to a standalone interactive HTML viewer file.</summary>
    public static void WriteViewer(SceneDocument scene, string htmlPath, HtmlViewerOptions? viewerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrEmpty(htmlPath);

        var resolved = NormalizeOptions(scene, viewerOptions);
        AtomicOutput.Write(htmlPath, stream => HtmlViewerExporter.Export(new ViewerDocument(scene), stream, resolved));
    }

    /// <summary>Writes a full <see cref="DwgSceneResult"/> (including sheets and text annotations) to a stream.</summary>
    public static void WriteViewer(DwgSceneResult result, Stream stream, HtmlViewerOptions? viewerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(stream);

        var resolved = NormalizeOptions(result.Document, viewerOptions);
        var viewerDoc = ToViewerDocument(result, resolved);
        HtmlViewerExporter.Export(viewerDoc, stream, resolved);
    }

    private static HtmlViewerOptions NormalizeOptions(SceneDocument scene, HtmlViewerOptions? viewerOptions)
    {
        if (viewerOptions is null)
        {
            return new HtmlViewerOptions { Title = scene.Title };
        }

        return new HtmlViewerOptions
        {
            Title = string.IsNullOrEmpty(viewerOptions.Title) ? scene.Title : viewerOptions.Title,
            IncludeProperties = viewerOptions.IncludeProperties,
            IncludeViewpoints = viewerOptions.IncludeViewpoints,
            IncludeGrids = viewerOptions.IncludeGrids,
            IncludeTimeLiner = viewerOptions.IncludeTimeLiner,
            IncludeClashes = viewerOptions.IncludeClashes,
            InitialWireframe = viewerOptions.InitialWireframe,
            InitialWhiteMode = viewerOptions.InitialWhiteMode,
            Initial2DMode = viewerOptions.Initial2DMode,
            InitialBackground = viewerOptions.InitialBackground,
            MaxMeshVertices = viewerOptions.MaxMeshVertices,
        };
    }

    private static ViewerDocument ToViewerDocument(DwgSceneResult result, HtmlViewerOptions options)
    {
        var viewer = new ViewerDocument(result.Document)
        {
            InitialSheetKey = result.InitialSheetKey,
        };

        foreach (var a in result.Annotations)
        {
            viewer.Annotations.Add(new ViewerAnnotation
            {
                Text = a.Text,
                Position = a.Position,
                Height = a.Height,
                RotationRadians = a.RotationRadians,
                Width = a.Width,
                Attachment = a.Attachment,
                Color = a.Color,
                ElementId = a.ElementId,
                SheetKey = a.SheetKey,
            });
        }

        string modelBackground = string.IsNullOrWhiteSpace(options.InitialBackground) ? "#14171c" : options.InitialBackground!;
        foreach (var s in result.Sheets)
        {
            viewer.Sheets.Add(new ViewerSheet
            {
                Key = s.Key,
                Name = s.Name,
                IsModelSpace = s.IsModelSpace,
                Is2D = s.IsModelSpace ? options.Initial2DMode : true,
                BackgroundColor = s.IsModelSpace ? modelBackground : "#ffffff",
                PaperBounds = s.PaperBounds,
                ElementIds = s.ElementIds,
            });
        }

        return viewer;
    }

    private static bool IsFlatScene(SceneDocument scene)
    {
        var bounds = scene.ComputeBounds();
        if (bounds.IsEmpty) return false;
        double dx = bounds.Max.X - bounds.Min.X;
        double dy = bounds.Max.Y - bounds.Min.Y;
        double dz = bounds.Max.Z - bounds.Min.Z;
        double xy = Math.Max(dx, dy);
        return xy > 0 && dz <= xy * 1e-4;
    }

    private static DwgSceneOptions ViewerOptionsFor(DwgDocument document, string path, DwgSceneOptions? options)
    {
        if (options?.ModelKey is { Length: > 0 })
        {
            return options;
        }

        return new DwgSceneOptions
        {
            LengthUnit = options?.LengthUnit ?? "m",
            UseDrawingUnits = options?.UseDrawingUnits ?? false,
            ExpandBlocks = options?.ExpandBlocks ?? true,
            ResolveXrefs = options?.ResolveXrefs ?? true,
            IncludePaperSpace = options?.IncludePaperSpace ?? true,
            ModelKey = Path.GetFileName(path),
            ReadProgress = options?.ReadProgress,
        };
    }
}
