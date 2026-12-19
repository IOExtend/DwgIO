using System.IO.Compression;
using DwgIO.Cli;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public sealed class DwgStoredHeaderTests
{
    // A synthetic envelope built from the HeaderLayoutTests R2007 sample. It has one
    // uncompressed AcDb:Header section, uncompressed maps and no object or handle-map pages.
    private const string Synthetic2007 =
        "H4sIAAAAAAACA+2Vf0icdRzHX+fj7Uyenc8pzh8TfTyr2ahQD0dbrO6ydKuIUs/CBbv5C3djBLkg3JCv2mLEEGsI9dcORrSI6I+iFmFeraCiMX"
        + "MLykUcbVDUHxutQpo/ep9ntKQoo0FUH+7zvHh/ns99f32+PJ9IQ21NXS2XWzn/EPOsIPcCzMPC4u/PWD/kXqm1/BW7BNl/xzg1K4xb/LdsdIX5"
        + "WSsZ59JDBD+htZ4XUjw+z8gGHryR785wZyHPOUzv4vS11O3lfCvnZ3htG/8bJ70E97Y4pqLFDVZFXTMX5ZbPo9nmpmh22/OtnvB247m4DwK9eK"
        + "xjJAL3cEPBbjFEYcv2HLekloOdFm4+2H0QC1yPPVyEWyBtcZvR9c6Rlxb4GFXMsiqotiawAlHlTG7NssZMrtXIo9bVejnFPmut6BK2qsEpLZ0u"
        + "yI7hDDJdlcDjVFMVyudFR3ei5Un8zsflpjNa5HcqU6YvR7oOhm1xmNgh1+dz3jsYPlL3hdexSZ0axBs4SqpvCtsxJI4PefICW5McGX3VDmDcQ7"
        + "DagcRZ8BfpWKqki3IwIZNrl5BI6L03AMmXFRfdi2muItng5voDBbFkqAVbZ+LGQqwmhCHNelzW2TbnYobTePmQlNyWhxd5wnV5f7OfOTemiK1p"
        + "E3KvPCXXkW65G9/GH3jLhbloB9F65B166HX0MobTleygTE+f+BUZvfjRDHZkCl3Yjucl7aCxiwENf1d/F+8WapaRLsxAOqFrceYp2omJt9PDO+"
        + "J9D/RQXaFVPdFD6/2wx+rBMwlmvB3i0Hpzb3pSTEpsgx3jvRgV8ZnBXq7SQkrblLdRA80puVnME98Wv49TdlR//SxOKk96j+KHxcn40s2Ms0rr"
        + "HxyKM5OW3Yrfm96HqH3QGMejfST74wxoH4z8COl9eFWqXZvhIwPHXPzlBne/DnCb9GHxuBgSQxmWi01iqlb6A8UtUXWhTRxfg2+tITJYyWz6UK"
        + "OV8Lo4W5k586HKReSzRpVWfo3iabpLpBJH41nigSyDo7xMPLjUEERd/FWBIPvVfWbCwcyHbb3ywsp7Svprg88J4i01zByQLlZ8XlwQbxUnjOoR"
        + "ZFOhdLF0hbg++Ms8Eb1fFyT3guFMw7cTjzWPRRINb5x9Zeep3U1Lzafpd5pQ8TKdvawXR+jUPelgE1voZoduUDcP/0bT/jn/j+a7wlaSc+5Eqn"
        + "nn0z2f1j3y7DVfvjlr/Xp5C8tazsK/q0WfTLZ1j13XP7MhFZn45o6ykp8AwcuwVHoKAAA=";

    [Fact]
    public void HeaderOnlyReadsSyntheticR2007WithoutAnyObjects()
    {
        var folder = Directory.CreateTempSubdirectory("dwg-header-2007-");
        try
        {
            string path = Path.Combine(folder.FullName, "header-only.dwg");
            using (var input = new MemoryStream(Convert.FromBase64String(Synthetic2007)))
            using (var gzip = new GZipStream(input, CompressionMode.Decompress))
            using (var output = File.Create(path))
                gzip.CopyTo(output);

            Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(path));
            var header = DwgDocument.ReadStoredHeaderVariables(path);
            Assert.Equal(DwgInsUnits.Millimeters, header.InsUnits);
            Assert.Equal(new DwgPoint3D(-10, -20, -1), header.ExtMin);
            Assert.Equal(new DwgPoint3D(1852.25, 111.5, 5.25), header.ExtMax);
            Assert.Equal(0x1234UL, header.Handseed);
            Assert.Equal(0x10UL, header.Handles.CurrentLayer);
            Assert.Contains("Current layer: (handle=10)", InspectHeader(path), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("primitives-ac1018.dwg")]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void StoredHeaderMatchesValuesFromNormalOpen(string fileName)
    {
        string path = TestFiles.PublicDrawing(fileName);
        var normal = Assert.IsType<DwgHeaderVariables>(DwgDocument.Open(path).HeaderVariables);
        var stored = DwgDocument.ReadStoredHeaderVariables(path);
        Assert.Equal(normal.InsUnits, stored.InsUnits);
        Assert.Equal(normal.ExtMin, stored.ExtMin);
        Assert.Equal(normal.ExtMax, stored.ExtMax);
        Assert.Equal(normal.Handseed, stored.Handseed);
        Assert.Equal(normal.Handles.CurrentLayer, stored.Handles.CurrentLayer);
        Assert.Null(stored.Measurement);
        Assert.Contains($"insunits={stored.InsUnits}", InspectHeader(path), StringComparison.Ordinal);
    }

    [Public2007HeaderFixture]
    public void StoredHeaderInspectionDoesNotEnableNormalOpenFor2007()
    {
        string path = Environment.GetEnvironmentVariable(Public2007HeaderFixtureAttribute.Variable)!;
        // LibreDWG example_2007.dwg; values independently read from its DWG header.
        Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(path));
        var header = DwgDocument.ReadStoredHeaderVariables(path);
        Assert.Equal(DwgInsUnits.Millimeters, header.InsUnits);
        Assert.Equal(new DwgPoint3D(-2680430.068109198, -1672547.1795475574, -299.28904508201015), header.ExtMin);
        Assert.Equal(new DwgPoint3D(860276.0217899824, 1053820.5150690218, 299.28904508200895), header.ExtMax);
        Assert.Equal(0x8AUL, header.Handles.CurrentLayer);
        string output = InspectHeader(path);
        Assert.Contains("Stored model extents:", output, StringComparison.Ordinal);
        Assert.Contains("Current layer: (handle=8A)", output, StringComparison.Ordinal);
    }

    private static string InspectHeader(string path)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run(["inspect", path, "--header-only"], output, error));
        Assert.Empty(error.ToString());
        return output.ToString();
    }

    private sealed class Public2007HeaderFixtureAttribute : FactAttribute
    {
        public const string Variable = "DWGIO_AC1021_HEADER_FIXTURE";

        public Public2007HeaderFixtureAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} to the path of LibreDWG example_2007.dwg.";
        }
    }
}
