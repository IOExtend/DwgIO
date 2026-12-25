using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;

namespace DwgIO.Tests;

public class BlockRecordTests
{
    [Fact]
    public void BlockRecord_NonzeroBasePointPlacesEachInsertInWorldSpace()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("nonzero-block-base-ac1032.dwg"));
        var block = Assert.Single(doc.Blocks, b => b.Name == "Marker");
        Assert.Equal(new DwgPoint3D(1, -2, 3), block.BasePoint);

        var scene = DwgSceneReader.Read(doc,
            new DwgSceneOptions { ModelKey = "nonzero-block-base", LengthUnit = "m" }).Document;
        (Vector3d Start, Vector3d End)[] expected =
        [
            (new(10, 20, 30), new(12, 21, 31)),
            (new(40, 50, 60), new(37, 54, 64)),
            (new(70, 80, 90), new(72, 81, 91)),
        ];

        Assert.Equal(expected.Length, scene.Instances.Count);
        var geometries = scene.Geometries.ToDictionary(g => g.Id);
        foreach (var (start, end) in expected)
        {
            var line = Assert.Single(scene.Instances.Select(i => geometries[i.GeometryId]),
                g => (g.Vertices[0] - start).Length < 1e-9);
            Assert.Equal(SceneTopology.Lines, line.Topology);
            Assert.Equal(2, line.Vertices.Count);
            Assert.True((line.Vertices[1] - end).Length < 1e-9);
        }
    }
}
