using DwgIO.Scene;
using IOScene;
using Xunit;

namespace DwgIO.Tests;

public class MInsertAttributeTests
{
    [Fact]
    public void RotatedArrayRepeatsTheAttributeWithoutReapplyingBlockScale()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("minsert-attributes-ac1032.dwg"));
        var result = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "minsert-attrib" });
        var labels = result.Annotations.Where(a => a.Text == "ARRAY_LABEL").ToArray();
        Vector3d[] anchors =
        [
            new(-8, 2.8, 35.4), new(-8, -2.8, 39.6), new(3, 2.8, 35.4), new(3, -2.8, 39.6),
        ];
        Assert.Equal(4, result.Document.Instances.Count);
        Assert.Equal(anchors.Length, labels.Length);
        foreach (var anchor in anchors)
        {
            var label = Assert.Single(labels, l => (anchor - l.Position).Length < 1e-9);
            Assert.Equal(2.0, label.Height, 10);
            Assert.Equal(labels[0].RotationRadians, label.RotationRadians, 10);
            Assert.Equal(labels[0].ElementId, label.ElementId);
        }

        var unexpanded = DwgSceneReader.Read(doc,
            new DwgSceneOptions { ModelKey = "minsert-attrib", ExpandBlocks = false });
        var singleLabel = Assert.Single(unexpanded.Annotations, a => a.Text == "ARRAY_LABEL");
        Assert.True((anchors[0] - singleLabel.Position).Length < 1e-9);
    }
}
