using System.Text;
using DwgIO.Dxf;
using DwgIO.Internal.Parsing;
using Xunit;

namespace DwgIO.Tests;

/// <summary>Layout names of R2004 (AC1018) drawings, which follow the inline plot settings of the record.</summary>
public class R2004LayoutTests
{
    /// <summary>The expected names and handles are those of AutoCAD's DXF of the drawing.</summary>
    [Fact]
    [Trait("Category", "Fixtures")]
    public void AutoCadDrawing_NamesItsLayoutsInTheApiAndDxf()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("autocad-basics-ac1018.dwg"),
            new DwgReaderOptions { VerifyChecksums = true });

        Assert.Empty(doc.Diagnostics);
        Assert.Equal([(0x22UL, "Model"), (0xD3UL, "Layout1"), (0xD7UL, "Layout2")],
            doc.Layouts.OrderBy(l => l.Handle).Select(l => (l.Handle, l.Name)));

        using var stream = new MemoryStream();
        DwgDxfExporter.WriteDrawing(doc, stream);
        string[] lines = Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n").Split('\n');
        var names = Enumerable.Range(0, lines.Length - 2)
            .Where(i => lines[i].Trim() == "100" && lines[i + 1] == "AcDbLayout")
            .Select(i => lines.Skip(i + 2).Chunk(2).First(pair => pair[0].Trim() == "1")[1]);
        Assert.Equal(["Layout1", "Layout2", "Model"], names.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(lines, line => line.StartsWith("Layout_", StringComparison.Ordinal));
    }

    [Fact]
    public void ShadePlotSettingsAreSkippedBeforeTheName()
    {
        var layout = Parse(truncated: false);

        Assert.Equal("Sheet", layout.Name);
    }

    [Fact]
    public void ANameThatRunsIntoTheHandleStreamIsRejected()
    {
        Assert.Throws<DwgException>(() => Parse(truncated: true));
    }

    private static Model.DwgLayoutInfo Parse(bool truncated)
    {
        var w = new RecordBitWriter();
        w.WritePackedShortRaw(LayoutParser.LayoutTypeCode);
        int sizeBit = w.BitsUsed;
        w.WriteRawUInt32(0);
        w.WriteHandle(0, 1, 0x30);
        w.WriteTwoBits(2); // no extended data
        w.WriteTwoBits(2); // no reactors
        w.WriteBit(true); // no extension dictionary
        for (int i = 0; i < 26; i++)
        {
            w.WriteTwoBits(2); // empty plot strings and zero settings, without a plot view name
        }

        foreach (ushort shadePlot in (ushort[])[1, 2, 300])
        {
            w.WritePackedShortRaw(shadePlot);
        }

        w.WritePackedShortRaw(5);
        foreach (char c in truncated ? "Shee" : "Sheet")
        {
            w.WriteRawByte((byte)c);
        }

        w.PatchRawUInt32(sizeBit, (uint)w.BitsUsed);
        w.WriteHandle(4, 1, 0x20); // owner
        byte[] payload = w.ToArray();

        return LayoutParser.Parse(RecordHandleTests.Info(payload, LayoutParser.LayoutTypeCode), payload, year: 2004,
            codepage: 30, new Dictionary<ulong, string>(), new HashSet<ulong>());
    }
}
