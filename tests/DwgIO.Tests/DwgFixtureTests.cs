using System.Text;
using System.Text.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// Smoke tests against committed public and optional private DWG files located by <see cref="TestFiles"/>.
/// Each test runs once per release it applies to, checks every file of that release and reports all failing
/// files at once. Releases without full entity support (R13 to R2000) take only the tests that list them.
/// </summary>
[Trait("Category", "Fixtures")]
public class DwgFixtureTests
{
    private const string R2004Polylines = "polylines-ac1018.dwg";
    private const string R2004Primitives = "primitives-ac1018.dwg";
    private const string R2004SymbolTables = "symbol-tables-ac1018.dwg";
    private const string R2004Curves = "curves-ac1018.dwg";
    private const string R2004Leaders = "leaders-ac1018.dwg";
    private const string R2004Dimensions = "dimensions-ac1018.dwg";
    private const string R2004Hatches = "hatches-ac1018.dwg";

    internal const string R13Drawing = "usfs-bar-graph-ac1012.dwg";
    internal const string R14Drawing = "inventory-ac1014.dwg";
    internal const string R2000Drawing = "floor-plan-ac1015.dwg";

    private static readonly string[] ReleasesWithMetadataSections = ["AC1018", "AC1021", "AC1024", "AC1027", "AC1032"];
    private static readonly string[] SupportedReleases = ["AC1015", .. ReleasesWithMetadataSections];

    // The committed drawing each of these releases must have; the others have autocad-basics-<release>.dwg.
    private static readonly Dictionary<string, string> LegacyDrawings = new()
    {
        ["AC1012"] = R13Drawing,
        ["AC1014"] = R14Drawing,
        ["AC1015"] = R2000Drawing,
    };

    // A drawing with one of these headers is checked under its own release, or not at all.
    private static readonly string[] KnownVersions = [.. SupportedReleases, "AC1012", "AC1014"];

    public static IEnumerable<object[]> Releases => SupportedReleases.Select(release => new object[] { release });

    /// <summary>The releases from R2004 on: R2000 drawings have no summary or application information sections.</summary>
    public static IEnumerable<object[]> MetadataReleases => ReleasesWithMetadataSections.Select(release => new object[] { release });

    public static IEnumerable<object[]> ReleasesFromR13 => KnownVersions.Select(release => new object[] { release });

