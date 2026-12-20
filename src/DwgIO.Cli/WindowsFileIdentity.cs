using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DwgIO.Cli;

[SupportedOSPlatform("windows")]
internal static class WindowsFileIdentity
{
    public static bool Matches(string source, string destination)
    {
        if (!File.Exists(destination)) return false;

        // Alternate Windows spellings can address the same file without matching as paths.
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        try
        {
            using var sourceHandle = File.OpenHandle(source, FileMode.Open, FileAccess.Read, share);
            using var destinationHandle = File.OpenHandle(destination, FileMode.Open, FileAccess.Read, share);
            const int fileIdInfo = 18; // FILE_INFO_BY_HANDLE_CLASS.FileIdInfo
            uint size = (uint)Marshal.SizeOf<FileId>();
            return GetFileInformationByHandleEx(sourceHandle, fileIdInfo, out var a, size)
                && GetFileInformationByHandleEx(destinationHandle, fileIdInfo, out var b, size)
                && a.Volume == b.Volume && a.Low == b.Low && a.High == b.High;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // If an identity cannot be read, the caller still checks resolved paths.
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId
    {
        public ulong Volume;
        public ulong Low;
        public ulong High;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileId id, uint size);
}