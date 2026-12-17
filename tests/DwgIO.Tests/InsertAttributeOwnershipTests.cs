using System.Text;
using DwgIO.Model;
using DwgIO.Scene;
using Xunit;

namespace DwgIO.Tests;

public class InsertAttributeOwnershipTests
{
    [Fact]
    public void OwnedAttributesFollowTheirInsertInHtmlAndSvg()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("insert-owned-attribs-ac1032.dwg"));
        var inserts = doc.Entities.Where(e => e.Kind == DwgEntityKind.Insert).ToArray();
        var hidden = Assert.Single(inserts, e => e.IsInvisible);
        var visible = Assert.Single(inserts, e => !e.IsInvisible);
        var attribs = doc.Entities.Where(e => e.Kind == DwgEntityKind.Attrib).ToArray();
        Assert.Equal(4, attribs.Length);
        Assert.Equal(attribs.Where(a => a.Text!.StartsWith("HIDDEN_", StringComparison.Ordinal))
            .Select(a => a.Handle).ToArray(), hidden.OwnedAttributeHandles);
        Assert.Equal(attribs.Where(a => a.Text!.StartsWith("VISIBLE_", StringComparison.Ordinal))
            .Select(a => a.Handle).ToArray(), visible.OwnedAttributeHandles);
        foreach (var attribute in attribs)
        {
            Assert.Equal(attribute.Text!.StartsWith("HIDDEN_", StringComparison.Ordinal)
                ? hidden.Handle : visible.Handle, attribute.OwnerHandle);
        }

        foreach (var mode in new[] { Export.DwgViewerMode.Cad2D, Export.DwgViewerMode.Scene3D })
        {
            using var output = new MemoryStream();
            Export.DwgViewerExport.ExportToStream(doc, output, viewerOptions: new Export.DwgViewerOptions { Mode = mode });
            AssertOnlyVisibleLabels(Encoding.UTF8.GetString(output.ToArray()));
        }

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        AssertOnlyVisibleLabels(Encoding.UTF8.GetString(svg.ToArray()));

        var neutral = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "insert-attributes" });
        Assert.Contains(neutral.Annotations, label => label.Text == "HIDDEN_LABEL");
        Assert.Contains(neutral.Annotations, label => label.Text == "VISIBLE_LABEL");
    }

    [Fact]
    public void OnlyUniqueAttributeClaimsSupplementMissingOwners()
    {
        var attribute = new DwgEntity { Handle = 1, TypeName = "ATTRIB", TypeCode = 0x02, Kind = DwgEntityKind.Attrib, Text = "HIDDEN_LABEL", Geometry = [1, 0, 0, 1, 0] };
        var conflict = new DwgEntity { Handle = 2, TypeName = "ATTRIB", TypeCode = 0x02, Kind = DwgEntityKind.Attrib };
        var explicitOwner = new DwgEntity { Handle = 3, TypeName = "ATTRIB", TypeCode = 0x02, Kind = DwgEntityKind.Attrib, OwnerHandle = 30 };
        var text = new DwgEntity { Handle = 4, TypeName = "TEXT", TypeCode = 0x01, Kind = DwgEntityKind.Text };
        var unowned = new DwgEntity { Handle = 5, TypeName = "ATTRIB", TypeCode = 0x02, Kind = DwgEntityKind.Attrib, Text = "FREE_LABEL", Geometry = [5, 0, 0, 1, 0] };
        var insert = new DwgEntity { Handle = 10, TypeName = "INSERT", TypeCode = 0x07, Kind = DwgEntityKind.Insert, IsInvisible = true, OwnedAttributeHandles = [1, 2, 3, 4, 1] };
        var other = new DwgEntity { Handle = 20, TypeName = "INSERT", TypeCode = 0x07, Kind = DwgEntityKind.Insert, OwnedAttributeHandles = [2] };

        DwgDocument.LinkOwnedAttributes([attribute, conflict, explicitOwner, text, unowned, insert, other]);

        Assert.Equal(10UL, attribute.OwnerHandle);
        Assert.Null(conflict.OwnerHandle);
        Assert.Equal(30UL, explicitOwner.OwnerHandle);
        Assert.Null(text.OwnerHandle);
        Assert.Null(unowned.OwnerHandle);

        var header = DwgDocument.Open(TestFiles.PublicDrawing("insert-owned-attribs-ac1032.dwg")).FileHeader;
        var flat = new DwgDocument("synthetic.dwg", header, [attribute, unowned, insert]);
        var neutral = DwgSceneReader.Read(flat, new DwgSceneOptions { ModelKey = "synthetic" });
        Assert.Contains(neutral.Annotations, a => a.Text == "HIDDEN_LABEL");
        using var html = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(flat, html);
        string exported = Encoding.UTF8.GetString(html.ToArray());
        Assert.DoesNotContain("HIDDEN_LABEL", exported, StringComparison.Ordinal);
        Assert.Contains("FREE_LABEL", exported, StringComparison.Ordinal);
    }

    private static void AssertOnlyVisibleLabels(string output)
    {
        Assert.DoesNotContain("HIDDEN_LABEL", output, StringComparison.Ordinal);
        Assert.DoesNotContain("HIDDEN_SECOND", output, StringComparison.Ordinal);
        Assert.Contains("VISIBLE_LABEL", output, StringComparison.Ordinal);
        Assert.Contains("VISIBLE_SECOND", output, StringComparison.Ordinal);
        Assert.Contains("FREE_LABEL", output, StringComparison.Ordinal);
    }
}