    /// <summary>Runs <paramref name="check"/> on every fixture of <paramref name="release"/> and fails with one line per
    /// failing file (name only, never the full path). The check returns false when a file legitimately lacks what it
    /// needs (an optional section), but the committed drawing required for the release must have it: a missing
    /// fixture or a check with nothing to check fails instead of being skipped. A drawing of another known release
    /// is left out; a file with any other header runs under every release, so one that is not a drawing is
    /// reported.</summary>
    internal static void CheckAll(string release, Func<string, bool> check, string requirement,
        IEnumerable<string>? files = null)
    {
        string required = TestFiles.PublicDrawing(
            LegacyDrawings.GetValueOrDefault(release) ?? $"autocad-basics-{release.ToLowerInvariant()}.dwg");
        bool requiredChecked = false;
        var failures = new List<string>();
        foreach (string path in files ?? TestFiles.DwgFiles())
        {
            try
            {
                string magic = ReadMagic(path);
                if (magic != release && KnownVersions.Contains(magic)) continue;
                bool applies = check(path);
                if (path == required) requiredChecked = applies;
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(path)}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.True(requiredChecked, $"{Path.GetFileName(required)} was not checked: it needs {requirement}.");
    }

    [Fact]
    public void CheckAll_ReportsFileThatIsNotADrawing()
    {
        string path = Path.Join(Path.GetTempPath(), $"not-a-drawing-{Guid.NewGuid():N}.dwg");
        try
        {
            File.WriteAllText(path, "This file is not a DWG drawing.");
            string required = TestFiles.PublicDrawing("autocad-basics-ac1018.dwg");
            var error = Assert.Throws<Xunit.Sdk.TrueException>(() => CheckAll("AC1018",
                file => DwgDocument.Open(file).FileSize > 0, "a readable container", [required, path]));
            Assert.Contains($"{Path.GetFileName(path)}: DwgUnsupportedVersionException", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void CheckAll(string release, Action<string> check) =>
        CheckAll(release, path => { check(path); return true; }, "a readable container");

    private static string ReadMagic(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[6];
        return Encoding.ASCII.GetString(magic[..stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false)]);
    }

    /// <summary>True when the section exists and its payload is not encrypted, i.e. the reader is expected to parse it.</summary>
    private static bool HasReadableSection(DwgDocument doc, string name) =>
        doc.Sections.Any(s => s.Name == name && s.Encryption != 1);

    private static string Diagnostics(DwgDocument doc) => string.Join(" | ", doc.Diagnostics);

    [Theory]
    [InlineData("AC1018", R2004Primitives)]
    [InlineData("AC1024", "primitives-ac1024.dwg")]
    [InlineData("AC1027", "primitives-ac1027.dwg")]
    [InlineData("AC1032", "primitives-ac1032.dwg")]
    public void PublicDrawing_DecodesAuthoredPrimitives(string signature, string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName), new DwgReaderOptions { VerifyChecksums = true });

        Assert.Equal(signature, doc.Version.Magic);
        Assert.Equal(4, doc.Entities.Count(entity => entity.Geometry is not null));
        using var json = JsonDocument.Parse(doc.ToJson());
        var jsonEntities = json.RootElement.GetProperty("entities");
        AssertGeometry(doc, jsonEntities, DwgEntityKind.Line, [1, 2, 3, 4, 6, 8]);
        AssertGeometry(doc, jsonEntities, DwgEntityKind.Arc, [-3, 7, 2, 5, Math.PI / 6, Math.PI / 2]);
        AssertGeometry(doc, jsonEntities, DwgEntityKind.Circle, [7, -2, 1, 4]);
        AssertGeometry(doc, jsonEntities, DwgEntityKind.Point, [-5, -6, 9]);

        // The layer pointer sits in the trailing handle stream, so it resolves only when the reader finds where
        // that stream starts (R2000–R2007: the object size after the type code; R2010+: the leading size).
        var layer0 = Assert.Single(doc.Layers, layer => layer.Name == "0");
        Assert.All(
            doc.Entities.Where(entity => entity.Geometry is not null),
            entity => Assert.Equal(layer0.Handle, entity.LayerHandle));
    }

    [Fact]
    public void PublicR2004Drawing_DecodesEntitiesWithoutDiagnostics()
    {
        // The pinned writer's metadata sections carry diagnostics of their own (AppInfo, FileDepList and
        // RevHistory). Entity decoding does not use them, so they are not read.
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(R2004Primitives),
            new DwgReaderOptions { VerifyChecksums = true, ReadMetadata = false });

        Assert.Empty(doc.Diagnostics);
        // Four primitives, the Paper Space viewport and the two block delimiter pairs.
        Assert.Equal(9, doc.Entities.Count);
        Assert.All(doc.Entities.Where(entity => entity.Geometry is not null), entity =>
        {
            Assert.Equal(256, entity.ColorIndex); // BYLAYER
            Assert.Equal(1.0, entity.LineTypeScale);
            Assert.Equal((short)-1, entity.LineWeight); // BYLAYER
            Assert.False(entity.IsInvisible);
        });
    }

