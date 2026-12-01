using DwgIO.Json;

namespace DwgIO;

public sealed partial class DwgDocument
{
    /// <summary>Writes this document as JSON to <paramref name="path"/> atomically.</summary>
    public void SaveJson(string path, DwgJsonExportOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        DwgJsonExporter.WriteFile(this, path, options ?? DwgJsonExportOptions.Default);
    }
}
