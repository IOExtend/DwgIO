using System.Text;
using Xunit;

namespace DwgIO.Tests;

public class DxfReaderTests
{
    // Each row is one record of a hand-written DXF file; '|' stands for a line break.
    private static readonly string Drawing = Dxf(
        "999|hand-written fixture",
        "0|SECTION|2|HEADER",
        "9|$ACADVER|1|AC1021",
        "9|$INSBASE|10|1.5|20|-2|30|0.125",
        "9|$INSUNITS|70|     4",
        "9|$LTSCALE|40|2.5E-1",
        "0|ENDSEC",
        "0|SECTION|2|CLASSES",
        "0|CLASS|1|ACDBPLACEHOLDER|2|AcDbPlaceHolder|90|0|280|0",
        "0|ENDSEC",
        "0|SECTION|2|TABLES",
        "0|TABLE|2|LAYER|5|2|70|2",
        "0|LAYER|5|10|2|0|70|0|62|7|6|Continuous",
        "0|LAYER|102|{ACAD_XDICTIONARY|360|77|330|99|102|}|5|11|330|2|2|Стены|70|4|62|-1|6|Continuous",
        "0|ENDTAB",
        "0|TABLE|2|STYLE|5|3|70|0",
        "0|ENDTAB",
        "0|TABLE|2|DIMSTYLE|5|A|70|1",
        "0|DIMSTYLE|105|27|2|Standard|70|0",
        "0|ENDTAB",
        "0|TABLE|2|BLOCK_RECORD|5|1|70|2",
        "0|BLOCK_RECORD|5|1F|330|1|2|*Model_Space",
        "0|BLOCK_RECORD|5|30|330|1|2|Door",
        "0|ENDTAB",
        "0|ENDSEC",
        "0|SECTION|2|BLOCKS",
        "0|BLOCK|5|20|8|0|2|*Model_Space|70|0|10|0|20|0|30|0",
        "0|ENDBLK|5|21|8|0",
        "0|BLOCK|5|31|330|30|8|0|2|Door|70|2|10|1|20|2|30|3",
        "0|LINE|5|32|8|0|10|0|20|0|30|0|11|0.9|21|0|31|0",
        "0|ATTDEF|5|33|8|0|10|0|20|0|30|0|40|0.2|1|A1|2|MARK",
        "0|ENDBLK|5|34|8|0",
        "0|ENDSEC",
        "0|SECTION|2|ENTITIES",
        "0|LINE|5|40|330|1F|100|AcDbEntity|8|Стены|100|AcDbLine|10|1.25|20|-2|30|3|11|4|21|5|31|6",
        "0|CIRCLE|5|41|67|1|8|0|10|7|20|8|30|0|40|2.5",
        "0|LWPOLYLINE|5|42|8|0|90|3|70|1|38|5|10|0|20|0|10|10|20|0|42|0.5|10|10|20|10",
        "0|POLYLINE|5|43|8|0|66|1|70|8|10|0|20|0|30|0",
        "0|VERTEX|5|44|330|43|8|0|10|1|20|2|30|3|70|32",
        "0|VERTEX|5|45|330|43|8|0|10|4|20|5|30|6|70|32",
        "0|SEQEND|5|46|8|0",
        "0|INSERT|5|47|8|0|66|1|2|Door|10|100|20|200|30|0",
        "0|ATTRIB|5|48|330|47|8|0|10|100|20|200|30|0|40|0.2|1|  B 7|2|MARK|3|",
        "0|SEQEND|5|49|8|0",
        "0|INSERT|5|4A|8|0|2|Door|10|300|20|200|30|0",
        "0|SPLINE|5|4B|8|0|70|8|71|2|72|6|73|3|74|2|40|0|40|0|40|0|40|1|40|1|40|1"
            + "|10|0|20|0|30|0|10|1|20|2|30|0|10|2|20|0|30|0|11|0|21|0|31|0|11|2|21|0|31|0",
        "0|ENDSEC",
        "0|SECTION|2|OBJECTS",
        "0|DICTIONARY|5|C|330|0",
        "0|ENDSEC",
        "0|EOF");

