using System.Text;
using DwgIO.Scene;
using Xunit;

namespace DwgIO.Tests;

public class GlobalLayerVisibilityTests
{
    [Fact]
    public void HtmlSkipsOffAndFrozenLayersButRetainsExplicitChildrenOnVisibleLayers()
    {
        var drawing = DwgDocument.Open(TestFiles.PublicDrawing("global-layer-visibility-ac1032.dwg"));
        Assert.True(Assert.Single(drawing.Layers, l => l.Name == "SwitchOff").IsOff);
        Assert.True(Assert.Single(drawing.Layers, l => l.Name == "Frozen").IsFrozen);
        var visible = Assert.Single(drawing.Layers, l => l.Name == "Visible");
        Assert.False(visible.IsPlottable);
        Assert.True(visible.IsLocked);

        var data = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "visibility" });
        Assert.Equal(12, data.Document.Instances.Count);
        Assert.Equal(6, data.Annotations.Count);

        var preview = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "visibility", HideInvisibleLayers = true });
        var geometry = preview.Document.Geometries.ToDictionary(g => g.Id);
        var starts = preview.Document.Instances.Select(i => geometry[i.GeometryId].Vertices[0])
            .OrderBy(v => v.X).ThenBy(v => v.Y).Select(v => (v.X, v.Y)).ToArray();
        Assert.Equal(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 2.0), (300.0, 2.0) }, starts);
        string[] labels = ["OFF_EXPLICIT", "ON_EXPLICIT", "ON_INHERIT"];
        Assert.Equal(labels,
            preview.Annotations.Select(a => a.Text).Order(StringComparer.Ordinal).ToArray());

        foreach (var mode in new[] { Export.DwgViewerMode.Cad2D, Export.DwgViewerMode.Scene3D })
        {
            using var html = new MemoryStream();
            Export.DwgViewerExport.ExportToStream(drawing, html, new Export.DwgViewerOptions { Mode = mode });
            var text = Encoding.UTF8.GetString(html.ToArray());
            Assert.Contains("ON_INHERIT", text, StringComparison.Ordinal);
            Assert.Contains("OFF_EXPLICIT", text, StringComparison.Ordinal);
            Assert.DoesNotContain("OFF_INHERIT", text, StringComparison.Ordinal);
            Assert.DoesNotContain("FROZEN_EXPLICIT", text, StringComparison.Ordinal);
        }
    }
}
