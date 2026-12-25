using System.Security.Cryptography;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// AutoCAD 2007 (AC1021) drawings saved by AutoCAD, in test-files/public/ac1021. The expected values come from
/// AutoCAD's own DXF export of each drawing and, for what DXF does not carry (section catalog, DWG class table,
/// summary dates and version GUID), from ACadSharp 3.8.35; none was captured from DwgIO. See
/// test-files/public/README.md.
/// </summary>
public class Ac1021FixtureTests
{
    /// <summary>Delete <c>Skip = Pending</c> from the tests below once <see cref="DwgDocument.Open(string)"/>
    /// reads AC1021 (#29).</summary>
    private const string Pending = "Pending AC1021 decoding (#29).";

    private const string BasicEntities = "ac1021/basic-entities-ac1021.dwg";
    private const string FloorPlan = "ac1021/floor-plan-ac1021.dwg";
    private const string BlocksAndHatches = "ac1021/blocks-hatches-ac1021.dwg";

    /// <summary>Sections of all three drawings that the reader can already extract (page encoding 4).
    /// The floor plan and block drawings also have <c>AcDb:XrefManifest</c>.</summary>
    private static readonly string[] ExtractableSections =
    [
        "AcDb:RevHistory", "AcDb:AcDbObjects", "AcDb:ObjFreeSpace", "AcDb:Template", "AcDb:Handles",
        "AcDb:Classes", "AcDb:AuxHeader", "AcDb:Header",
    ];

