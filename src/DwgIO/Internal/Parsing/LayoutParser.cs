using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses <c>LAYOUT</c> (<c>0x52</c>) dictionary entries from <c>AcDb:AcDbObjects</c> into <see cref="DwgLayoutInfo"/>.
/// </summary>
internal static class LayoutParser
{
    public const ushort LayoutTypeCode = 0x52;

    public static DwgLayoutInfo Parse(
        DwgObjectInfo info,
        byte[] stream,
        int year,
        ushort codepage,
        IReadOnlyDictionary<ulong, string> blockNamesByHandle,
        IReadOnlySet<ulong> viewportHandles)
    {
        var reader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
        ulong handleStreamBits = year >= 2010 ? reader.ReadVarUInt() : 0UL;

        _ = reader.ReadObjectType(year >= 2010);
        _ = reader.ReadHandle();

        EntityDecoder.SkipExtendedData(reader);
        _ = reader.ReadPackedInt(); // reactor count
        _ = reader.ReadBit(); // no extension dictionary
        if (year >= 2013)
        {
            _ = reader.ReadBit(); // has AcDs binary data
        }

        // PlotSettings contributes up to 4 strings (pageSetupName, plotConfigName, paperSize, plotViewName) before LayoutName.
        var strings = RecordStringStream.Open(info, stream, year, codepage, handleStreamBits, reader.PositionBit, "LAYOUT");
        string name = string.Empty;
        if (year >= 2007)
        {
            for (int i = 0; i < 4; i++)
            {
                _ = strings.Read(reader, "LAYOUT", year);
            }

            name = strings.Read(reader, "LAYOUT", year);
        }

        ulong? blockHeaderHandle = null;
        ulong? overallViewportHandle = null;
        var floatingViewports = new List<ulong>();

        if (year >= 2010 && handleStreamBits > 0 && handleStreamBits <= (ulong)info.BitsLength * 8)
        {
            reader.SeekBit(info.BitsLength * 8 - (int)handleStreamBits);
            while (reader.RemainingBits >= 8)
            {
                ulong target;
                try
                {
                    target = reader.ReadHandle().ResolveTarget(info.Handle);
                }
                catch (DwgException)
                {
                    break;
                }

                if (target == 0)
                {
                    continue;
                }

                if (blockHeaderHandle is null && blockNamesByHandle.ContainsKey(target))
                {
                    blockHeaderHandle = target;
                }
                else if (viewportHandles.Contains(target))
                {
                    if (overallViewportHandle is null)
                    {
                        overallViewportHandle = target;
                    }
                    else
                    {
                        floatingViewports.Add(target);
                    }
                }
            }
        }

        bool isModel = name.Equals("Model", StringComparison.OrdinalIgnoreCase)
            || (blockHeaderHandle is ulong bh && blockNamesByHandle.TryGetValue(bh, out string? bName)
                && bName.Equals("*Model_Space", StringComparison.OrdinalIgnoreCase));

        return new DwgLayoutInfo
        {
            Handle = info.Handle,
            Name = string.IsNullOrWhiteSpace(name) ? $"Layout_{info.Handle:X}" : name,
            BlockHeaderHandle = blockHeaderHandle,
            OverallViewportHandle = overallViewportHandle,
            ViewportHandles = floatingViewports,
            IsModelSpace = isModel,
        };
    }
}
