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
        byte[] record = stream[info.BitsStart..(info.BitsStart + info.BitsLength)];
        var reader = new BitReaderMsb(record);
        ulong handleStreamBits = ObjectRecordPreamble.ReadUpToHandle(reader, year, info.BitsLength * 8);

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
        bool hasActiveViewport = false;
        bool isAfterBlock = false; // where the viewport that was active last is stored
        var floatingViewports = new List<ulong>();

        if (ObjectRecordPreamble.HasHandleStreamPosition(year) && handleStreamBits > 0 && handleStreamBits <= (ulong)info.BitsLength * 8)
        {
            var handles = new BitReaderMsb(record);
            handles.SeekBit(info.BitsLength * 8 - (int)handleStreamBits);
            while (handles.RemainingBits >= 8)
            {
                ulong target;
                try
                {
                    target = handles.ReadHandle().ResolveTarget(info.Handle);
                }
                catch (DwgException)
                {
                    break;
                }

                if (isAfterBlock)
                {
                    hasActiveViewport = target != 0 && viewportHandles.Contains(target);
                    isAfterBlock = false;
                }

                if (target == 0)
                {
                    continue;
                }

                if (blockHeaderHandle is null && blockNamesByHandle.ContainsKey(target))
                {
                    blockHeaderHandle = target;
                    isAfterBlock = true;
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
            HasActiveViewport = hasActiveViewport,
            IsModelSpace = isModel,
        };
    }
}
