using System.IO.Compression;
using DwgIO.Cli;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public sealed class DwgStoredHeaderTests
{
    // A synthetic envelope built from the HeaderLayoutTests R2007 sample without strings, with the two CRC bytes
    // and the 16-byte end sentinel. It has one uncompressed AcDb:Header section, uncompressed maps and
    // no object or handle-map pages.
    private const string Synthetic2007 =
        "H4sIAAAAAAAC/+2Vf0jcdRjHX/fbRNzNPLLz5k4b282G6NlJW1R3tXSrNSo9DQx0X7OiEZHsLy2704wRQ5ww4gjSgtDRH6N/1vpD1M1qi4uZbDBqxLcaQyra"
        + "oIKr+aP3nXOpFWQURfVw7/t8Ps/zfJ/n+Tzf5/s8kbsryoMVLKUi/iFkWYXuZZiD+czv91A7ZP9VsfwRugL2P8NO+Sr5Nv5b1LdKfetq7Fx5mpJz1IV40+TF"
        + "OXqreKSM7z7hXg9Dbj7ey5mNBDu4VMelFG838j9xmg+MDmw56/EbN1GfO8uI8amr0H1rJG4cnpnOayJqPMs7+U8wYxwj7N1Nl/FUmLLKPIwmPwUVlBuq4VvQ"
        + "8zIXHALD47b5VNgG+60XcJPmX3RBi76C4HrJR9lQFXWuNSZ77HccSoWNavoCGyg1pghvLKTf8PPlloDL3eJ1eK321P6WOAX2QeZaAsw787hTNTHKQcskZ7d5"
        + "iFJAMevIopSgHOUI3UTwWzZxMvsyQYd4tW7itX6Go36mohCL2ukSdtZZ6ItZlnSYM8tyk5Ul3WWV6F8md961wLleqNWFK9khsIjy0E5e2BTDvADnZdmaxFqc"
        + "hPeFemHwQy/dp5p5OQU1euQt6O+XR4kYzESkSTB4A3Sa6VNYCCyKwKXIDsRwfQ7NV6U/k1cPK+NjJq6jMC7V1C++qtcXbq0ufFImn9c+uqzbqqPTudCl5WBd"
        + "2qVgXtN5TtDbzIll5GnZQZb6KVByxL3dvJa2dINN5/N+YRdOkjvGSW79kaQ/l2TUytehDgZC+Xo/ZQpGKYl+JrTpcq9lcu/TaHSRz3TGyymF+RiUfKv9zeA5"
        + "h+WIhbHqhPKV4L72BO96EuT1Joh1viqdBA5+YIq4wh1nuwbVhEbWgw9bCegajpfs1DVY2WfrxjIZJDZSDE/6qLvNn7lczFQHr4c9I9oXylocrptWpsVj6xsw"
        + "q/Uhlfoa6R/X+n0JvmED1/lSzDUq/X1bYED8yd1SNDITwWkxiHc16zZKYKvwgPge4Yj21c1YTIOx9hI6PTr3Cp2CQ9grnY+OwzGD3KIJ/D06N763YP+E3m2l"
        + "1kp7Zi2qdFKj1azI5sTs4bbGzRcP9LwyMPj4N9lnG64On5rfGEIFK872FbM4ok96u+6yTXXfyh4e1X/brwztRf1Ffw1/z9CLmaFnyp1fDA+5s5sG+ndNzNiW"
        + "hze/YuTM/7tG9Omx+tZDm9tTVWZk9Kt7fDf+BP8Op7Z6CgAA";

    // The same file with its AcDb:Header section and page sizes shortened to 854 bytes (the last end
    // sentinel byte removed) and to 837 bytes (the CRC bytes and end sentinel removed).
    private const string Synthetic2007TruncatedSentinel =
        "H4sIAAAAAAAC/+2Vf2ibZRDHP0nzoyuli7XBmGZdWsfW1VHaxBY3mTY6203nUNtEXYV1b62KQ4Syv1oXk9bKkFG64pAo2CrINvbH8B+df5S2W9VNIqtlg6FD"
        + "XmWMouIGKkTXH36TrrOpClYURT3yzfM8d/fe3XPvvXehu6qrAtUspBL+IWRZgu5lmIHZzO/3UAfk/VWx/BG6ArY/w07VEvk5/Leob4n61qXYufIMZedoquGI"
        + "yQsz9NbyaCXffco9bg66+GQXZ1YT6ORSE5dSvNPM/8RpPjQ6yclfid+4iUjBNEPGZ85i162huHF4arJwB2HjWd4tepIp4xh13m10GU/XURksxNjhx1NNlaEa"
        + "vgU9L3OBg2C4XTk+FbbBXusFXKT5F53Qqq8gsFLyYVbVhh3XGeM9ttsPpOqMevrKV1FhTFC3uph+w8+X68qdrlav3Wu1pfa2xvHYBplpLWfWUcgdqolh9lvG"
        + "ObvBTRgPpawglwoCcpQvdBPCb1nDybzLBOziNbqIN/o5FPYzEYZY2EaXsKXJQl/MsqDDnMnKTW6udLMq0Z8ld9w5x7leaNSFg2wWmEdVzRaeXxPDvADnZdma"
        + "xFqahA+EiDD4kZfuUy28nIIGPfIW9PfLo0QMZiLSJBi8AaJm+lQnlM+LwKnI9sVwfgEtV6U/k1cPK+MjJs63YVSqqV98VW/M3Vpd+KRMPqd9OKvbqqMTnevS"
        + "crAi7VIwr+nsEfQ282MZeVq2n4V+PEqOuBvNa2lLN9h0Pu8TtuIguXmU5PofSfoLSIatfF3TyUBNkd5PpYJRSsKfC+263OuZ3Ps0Gp0UMZnxckphPg5l32p/"
        + "M7jPYTlqYaQ+oXwluLcjwXvuBIW9CWLR16STwM4PTBBXuKNs0qAa08h64GEr5bqG/UUbTQ9Z2Z3TjWU8QGyoFJ7y0XSbP3O5mKkOHoGdQ9oXy1oclk0q0+Kx"
        + "/k2Y1vqgSn259I9r/b4M3yED5/kKzOUq/d3rYED88W1SNDITwWExiHe16DZKYJtwv/hu4aj29S1YTIORjjKibp17hahgF3ZJ5+PjcMygoGQMf4/Oze/P2T+h"
        + "dxvUGrRl1pKggwatZnUeJ6YPtzevvbiv59WBwSe+yTsbuTp8Gn5jCHkWnW2LZnFIn/Qm3WWD6r6NnTym//ZfGdrz+vP+In/P0BvY/spLGx9pP7Isb2jMvnXP"
        + "9qmc7PBmF42c2X/XiD49Emk7sLYjVWuGhr+623fjT9br5MN6CgAA";

    private const string Synthetic2007TruncatedTrailer =
        "H4sIAAAAAAAC/+2Vf0jcdRjHX9+7885E3M08MnXutDGdDdG7Ttqi0pq69WNU3llgMPc1KxoVyP7SsjvNGDHECSOOYF5BbKM/Rv+s9Yeo26otLma2wagR32IM"
        + "aasJFVybP3rfOZdnBRlFUT3c+z6fz/M83+d5Ps/3+T5P3b3VVb5qFlMx/xAylqE7BbMwl/r9HuqErL8qlj9CV8HxZ9ipWibfzn+LBpapb1uOnavPU3qWYIC3"
        + "LV6Zpb+Gxyv5/nPu87DfzWc7OL0WXxeXg1xO8G4L/xOn+Mjswp69Gq95C805MwybX7gK3bfXRcyD05O52wiZL/Be3tNMm0eoLdhKj/lsLZX+XMxtXvKrqTJV"
        + "w7eh52XOtx9Mj9tepMI22WU7j5sk/4IL2vQV+FZLPsKampBzpTne57hrb6LWbGCgfA0V5gS1awsZNL18vb7c5W4ryCiwORK72iLkO2LMtpUz58zlbtXECHuM"
        + "cc5s9BAinxJWkUkFPjnKFnqpw2uUcSJrCl+GeE1uIk1eDoS8TIQgHHLQI2wJGgyEjUUd5nRabjIzpZtWid40ufOeec6NQpMu7GezwAKqAlt4uSyMdR7OybIt"
        + "jq0kDh8KzULs4wJ6T7byWgIa9cg7MDgojxIRS0WkSRC7Cbqt5KlWKF8QgUuR7Q7j+gpar0l/pgI9rIyPWrgOw5hUE7/4qt6cv7W68AmZfEn7UFq3VUene75L"
        + "y8GqpEvBuq7zoqC3mR1OyZOyPSz2k6/kiHundT1tyQabzOeDwgM4iW8eI77hCnFvDvGQjUuBLoYCeXo/lQpGKQl9KXTocm+kcl+k0egij8mUl5MK80ko/U77"
        + "W8FzFuOQwWhDVPmKcn9nlPc9UXL7o4S790knSgY/MkFE4Y6xSYPquEbWw4/ZKNc1Ml51EHzUxk57L8a4j/BwCTxTRPAOb+pyYUsdvBm2D2tfKGsRuGFSmRaP"
        + "DW/BjNZHVOorpH9U6w+lFB0wcZ2rwFqh0t+5HobEH98qRTM1EZyGSaSnVbdRAtuFh8T3CIe0b2jFsExGO0vp9ujcL3QLGcIO6XxyFI6Y5BQfx9unc8sH8/aP"
        + "6d36tfodqbXY76RRq1WdxbGZgx0t6y7s7nt9KPbUt1ln6q8Nn8bfGEL5S86OJbO4Tp/0Jt1lo+q+ne08of+OXxnaC/oL/ur/nqFX5vn0uSuXSvc1fROoSEz1"
        + "XZy2p4c3t2TkzP27RvSp0eb2ves6EzVW3cjF+qKbfwL3B1HGegoAAA==";

    [Fact]
    public void HeaderOnlyReadsSyntheticR2007WithoutAnyObjects()
    {
        var folder = Directory.CreateTempSubdirectory("dwg-header-2007-");
        try
        {
            string path = WriteSynthetic(Synthetic2007, folder.FullName, "header-only.dwg");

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
    [InlineData(Synthetic2007TruncatedSentinel, "truncated-sentinel.dwg")]
    [InlineData(Synthetic2007TruncatedTrailer, "truncated-trailer.dwg")]
    public void HeaderOnlyRejectsSyntheticR2007WithoutCompleteTrailer(string fixture, string fileName)
    {
        var folder = Directory.CreateTempSubdirectory("dwg-header-2007-");
        try
        {
            string path = WriteSynthetic(fixture, folder.FullName, fileName);

            var error = Assert.Throws<DwgException>(() => DwgDocument.ReadStoredHeaderVariables(path));
            Assert.Contains("end sentinel", error.Message, StringComparison.Ordinal);

            using var output = new StringWriter();
            using var consoleError = new StringWriter();
            Assert.Equal(DwgExitCodes.ParseError, Program.Run(["inspect", path, "--header-only"], output, consoleError));
            Assert.Empty(output.ToString());
            Assert.Contains("end sentinel", consoleError.ToString(), StringComparison.Ordinal);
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

    [Fact]
    [Trait("Category", "Fixtures")]
    public void StoredHeaderInspectionDoesNotEnableNormalOpenFor2007()
    {
        // AutoCAD's own DXF of this drawing states the same unit, extents and current layer.
        AssertStoredHeaderOnly(TestFiles.PublicDrawing("autocad-basics-ac1021.dwg"),
            new DwgPoint3D(-2.315546225872822E-06, 6.339745908857367, -1.1641525077266124E-08),
            new DwgPoint3D(159.9999995944072, 196.32332493816375, -1.1641525077266124E-08),
            currentLayer: 0x10);

        // LibreDWG example_2007.dwg stays outside the repository; it is checked too when configured.
        // Its values were independently read from its DWG header.
        if (Environment.GetEnvironmentVariable("DWGIO_AC1021_HEADER_FIXTURE") is { Length: > 0 } external)
        {
            AssertStoredHeaderOnly(external,
                new DwgPoint3D(-2680430.068109198, -1672547.1795475574, -299.28904508201015),
                new DwgPoint3D(860276.0217899824, 1053820.5150690218, 299.28904508200895),
                currentLayer: 0x8A);
        }
    }

    private static void AssertStoredHeaderOnly(string path, DwgPoint3D extMin, DwgPoint3D extMax, ulong currentLayer)
    {
        Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(path));
        var header = DwgDocument.ReadStoredHeaderVariables(path);
        Assert.Equal(DwgInsUnits.Millimeters, header.InsUnits);
        Assert.Equal(extMin, header.ExtMin);
        Assert.Equal(extMax, header.ExtMax);
        Assert.Equal(currentLayer, header.Handles.CurrentLayer);
        string output = InspectHeader(path);
        Assert.Contains("Stored model extents:", output, StringComparison.Ordinal);
        Assert.Contains($"Current layer: (handle={currentLayer:X})", output, StringComparison.Ordinal);
    }

    private static string WriteSynthetic(string fixture, string folder, string fileName)
    {
        string path = Path.Combine(folder, fileName);
        using var input = new MemoryStream(Convert.FromBase64String(fixture));
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = File.Create(path);
        gzip.CopyTo(output);
        return path;
    }

    private static string InspectHeader(string path)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run(["inspect", path, "--header-only"], output, error));
        Assert.Empty(error.ToString());
        return output.ToString();
    }
}
