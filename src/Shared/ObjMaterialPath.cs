using System.Security.Cryptography;
using System.Text;

namespace DwgIO.Output;

/// <summary>Chooses the Wavefront MTL library path written next to an OBJ destination.</summary>
internal static class ObjMaterialPath
{
    public static string ForObj(string objPath)
    {
        string fullPath = Path.GetFullPath(objPath);
        string directory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        string objName = Path.GetFileName(fullPath);
        string mtlName = Path.ChangeExtension(objName, ".mtl");
        if (mtlName.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ':' or '#' or '\\'))
        {
            mtlName = $"materials-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(objName)))}.mtl";
        }

        return Path.Combine(directory, mtlName);
    }
}
