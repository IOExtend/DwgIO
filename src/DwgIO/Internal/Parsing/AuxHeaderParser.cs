using System.Buffers.Binary;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses the decompressed <c>AcDb:AuxHeader</c> payload: a fixed 123-byte little-endian layout (plus up
/// to three trailing words in R2018 files), per libredwg's auxheader.spec. AutoCAD's R2018 variant is
/// normalised to the ODA layout before the fields are read.
/// </summary>
internal static class AuxHeaderParser
{
    // Offsets into the normalised ODA layout.
    private const int MinSize = 123;
    private const int AutoCadR2018MinSize = 129;

    public static DwgAuxHeader Parse(byte[] data, int year)
    {
        if (data.Length < MinSize)
        {
            throw new DwgException($"AuxHeader is {data.Length} bytes; the fixed layout needs {MinSize}.");
        }

        // R2000 uses the fixed offsets even when a newer writer stores another value after the save counter.
        // For other releases the -1 word tells the two layouts apart.
        bool isAutoCadR2018 = false;
        if (year != 2000 && ReadU32(data, 11) != uint.MaxValue)
        {
            if (ReadU32(data, 13) != uint.MaxValue)
            {
                throw new DwgException("AuxHeader has no -1 marker at offset 11 or 13.");
            }

            if (data.Length < AutoCadR2018MinSize)
            {
                throw new DwgException(
                    $"AuxHeader is {data.Length} bytes; the R2018 layout needs {AutoCadR2018MinSize}.");
            }

            isAutoCadR2018 = true;
        }

        var bytes = (byte[])data.Clone();
        if (isAutoCadR2018)
        {
            NormaliseR2018(bytes);
        }

        var created = ReadTime(bytes, 63);
        var modified = ReadTime(bytes, 71);
        return new DwgAuxHeader
        {
            Intro = [bytes[0], bytes[1], bytes[2]],
            DwgVersion = ReadU16(bytes, 3),
            MaintVersion = ReadU16(bytes, 5),
            Numsaves = ReadU32(bytes, 7),
            CreatedRaw = created,
            ModifiedRaw = modified,
            // 32 bits: the next word is the educational plot stamp.
            Handseed = ReadU32(bytes, 79),
            CreatedUtc = ToUtc(created),
            ModifiedUtc = ToUtc(modified),
        };
    }

    /// <summary>AutoCAD's R2018 auxheader writes the maint_version as 32 bits and two extra words in the
    /// version area; compact them out in place.</summary>
    private static void NormaliseR2018(byte[] bytes)
    {
        Buffer.BlockCopy(bytes, 9, bytes, 7, 18);  // through dwg_version_1
        Buffer.BlockCopy(bytes, 27, bytes, 25, 2); // maint_version_1
        Buffer.BlockCopy(bytes, 31, bytes, 27, 4); // dwg/maint_version_2
        Buffer.BlockCopy(bytes, 37, bytes, 31, 92); // unknown words through zero_8
        Array.Clear(bytes, 123, 6);
    }

    private static ushort ReadU16(byte[] b, int pos) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(pos));

    private static uint ReadU32(byte[] b, int pos) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos));

    private static (uint, uint) ReadTime(byte[] b, int pos) => (ReadU32(b, pos), ReadU32(b, pos + 4));

    private static DateTime? ToUtc((uint JulianDay, uint Milliseconds) time) =>
        SummaryInfoParser.ToDateTimeUtc(time.JulianDay, time.Milliseconds) is long ticks
            ? new DateTime(ticks, DateTimeKind.Utc)
            : null;
}
