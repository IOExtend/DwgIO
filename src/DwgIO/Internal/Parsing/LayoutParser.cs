using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses <c>LAYOUT</c> (<c>0x52</c>) dictionary entries from <c>AcDb:AcDbObjects</c> into <see cref="DwgLayoutInfo"/>.
/// </summary>
internal static class LayoutParser
{
    public const ushort LayoutTypeCode = 0x52;

    /// <summary>Whether the record is a layout: AutoCAD 2000 saves it under a class code, later releases under its fixed one.</summary>
    public static bool IsLayout(DwgObjectInfo info) => info.TypeCode == LayoutTypeCode || info.ClassName == "LAYOUT";

    /// <summary>
    /// Reads the layout name of an R2000 or R2004 record, which follows the inline plot settings (ODA 20.4.84).
    /// R2004 refers to the plot view by handle instead of name and adds the shade plot settings.
    /// </summary>
    private static string ReadInlineName(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        void Strings(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = strings.Read(reader, "LAYOUT", year);
            }
        }

        void Shorts(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = reader.ReadPackedShort();
            }
        }

        void Doubles(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = reader.ReadPackedDouble();
            }
        }

        Strings(2); // page setup and printer names
        Shorts(1); // plot layout flags
        Doubles(6); // margins and paper size
        Strings(1); // paper size name
        Doubles(2); // plot origin
        Shorts(3); // paper units, rotation and plot type
        Doubles(4); // plot window
        if (year == 2000)
        {
            Strings(1); // plot view name
        }

        Doubles(2); // custom scale
        Strings(1); // style sheet
        Shorts(1); // scale type
        Doubles(3); // scale factor and paper image origin
        if (year == 2004)
        {
            Shorts(3); // shade plot mode, resolution level and DPI
        }

        return strings.Read(reader, "LAYOUT", year);
    }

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
        if (year is 2000 or 2004)
        {
            int dataEndBit = info.BitsLength * 8 - (int)handleStreamBits;
            if (handleStreamBits < 8 || dataEndBit <= reader.PositionBit)
            {
                throw new DwgException("LAYOUT has invalid object size or handle stream framing.");
            }
            reader.LimitTo(dataEndBit);
        }

        EntityDecoder.SkipExtendedData(reader);
        _ = reader.ReadPackedInt(); // reactor count
        if (year >= 2004)
        {
            _ = reader.ReadBit(); // no extension dictionary
        }

        if (year >= 2013)
        {
            _ = reader.ReadBit(); // has AcDs binary data
        }

        // From R2007 the string stream holds 4 plot settings strings (page setup, printer, paper size, style sheet) before the name.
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
        else
        {
            name = ReadInlineName(reader, strings, year);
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
            SheetViewportHandle = hasActiveViewport
                ? (floatingViewports.Count > 0 ? floatingViewports[0] : null)
                : overallViewportHandle,
            ViewportHandles = floatingViewports,
            HasActiveViewport = hasActiveViewport,
            IsModelSpace = isModel,
        };
    }
}
