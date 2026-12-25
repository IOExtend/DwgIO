namespace DwgIO.Tests;

/// <summary>Resolves the committed public DWG fixtures from the test output and adds optional inputs from
/// DWGIO_TEST_FILES and test_files folders in ancestors of the test binary.</summary>
internal static class TestFiles
{
    public const string EnvironmentVariable = "DWGIO_TEST_FILES";

    // The build's copy of test-files/public, which is there even when the output is outside the checkout.
    private static readonly string PublicFolder = Path.Combine(AppContext.BaseDirectory, "PublicFixtures");

    /// <summary>Folders searched for fixtures: the one named by the environment variable first, then the
    /// committed redistributable drawings, then a test_files folder in the repository root (or in an ancestor
    /// of the test binary).</summary>
    public static IEnumerable<string> Roots()
    {
        if (Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } configured && Directory.Exists(configured))
            yield return configured;
        yield return PublicFolder;
        for (var directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string candidate = Path.Combine(directory, "test_files");
            if (Directory.Exists(candidate)) yield return candidate;
        }
    }

    /// <summary>Resolve the build's fixture copy, never a private file with the same name.</summary>
    public static string PublicDrawing(string fileName)
    {
        string path = Path.Combine(PublicFolder, fileName);
        if (File.Exists(path)) return path;
        throw new FileNotFoundException($"Required public DWG fixture '{fileName}' is missing from the test output.", path);
    }

    /// <summary>The build's copies of the public drawings that <c>DwgDocument.Open</c> accepts. R2007 is left out:
    /// only its class table, stored header and raw sections can be read.</summary>
    public static IEnumerable<string> OpenablePublicDrawings() =>
        Directory.GetFiles(PublicFolder, "*.dwg")
            .Where(path => !path.EndsWith("-ac1021.dwg", StringComparison.Ordinal));

    /// <summary>Every *.dwg in the fixture folders (root plus one level of subfolders, so a mistyped variable cannot sweep a
    /// whole tree), sorted ordinally.</summary>
    public static List<string> DwgFiles()
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string root in Roots())
        {
            foreach (string file in Directory.EnumerateFiles(root, "*.dwg")) files.Add(file);
            foreach (string folder in Directory.EnumerateDirectories(root))
                foreach (string file in Directory.EnumerateFiles(folder, "*.dwg")) files.Add(file);
        }
        return [.. files];
    }
}