    [Fact]
    public void Parse_ReadsSectionsAndHeaderVariables()
    {
        var dxf = DxfReader.Parse(Drawing);

        Assert.Equal(["HEADER", "CLASSES", "TABLES", "BLOCKS", "ENTITIES", "OBJECTS"], dxf.Sections);
        Assert.Equal(["$ACADVER", "$INSBASE", "$INSUNITS", "$LTSCALE"], dxf.Header.Keys);
        Assert.Equal("AC1021", dxf.Header["$ACADVER"].Value(1));
        Assert.Equal(new DxfPoint(1.5, -2, 0.125), dxf.Header["$INSBASE"].Point());
        Assert.Equal(4, dxf.Header["$INSUNITS"].Int(70));
        Assert.Equal(0.25, dxf.Header["$LTSCALE"].Double(40));
    }

    [Fact]
    public void Parse_ReadsTableRecords()
    {
        var dxf = DxfReader.Parse(Drawing);

        Assert.Equal(["LAYER", "STYLE", "DIMSTYLE", "BLOCK_RECORD"], dxf.Tables.Keys);
        Assert.Equal(2, dxf.Tables["LAYER"].Declaration.Int(70));
        Assert.Empty(dxf.Records("STYLE"));
        Assert.Empty(dxf.Records("LTYPE"));
        Assert.Equal(["0", "Стены"], dxf.Records("LAYER").Select(layer => layer.Name));
        var walls = dxf.Records("LAYER")[1];
        Assert.Equal(-1, walls.Int(62));
        Assert.Equal(0x11UL, walls.Handle);
        // The 330 inside the 102 group is not the owner of the record.
        Assert.Equal(2UL, walls.Owner);
        Assert.False(walls.Has(360));
        Assert.Contains(walls.Pairs, pair => pair is { Code: 360, Value: "77" });
        Assert.Equal(0x27UL, Assert.Single(dxf.Records("DIMSTYLE")).Handle);
        Assert.Equal(["*Model_Space", "Door"], dxf.Records("BLOCK_RECORD").Select(record => record.Name));
    }

    [Fact]
    public void Parse_ReadsBlockDefinitionsWithTheirEntities()
    {
        var dxf = DxfReader.Parse(Drawing);

        Assert.Equal(["*Model_Space", "Door"], dxf.Blocks.Keys);
        Assert.Empty(dxf.Blocks["*Model_Space"].Entities);
        var door = dxf.Blocks["DOOR"];
        Assert.Equal(new DxfPoint(1, 2, 3), door.Begin.Point());
        Assert.Equal(0x30UL, door.Begin.Owner);
        Assert.Equal(0x34UL, door.End.Handle);
        Assert.Equal(["LINE", "ATTDEF"], door.Entities.Select(entity => entity.Type));
        Assert.Equal(new DxfPoint(0.9, 0, 0), door.Entities[0].Point(11));
        Assert.Equal("MARK", door.Entities[1].Name);
    }

    [Fact]
    public void Parse_SeparatesSpacesAndCountsEntitiesByType()
    {
        var dxf = DxfReader.Parse(Drawing);

        Assert.Equal("CIRCLE", Assert.Single(dxf.PaperSpace).Type);
        Assert.Equal(
            new Dictionary<string, int> { ["LINE"] = 1, ["LWPOLYLINE"] = 1, ["POLYLINE"] = 1, ["INSERT"] = 2, ["SPLINE"] = 1 },
            dxf.ModelSpace.CountByType());
        var all = dxf.Entities.SelectMany(entity => entity.SelfAndChildren).CountByType();
        Assert.Equal(2, all["VERTEX"]);
        Assert.Equal(1, all["ATTRIB"]);
        Assert.False(all.ContainsKey("SEQEND"));
    }

