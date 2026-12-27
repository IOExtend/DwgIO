using System.Text.Json;
using DwgIO.Export;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class DwgViewerExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dwgio-tests-" + Guid.NewGuid().ToString("N"));

    public DwgViewerExportTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static DwgDocument CreateDocument(params DwgEntity[] entities) =>
        new(
            "synthetic.dwg",
            new DwgFileHeader
            {
                Version = new DwgVersionInfo
                {
                    Magic = "AC1024",
                    Release = "R2010",
                    Family = DwgContainerFamily.R2004Family,
                    Year = 2010,
                },
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            entities);

    private static DwgDocument SampleDrawing() => CreateDocument(
        new DwgEntity
        {
            Handle = 0x2A,
            TypeCode = 0x13,
            TypeName = "LINE",
            Kind = DwgEntityKind.Line,
            Geometry = [0.0, 0.0, 0.0, 10.0, 0.0, 0.0],
            ColorIndex = 1,
        },
        new DwgEntity
        {
            Handle = 0x2B,
            TypeCode = 0x12,
            TypeName = "CIRCLE",
            Kind = DwgEntityKind.Circle,
            Geometry = [5.0, 0.0, 0.0, 5.0],
            ColorIndex = 40,
        },
        new DwgEntity
        {
            Handle = 0x2C,
            TypeCode = 0x1B,
            TypeName = "POINT",
            Kind = DwgEntityKind.Point,
            Geometry = [2.0, 3.0, 0.0],
        });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SaveViewer_OmitsInvisibleEntitiesAndContentsOfInvisibleInserts(bool structured, bool cadViewer)
    {
        const ulong model = 0x10, block = 0x20, hiddenInsert = 0x31;
        DwgEntity Line(ulong id, ulong owner, double x, bool hidden = false) => new()
        {
            Handle = id, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            OwnerHandle = owner, IsModelSpace = owner == model, IsInvisible = hidden,
            Geometry = [x, 0, 0, x + 10, 0, 0],
        };
        DwgEntity Insert(ulong id, double x, bool hidden) => new()
        {
            Handle = id, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block, IsModelSpace = true, IsInvisible = hidden,
            Geometry = [x, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
        };
        DwgEntity[] modelEntities = [Line(1, model, 0), Line(2, model, 1000, hidden: true),
            Insert(hiddenInsert, 2000, hidden: true), new DwgEntity
            {
                Handle = 3, TypeCode = 0x02, TypeName = "ATTRIB", Kind = DwgEntityKind.Attrib,
                OwnerHandle = hiddenInsert, IsModelSpace = false,
                Geometry = [2000, 0, 0, 2, 0], Text = "HIDDEN_ATTRIBUTE",
            }];
        var doc = structured
            ? new DwgDocument("blocks.dwg", SampleDrawing().FileHeader, [.. modelEntities, Insert(0x32, 20, hidden: false), Line(4, block, 0)],
                blocks: [new DwgBlockInfo { Handle = model, Name = "*Model_Space" }, new DwgBlockInfo { Handle = block, Name = "Symbol" }])
            : CreateDocument(modelEntities);

        var options = new Scene.DwgSceneOptions { ModelKey = "my-key" };
        string htmlPath = Path.Combine(_directory, "visibility.html");
        var visible = cadViewer
            ? DwgViewerExport.SaveViewer(doc, htmlPath, options, new DwgViewerOptions { Mode = DwgViewerMode.Cad2D })
            : Scene.DwgViewerExport.SaveViewer(doc, htmlPath, options);
        Assert.Equal("my-key", Assert.Single(visible.Document.Models).Key);
        Assert.False(options.HideInvisibleEntities);
        Assert.Empty(visible.Annotations);
        Assert.Equal(structured ? 2 : 1, visible.Document.Instances.Count);
        Assert.All(visible.Document.Geometries.SelectMany(g => g.Vertices), v => Assert.InRange(v.X, 0, 30));

        string html = File.ReadAllText(htmlPath);
        int metaStart = html.IndexOf('>', html.IndexOf("id=\"ioviewer-meta\"", StringComparison.Ordinal)) + 1;
        int metaEnd = html.IndexOf("</script>", metaStart, StringComparison.Ordinal);
        using var payload = JsonDocument.Parse(html[metaStart..metaEnd]);
        Assert.Equal(structured ? 2 : 1, payload.RootElement.GetProperty("lines").GetProperty("count").GetInt32());

        var data = Scene.DwgSceneReader.Read(doc, options);
        Assert.Contains(data.Document.Elements, e => e.SourceId == "2");
        Assert.Single(data.Annotations);
        Assert.Equal(structured ? 4 : 2, data.Document.Instances.Count);
    }

    [Fact]
    public void ViewerMode_KeepsExistingNumericValues()
    {
        Assert.Equal(0, (int)DwgViewerMode.Cad2D);
        Assert.Equal(1, (int)DwgViewerMode.Scene3D);
    }

    [Theory]
    [InlineData(DwgViewerMode.Cad2D)]
    [InlineData(DwgViewerMode.Scene3D)]
    public void ExportToStream_RoundTripsXmlInvalidScalarsInHtmlJsonPayload(DwgViewerMode mode)
    {
        const string scalars = "A\u0002B\u001EC\u001FD\u0000E\uFFFEF\uFFFFG\t\n\U0001F680";
        var drawing = CreateDocument(new DwgEntity
        {
            Handle = 0x2A, TypeCode = 0x01, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 2, 0], Text = scalars + "\uD800X\uDC00",
        });
        using var stream = new MemoryStream();
        DwgViewerExport.ExportToStream(drawing, stream, new DwgViewerOptions { Mode = mode, Title = scalars });

        string html = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        int metaStart = html.IndexOf('>', html.IndexOf("id=\"ioviewer-meta\"", StringComparison.Ordinal)) + 1;
        int metaEnd = html.IndexOf("</script>", metaStart, StringComparison.Ordinal);
        string meta = html[metaStart..metaEnd];
        Assert.DoesNotContain('\u001F', meta);
        Assert.DoesNotContain('\0', meta);
        using var payload = JsonDocument.Parse(meta);
        Assert.Equal(scalars, payload.RootElement.GetProperty("title").GetString());
        var annotation = Assert.Single(payload.RootElement.GetProperty("annotations").EnumerateArray());
        Assert.Equal(scalars + "\uFFFDX\uFFFD", annotation.GetProperty("text").GetString());
    }

    [Fact]
    public void SaveViewer_Cad2DMode_WritesUnifiedIOViewer2DHtml()
    {
        string htmlPath = Path.Combine(_directory, "drawing.html");

        var result = DwgViewerExport.SaveViewer(SampleDrawing(), htmlPath, viewerOptions: new DwgViewerOptions { Mode = DwgViewerMode.Cad2D });

        Assert.Equal(3, result.ElementCount);
        string html = File.ReadAllText(htmlPath);
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("id=\"ioviewer-canvas\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link rel=\"stylesheet\" href=\"http", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("id=\"ioviewer-meta\"", html, StringComparison.Ordinal);

        int metaStart = html.IndexOf('>', html.IndexOf("id=\"ioviewer-meta\"", StringComparison.Ordinal)) + 1;
        int metaEnd = html.IndexOf("</script>", metaStart, StringComparison.Ordinal);
        using var payload = JsonDocument.Parse(html[metaStart..metaEnd]);
        Assert.True(payload.RootElement.GetProperty("options").GetProperty("initial2DMode").GetBoolean());
        Assert.Equal("#14171c", payload.RootElement.GetProperty("options").GetProperty("initialBackground").GetString());
        Assert.Equal(2, payload.RootElement.GetProperty("lines").GetProperty("count").GetInt32());
        Assert.Equal(1, payload.RootElement.GetProperty("points").GetProperty("count").GetInt32());
        Assert.Equal(3, payload.RootElement.GetProperty("elements").GetArrayLength());
    }

    [Fact]
    public void SaveViewer_Cad2D_ThemeOptionSetsBackgroundInIOViewer()
    {
        string htmlPath = Path.Combine(_directory, "slate.html");

        DwgViewerExport.SaveViewer(SampleDrawing(), htmlPath, viewerOptions: new DwgViewerOptions
        {
            Mode = DwgViewerMode.Cad2D,
            Theme = DwgCadTheme.Slate,
            Title = "Floor Plan",
        });

        string html = File.ReadAllText(htmlPath);
        Assert.Contains("\"initialBackground\":\"#212830\"", html, StringComparison.Ordinal);
        Assert.Contains("Floor Plan", html, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveViewer_CompatibilityApi_WritesSelfContainedIOViewerHtml()
    {
        string htmlPath = Environment.GetEnvironmentVariable("DWGIO_VIEWER_DEBUG_PATH") is { Length: > 0 } debug
            ? debug
            : Path.Combine(_directory, "drawing-3d.html");

        var result = Scene.DwgViewerExport.SaveViewer(SampleDrawing(), htmlPath);

        Assert.Equal(3, result.ElementCount);
        Assert.Contains(result.Document.Geometries, geometry => geometry.Topology == IOScene.SceneTopology.Lines);
        Assert.Contains(result.Document.Geometries, geometry => geometry.Topology == IOScene.SceneTopology.Points);
        string html = File.ReadAllText(htmlPath);
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("canvas", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link rel=\"stylesheet\" href=\"http", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("id=\"ioviewer-meta\"", html, StringComparison.Ordinal);
        int metaStart = html.IndexOf('>', html.IndexOf("id=\"ioviewer-meta\"", StringComparison.Ordinal)) + 1;
        int metaEnd = html.IndexOf("</script>", metaStart, StringComparison.Ordinal);
        using var metadata = JsonDocument.Parse(html[metaStart..metaEnd]);
        Assert.Equal(3, metadata.RootElement.GetProperty("geometries").GetArrayLength());
        Assert.Contains("id=\"ioviewer-bin\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveViewer_TitleFollowsTheScene()
    {
        string htmlPath = Path.Combine(_directory, "drawing.html");

        DwgViewerExport.SaveViewer(SampleDrawing(), htmlPath, viewerOptions: new DwgViewerOptions { Mode = DwgViewerMode.Scene3D });

        string html = File.ReadAllText(htmlPath);
        Assert.Contains("drawing.html", html, StringComparison.Ordinal);
    }
}
