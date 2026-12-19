using System.IO.Compression;
using DwgIO.Cli;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public sealed class DwgStoredHeaderTests
{
    // A synthetic envelope built from the HeaderLayoutTests R2007 sample, including the two CRC bytes
    // and the 16-byte end sentinel. It has one uncompressed AcDb:Header section, uncompressed maps and
    // no object or handle-map pages.
    private const string Synthetic2007 =
        "H4sIAAAAAAAC/+2VbUidZRjHf8fH47HD4/E5ivNlovd5jOZGhXpwtMXqmKXbGlHTcwwXeOYbdkZEuQ/hhtzqFhJDzCHRJw/sg0ZERKOMEE9t0QvGzC0IN+Kh"
        + "9SHqw0arkOZL1/E4WlKQURTVxbnvH//rvs593W88V01tZUVVJTdbCf8Qc20g9iosw8rq7/dYD3j/qrX8EbsO6X/GPBUb9Bv8t2x4g/FpG5nn+pPYn9FYzcsO"
        + "zy4ztJ3H7uS7i+zNY9xi/hAXbqPqCFcaubLAmwf43zjnxj7SYOnSBmWXhZVeCnPP5+F0fVc4PfJSoyvUol3XjoK/C5cxSdz/EHfkPiEMktfQkqkKKznRZqBy"
        + "wOyGqP92zIF8VK5og/u0PO9MaUW5HobFZxillBvTGP6wxMzuSTNGtdeo4xnjVhmc46ixWagIGeVgFRXN56ZHsfqYL4vjssopC+bwiiVvouF5fNanJbotnO+z"
        + "Ao7uzhRdBQOmcIDoSeXxWB+cCJ2q+sJtmTjn+3D7J3C65zAtTfxMvyvbvyfBqeE3TD9anYQsC+KXwZcvx1ImOj8THdRes5B4XMbdfki8Ln6hupZkBola5fX5"
        + "c6OJYAOmnImKBskiiJaWVVGNOrbFNJ0vo/rSBdxpMziBGcz3ZwhFhPGPlRr4cJfvhSUVrQ9hvib5RyTPDDhxkCPdvQ/Pjh94R8FSuJVwNdJapZMVhm9iKHmT"
        + "rRRL7xF+RUqvfjTt1tRF5zXjelV2UNdOrwMP9rTzXp5kGWpH9yYD2nFLP0czUeH9dHJW+MijnZSXyqqe66SxCQ4bnbhmQU81Qwwa7+5KJkU7wggcnOpCyyW+"
        + "2NfFLbKQoojE7ZCJliR4vzBb+K7w+xjFE/LXSzGcbNGHxT8mnI2tvcwYGbL+vv4YC0nZIf6Hk/sQyj6oi+GSfSR6YvTKPhj6EZL7cMtVHdoFn2iYVPhKNOq4"
        + "HOAB0WPCM8KgMJhiibBe6FSK/kj8hlAJI8KpTXg2a2r6AiwmDzUcgLeEi4HUmfcHVpHDJpTcORXiT1KtkQCWzGcIB9M0lsSl/PZaQRDKw8/w2xyX6rMQslMf"
        + "tm0SF5K4EdFfazyWjbtIszAoukD8y8IV4b3CaS33YbMzT3SB6FLhNvvnPDUyvsXGe1VzsfbbyWP7RwfjtW9vPf34+fGmteJT/xtFqGCdTl9Xi2tok3fSyk52"
        + "08FBeUEdPP0rRftG/I18TX9P0dNO9VMVGZcnxi1vy9jIvrOLxi+Xt7Ku5Kz8u0r0uUSkY3Rrz8J2p2b6mweKC38CzjOav3oKAAA=";

    // The same file with its AcDb:Header section and page sizes shortened to 854 bytes (the last end
    // sentinel byte removed) and to 837 bytes (the CRC bytes and end sentinel removed).
    private const string Synthetic2007TruncatedSentinel =
        "H4sIAAAAAAAC/+2VbWibVRTHf+nTNF14mj5p6fqy0t48FdcNlbahw02qqdV20yG6NFE7YVnf6DJEWPdBullu202KjFI3i+iXBvZhkyEiilakNLqJL1RWuwnS"
        + "DXlQP4h+2HAqZeuLJ02HsyhYURT1kHt//M89uee+8Zz6huqqmmputDL+IeZaRexlWIDFpd/vsR7w/lVr+SN2DTL/jHmqVuk3+G/Z8CrjM1Yzz7UnsD+juZZT"
        + "Dk8vMLSJx27j+wvcV8AJi5m9nL+ZmgNcaubSLG/u5H/jrBv7QNjS5WFlV0SUno9w5+eRTH17JDP6UrMrtEu7rhwEfxcuY4yE/wFuzX9cGKQgvCtbFVdzpM1A"
        + "5YHZDTH/LZgDhah80QZ3a3ne2dJK8j0Mi88wyqk0JjD8EYmZ2pZhjGiv0ciTxk0yOM1BY51QETIqwSopmcnPjGH1MVORwGVVUhHM42VL3kT4WXzWp2W6LVLo"
        + "swKO7s4WXQMDpnCA2DHl8VgfHAkdr/nCbZk45/pw+0/idE9jWprE6X5Xrn9bkuPDb5h+tDoGORYkvgRfoRxLhejCbHRQe81iEgkZd/sh+Zr4hepKilkkG5TX"
        + "58+PJYNhTDkTFQuSQxAtLaeqFnVovWk6X8X0xfO4MyZxApOY708SigoTHys18GGd7/l5FWsKYb4q+Y9KnklwEiBHunU7ns0/8o6C+UgrkVqktUonK4zcwFDq"
        + "Jlspld4j/Jq0Xvpo2q3piy5owfWK7KCxnV4H7u9p570CyTLUju5NBbTjln6aFmLCe+jkjPChRzqpLJdVPdNJ88Ow3+jENQV6vAXi0HxHVyop2hFGYfd4F1ou"
        + "8YW+LtbIQkqiErdZJpqX4B3CXOG7wh/ilJ6Uv16M4+SK3i/+UeFUfPllxsmS9ff1x5lNyQ7xP5jah1D2QWMcl+wj2ROnV/bB0FVI7cMtV7W3Dj7RMKbwlWnU"
        + "YTnAnaJHhaeFQWEwzTJhk9CpFv2R+A2hEkaF42vxrNPU9wWYSx1qJABvCecC6TPvDywhj7UouXOqxJ+iWiYBLJnPEA5maCyJS/vt5YIglIef5bc5LNVnNmSn"
        + "P2wbJS4kcUdFf6PxWDbuEs3soOgi8S8IF4V3CSe03IfNlgLRRaLLhRvtn/PUy/h6G+9lzYWG78YO7RgZTDS8veH1PedORJeLT9NvFKGiFTpzRS2up03eSStb"
        + "2EoHu+UFdbDvV4r29fjr+aJ/T9EbbXnxubpH951a4x0/497+VMuc8cvlLa4oOYv/rhJ9NhntGNnQM7vJqZ/49t7S4p8A59bZynoKAAA=";

    private const string Synthetic2007TruncatedTrailer =
        "H4sIAAAAAAAC/+2VbWhbVRjH/+lNmhpu03sbsrZZaU9uxXZFpW3ocJNpYm27qYguuVE6YVn6Qs1Qwe6DdKOctKsUGaVuFPGLu7APm4iIKFqR0ugUX6isthOk"
        + "G3JRP4hTVpxK2PriP02HsyhYURT1Ief8+D/nyXnOG/eJtDQ2NDXiWqvCP8QcG4hdAJaBldXf77F+wPNXreWP2BXA+WfM07BBv4L/lo1tML5gI/NceQzGp4g1"
        + "4wUbTy5jdCseuhnfn8NdfpzUML8fZ29A00FcjOFiFq/vwf+GMy4YB6OarI4Ko8YUcsnEbZ+ZTnmL6Yw/H3OE90rHpUOA3guHMgFLvxc3+R4hQ/BH9xaJikYc"
        + "6VQgSgG1D0joN0IdKoPwUSu4Q/J5F7EFfG6M0aco1ahTpqDoJmNmdhUo49KjtOEJ5XoOzuKQspkUCCt1gBYIzPucCWhpzNdYcGh1qAmV4kWNbyL6NLzaJ1Wy"
        + "0yzzakFb9hVRNwFDKjmExDHhdmvvHwmfaPrcpamw59Jw6adg981C1SSs04OOEn1XBifGXlN1SHEMKNYA6wvAW8ZjqaEuK4IMSY9aAcviuEsHMq/QT4pLORYi"
        + "0yI8Xt2XyISiUHkmIhFCMUKQbMUNzRCHa1XV/jIhz5+Fq2AadnAa6nvTCMdJ6yMhhj7Y4X1mSSTaw1BfZv6jzDMN2BbAI915D9zbfsRbAlgykzCbwZZkxxWa"
        + "1zCcu8kkKtm7ya+Q16sfTSOZv2h/BxwvcQdtXRiwgbv7u/Cun1lGuyAHcgFdcLGfRQcS5J3owTvk/Q/2oK6aq3qqB7EHgANKDxwzgJzsAFJA7NbeXFJIm4wD"
        + "+yZ7IXmJz6Z7cR0XEogzbhsnWmLwbrKEfJv8IYXKU/zr+RTsEuoD9B8nZ1JrLzOFQq4/PZhCNie76b8vtw+S+0BbCg7uI9OfwgD3gdHLQG4fLl7V/h3AxxKY"
        + "EPBWSYhhHuAe6uPkaTJEhvKsIttJu5H6Q/oVUpBxcnIT3JslIukgFnOHagaBN8jFYP7MB4OrKMUmCN45GujPUawRQWicTyFHCiQ0xuX9xlpBIPnwC3UDw6w+"
        + "2bCR/7DVMy7MuKPUX0u4NQOugER2hLqc/mVyhbydnJK8DwPb/dTl1NVkvfFzngjHaw14FiTOtXw3cXj3+IjV8uaWVx+eO9m6Vnzaf6MIla/TznW1OIJOvpMk"
        + "tmMnurGPL6gbj/9K0b4afzVf699T9Gr9c49e/sZ4Lvptc312YfjCovLL5a2sKzkr/64SfSYT7x7f0p/dakemLrRWVvwExjpsz3oKAAA=";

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