    [Fact]
    public void Parse_ExposesCoordinatesIncludingRepeatedGroups()
    {
        var entities = DxfReader.Parse(Drawing).Entities;

        var line = entities[0];
        Assert.Equal("Стены", line.Layer);
        Assert.Equal(0x40UL, line.Handle);
        Assert.Equal(new DxfPoint(1.25, -2, 3), line.Point());
        Assert.Equal(new DxfPoint(4, 5, 6), line.Point(11));
        Assert.Equal(["AcDbEntity", "AcDbLine"], line.Values(100));
        Assert.Equal(2.5, entities[1].Double(40));

        var polyline = entities[2];
        Assert.Equal([new(0, 0, 0), new(10, 0, 0), new(10, 10, 0)], polyline.Points());
        Assert.Equal(5, polyline.Double(38));
        Assert.Equal([0.5], polyline.Doubles(42));

        Assert.Equal([new DxfPoint(1, 2, 3), new DxfPoint(4, 5, 6)], entities[3].Children.Select(vertex => vertex.Point()));
        Assert.Equal(0x46UL, entities[3].SequenceEnd?.Handle);

        var attribute = Assert.Single(entities[4].Children);
        Assert.Equal("  B 7", attribute.Value(1));
        Assert.Equal("", attribute.Value(3));
        Assert.Empty(entities[5].Children);
        Assert.Null(entities[5].SequenceEnd);

        var spline = entities[6];
        Assert.Equal([new(0, 0, 0), new(1, 2, 0), new(2, 0, 0)], spline.Points());
        Assert.Equal([new(0, 0, 0), new(2, 0, 0)], spline.Points(11));
        Assert.Equal([0, 0, 0, 1, 1, 1], spline.Doubles(40));
    }

    [Fact]
    public void Read_AcceptsByteOrderMarkLineFeedsAndPaddedGroupCodes()
    {
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. "  0\nSECTION\n  2\nENTITIES\n  0\nPOINT\n 10\n1\n 20\n2\n  0\nENDSEC\n  0\nEOF"u8];
        using var stream = new MemoryStream(bytes);

