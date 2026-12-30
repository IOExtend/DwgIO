using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DwgIO.Scene;

// The managed file APIs do not expose file IDs. Query the opened file, not its directory or payload.
internal readonly record struct XrefFileIdentity(ulong Volume, ulong Id, ulong IdHigh = 0)
{
    internal static XrefFileIdentity? Read(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (OperatingSystem.IsWindows())
            {
                const int fileIdInfo = 18;
                return GetFileInformationByHandleEx(handle, fileIdInfo, out var info, 24) != 0
                    && (info.IdLow != 0 || info.IdHigh != 0)
                    ? new(info.VolumeSerialNumber, info.IdLow, info.IdHigh)
                    : null;
            }

            int fd = handle.DangerousGetHandle().ToInt32();
            if (OperatingSystem.IsLinux())
            {
                const int atEmptyPath = 0x1000;
                const uint statxIno = 0x100;
                byte emptyPath = 0; // AT_EMPTY_PATH requires a NUL-terminated empty string on older kernels.
                return Statx(fd, in emptyPath, atEmptyPath, statxIno, out var info) == 0
                    && (info.Mask & statxIno) != 0 && info.Inode != 0
                    ? new(((ulong)info.DeviceMajor << 32) | info.DeviceMinor, info.Inode)
                    : null;
            }

            if (OperatingSystem.IsMacOS())
            {
                const uint deviceId = 0x00000002, fileId = 0x02000000;
                var attributes = new DarwinAttributes { BitmapCount = 5, CommonAttributes = deviceId | fileId };
                return FGetAttrList(fd, ref attributes, out var info, 16, 0) == 0
                    && info.Length == 16 && info.FileId != 0
                    ? new(info.Device, info.FileId)
                    : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            // No identity evidence: the caller keeps the literal path and handles any load failure.
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)] // FILE_ID_INFO
    private struct WindowsFileId
    {
        public ulong VolumeSerialNumber;
        public ulong IdLow;
        public ulong IdHigh;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetFileInformationByHandleEx(SafeFileHandle handle, int fileInformationClass,
        out WindowsFileId information, uint bufferSize);

    [StructLayout(LayoutKind.Explicit, Size = 256)] // Linux statx ABI; only the identity fields are used.
    private struct LinuxStatx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
    private static extern int Statx(int fd, in byte emptyPath, int flags, uint mask, out LinuxStatx stat);

    [StructLayout(LayoutKind.Sequential)] // Darwin attrlist
    private struct DarwinAttributes
    {
        public ushort BitmapCount;
        public ushort Reserved;
        public uint CommonAttributes;
        public uint VolumeAttributes;
        public uint DirectoryAttributes;
        public uint FileAttributes;
        public uint ForkAttributes;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)] // fgetattrlist returns a byte count followed by the requested fields.
    private struct DarwinFileId
    {
        public uint Length;
        public uint Device;
        public ulong FileId;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "fgetattrlist", ExactSpelling = true)]
    private static extern int FGetAttrList(int fd, ref DarwinAttributes attributes, out DarwinFileId buffer, nuint bufferSize, nuint options);
}
