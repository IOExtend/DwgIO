using DwgIO.Scene;
using IOScene;
using IOViewer.Exporters;

namespace DwgIO.Export;

/// <summary>
/// Exports a drawing as a standalone interactive HTML viewer powered by
/// <see href="https://github.com/IOExtend/IOViewer">IOViewer</see>, with integrated 2D CAD mode,
/// sheets, native vector lines and text annotations.
/// </summary>
public static class DwgViewerExport
{
    /// <summary>Converts the drawing and writes it to a standalone interactive HTML viewer file.</summary>
    public static DwgSceneResult SaveViewer(
        DwgDocument document,
        string htmlPath,
        DwgSceneOptions? options = null,
        DwgViewerOptions? viewerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrEmpty(htmlPath);
        viewerOptions ??= new DwgViewerOptions();
        var sceneOptions = ViewerOptionsFor(htmlPath, options, viewerOptions);
        var result = DwgSceneReader.Read(document, sceneOptions);

        var htmlOptions = BuildHtmlOptions(result, viewerOptions);
        Scene.DwgViewerExport.WriteViewer(result, htmlPath, htmlOptions);
        return result;
    }

    /// <summary>Writes an IOViewer HTML file from an existing <see cref="SceneDocument"/>.</summary>
    public static void WriteViewer(SceneDocument scene, string htmlPath, HtmlViewerOptions? viewerOptions = null) =>
        Scene.DwgViewerExport.WriteViewer(scene, htmlPath, viewerOptions);

    internal static void ExportToStream(DwgDocument document, Stream stream, DwgViewerOptions? viewerOptions = null, string lengthUnit = "m")
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(stream);
        viewerOptions ??= new DwgViewerOptions();
        var sceneOptions = new DwgSceneOptions
        {
            LengthUnit = lengthUnit,
            ModelKey = string.IsNullOrWhiteSpace(document.Path) ? "drawing.dwg" : Path.GetFileName(document.Path),
            IncludePaperSpace = viewerOptions.IncludePaperSpace,
            HideInvisibleEntities = true,
            HideInvisibleLayers = true,
        };
        var result = DwgSceneReader.Read(document, sceneOptions);
        var htmlOptions = BuildHtmlOptions(result, viewerOptions);
        Scene.DwgViewerExport.WriteViewer(result, stream, htmlOptions);
    }

    private static HtmlViewerOptions BuildHtmlOptions(DwgSceneResult result, DwgViewerOptions viewerOptions)
    {
        var baseOpts = viewerOptions.Scene3DOptions;
        string title = !string.IsNullOrWhiteSpace(viewerOptions.Title)
            ? viewerOptions.Title!
            : !string.IsNullOrEmpty(baseOpts?.Title)
                ? baseOpts!.Title
                : result.Document.Title;

        bool hasSheets = result.Sheets.Count > 0;
        bool is2D = viewerOptions.Mode switch
        {
            DwgViewerMode.Cad2D => true,
            DwgViewerMode.Auto => (baseOpts?.Initial2DMode ?? false) || hasSheets || IsFlat2DScene(result.Document),
            _ => baseOpts?.Initial2DMode ?? false,
        };
        string? bg = baseOpts?.InitialBackground ?? ThemeBackground(viewerOptions, is2D);

        return new HtmlViewerOptions
        {
            Title = title,
            IncludeProperties = baseOpts?.IncludeProperties ?? true,
            IncludeViewpoints = baseOpts?.IncludeViewpoints ?? true,
            IncludeGrids = baseOpts?.IncludeGrids ?? true,
            IncludeTimeLiner = baseOpts?.IncludeTimeLiner ?? true,
            IncludeClashes = baseOpts?.IncludeClashes ?? true,
            InitialWireframe = baseOpts?.InitialWireframe ?? false,
            InitialWhiteMode = baseOpts?.InitialWhiteMode ?? false,
            Initial2DMode = is2D,
            InitialBackground = bg,
            MaxMeshVertices = baseOpts?.MaxMeshVertices ?? int.MaxValue,
        };
    }

    private static string? ThemeBackground(DwgViewerOptions options, bool is2D) => is2D
        ? options.Theme switch
        {
            DwgCadTheme.Light => "#ffffff",
            DwgCadTheme.Slate => "#212830",
            _ => "#14171c",
        }
        : options.Theme switch
        {
            DwgCadTheme.Light => "#ffffff",
            DwgCadTheme.Slate => "#212830",
            _ => null,
        };

    private static bool IsFlat2DScene(SceneDocument scene)
    {
        double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
        foreach (var geom in scene.Geometries)
        {
            foreach (var v in geom.Vertices)
            {
                if (v.Z < minZ) minZ = v.Z;
                if (v.Z > maxZ) maxZ = v.Z;
            }
        }

        return minZ > maxZ || (maxZ - minZ) <= 1e-3;
    }

    private static DwgSceneOptions ViewerOptionsFor(string path, DwgSceneOptions? options, DwgViewerOptions viewerOptions)
    {
        string key = options?.ModelKey is { Length: > 0 } k ? k : Path.GetFileName(path);
        return new DwgSceneOptions
        {
            LengthUnit = options?.LengthUnit ?? "m",
            UseDrawingUnits = options?.UseDrawingUnits ?? false,
            ExpandBlocks = options?.ExpandBlocks ?? true,
            ResolveXrefs = options?.ResolveXrefs ?? false,
            IncludePaperSpace = viewerOptions.IncludePaperSpace && (options?.IncludePaperSpace ?? true),
            HideInvisibleEntities = true,
            HideInvisibleLayers = true,
            ModelKey = key,
            ReadProgress = options?.ReadProgress,
        };
    }
}