        Assert.Equal(new DxfPoint(1, 2, 0), Assert.Single(DxfReader.Read(stream).Entities).Point());
    }

    [Fact]
    public void Read_RejectsInvalidUtf8()
    {
        using var stream = new MemoryStream([(byte)'0', (byte)'\n', 0xC3, (byte)'\n']);

        Assert.Contains("UTF-8", Assert.Throws<FormatException>(() => DxfReader.Read(stream)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "without 0/EOF")]
    [InlineData("0|SECTION|2", "odd number of lines (3)")]
    [InlineData("0|SECTION|2|ENTITIES|0|ENDSEC", "without 0/EOF")]
    [InlineData("0|SECTION|2|ENTITIES|0|EOF", "section ENTITIES is not terminated with ENDSEC")]
    [InlineData("0|SECTION|2|HEADER|9|$LTSCALE|40|1", "section HEADER is not terminated with ENDSEC")]
    [InlineData("0|SECTION|2|ENTITIES|0|SECTION|2|OBJECTS|0|ENDSEC|0|EOF", "section ENTITIES is not terminated with ENDSEC")]
    [InlineData("0|SECTION|0|ENDSEC|0|EOF", "SECTION has no 2/name group")]
    [InlineData("0|SECTION|2|ENTITIES|0|ENDSEC|0|SECTION|2|ENTITIES|0|ENDSEC|0|EOF", "second ENTITIES section")]
    [InlineData("0|SECTION|2|ENTITIES|0|ENDSEC|8|0|0|EOF", "unexpected group 8 after 0/ENDSEC")]
    [InlineData("0|LINE|0|EOF", "expected 0/SECTION or 0/EOF")]
    [InlineData("8|0|0|EOF", "group 8 before the first 0 group")]
    [InlineData("0|SECTION|2|ENTITIES|8|0|0|ENDSEC|0|EOF", "unexpected group 8 after the ENTITIES section name")]
    [InlineData("0|SECTION|2|HEADER|0|LINE|0|ENDSEC|0|EOF", "0/LINE in the HEADER section")]
    [InlineData("0|SECTION|2|TABLES|0|LAYER|2|0|0|ENDSEC|0|EOF", "expected 0/TABLE, found 0/LAYER")]
    [InlineData("0|SECTION|2|BLOCKS|0|LINE|0|ENDSEC|0|EOF", "expected 0/BLOCK, found 0/LINE")]
    [InlineData("0|SECTION|2|ENTITIES|0|LINE|102|}|0|ENDSEC|0|EOF", "102 '}' has no opening group")]
    [InlineData("0|EOF|0|LINE", "content after 0/EOF")]
    [InlineData("x|SECTION", "DXF line 1: 'x' is not a group code")]
    [InlineData("0|SECTION|2|ENTITIES|0|POINT|10|1,5|0|ENDSEC|0|EOF", "DXF line 7: '1,5' is not a valid value for group 10")]
    [InlineData("40|NaN", "not a valid value for group 40")]
    [InlineData("70|40000", "not a valid value for group 70")]
    [InlineData("90|1.5", "not a valid value for group 90")]
    [InlineData("290|2", "not a valid value for group 290")]
    [InlineData("0|SECTION|2|HEADER|9|$A|9|$B|70|1|0|ENDSEC|0|EOF", "header variable $A has no value")]
    [InlineData("0|SECTION|2|HEADER|9|$A|70|1|9|$A|70|1|0|ENDSEC|0|EOF", "second header variable $A")]
    [InlineData("0|SECTION|2|TABLES|0|TABLE|2|LAYER|0|LAYER|2|0|0|ENDSEC|0|EOF", "table LAYER is not terminated with ENDTAB")]
    [InlineData("0|SECTION|2|TABLES|0|TABLE|2|LTYPE|0|LAYER|2|0|0|ENDTAB|0|ENDSEC|0|EOF", "0/LAYER record in the LTYPE table")]
    [InlineData("0|SECTION|2|TABLES|0|TABLE|2|LAYER|0|LAYER|70|0|0|ENDTAB|0|ENDSEC|0|EOF", "LAYER record has no name")]
    [InlineData("0|SECTION|2|BLOCKS|0|BLOCK|2|A|0|LINE|0|ENDSEC|0|EOF", "block A is not terminated with ENDBLK")]
    [InlineData("0|SECTION|2|BLOCKS|0|BLOCK|2|A|0|ENDBLK|0|BLOCK|2|a|0|ENDBLK|0|ENDSEC|0|EOF", "second block a")]
    [InlineData("0|SECTION|2|ENTITIES|0|POLYLINE|0|VERTEX|0|ENDSEC|0|EOF", "POLYLINE is not terminated with SEQEND")]
    [InlineData("0|SECTION|2|ENTITIES|0|INSERT|66|1|0|LINE|0|ENDSEC|0|EOF", "INSERT is not terminated with SEQEND")]
    [InlineData("0|SECTION|2|ENTITIES|0|INSERT|0|ATTRIB|0|ENDSEC|0|EOF", "0/ATTRIB is out of place")]
    [InlineData("0|SECTION|2|ENTITIES|0|LINE|102|{ACAD_REACTORS|0|ENDSEC|0|EOF", "unterminated 102 group")]
    public void Parse_RejectsMalformedInput(string groups, string message)
    {
        string text = groups.Length == 0 ? "" : Dxf(groups);

        Assert.Contains(message, Assert.Throws<FormatException>(() => DxfReader.Parse(text)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("10|1|10|2|20|2", "has no group 20")]
    [InlineData("20|1", "group 20 has no group 10")]
    [InlineData("10|1|20|2|30|3|30|4", "group 30 has no group 10")]
    public void Points_RejectsIncompleteCoordinates(string groups, string message)
    {
        var entity = Assert.Single(DxfReader.Parse(Dxf("0|SECTION|2|ENTITIES|0|LWPOLYLINE", groups, "0|ENDSEC|0|EOF")).Entities);

        Assert.Contains(message, Assert.Throws<FormatException>(() => entity.Points()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Value_NamesTheRecordThatLacksTheGroup()
    {
        var line = DxfReader.Parse(Drawing).Entities[0];

        var missing = Assert.Throws<KeyNotFoundException>(() => line.Double(40));
        Assert.StartsWith("LINE at DXF line ", missing.Message, StringComparison.Ordinal);
        Assert.Equal(1, line.Double(40, 1));
        Assert.Null(line.ValueOrNull(40));
    }

    private static string Dxf(params string[] rows) => string.Join("\r\n", rows.SelectMany(row => row.Split('|'))) + "\r\n";
}
