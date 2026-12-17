using System.Security.Cryptography;
using System.Text;
using DwgIO.Output;
using IOScene;
using IOScene.Formats;

namespace DwgIO.Scene;

/// <summary>
/// Exports a drawing to the mesh exchange formats written by <see cref="IOScene.Formats"/>: Wavefront OBJ
/// with an adjacent MTL library and binary glTF (GLB). Both go through the <see cref="SceneDocument"/> adapter,
/// preserving colours, line/point topologies and drawing-unit scaling.
/// </summary>
public static class DwgSceneExport
{
    /// <summary>Converts the drawing and writes it to a Wavefront OBJ file with an adjacent MTL library.</summary>
    public static DwgSceneResult SaveObj(DwgDocument document, string objPath, DwgSceneOptions? options = null)
    {
        var result = DwgSceneReader.Read(document, OptionsFor(objPath, options));
        WriteObj(result.Document, objPath);
        return result;
    }

    /// <summary>Writes a scene to a Wavefront OBJ file with an adjacent MTL library atomically.</summary>
    public static void WriteObj(SceneDocument scene, string objPath)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrEmpty(objPath);
        string fullPath = Path.GetFullPath(objPath);
        string directory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        if (Path.GetExtension(fullPath).Equals(".mtl", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The OBJ destination must differ from its material file.", nameof(objPath));
        }

        string objName = Path.GetFileName(fullPath);
        string mtlName = Path.ChangeExtension(objName, ".mtl");
        if (mtlName.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ':' or '#' or '\\'))
        {
            mtlName = $"materials-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(objName)))}.mtl";
        }

        string mtlPath = Path.Combine(directory, mtlName);
        string? objTemp = null;
        string? mtlTemp = null;
        string? mtlBackup = null;
        bool mtlReplaced = false;
        try
        {
            objTemp = AtomicOutput.CreateTemporary(fullPath);
            mtlTemp = AtomicOutput.CreateTemporary(mtlPath);
            using (var objStream = new FileStream(objTemp, FileMode.Truncate, FileAccess.Write, FileShare.None))
            using (var objWriter = new StreamWriter(objStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            using (var mtlStream = new FileStream(mtlTemp, FileMode.Truncate, FileAccess.Write, FileShare.None))
            using (var mtlWriter = new StreamWriter(mtlStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                ObjSceneWriter.Write(scene, objWriter, mtlWriter, mtlName);
            }

            if (File.Exists(mtlPath))
            {
                mtlBackup = Path.Combine(directory, $".dwgio-{Guid.NewGuid():N}.bak");
                File.Move(mtlPath, mtlBackup);
            }

            File.Move(mtlTemp, mtlPath, overwrite: true);
            mtlReplaced = true;
            File.Move(objTemp, fullPath, overwrite: true);
            if (mtlBackup is not null)
            {
                AtomicOutput.TryDelete(mtlBackup);
            }
        }
        catch
        {
            if (mtlBackup is not null && File.Exists(mtlBackup))
            {
                File.Move(mtlBackup, mtlPath, overwrite: true);
            }
            else if (mtlReplaced && File.Exists(mtlPath))
            {
                File.Delete(mtlPath);
            }

            throw;
        }
        finally
        {
            AtomicOutput.TryDelete(objTemp);
            AtomicOutput.TryDelete(mtlTemp);
        }
    }

    /// <summary>Converts the drawing and writes it to a binary glTF (GLB) file.</summary>
    public static DwgSceneResult SaveGlb(DwgDocument document, string glbPath, DwgSceneOptions? options = null)
    {
        var result = DwgSceneReader.Read(document, OptionsFor(glbPath, options));
        WriteGlb(result.Document, glbPath);
        return result;
    }

    /// <summary>Writes a scene to a binary glTF (GLB) file.</summary>
    public static void WriteGlb(SceneDocument scene, string glbPath)
    {
        ArgumentNullException.ThrowIfNull(scene);
        AtomicOutput.Write(glbPath, stream => GlbSceneWriter.Write(scene, stream));
    }

    private static DwgSceneOptions OptionsFor(string path, DwgSceneOptions? options)
    {
        if (options?.ModelKey is { Length: > 0 })
        {
            return options;
        }

        return new DwgSceneOptions
        {
            LengthUnit = options?.LengthUnit ?? "m",
            UseDrawingUnits = options?.UseDrawingUnits ?? false,
            ExpandBlocks = options?.ExpandBlocks ?? true,
            ResolveXrefs = options?.ResolveXrefs ?? false,
            IncludePaperSpace = options?.IncludePaperSpace ?? true,
            HideInvisibleEntities = options?.HideInvisibleEntities ?? false,
            HideInvisibleLayers = options?.HideInvisibleLayers ?? false,
            ModelKey = Path.GetFileName(path),
            ReadProgress = options?.ReadProgress,
        };
    }
}
