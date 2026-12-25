using System.Buffers.Binary;
using System.Text;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

internal static class AppInfoHistoryParser
{
    // Observed in files with the counted AppInfoDataList history payload.
    private static ReadOnlySpan<byte> Header =>
        [0x53, 0xDE, 0x38, 0x1D, 0xEC, 0x43, 0x21, 0xCA, 0x96, 0x19, 0xE1, 0xE2, 0x17, 0x1A, 0x2A, 0x67,
         0x3B, 0xD9, 0x7F, 0xF7, 0x3C, 0xBB, 0xCE, 0x08, 0xA0, 0x53, 0xD8, 0xED, 0xD2, 0x8D, 0xC5, 0xC7];

    private static ReadOnlySpan<byte> VersionEntry =>
        [0x1B, 0xD8, 0x48, 0xF3, 0xCC, 0x0A, 0x3E, 0x4D, 0xBA, 0xB1, 0xCF, 0x81, 0xF7, 0xB4, 0x50, 0xB3];

    public static DwgAppInfoHistoryInfo? Parse(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith(Header))
        {
            // A payload that stops inside the signature is a cut-off list, not an unknown layout.
            if (Header.StartsWith(data))
            {
                throw new DwgException("AppInfoHistory signature is truncated.");
            }

            return null;
        }

        data = data[Header.Length..];
        if (ReadCount(ref data) != 0)
        {
            return null;
        }

        if (!ReadString(ref data).SequenceEqual("A\0p\0p\0I\0n\0f\0o\0D\0a\0t\0a\0L\0i\0s\0t\0"u8))
        {
            return null;
        }

        uint count = ReadCount(ref data);
        // Minimum record: 16-byte identifier and two-byte string length.
        if (count > data.Length / 18)
        {
            throw new DwgException("AppInfoHistory entry list is truncated.");
        }

        string? version = null;
        for (uint i = 0; i < count; i++)
        {
            if (data.Length < 16)
            {
                throw new DwgException("AppInfoHistory entry identifier is truncated.");
            }

            bool isVersion = data[..16].SequenceEqual(VersionEntry);
            data = data[16..];
            var value = ReadString(ref data);
            if (isVersion && version is null)
            {
                version = Encoding.Unicode.GetString(value);
            }
        }

        if (!data.IsEmpty)
        {
            // An unrecognized variant, not a verified counted list.
            return null;
        }

        return new((int)count, version);
    }

    private static uint ReadCount(ref ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new DwgException("AppInfoHistory count is truncated.");
        }

        uint value = BinaryPrimitives.ReadUInt32LittleEndian(data);
        data = data[4..];
        return value;
    }

    private static ReadOnlySpan<byte> ReadString(ref ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            throw new DwgException("AppInfoHistory string length is truncated.");
        }

        int byteCount = BinaryPrimitives.ReadUInt16LittleEndian(data) * 2;
        data = data[2..];
        if (byteCount == 0)
        {
            return [];
        }

        if (byteCount > data.Length)
        {
            throw new DwgException("AppInfoHistory string is truncated.");
        }

        var value = data[..byteCount];
        data = data[byteCount..];
        if (BinaryPrimitives.ReadUInt16LittleEndian(value[^2..]) != 0)
        {
            throw new DwgException("AppInfoHistory string is not NUL-terminated.");
        }

        return value[..^2];
    }
}
