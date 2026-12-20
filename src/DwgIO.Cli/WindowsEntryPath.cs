using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DwgIO.Cli;

[SupportedOSPlatform("windows")]
internal static class WindowsEntryPath
{
    public static bool Matches(string source, string destination)
    {
        if (!File.Exists(destination)) return false;

        // Compare the normalized names used to open the entries, not their file IDs:
        // replacing a hard link changes only the named directory entry.
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        try
        {
            using var sourceHandle = File.OpenHandle(source, FileMode.Open, FileAccess.Read, share);
            using var destinationHandle = File.OpenHandle(destination, FileMode.Open, FileAccess.Read, share);
            return GetNormalizedEntryPath(sourceHandle) is { } sourcePath && sourcePath == GetNormalizedEntryPath(destinationHandle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // If a normalized name cannot be read, the caller still checks resolved paths.
            return false;
        }
    }

    private static string? GetNormalizedEntryPath(SafeFileHandle handle)
    {
        var buffer = new char[260];
        // Zero requests FILE_NAME_NORMALIZED with a DOS volume name.
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length >= buffer.Length)
        {
            // For an undersized buffer the returned length includes the terminator.
            buffer = new char[length];
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        }
        if (length == 0 || length >= buffer.Length) return null;

        // A stream belongs to the file entry; replacing that entry removes its streams.
        // Skip the directory prefix so a drive-letter colon is not treated as a stream.
        var path = buffer.AsSpan(0, (int)length);
        int nameStart = path.LastIndexOf('\\') + 1;
        int stream = path[nameStart..].IndexOf(':');
        return new string(stream < 0 ? path : path[..(nameStart + stream)]);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint size, uint flags);
}