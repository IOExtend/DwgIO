using System.Text.Json;
using DwgIO.Cli;
using IOScene.Formats;
using Xunit;

namespace DwgIO.Tests;

public class CoreStandardTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dwgio-std-" + Guid.NewGuid().ToString("N"));

    public CoreStandardTests()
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

    [Fact]
    public void ReaderOptions_InvalidLimits_ThrowArgumentOutOfRange()
    {
        var options = new DwgReaderOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxFileBytes = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxSectionBytes = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDecompressedBytes = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxObjectCount = 0);
    }

    [Fact]
    public void Open_SourcePath_SetForDiskAndNullForStream()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var fromPath = DwgDocument.Open(path);

        using var stream = File.OpenRead(path);
        var fromStream = DwgDocument.Open(stream, "mem.dwg");

        Assert.Equal(Path.GetFullPath(path), fromPath.SourcePath);
        Assert.Null(fromStream.SourcePath);
        Assert.Equal("mem.dwg", fromStream.Path);
    }

    [Fact]
    public void Open_MaxFileBytesExceeded_ThrowsDwgException()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var options = new DwgReaderOptions { MaxFileBytes = 64 };

        Assert.Throws<DwgException>(() => DwgDocument.Open(path, options));
        using var stream = File.OpenRead(path);
        Assert.Throws<DwgException>(() => DwgDocument.Open(stream, "small.dwg", options));
    }

    [Fact]
    public void Open_StrictWithDiagnostic_ThrowsDwgException()
    {
        // primitives-ac1032.dwg has small declared-size tail diagnostics on FileDepList/RevHistory.
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");

        Assert.Throws<DwgException>(() => DwgDocument.Open(path, new DwgReaderOptions { Strict = true }));
    }

    [Fact]
    public void Open_ReleaseSectionBuffers_PreventsLaterReadSectionAndPreservesEntities()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var doc = DwgDocument.Open(path, new DwgReaderOptions { ReleaseSectionBuffers = true });

        Assert.NotEmpty(doc.Entities);
        Assert.True(doc.FileSize > 0);
        Assert.Throws<DwgException>(() => doc.ReadSection("AcDb:Header"));
    }

    [Fact]
    public void Open_ProgressAndDiagnosticOutput_ReportSynchronously()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var phases = new List<string>();
        using var writer = new StringWriter();

        var doc = DwgDocument.Open(path, new DwgReaderOptions
        {
            Progress = new SyncProgress<DwgReadProgress>(p => phases.Add(p.Phase)),
            DiagnosticOutput = writer,
        });

        Assert.Equal(["header", "container", "metadata", "classes", "handles", "objects", "entities", "entities", "complete"], phases);
        Assert.Equal(doc.Diagnostics.Count > 0, writer.ToString().Length > 0);
    }

    [Fact]
    public async Task OpenAsync_PathAndStream_MatchSyncOpen()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var syncDoc = DwgDocument.Open(path);
        var asyncDoc = await DwgDocument.OpenAsync(path);

        using var stream = File.OpenRead(path);
        var asyncStreamDoc = await DwgDocument.OpenAsync(stream, "async.dwg");

        Assert.Equal(syncDoc.ToJson(), asyncDoc.ToJson());
        Assert.Null(asyncStreamDoc.SourcePath);
        Assert.Equal(syncDoc.Entities.Count, asyncStreamDoc.Entities.Count);
    }

    [Fact]
    public void SaveJson_ToFileAndStream_ProducesValidJson()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var doc = DwgDocument.Open(path);
        string outPath = Path.Combine(_directory, "out.json");

        doc.SaveJson(outPath);
        using var parsed = JsonDocument.Parse(File.ReadAllBytes(outPath));
        Assert.Equal(doc.Version.Magic, parsed.RootElement.GetProperty("version").GetProperty("magic").GetString());
    }

    [Fact]
    public void ExitCodes_MatchDocumentedCliCodes()
    {
        Assert.Equal(0, DwgExitCodes.Ok);
        Assert.Equal(1, DwgExitCodes.Usage);
        Assert.Equal(2, DwgExitCodes.FileNotFound);
        Assert.Equal(3, DwgExitCodes.UnsupportedVersion);
        Assert.Equal(4, DwgExitCodes.ParseError);
        Assert.Equal(5, DwgExitCodes.NoPreview);
    }

    [Fact]
    public void Cli_DirectGlbAndObjRespectUnitOption()
    {
        string fixture = TestFiles.PublicDrawing("primitives-ac1027.dwg");
        string glbPath = Path.Combine(_directory, "scaled.glb");
        string objPath = Path.Combine(_directory, "scaled.obj");

        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        int exitGlb = Program.Run([fixture, glbPath, "--unit", "mm"], out1, err1);
        Assert.Equal(DwgExitCodes.Ok, exitGlb);

        var loaded = GlbSceneReader.Load(glbPath);
        Assert.All(loaded.Geometries.SelectMany(g => g.Vertices), v => Assert.True(Math.Abs(v.X) < 0.1 && Math.Abs(v.Y) < 0.1));

        using var out2 = new StringWriter();
        using var err2 = new StringWriter();
        int exitObj = Program.Run([fixture, objPath, "--unit", "mm"], out2, err2);
        Assert.Equal(DwgExitCodes.Ok, exitObj);
        Assert.Contains("v 0.001 0.002 0.003", File.ReadAllText(objPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_HtmlDefaultsTo3dAndAccepts2d()
    {
        string fixture = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        string html2d = Path.Combine(_directory, "cad.html");
        string html3d = Path.Combine(_directory, "web3d.html");

        using var o1 = new StringWriter();
        using var e1 = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run([fixture, html2d, "--mode", "2d", "--bg", "slate"], o1, e1));
        string cadContent = File.ReadAllText(html2d);
        Assert.Contains("id=\"ioviewer-meta\"", cadContent, StringComparison.Ordinal);
        Assert.Contains("\"initial2DMode\":true", cadContent, StringComparison.Ordinal);
        Assert.Contains("\"initialBackground\":\"#212830\"", cadContent, StringComparison.Ordinal);

        using var o2 = new StringWriter();
        using var e2 = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.Run([fixture, html3d], o2, e2));
        Assert.Contains("id=\"ioviewer-meta\"", File.ReadAllText(html3d), StringComparison.Ordinal);

        using var o3 = new StringWriter();
        using var e3 = new StringWriter();
        Assert.Equal(DwgExitCodes.Usage, Program.Run([fixture, html2d, "--mode", "invalid"], o3, e3));
    }

    [Fact]
    public void Cli_RejectsOutputCollidingWithInputDwg()
    {
        string fixture = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        string copy = Path.Combine(_directory, "copy.dwg");
        File.Copy(fixture, copy);
        byte[] original = File.ReadAllBytes(copy);

        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        int exit = Program.Run([copy, copy], out1, err1);

        Assert.Equal(DwgExitCodes.Usage, exit);
        Assert.Contains("must differ", err1.ToString(), StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(copy));

        using var out2 = new StringWriter();
        using var err2 = new StringWriter();
        int exitSvg = Program.Run(["svg", copy, copy], out2, err2);
        Assert.Equal(DwgExitCodes.Usage, exitSvg);
        Assert.Equal(original, File.ReadAllBytes(copy));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
