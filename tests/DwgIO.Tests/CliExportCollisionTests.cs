using System.Security.Cryptography;
using System.Text;
using DwgIO.Cli;
using Xunit;

namespace DwgIO.Tests;

public class CliExportCollisionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dwgio-collide-" + Guid.NewGuid().ToString("N"));

    public CliExportCollisionTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Theory]
    [InlineData("default", "copy.dwg")]
    [InlineData("extract", "copy.dwg")]
    [InlineData("preview", "copy.dwg")]
    [InlineData("scene", "copy.dwg")]
    [InlineData("svg", "copy.dwg")]
    [InlineData("obj", "copy.obj")]
    [InlineData("glb", "copy.glb")]
    [InlineData("html", "copy.html")]
    [InlineData("dxf", "copy.dxf")]
    [InlineData("convert", "copy.dxf")]
    public void Cli_RejectsDestinationThatIsTheSourceInEveryExportMode(string mode, string fileName)
    {
        string source = Path.Combine(_directory, fileName);
        byte[] drawing = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        File.WriteAllBytes(source, drawing);

        string[] args = mode switch
        {
            "default" => [source, source],
            "extract" => ["extract", source, "AcDb:Header", source],
            "preview" => ["preview", source, source],
            "scene" => ["scene", source, source],
            "svg" => ["svg", source, source],
            "dxf" => ["dxf", source, source],
            "convert" => ["convert", source, source],
            _ => [source, source],
        };

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = Program.Run(args, output, error);

        Assert.Equal(DwgExitCodes.Usage, exit);
        Assert.Contains("must differ", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(drawing, File.ReadAllBytes(source));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cli_RejectsSourceSpelledWithDotSegments(bool parentSegment)
    {
        string source = Path.Combine(_directory, "copy.dwg");
        byte[] drawing = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        File.WriteAllBytes(source, drawing);
        string spelled = parentSegment
            ? Path.Combine(_directory, "nested", "..", "copy.dwg")
            : Path.Combine(_directory, ".", "copy.dwg");

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = Program.Run([spelled, source], output, error);

        Assert.Equal(DwgExitCodes.Usage, exit);
        Assert.Contains("must differ", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(drawing, File.ReadAllBytes(source));
    }

    [Fact]
    public void Cli_RejectsObjMaterialSidecarCollidingWithSource()
    {
        string objName = "drawing with spaces.obj";
        string materialsName = $"materials-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(objName)))}.mtl";
        string source = Path.Combine(_directory, materialsName);
        string target = Path.Combine(_directory, objName);
        byte[] drawing = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        File.WriteAllBytes(source, drawing);

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = Program.Run([source, target], output, error);

        Assert.Equal(DwgExitCodes.Usage, exit);
        Assert.Contains("must differ", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(drawing, File.ReadAllBytes(source));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void Cli_WritesDistinctDestinationWithoutChangingSource()
    {
        string source = Path.Combine(_directory, "copy.dwg");
        string target = Path.Combine(_directory, "copy.json");
        byte[] drawing = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        File.WriteAllBytes(source, drawing);

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = Program.Run([source, target], output, error);

        Assert.Equal(DwgExitCodes.Ok, exit);
        Assert.Equal(drawing, File.ReadAllBytes(source));
        Assert.True(File.Exists(target));
    }
}