    [Theory]
    [InlineData(BasicEntities, "134ad344110c4ce142e64eebb85dce3f6f364301f59754198f2eb995fbb9fb1f")]
    [InlineData(FloorPlan, "4eed35637db00993406adf8de0a44cc5efa30ed471f93e79dd3011f7b277eda6")]
    [InlineData(BlocksAndHatches, "56dd45fda9e7c4a402ac67e463b884f8ccf45026c9e2d99f4179b385325c89b7")]
    public void Fixture_IsTheRecordedAc1021Drawing(string fileName, string sha256)
    {
        byte[] bytes = File.ReadAllBytes(TestFiles.PublicDrawing(fileName));

        Assert.Equal("AC1021"u8.ToArray(), bytes[..6]);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(bytes)), ignoreCase: true);
    }

    // Sizes in the order of ExtractableSections. AcDb:AcDbObjects spans 3 or 4 pages of 63,488 bytes.
    [Theory]
    [InlineData(BasicEntities, new[] { 16, 192041, 53, 6, 725, 1136, 123, 832 })]
    [InlineData(FloorPlan, new[] { 16, 226061, 53, 6, 1058, 2256, 123, 825 })]
    [InlineData(BlocksAndHatches, new[] { 16, 221630, 53, 6, 832, 1967, 123, 808 })]
    public void Fixture_RawSectionsHaveTheRecordedSizes(string fileName, int[] sizes)
    {
        string path = TestFiles.PublicDrawing(fileName);

        Assert.Equal(sizes, ExtractableSections.Select(name => DwgDocument.ReadRawSection(path, name).Length));
    }

    [Theory]
    [InlineData(BasicEntities, "2026-11-12T17:43:24Z", 12.4, 8.3, 187.9333333333332, 94.22761627906977, 2.5, 1.0, 0x54UL,
        "{9D57E4BE-D8DF-784D-92D3-D0F7553C2EB5}", "{85C5ED5F-B20B-E043-BC9A-B36E433E808A}")]
    [InlineData(FloorPlan, "2026-11-20T06:31:19Z", -991.4648703956348, -862.5, 11213.1565484311, 6991.464870395635, 2.5,
        50.0, 0x2D9UL, "{AEEB0712-6C5E-2040-869E-DE74C28F177E}", "{3CBCFA1B-3881-BC41-ACF8-0DA241E55A79}")]
    [InlineData(BlocksAndHatches, "2026-11-29T17:40:36Z", -0.0000023155462259, 6.339745908857366, 159.9999995944072,
        196.3233249381637, 5.0, 1.0, 0x10UL, "{5DE9057D-6213-7B4C-93C2-BD538DF6D1A2}",
        "{5C6CD26A-74D0-F74A-90E2-D3BE11F72C9A}")]
    public void Fixture_StoredHeaderMatchesAutoCad(string fileName, string createdUtc, double minX, double minY,
        double maxX, double maxY, double textSize, double dimScale, ulong currentLayer, string fingerprint,
        string versionGuid)
    {
        var header = DwgDocument.ReadStoredHeaderVariables(TestFiles.PublicDrawing(fileName));

        Assert.Equal(DwgInsUnits.Millimeters, header.InsUnits);
        Assert.Equal(minX, header.ExtMin.X, 6);
        Assert.Equal(minY, header.ExtMin.Y, 6);
        Assert.Equal(maxX, header.ExtMax.X, 6);
        Assert.Equal(maxY, header.ExtMax.Y, 6);
        Assert.Equal(1.0, header.LtScale);
        Assert.Equal(textSize, header.TextSize);
        Assert.Equal(dimScale, header.DimScale);
        Assert.Equal(currentLayer, header.Handles.CurrentLayer);
        AssertWithin(Utc(createdUtc), header.CreatedUtc, TimeSpan.FromSeconds(1));
        Assert.Equal(fingerprint, header.FingerprintGuid, ignoreCase: true);
        Assert.Equal(versionGuid, header.VersionGuid, ignoreCase: true);
    }

    [Theory]
    [InlineData(BasicEntities,
        "ACDBDICTIONARYWDFLT MATERIAL VISUALSTYLE SCALE TABLESTYLE MLEADERSTYLE ACDBSECTIONVIEWSTYLE " +
        "ACDBDETAILVIEWSTYLE DICTIONARYVAR CELLSTYLEMAP")]
    [InlineData(FloorPlan,
        "ACDBDICTIONARYWDFLT ACDBPLACEHOLDER LAYOUT DICTIONARYVAR TABLESTYLE MATERIAL VISUALSTYLE SCALE " +
        "MLEADERSTYLE CELLSTYLEMAP EXACXREFPANELOBJECT NPOCOLLECTION LAYER_INDEX SPATIAL_INDEX IDBUFFER " +
        "ACDBSECTIONVIEWSTYLE ACDBDETAILVIEWSTYLE DIMASSOC RASTERVARIABLES")]
    [InlineData(BlocksAndHatches,
        "ACDBDICTIONARYWDFLT ACDBPLACEHOLDER LAYOUT DICTIONARYVAR TABLESTYLE MATERIAL VISUALSTYLE SCALE " +
        "MLEADERSTYLE CELLSTYLEMAP EXACXREFPANELOBJECT NPOCOLLECTION LAYER_INDEX SPATIAL_INDEX IDBUFFER " +
        "ACDBSECTIONVIEWSTYLE ACDBDETAILVIEWSTYLE SORTENTSTABLE")]
    public void Fixture_ClassTableHasTheStoredClasses(string fileName, string dxfNames)
    {
        var classes = DwgDocument.ReadClassTable(TestFiles.PublicDrawing(fileName));

        Assert.Equal(dxfNames.Split(' '), classes.Select(entry => entry.DxfName));
        Assert.Equal(Enumerable.Range(500, classes.Count), classes.Select(entry => (int)entry.ClassNumber));
    }

    [Theory(Skip = Pending)]
    [InlineData(BasicEntities,
        "AcDb:AppInfoHistory=1582/1 AcDb:AppInfo=780/1 AcDb:Preview=38319/1 AcDb:SummaryInfo=86/1 " +
        "AcDb:RevHistory=16/1 AcDb:AcDbObjects=192041/3 AcDb:ObjFreeSpace=53/1 AcDb:Template=6/1 " +
        "AcDb:Handles=725/1 AcDb:Classes=1136/1 AcDb:AuxHeader=123/1 AcDb:Header=832/1")]
    [InlineData(FloorPlan,
        "AcDb:XrefManifest=342/1 AcDb:AppInfoHistory=1522/1 AcDb:AppInfo=752/1 AcDb:Preview=183471/1 " +
        "AcDb:SummaryInfo=80/1 AcDb:RevHistory=16/1 AcDb:AcDbObjects=226061/4 AcDb:ObjFreeSpace=53/1 " +
        "AcDb:Template=6/1 AcDb:Handles=1058/1 AcDb:Classes=2256/1 AcDb:AuxHeader=123/1 AcDb:Header=825/1")]
    [InlineData(BlocksAndHatches,
        "AcDb:XrefManifest=342/1 AcDb:AppInfoHistory=1522/1 AcDb:AppInfo=752/1 AcDb:Preview=186031/1 " +
        "AcDb:SummaryInfo=80/1 AcDb:RevHistory=16/1 AcDb:AcDbObjects=221630/4 AcDb:ObjFreeSpace=53/1 " +
        "AcDb:Template=6/1 AcDb:Handles=832/1 AcDb:Classes=1967/1 AcDb:AuxHeader=123/1 AcDb:Header=808/1")]
    public void Open_ListsTheSectionCatalog(string fileName, string sections)
    {
        var doc = Open(fileName);

        Assert.Equal("AC1021", doc.Version.Magic);
        // Other releases also list the empty, unnamed slot of the section map; it carries no data.
        Assert.Equal(
            sections.Split(' ').Order(StringComparer.Ordinal),
            doc.Sections.Where(section => section.Name.Length > 0)
                .Select(section => $"{section.Name}={section.Size}/{section.PageCount}")
                .Order(StringComparer.Ordinal));
    }

    [Theory(Skip = Pending)]
    [InlineData(BasicEntities, "tecnigrafo", "2026-11-12T17:43:24Z", "2026-11-29T21:51:10Z", "R.47.0.0(x64)", 10)]
    [InlineData(FloorPlan, "raidott", "2026-11-20T06:31:19Z", "2026-11-25T20:11:12Z", "X.60.M.171(x64)", 19)]
    [InlineData(BlocksAndHatches, "raidott", "2026-11-29T17:40:36Z", "2026-11-29T17:43:36Z", "X.60.M.171(x64)", 18)]
    public void Open_ReadsMetadata(string fileName, string lastSavedBy, string createdUtc, string modifiedUtc,
        string build, int classCount)
    {
        var doc = Open(fileName);

        var summary = Assert.IsType<DwgSummaryInfo>(doc.SummaryInfo);
        Assert.All(
            [summary.Title, summary.Subject, summary.Author, summary.Keywords, summary.Comments, summary.RevisionNumber,
                summary.HyperlinkBase],
            value => Assert.Equal(string.Empty, value));
        Assert.Equal(lastSavedBy, summary.LastSavedBy);
        Assert.Empty(summary.Properties);
        AssertWithin(Utc(createdUtc), summary.CreatedUtc, TimeSpan.FromSeconds(1));
        AssertWithin(Utc(modifiedUtc), summary.ModifiedUtc, TimeSpan.FromSeconds(1));

        var app = Assert.IsType<DwgAppInfo>(doc.AppInfo);
        Assert.Equal("AppInfoDataList", app.Name);
        Assert.Contains(build, app.ProductXml, StringComparison.Ordinal);
        Assert.Equal(1, doc.HeaderVariables?.Measurement);
        Assert.Equal(classCount, doc.Classes.Count);
    }

    [Fact(Skip = Pending)]
    public void Open_DecodesBasicEntitiesAndStrings()
    {
        var doc = Open(BasicEntities);

        AssertLayers(doc, "0", "EB-ACI", "EB-NASCOSTO", "EB-VERO");
        Assert.Equal(0xAD2943u, doc.Layers.Single(layer => layer.Name == "EB-VERO").TrueColorRgb);
        AssertModelSpace(doc, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9A, 0x9B, 0x9C, 0x9D);

        AssertGeometry(doc, 0x93, DwgEntityKind.Line, "EB-ACI", 12.7, 8.3, 0, 57.9, 21.4, 0);
        AssertGeometry(doc, 0x94, DwgEntityKind.Line, "EB-NASCOSTO", 14.2, 33.6, 0, 48.1, 47.3, 0);
        AssertGeometry(doc, 0x95, DwgEntityKind.Line, "EB-VERO", 19.6, 58.2, 0, 61.4, 52.7, 0);
        AssertGeometry(doc, 0x96, DwgEntityKind.Circle, "EB-VERO", 81.3, 19.6, 0, 9.7);
        AssertGeometry(doc, 0x97, DwgEntityKind.Circle, "EB-ACI", 103.9, 42.7, 0, 5.35);
        AssertGeometry(doc, 0x98, DwgEntityKind.Arc, "EB-NASCOSTO",
            134.523725, 10.769436, 0, 13.130786, Radians(13.34408059079384), Radians(178.1209097948494));
        AssertGeometry(doc, 0x99, DwgEntityKind.Arc, "EB-NASCOSTO",
            165.2, 31.7, 0, 9.972963, Radians(26.8219812015815), Radians(139.8219812015815));
        AssertGeometry(doc, 0x9A, DwgEntityKind.Polyline, "EB-ACI",
            0, 0, 12.4, 71.3, 0, 38.7, 71.3, -0.680876, 55.2, 79.4, 0, 71.6, 88.3, 0);
        AssertGeometry(doc, 0x9B, DwgEntityKind.Polyline, "EB-VERO",
            1, 0, 88.3, 66.1, 0, 113.7, 66.1, 0, 113.7, 82.9, 0.6085, 96.5, 91.8, 0);
        var text = AssertGeometry(doc, 0x9C, DwgEntityKind.Text, "EB-ACI",
            131.6, 72.4, 0, 3.7, Radians(8.5), 1, 0, 0, 0);
        Assert.Equal("Entita base T1", text.Text);
        var mtext = AssertGeometry(doc, 0x9D, DwgEntityKind.MText, "EB-NASCOSTO", 151.2, 88.6, 0, 2.9, 0, 41.3, 1);
        Assert.Equal("Entita base M1", mtext.Text);
    }

    [Fact(Skip = Pending)]
    public void Open_DecodesFloorPlanDimensionsAndNonAsciiStrings()
    {
        var doc = Open(FloorPlan);

        AssertLayers(doc, "0", "A-DIMS", "A-VPORT", "A-WALL", "Defpoints");
        AssertModelSpace(doc, 0x2DA, 0x2DB, 0x2DC, 0x2DD, 0x2DE, 0x2DF, 0x2E1, 0x2EF, 0x2FC, 0x309, 0x317, 0x329,
            0x33F, 0x357);

        AssertGeometry(doc, 0x2DA, DwgEntityKind.Polyline, "A-WALL",
            1, 0, 0, 0, 0, 10000, 0, 0, 10000, 6000, 0, 0, 6000, 0);
        AssertGeometry(doc, 0x2DB, DwgEntityKind.Line, "A-WALL", 6000, 0, 0, 6000, 6000, 0);
        AssertGeometry(doc, 0x2DD, DwgEntityKind.Circle, "A-WALL", 8000, 3000, 0, 1000);
        AssertGeometry(doc, 0x2DF, DwgEntityKind.Solid, "A-WALL",
            7500, 500, 0, 9500, 500, 0, 7500, 1500, 0, 9500, 1500, 0);

        (ulong Handle, string Type, double Measurement)[] dimensions =
        [
            (0x2E1, "DIMENSION_LINEAR", 10000),
            (0x2EF, "DIMENSION_LINEAR", 6000),
            (0x2FC, "DIMENSION_LINEAR", 4000),
            (0x309, "DIMENSION_ALIGNED", 3605.551275463989),
            (0x317, "DIMENSION_RADIUS", 1000),
            (0x329, "DIMENSION_DIAMETER", 2000),
            (0x33F, "DIMENSION_ANG2LN", 0.4636476090008059),
            (0x357, "DIMENSION_ORDINATE", 6000),
        ];
        foreach (var (handle, type, measurement) in dimensions)
        {
            var entity = Entity(doc, handle, DwgEntityKind.Dimension, "A-DIMS");
            Assert.Equal(type, entity.TypeName);
            Assert.Equal(measurement, entity.Dimension!.ActualMeasurement, 6);
        }

        // The strings of the anonymous dimension blocks. U+2205 is stored as a character, the degree sign as an escape.
        (ulong Handle, string Text)[] labels =
        [
            (0x2EB, "10000"), (0x2F8, "6000"), (0x305, "4000"), (0x312, "3605,55"), (0x323, "R1000"),
            (0x338, "\u22052000"), (0x350, "27\\U+00B0"), (0x35C, "6000"),
        ];
        foreach (var (handle, text) in labels)
        {
            Assert.Equal(text, Entity(doc, handle, DwgEntityKind.MText, "A-DIMS").Text);
        }

        Assert.Equal("27\u00B0", doc.Entities.Single(entity => entity.Handle == 0x350).PlainText);
        Assert.Equal(new ulong[] { 0x362, 0x381, 0x385 },
            doc.Entities.Where(entity => entity.Kind == DwgEntityKind.Viewport).Select(entity => entity.Handle).Order());
    }

    [Fact(Skip = Pending)]
    public void Open_DecodesBlocksAttributesAndHatches()
    {
        var doc = Open(BlocksAndHatches);

        AssertLayers(doc, "0", "Defpoints");
        Assert.Contains(doc.Blocks, block => block.Name == "PLAIN");
        Assert.Contains(doc.Blocks, block => block.Name == "TAGGED");
        AssertModelSpace(doc, 0x2E5, 0x2E6, 0x2E7, 0x2EA, 0x2EB, 0x2F2, 0x2F8, 0x2F9, 0x2FA, 0x2FB, 0x2FD, 0x30B,
            0x31A, 0x31B);

        var scaled = Entity(doc, 0x2E6, DwgEntityKind.Insert, "0");
        Assert.Equal("PLAIN", scaled.BlockName);
        Assert.Equal(new DwgPoint3D(50, 20, 0), scaled.Insert!.InsertionPoint);
        Assert.Equal(new DwgPoint3D(2, 2, 2), scaled.Insert.Scale);
        Assert.Equal(Radians(30), scaled.Insert.Rotation, 9);

        var tagged = Entity(doc, 0x2E7, DwgEntityKind.Insert, "0");
        Assert.Equal("TAGGED", tagged.BlockName);
        var attribute = Assert.Single(tagged.Attributes);
        Assert.Equal((0x2E9UL, "MARK", "B7"), (attribute.Handle, attribute.Attrib?.Tag, attribute.Text));
        var definition = Entity(doc, 0x2E3, DwgEntityKind.AttDef, "0");
        Assert.Equal(("MARK", "Mark", "A1"), (definition.Attrib?.Tag, definition.Attrib?.Prompt, definition.Text));

        var pattern = Entity(doc, 0x2F2, DwgEntityKind.Hatch, "0").Hatch!;
        Assert.Equal(("ANSI31", false, 1), (pattern.PatternName, pattern.IsSolidFill, pattern.Loops.Count));
        var solid = Entity(doc, 0x2F8, DwgEntityKind.Hatch, "0").Hatch!;
        Assert.Equal(("SOLID", true, 1), (solid.PatternName, solid.IsSolidFill, solid.Loops.Count));

        Assert.Equal(60, Entity(doc, 0x2FD, DwgEntityKind.Dimension, "0").Dimension!.ActualMeasurement, 6);
        Assert.Equal(67.0820393249937, Entity(doc, 0x30B, DwgEntityKind.Dimension, "0").Dimension!.ActualMeasurement, 6);
        Assert.Equal("BASIC TEXT 2004", Entity(doc, 0x31A, DwgEntityKind.Text, "0").Text);
        Assert.Equal("BASIC MTEXT", Entity(doc, 0x31B, DwgEntityKind.MText, "0").Text);
    }

    private static DwgDocument Open(string fileName) =>
        DwgDocument.Open(TestFiles.PublicDrawing(fileName), new DwgReaderOptions { VerifyChecksums = true });

    private static DateTime Utc(string value) =>
        DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;

    private static void AssertWithin(DateTime expected, DateTime? actual, TimeSpan tolerance)
    {
        Assert.NotNull(actual);
        Assert.InRange((actual.Value - expected).Duration(), TimeSpan.Zero, tolerance);
    }

    private static double Radians(double degrees) => degrees * Math.PI / 180;

    private static void AssertLayers(DwgDocument doc, params string[] names) =>
        Assert.Equal(names, doc.Layers.Select(layer => layer.Name).Order(StringComparer.Ordinal));

    // Not through DwgBlockInfo.OwnedEntityHandles: the DXF handles are in ascending order, and IsModelSpace also
    // holds for the BLOCK and ENDBLK records of model space, which DXF does not list among the entities.
    private static void AssertModelSpace(DwgDocument doc, params ulong[] handles) =>
        Assert.Equal(handles, doc.Entities
            .Where(entity => entity.IsModelSpace && entity.Kind is not (DwgEntityKind.Block or DwgEntityKind.EndBlk))
            .Select(entity => entity.Handle)
            .Order());

    private static DwgEntity Entity(DwgDocument doc, ulong handle, DwgEntityKind kind, string layer)
    {
        var entity = Assert.Single(doc.Entities, candidate => candidate.Handle == handle);
        Assert.Equal(kind, entity.Kind);
        Assert.Equal(layer, entity.LayerName);
        return entity;
    }

    private static DwgEntity AssertGeometry(DwgDocument doc, ulong handle, DwgEntityKind kind, string layer,
        params double[] expected)
    {
        var entity = Entity(doc, handle, kind, layer);
        var actual = Assert.IsType<double[]>(entity.Geometry);
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], 6);
        }

        return entity;
    }
}
