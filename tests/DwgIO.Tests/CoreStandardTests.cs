using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using DwgIO.Cli;
using IOScene;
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
        var kept = DwgDocument.Open(path);
        Assert.All(doc.Entities, e => Assert.Null(e.CommonHandles)); // only the reader needs them
        Assert.Contains(kept.Entities, e => e.CommonHandles is not null);
        Assert.Equal(kept.ToJson(), doc.ToJson());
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

    [Theory]
    [InlineData(null, 1.0)]
    [InlineData("m", 1.0)]
    [InlineData("mm", 0.001)]
    [InlineData("cm", 0.01)]
    [InlineData("ft", 0.3048)]
    [InlineData("in", 0.0254)]
    public void Cli_DirectGlbAndObjRespectUnitOption(string? unit, double scale)
    {
        string fixture = TestFiles.PublicDrawing("primitives-ac1027.dwg");
        string glbPath = Path.Combine(_directory, "scaled.glb");
        string objPath = Path.Combine(_directory, "scaled.obj");

        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        int exitGlb = Program.Run(Args(glbPath), out1, err1);
        Assert.Equal(DwgExitCodes.Ok, exitGlb);

        var loaded = GlbSceneReader.Load(glbPath);
        // The fixture contains a line from (1, 2, 3) to (4, 6, 8), an arc, a circle and a point.
        Assert.Equal(4, loaded.Geometries.Count);
        Assert.Equal(4, loaded.Instances.Count);
        var line = Assert.Single(loaded.Geometries, g =>
            g.Topology == SceneTopology.Lines && g.Vertices.Count == 2);
        var lineInstance = Assert.Single(loaded.Instances, instance => instance.GeometryId == line.Id);
        AssertWorldVertex(lineInstance, line.Vertices[0], 1, 2, 3);
        AssertWorldVertex(lineInstance, line.Vertices[1], 4, 6, 8);
        var point = Assert.Single(loaded.Geometries, g => g.Topology == SceneTopology.Points);
        var pointInstance = Assert.Single(loaded.Instances, instance => instance.GeometryId == point.Id);
        AssertWorldVertex(pointInstance, Assert.Single(point.Vertices), -5, -6, 9);

        using var out2 = new StringWriter();
        using var err2 = new StringWriter();
        int exitObj = Program.Run(Args(objPath), out2, err2);
        Assert.Equal(DwgExitCodes.Ok, exitObj);
        var objVertices = File.ReadLines(objPath)
            .Where(row => row.StartsWith("v ", StringComparison.Ordinal))
            .Select(row => row.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)
                .Select(number => double.Parse(number, CultureInfo.InvariantCulture)).ToArray())
            .ToArray();
        Assert.Contains(objVertices, v => Matches(v, 1, 2, 3));
        Assert.Contains(objVertices, v => Matches(v, 4, 6, 8));
        Assert.Contains(objVertices, v => Matches(v, -5, -6, 9));

        string[] Args(string path) => unit is null ? [fixture, path] : [fixture, path, "--unit", unit];

        void AssertWorldVertex(SceneInstance instance, Vector3d vertex, double expectedX, double expectedY, double expectedZ)
        {
            var world = instance.Transform?.Apply(vertex) ?? vertex;
            Assert.InRange(Math.Abs(world.X - expectedX * scale), 0, 1e-6);
            Assert.InRange(Math.Abs(world.Y - expectedY * scale), 0, 1e-6);
            Assert.InRange(Math.Abs(world.Z - expectedZ * scale), 0, 1e-6);
        }

        bool Matches(double[] v, double x, double y, double z) => v.Length == 3
            && Math.Abs(v[0] - x * scale) <= 1e-6
            && Math.Abs(v[1] - y * scale) <= 1e-6
            && Math.Abs(v[2] - z * scale) <= 1e-6;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cli_ReplacesSeparateWindowsHardLinkWithoutChangingInput(bool sameName)
    {
        if (!OperatingSystem.IsWindows()) return;

        string source = Path.Combine(_directory, "source.json");
        string destination = sameName
            ? Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, "exports")).FullName, "source.json")
            : Path.Combine(_directory, "export.json");
        byte[] original = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        File.WriteAllBytes(source, original);
        if (!CreateHardLink(destination, source, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = Program.Run([source, destination], output, error);
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.True(exitCode == DwgExitCodes.Ok, error.ToString());
        using var json = JsonDocument.Parse(File.ReadAllText(destination));
        Assert.True(json.RootElement.GetProperty("entityCount").GetInt32() > 0);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cli_RejectsInputOutputAliasesInParentDirectories(bool aliasAsInput)
    {
        // Creating a symbolic link on Windows may require Developer Mode or elevation.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string originalDirectory = Path.Combine(_directory, "original");
        Directory.CreateDirectory(Path.Combine(originalDirectory, "drawings"));
        Directory.CreateSymbolicLink(Path.Combine(_directory, "relative"), "original");
        Directory.CreateSymbolicLink(Path.Combine(_directory, "linked"), Path.Combine(_directory, "relative"));
        string original = Path.Combine(originalDirectory, "drawings", "sample.dwg");
        string alias = Path.Combine(_directory, "linked", "drawings", "sample.dwg");
        byte[] drawing = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        File.WriteAllBytes(original, drawing);

        using var output = new StringWriter();
        using var error = new StringWriter();
        string input = aliasAsInput ? alias : original;
        string target = aliasAsInput ? original : alias;
        int exit = Program.Run([input, target], output, error);

        Assert.Equal(DwgExitCodes.Usage, exit);
        Assert.Contains("must differ", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(drawing, File.ReadAllBytes(original));

        string sibling = Path.Combine(_directory, "linked", "drawings", "sample.json");
        Assert.Equal(DwgExitCodes.Ok, Program.Run([input, sibling], output, error));
        Assert.True(File.Exists(Path.Combine(originalDirectory, "drawings", "sample.json")));
        Assert.Equal(drawing, File.ReadAllBytes(original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cli_UsesFileSystemCaseSensitivityForExportPaths(bool existingOutput)
    {
        string real = Path.Combine(_directory, "drawings");
        Directory.CreateDirectory(real);
        string original = Path.Combine(real, "Source.dwg");
        string target = Path.Combine(real, "source.dwg");
        byte[] drawing = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        File.WriteAllBytes(original, drawing);
        bool sameEntry = File.Exists(target);
        if (existingOutput && !sameEntry)
        {
            File.WriteAllText(target, "existing output");
        }

        string input = original;
        if (!OperatingSystem.IsWindows())
        {
            string linked = Path.Combine(_directory, "linked");
            Directory.CreateSymbolicLink(linked, real);
            input = Path.Combine(linked, Path.GetFileName(original));
        }

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = Program.Run([input, target], output, error);

        if (sameEntry)
        {
            Assert.Equal(DwgExitCodes.Usage, exit);
            Assert.Contains("must differ", error.ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(DwgExitCodes.Ok, exit);
            using var json = JsonDocument.Parse(File.ReadAllBytes(target));
            Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
        }
        Assert.Equal(drawing, File.ReadAllBytes(original));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