    [Fact]
    public void PublicR2004Drawing_ReadsSummaryStringsAndDates()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(R2004Primitives));

        // The writer leaves every summary string empty (stored as a count of 1 and a NUL) and stamps the
        // same creation time as the auxiliary header.
        var summary = Assert.IsType<DwgSummaryInfo>(doc.SummaryInfo);
        Assert.Equal(string.Empty, summary.Title);
        Assert.Equal(string.Empty, summary.LastSavedBy);
        Assert.NotNull(doc.AuxHeader?.CreatedUtc);
        Assert.NotNull(summary.CreatedUtc);
        Assert.InRange((summary.CreatedUtc.Value - doc.AuxHeader.CreatedUtc.Value).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Equal(summary.CreatedUtc, summary.ModifiedUtc);
    }

    private static void AssertGeometry(DwgDocument document, JsonElement jsonEntities, DwgEntityKind kind, double[] expected)
    {
        var entity = Assert.Single(document.Entities, entity => entity.Kind == kind);
        var geometry = Assert.IsType<double[]>(entity.Geometry);
        var jsonEntity = Assert.Single(jsonEntities.EnumerateArray(),
            entry => entry.GetProperty("kind").GetString() == kind.ToString());
        var jsonGeometry = jsonEntity.GetProperty("geometry");
        Assert.Equal(expected.Length, geometry.Length);
        Assert.Equal(expected.Length, jsonGeometry.GetArrayLength());
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], geometry[i], precision: 10);
            Assert.Equal(Math.Round(expected[i], 6), jsonGeometry[i].GetDouble());
        }
    }

    [Theory]
    [MemberData(nameof(Releases))]
    public void Open_ParsesSectionMap(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path);

        Assert.True(doc.FileSize > 0);
        Assert.NotEmpty(doc.Sections);
        if (doc.Version.Family is DwgContainerFamily.R2007 or DwgContainerFamily.R13R15)
        {
            Assert.Null(doc.ContainerHeader); // R2007 has a header of another layout, R13 to R2000 have none
        }
        else
        {
            Assert.Equal("AcFssFcAJMB", doc.ContainerHeader?.FileId);
        }

        Assert.True(doc.PageCount > 0 || doc.Version.Family == DwgContainerFamily.R13R15); // R13 to R2000 have no pages
    });

    [Theory]
    [MemberData(nameof(ReleasesFromR13))]
    public void ReadSection_AcDbHeader_Decodes(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path);

        var header = doc.ReadSection("AcDb:Header");
        var expectedSize = doc.Sections.Single(s => s.Name == "AcDb:Header").Size;
        Assert.Equal(expectedSize, header.LongLength);
        Assert.True(header.Length > 0);
    });

    [Theory]
    [MemberData(nameof(ReleasesFromR13))]
    public void CrcVerification_PassesOnRealFiles(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path, new DwgReaderOptions { VerifyChecksums = true });

        // The R2007 container throws on a header CRC mismatch when checksums are verified, and the R13 to R2000
        // container on a locator table mismatch.
        Assert.True(doc.Version.Family is DwgContainerFamily.R2007 or DwgContainerFamily.R13R15
            || doc.ContainerHeader!.HeaderCrcValid, "header CRC mismatch");
        doc.ReadSection("AcDb:Header");
        doc.ReadSection("AcDb:Classes");
        if (doc.Version.Family == DwgContainerFamily.R13R15)
        {
            // A wrong object map or record CRC does not throw: what it covers is left out of the inventory.
            Assert.Equal(DwgDocument.Open(path).Objects.Count, doc.Objects.Count);
        }
    });

    [Theory]
    [MemberData(nameof(ReleasesFromR13))]
    public void ClassCodedObjects_ResolveToAClass(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path);
        var codes = doc.Objects.Select(o => o.TypeCode).Where(code => code >= 500).Distinct().ToArray();
        if (codes.Length == 0 || !HasReadableSection(doc, "AcDb:Classes"))
        {
            // The committed R13 drawing has no custom class, so there is nothing it has to resolve.
            return release == "AC1012";
        }

        var numbers = doc.Classes.Select(c => c.ClassNumber).ToHashSet();
        var unresolved = codes.Where(code => !numbers.Contains(code)).ToArray();
        Assert.True(unresolved.Length == 0,
            $"{unresolved.Length} class-coded object type(s) have no class; diagnostics: {Diagnostics(doc)}");
        return true;
    }, "an object with a class type code");

    [Theory]
    [MemberData(nameof(MetadataReleases))]
    public void SummaryInfo_ParsesWhenPresent(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path);
        if (!HasReadableSection(doc, "AcDb:SummaryInfo"))
        {
            return false;
        }

        Assert.True(doc.SummaryInfo is not null, $"AcDb:SummaryInfo present but not parsed; diagnostics: {Diagnostics(doc)}");
        Assert.True(doc.SummaryInfo.CreatedUtc is null || doc.SummaryInfo.CreatedUtc.Value.Year is >= 1990 and <= 2100,
            $"implausible create date {doc.SummaryInfo.CreatedUtc}");
        Assert.True(doc.SummaryInfo.ModifiedUtc is null || doc.SummaryInfo.ModifiedUtc.Value.Year is >= 1990 and <= 2100,
            $"implausible modified date {doc.SummaryInfo.ModifiedUtc}");
        return true;
    }, "a readable AcDb:SummaryInfo section");

    [Theory]
    [MemberData(nameof(MetadataReleases))]
    public void AppInfo_IdentifiesProducer(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path);
        if (!HasReadableSection(doc, "AcDb:AppInfo"))
        {
            return false;
        }

        // The pinned R2004 writer produced a malformed AppInfo string in these specific public fixtures.
        if (doc.AppInfo is null && Path.GetFileName(path) is (R2004Primitives or R2004SymbolTables or R2004Curves or R2004Leaders or R2004Dimensions or R2004Hatches
                or "block-references-ac1018.dwg")
            && File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(TestFiles.PublicDrawing(Path.GetFileName(path)))))
        {
            Assert.Contains("AcDb:AppInfo: Metadata section truncated.", doc.Diagnostics);
            return true;
        }

        // The committed polyline fixture has the same malformed string.
        if (doc.AppInfo is null && Path.GetFileName(path) is R2004Polylines
            && File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(TestFiles.PublicDrawing(R2004Polylines))))
        {
            Assert.Contains("AcDb:AppInfo: Metadata section truncated.", doc.Diagnostics);
            return true;
        }

        Assert.True(doc.AppInfo is not null, $"AcDb:AppInfo present but not parsed; diagnostics: {Diagnostics(doc)}");
        Assert.Equal("AppInfoDataList", doc.AppInfo.Name);
        return true;
    }, "a readable AcDb:AppInfo section");

    [Theory]
    [MemberData(nameof(ReleasesFromR13))]
    public void HandleMap_AndObjectInventory_AreConsistent(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path);
        var diagnostics = Diagnostics(doc);
        Assert.True(doc.HandleMap is not null, $"handle map null; diagnostics: {diagnostics}");
        Assert.True(doc.HandleMap.Count > 0, "empty handle map");

        // Objects sit inside the decompressed AcDbObjects section; at least 99% of their handles
        // resolve through the map (some objects are absent from the map), and the two counts
        // agree within about 1%.
        var acDbObjects = doc.Sections.Single(s => s.Name == "AcDb:AcDbObjects");
        Assert.True(doc.Objects.Count > 0, $"object inventory empty; diagnostics: {diagnostics}");
        int mapped = doc.Objects.Count(o => doc.HandleMap.Find(o.Handle) is not null);
        Assert.True(mapped >= doc.Objects.Count * 99 / 100,
            $"only {mapped}/{doc.Objects.Count} object handles resolved; diagnostics: {diagnostics}");
        int missing = DwgDocument.CountUnreachedObjects(doc.Objects, doc.HandleMap);
        Assert.True(missing <= doc.HandleMap.Count / 100 + 64,
            $"inventory missed {missing} of {doc.HandleMap.Count} handle-map entries; diagnostics: {diagnostics}");
        if (missing > 0)
        {
            Assert.Contains($"{missing} of {doc.HandleMap.Count} handle-map entries were unreached", diagnostics, StringComparison.Ordinal);
        }

        Assert.True(doc.Objects.Count <= doc.HandleMap.Count * 102 / 100 + 64,
            $"inventory {doc.Objects.Count} far exceeds handle map {doc.HandleMap.Count}");
        Assert.All(doc.Objects, o =>
            Assert.True(o.StreamOffset >= 0 && o.StreamOffset < acDbObjects.Size));
    });

    [Theory]
    [MemberData(nameof(MetadataReleases))]
    public void AppInfoHistory_PreservesTheRawSection(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path, new DwgReaderOptions { ReadObjects = false });
        if (!HasReadableSection(doc, "AcDb:AppInfoHistory"))
        {
            return false;
        }

        Assert.Equal(doc.ReadSection("AcDb:AppInfoHistory"), doc.AppInfoHistory.ToArray());
        return true;
    }, "a readable AcDb:AppInfoHistory section");

    [Theory]
    [MemberData(nameof(ReleasesFromR13))]
    public void Preview_HasImageWhenSectionPresent(string release) => CheckAll(release, path =>
    {
        var doc = DwgDocument.Open(path);
        if (!HasReadableSection(doc, "AcDb:Preview"))
        {
            return false;
        }

        Assert.True(doc.Preview is not null, $"AcDb:Preview present but not parsed; diagnostics: {Diagnostics(doc)}");

        // A preview section may still lack a usable image when its directory is absent,
        // points outside the section, or does not describe a recognised image format.
        if (doc.Preview.ImageKind != DwgPreviewImageKind.None)
        {
            Assert.True(doc.Preview.HasImage, $"preview kind {doc.Preview.ImageKind} but no bytes");
            Assert.True(doc.Preview.ImageBytes.Length > 8);
        }

        return true;
    }, "a readable AcDb:Preview section");
}
