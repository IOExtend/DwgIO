using System.Buffers.Binary;
using System.Text.Json;
using DwgIO.Cli;
using Xunit;

namespace DwgIO.Tests;

public sealed class DwgClassTableTests
{
    private static readonly string[] AutoCad2007DxfClasses =
    [
        "ACDBDICTIONARYWDFLT", "DICTIONARYVAR", "TABLESTYLE", "MATERIAL", "VISUALSTYLE", "SCALE", "MLEADERSTYLE",
        "CELLSTYLEMAP", "EXACXREFPANELOBJECT", "NPOCOLLECTION", "LAYER_INDEX", "SPATIAL_INDEX", "IDBUFFER",
        "ACDBSECTIONVIEWSTYLE", "ACDBDETAILVIEWSTYLE", "SORTENTSTABLE",
    ];

    [Theory]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void ClassTableMatchesNormalOpenAndCliJson(string fileName)
    {
        string path = TestFiles.PublicDrawing(fileName);
        var classes = DwgDocument.ReadClassTable(path);
        Assert.Equal(DwgDocument.Open(path).Classes.Select(Values), classes.Select(Values));

        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run(["classes", path], output, error));
        Assert.Empty(error.ToString());
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal(classes.Select(c => c.DxfName),
            result.RootElement.EnumerateArray().Select(c => c.GetProperty("dxfName").GetString()));
        Assert.Equal(500, result.RootElement[0].GetProperty("classNumber").GetInt32());
    }

    [Fact]
    [Trait("Category", "Fixtures")]
    public void Public2007ClassTableDoesNotEnableDrawingOpen()
    {
        var classes = AssertClassTableOnly(TestFiles.PublicDrawing("autocad-basics-ac1021.dwg"), 18);
        // AutoCAD's own DXF of this drawing lists these classes in this order, without ACDBPLACEHOLDER and LAYOUT.
        Assert.Equal(AutoCad2007DxfClasses,
            classes.Select(c => c.DxfName).Where(name => name is not ("ACDBPLACEHOLDER" or "LAYOUT")));

        // LibreDWG test/test-data/example_2007.dwg stays outside the repository; it is checked too when configured.
        if (Environment.GetEnvironmentVariable("DWGIO_AC1021_CLASS_FIXTURE") is { Length: > 0 } external)
            AssertClassTableOnly(external, 35);
    }

    private static IReadOnlyList<DwgIO.Model.DwgClassInfo> AssertClassTableOnly(string path, int count)
    {
        Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(path));

        var classes = DwgDocument.ReadClassTable(path);
        Assert.Equal(count, classes.Count);
        Assert.Equal(("ACDBDICTIONARYWDFLT", "AcDbDictionaryWithDefault", "ObjectDBX Classes"),
            (classes[0].DxfName, classes[0].CppClassName, classes[0].AppName));

        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run(["classes", path], output, error));
        Assert.Empty(error.ToString());
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal(count, result.RootElement.GetArrayLength());
        return classes;
    }

    [Theory]
    [InlineData(16, "cover 16")]
    [InlineData(20, "exceeding the 20 stored bytes")]
    public void ShortStoredClassPageIsAParseError(int storedLength, string reason)
    {
        byte[] section = SyntheticClassDrawing.ClassSection(2018,
            ("ObjectDBX Classes", "AcDbScale", "SCALE"));
        byte[] file = SyntheticClassDrawing.R2004File(section, storedLength);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadClassTable(path));
            Assert.Contains("AcDb:Classes", error.Message, StringComparison.Ordinal);
            Assert.Contains(reason, error.Message, StringComparison.Ordinal);

            using var output = new StringWriter();
            using var cliError = new StringWriter();
            Assert.Equal(DwgExitCodes.ParseError, Program.Run(["classes", path], output, cliError));
            Assert.Empty(output.ToString());
            Assert.Contains("AcDb:Classes", cliError.ToString(), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("AC1024", 4, 20)]
    [InlineData("AC1024", 4, 23)]
    [InlineData("AC1032", 0, 20)]
    [InlineData("AC1032", 0, 23)]
    public void IncompleteClassHeaderWithZeroSizeIsAParseError(string versionMagic, int maintenanceVersion, int storedLength)
    {
        byte[] file = SyntheticClassDrawing.R2004File(
            EmptyClassSection(24), storedLength, versionMagic, (byte)maintenanceVersion);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            var exception = Assert.Throws<DwgException>(() => DwgDocument.ReadClassTable(path));
            Assert.Contains("AcDb:Classes", exception.Message, StringComparison.Ordinal);
            Assert.Contains($"exceeding the {storedLength} stored bytes", exception.Message, StringComparison.Ordinal);

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.ParseError, Program.Run(["classes", path], output, error));
            Assert.Empty(output.ToString());
            Assert.Contains(exception.Message, error.ToString(), StringComparison.Ordinal);

            var doc = DwgDocument.Open(path);
            Assert.Empty(doc.Classes);
            Assert.Contains(doc.Diagnostics, diagnostic => diagnostic.Contains(exception.Message, StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("AC1024", 3, 20)]
    [InlineData("AC1024", 4, 24)]
    [InlineData("AC1032", 0, 24)]
    public void CompleteClassHeaderWithZeroSizeIsAnEmptyClassTable(string versionMagic, int maintenanceVersion, int headerSize)
    {
        byte[] file = SyntheticClassDrawing.R2004File(
            EmptyClassSection(headerSize), headerSize, versionMagic, (byte)maintenanceVersion);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            Assert.Empty(DwgDocument.ReadClassTable(path));

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.Ok, Program.Run(["classes", path], output, error));
            Assert.Empty(error.ToString());
            Assert.Equal("[]", output.ToString().Trim());

            var doc = DwgDocument.Open(path);
            Assert.Empty(doc.Classes);
            Assert.DoesNotContain(doc.Diagnostics, diagnostic => diagnostic.Contains("AcDb:Classes", StringComparison.Ordinal));
        });
    }

    private static byte[] EmptyClassSection(int headerSize)
    {
        byte[] section = new byte[headerSize];
        Convert.FromHexString("8DA1C4B8C4A9F8C5C0DCF45FE7CFB68A").CopyTo(section, 0);
        return section;
    }

    [Fact]
    public void Synthetic2007ClassTableDecodesValuesAndCliJsonWithoutOpeningTheDrawing()
    {
        byte[] section = SyntheticClassDrawing.ClassSection(2007,
            ("ObjectDBX Classes", "AcDbScale", "SCALE"));
        byte[] file = SyntheticClassDrawing.R2007File(section);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(path));

            var classes = DwgDocument.ReadClassTable(path);
            var cls = Assert.Single(classes);
            Assert.Equal(500, cls.ClassNumber);
            Assert.Equal("SCALE", cls.DxfName);
            Assert.Equal("AcDbScale", cls.CppClassName);
            Assert.Equal("ObjectDBX Classes", cls.AppName);
            Assert.Equal(0x1F3, cls.ItemClassId);
            Assert.False(cls.IsEntity);

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.Ok, Program.Run(["classes", path], output, error));
            Assert.Empty(error.ToString());
            using var result = JsonDocument.Parse(output.ToString());
            var entry = Assert.Single(result.RootElement.EnumerateArray());
            Assert.Equal(500, entry.GetProperty("classNumber").GetInt32());
            Assert.Equal("SCALE", entry.GetProperty("dxfName").GetString());
            Assert.Equal("AcDbScale", entry.GetProperty("cppClassName").GetString());
            Assert.Equal("ObjectDBX Classes", entry.GetProperty("appName").GetString());
        });
    }

    [Fact]
    public void Synthetic2007ClassTableWithDeclaredBitSizeInsideMaximumClassNumberIsAParseError()
    {
        byte[] section = SyntheticClassDrawing.ClassSection(2007,
            ("ObjectDBX Classes", "AcDbScale", "SCALE"));
        // End the declared data stream inside the packed maximum class number (bit 40 is zero),
        // while the stored section still contains the whole class record after it.
        BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(20), 41);
        byte[] file = SyntheticClassDrawing.R2007File(section);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            var exception = Assert.Throws<DwgException>(() => DwgDocument.ReadClassTable(path));
            Assert.Contains("Bit stream exhausted", exception.Message, StringComparison.Ordinal);

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.ParseError, Program.Run(["classes", path], output, error));
            Assert.Empty(output.ToString());
            Assert.Contains("Bit stream exhausted", error.ToString(), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void SyntheticR2010ClassTableReadsBothSizeWordLayouts(int maintenanceVersion)
    {
        byte[] section = SyntheticClassDrawing.ClassSection(2010, maintenanceVersion,
            ("ObjectDBX Classes", "AcDbScale", "SCALE"));
        byte[] file = SyntheticClassDrawing.R2004File(
            section, section.Length, "AC1024", (byte)maintenanceVersion);
        SyntheticClassDrawing.WithFile(file, path =>
        {
            var classes = DwgDocument.ReadClassTable(path);
            var cls = Assert.Single(classes);
            Assert.Equal(500, cls.ClassNumber);
            Assert.Equal("SCALE", cls.DxfName);
            Assert.Equal("AcDbScale", cls.CppClassName);
            Assert.Equal("ObjectDBX Classes", cls.AppName);
            Assert.Equal("SCALE", Assert.Single(DwgDocument.Open(path).Classes).DxfName);

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.Ok, Program.Run(["classes", path], output, error));
            Assert.Empty(error.ToString());
            using var result = JsonDocument.Parse(output.ToString());
            var entry = Assert.Single(result.RootElement.EnumerateArray());
            Assert.Equal("SCALE", entry.GetProperty("dxfName").GetString());
        });
    }

    private static object Values(DwgIO.Model.DwgClassInfo item) => new
    {
        item.ClassNumber, item.ProxyFlags, item.AppName, item.CppClassName, item.DxfName,
        item.WasZombie, item.ItemClassId, item.InstanceCount, item.DwgVersion, item.MaintVersion,
    };
}
