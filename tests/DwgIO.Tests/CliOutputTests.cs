using System.Globalization;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class CliOutputTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Run_JsonStdoutMatchesTheTextWriterWithoutExtraOutput(bool entities)
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        string[] args = entities ? ["entities", path, "--json"] : [path, "-"];
        using var expected = new StringWriter();
        using var text = new StringWriter();
        using var error = new StringWriter();
        using var bytes = new MemoryStream();
        Assert.Equal(0, Program.Run(args, expected, error));
        Assert.Equal(0, Program.Run(args, text, error, bytes));
        Assert.Empty(text.ToString());
        Assert.Empty(error.ToString());
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected.ToString()), bytes.ToArray());
    }

    [Fact]
    public void Count_GroupsWithTheInvariantSeparator_UnderANonEnglishCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // Turkish uses a dot as the thousands separator and, notably, different digits rules; the output
            // must not follow it.
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            Assert.Equal("1,234,567", Program.Count(1_234_567));
            Assert.Equal("10", Program.Count(10));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Count_IsStableUnderTheDefaultCulture()
    {
        Assert.Equal("1,234,567", Program.Count(1_234_567));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ru-RU")]
    [InlineData("th-TH")]
    public void Inspect_PrintsGregorianUtcDates_InEveryCulture(string cultureName)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName);
            string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
            var document = DwgDocument.Open(path);
            Assert.NotNull(document.SummaryInfo?.ModifiedUtc);
            Assert.NotNull(document.AuxHeader?.CreatedUtc);
            Assert.NotNull(document.AuxHeader?.ModifiedUtc);

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, Program.Run(["inspect", path], output, error));
            Assert.Equal(string.Empty, error.ToString());
            string text = output.ToString();
            Assert.Contains("modified=2026-11-21 03:23 UTC", text, StringComparison.Ordinal);
            Assert.Contains("created=2026-11-21 03:23 UTC  updated=2026-11-21 03:23 UTC", text, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("ru-RU")]
    [InlineData("tr-TR")]
    [InlineData("th-TH")]
    [InlineData("sv-SE")]
    public void Cli_Inspect_Entities_And_Extract_Match_English_Output(string cultureName)
    {
        string fixture = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var document = DwgDocument.Open(fixture);
        string directory = Path.Combine(Path.GetTempPath(), "dwgio-culture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string sectionName = document.Sections.OrderByDescending(section => section.Size).First().Name;
        byte[] expectedSection = document.ReadSection(sectionName);
        Assert.True(expectedSection.Length > 1000);
        string target = Path.Combine(directory, "section.dat");
        var previous = CultureInfo.CurrentCulture;
        try
        {
            string Invoke(string culture, params string[] args)
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                // A caller can pass a writer that also uses the non-English culture.
                using var stdout = new StringWriter(CultureInfo.CurrentCulture);
                using var stderr = new StringWriter(CultureInfo.CurrentCulture);
                Assert.Equal(0, Program.Run(args, stdout, stderr));
                Assert.Empty(stderr.ToString());
                return stdout.ToString();
            }

            string inspect = Invoke("en-US", "inspect", fixture);
            Assert.Contains($"({new FileInfo(fixture).Length.ToString("N0", CultureInfo.InvariantCulture)} bytes)", inspect);
            Assert.Equal(inspect, Invoke(cultureName, "inspect", fixture));

            string entities = Invoke("en-US", "entities", fixture);
            Assert.NotEmpty(entities);
            Assert.Contains(".000", entities);
            Assert.Equal(entities, Invoke(cultureName, "entities", fixture));
            Assert.Equal(Invoke("en-US", "entities", fixture, "--json"),
                Invoke(cultureName, "entities", fixture, "--json"));

            string extract = Invoke("en-US", "extract", fixture, sectionName, target);
            Assert.Contains($"{expectedSection.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes", extract);
            Assert.Equal(expectedSection, File.ReadAllBytes(target));

            File.Delete(target);
            Assert.Equal(extract, Invoke(cultureName, "extract", fixture, sectionName, target));
            Assert.Equal(expectedSection, File.ReadAllBytes(target));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Inspect_PrintsDiagnosticsWithoutDecodedEntities()
    {
        var document = new DwgDocument(
            "synthetic.dwg",
            new DwgFileHeader
            {
                Version = new DwgVersionInfo
                {
                    Magic = "AC1024",
                    Release = "R2010",
                    Family = DwgContainerFamily.R2004Family,
                    Year = 2010,
                },
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            [],
            diagnostics: ["AcDb:Handles: unexpected end of stream"]);

        using var output = new StringWriter();
        int exit = Program.InspectDocument(document, output);

        Assert.Equal(0, exit);
        string text = output.ToString();
        Assert.Contains("Diagnostics: 1", text, StringComparison.Ordinal);
        Assert.Contains("AcDb:Handles: unexpected end of stream", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Entities decoded", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Inspect_PrintsTheDiagnosticTotal_Invariantly()
    {
        var document = new DwgDocument(
            "synthetic.dwg",
            new DwgFileHeader
            {
                Version = new DwgVersionInfo
                {
                    Magic = "AC1024",
                    Release = "R2010",
                    Family = DwgContainerFamily.R2004Family,
                    Year = 2010,
                },
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            [],
            diagnostics: Enumerable.Range(0, 1234).Select(i => $"problem {i}"));

        using var output = new StringWriter();
        Program.InspectDocument(document, output);

        Assert.Contains("Diagnostics: 1,234", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Inspect_DoesNotPrintTheDiagnosticBlockWithoutDiagnostics()
    {
        var document = new DwgDocument(
            "synthetic.dwg",
            new DwgFileHeader
            {
                Version = new DwgVersionInfo
                {
                    Magic = "AC1024",
                    Release = "R2010",
                    Family = DwgContainerFamily.R2004Family,
                    Year = 2010,
                },
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            []);

        using var output = new StringWriter();
        Program.InspectDocument(document, output);

        Assert.DoesNotContain("Diagnostics:", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_R2000Exports_ReportIncompleteDecodingOnStandardError()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0x41, next: 0x31);
        builder.AddOwnedLineRecord(0x31, owner: 0x41, previous: 0x30);
        builder.AddBlockRecord(0x41, "*Model_Space", firstEntity: 0x30, lastEntity: 0x31);
        builder.AddMap();
        string folder = Path.Combine(Path.GetTempPath(), "dwgio-r2000-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "lines.dwg");
            File.WriteAllBytes(path, builder.Build());
            const string warning = "R13-R2000 entity decoding is incomplete";

            string dxf = Path.Combine(folder, "lines.dxf");
            using (var output = new StringWriter())
            using (var error = new StringWriter())
            {
                Assert.Equal(0, Program.Run(["dxf", path, dxf], output, error));
                Assert.Contains(warning, error.ToString(), StringComparison.Ordinal);
                Assert.True(File.Exists(dxf));
            }

            using (var text = new StringWriter())
            using (var error = new StringWriter())
            using (var bytes = new MemoryStream())
            {
                Assert.Equal(0, Program.Run([path, "-"], text, error, bytes));
                Assert.Empty(text.ToString());
                Assert.Contains(warning, error.ToString(), StringComparison.Ordinal);
                using var json = JsonDocument.Parse(bytes.ToArray());
                Assert.Equal(2, json.RootElement.GetProperty("entityCount").GetInt32());
            }

            using (var text = new StringWriter())
            using (var error = new StringWriter())
            using (var bytes = new MemoryStream())
            {
                Assert.Equal(0, Program.Run(["entities", path, "--json"], text, error, bytes));
                Assert.Empty(text.ToString());
                Assert.Contains(warning, error.ToString(), StringComparison.Ordinal);
                using var json = JsonDocument.Parse(bytes.ToArray());
                Assert.Equal(2, json.RootElement.GetArrayLength());
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Run_R2000InspectAndScene_ReportEveryDiagnosticOnStandardError()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0x40);
        for (ulong block = 0x40; block < 0x47; block++)
        {
            builder.AddBlockRecord(block, $"B{block:X}", firstEntity: 0x30, lastEntity: 0x3F); // no such last entity
        }

        builder.AddMap();
        string folder = Path.Combine(Path.GetTempPath(), "dwgio-r2000-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "lines.dwg");
            File.WriteAllBytes(path, builder.Build());
            foreach (string[] args in new[] { new[] { "inspect", path }, ["scene", path, Path.Combine(folder, "scene.json")] })
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                Assert.Equal(0, Program.Run(args, output, error));
                Assert.Contains("block 46: the stored entity sequence", error.ToString(), StringComparison.Ordinal);
                Assert.Contains("R13-R2000 entity decoding is incomplete", error.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("R13-R2000 entity decoding is incomplete", output.ToString(), StringComparison.Ordinal);
                if (args[0] == "inspect")
                {
                    Assert.Contains("pages=n/a", output.ToString(), StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
