using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses LTYPE and STYLE records, the control objects of the symbol tables, and dictionaries. Damaged data throws
/// <see cref="DwgException"/>; damaged references of a table record leave the properties they feed null.
/// </summary>
internal static class SymbolTableParser
{
    public const ushort DictionaryTypeCode = 0x2A;
    public const ushort LayerControlTypeCode = 0x32;
    public const ushort StyleControlTypeCode = 0x34;
    public const ushort StyleTypeCode = 0x35;
    public const ushort LinetypeControlTypeCode = 0x38;
    public const ushort LinetypeTypeCode = 0x39;
    public const string DictionaryWithDefaultClass = "ACDBDICTIONARYWDFLT";

    public static bool IsDictionary(DwgObjectInfo info) =>
        info.TypeCode == DictionaryTypeCode || info.ClassName == DictionaryWithDefaultClass;

    public static DwgLinetypeInfo ParseLinetype(ObjectRecord record)
    {
        var data = record.Data;
        string name = record.ReadString();
        bool xrefDependent = ObjectRecordPreamble.ReadTableEntryXrefFields(data, record.Year);
        string description = record.ReadString();
        double patternLength = data.ReadPackedDouble();
        _ = data.ReadRawByte(); // alignment, always 'A'
        int count = data.ReadRawByte();
        var dashes = new DwgLinetypeDash[count];
        for (int i = 0; i < count; i++)
        {
            dashes[i] = new DwgLinetypeDash
            {
                Length = data.ReadPackedDouble(),
                ShapeCode = (ushort)data.ReadPackedShort(),
                Offset = new DwgPoint2D(data.ReadRawDouble(), data.ReadRawDouble()),
                Scale = data.ReadPackedDouble(),
                RotationRadians = data.ReadPackedDouble(),
                Flags = (ushort)data.ReadPackedShort(),
            };
        }

        // The string area follows even without text before R2007, but nothing after it needs its size.
        byte[] strings = Array.Exists(dashes, d => d.HasText) ? ReadStringArea(record) : [];
        var styles = ReadDashStyles(record, count);
        for (int i = 0; i < count; i++)
        {
            dashes[i] = dashes[i] with
            {
                Text = dashes[i].HasText ? ReadDashText(strings, dashes[i].ShapeCode, record) : null,
                Style = i < styles.Length ? styles[i] : null,
            };
        }

        return new DwgLinetypeInfo
        {
            Handle = record.Info.Handle,
            Name = name,
            IsXrefDependent = xrefDependent,
            Description = description,
            PatternLength = patternLength,
            Dashes = dashes,
        };
    }

    public static DwgTextStyleInfo ParseTextStyle(ObjectRecord record)
    {
        var data = record.Data;
        string name = record.ReadString();
        bool xrefDependent = ObjectRecordPreamble.ReadTableEntryXrefFields(data, record.Year);
        bool isShapeFile = data.ReadBit();
        bool isVertical = data.ReadBit();
        double fixedHeight = data.ReadPackedDouble();
        double widthFactor = data.ReadPackedDouble();
        double obliqueAngle = data.ReadPackedDouble();
        byte generation = data.ReadRawByte();
        double lastHeight = data.ReadPackedDouble();
        return new DwgTextStyleInfo
        {
            Handle = record.Info.Handle,
            Name = name,
            IsXrefDependent = xrefDependent,
            IsShapeFile = isShapeFile,
            IsVertical = isVertical,
            FixedHeight = fixedHeight,
            WidthFactor = widthFactor,
            ObliqueAngleRadians = obliqueAngle,
            IsBackward = (generation & 2) != 0,
            IsUpsideDown = (generation & 4) != 0,
            LastHeight = lastHeight,
            FontFile = record.ReadString(),
            BigFontFile = record.ReadString(),
        };
    }

    public static TableControlRecord ParseControl(ObjectRecord record)
    {
        var entries = record.Handles.ReadMany(record.Data.ReadPackedInt(), HandleReferenceKind.SoftOwner);
        HandleReference? byBlock = null;
        HandleReference? byLayer = null;
        if (record.Info.TypeCode == LinetypeControlTypeCode)
        {
            try
            {
                byBlock = record.Handles.Read(HandleReferenceKind.HardOwner);
                byLayer = record.Handles.Read(HandleReferenceKind.HardOwner);
            }
            catch (DwgException)
            {
                // The entries are still good.
            }
        }

        return new TableControlRecord
        {
            Handle = record.Info.Handle,
            Entries = entries,
            ByBlock = byBlock,
            ByLayer = byLayer,
        };
    }

    public static DictionaryRecord ParseDictionary(ObjectRecord record)
    {
        uint count = record.Data.ReadPackedInt();
        ushort cloningFlag = (ushort)record.Data.ReadPackedShort();
        bool isHardOwner = record.Data.ReadRawByte() != 0;

        // Read the references first: they reject an implausible count before any name is read.
        var targets = record.Handles.ReadMany(count, isHardOwner ? HandleReferenceKind.HardOwner : HandleReferenceKind.SoftOwner);
        var entries = new DictionaryEntry[targets.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            entries[i] = new DictionaryEntry(record.ReadString(), targets[i]);
        }

        HandleReference? defaultEntry = null;
        if (record.Info.ClassName == DictionaryWithDefaultClass && record.Handles.MaxRemaining > 0)
        {
            try
            {
                defaultEntry = record.Handles.Read(HandleReferenceKind.HardPointer);
            }
            catch (DwgException)
            {
                // The entries are still good.
            }
        }

        return new DictionaryRecord
        {
            Handle = record.Info.Handle,
            Entries = entries,
            CloningFlag = cloningFlag,
            IsHardOwner = isHardOwner,
            DefaultEntry = defaultEntry,
        };
    }

    /// <summary>The fixed-size block of NUL-terminated dash texts: 256 codepage bytes, or 256 UTF-16 units since R2007.</summary>
    private static byte[] ReadStringArea(ObjectRecord record)
    {
        var area = new byte[record.Year >= 2007 ? 512 : 256];
        for (int i = 0; i < area.Length; i++)
        {
            area[i] = record.Data.ReadRawByte();
        }

        return area;
    }

    /// <param name="area">The string area.</param>
    /// <param name="offset">Start of the text in characters: bytes before R2007, UTF-16 units since.</param>
    /// <param name="record">The record, for its release and encoding.</param>
    private static string? ReadDashText(byte[] area, int offset, ObjectRecord record)
    {
        int unit = record.Year >= 2007 ? 2 : 1;
        int start = offset * unit;
        if (start >= area.Length)
        {
            return null;
        }

        int end = start;
        while (end < area.Length && (area[end] | area[end + unit - 1]) != 0)
        {
            end += unit;
        }

        return (unit == 2 ? Encoding.Unicode : record.Encoding).GetString(area, start, end - start);
    }

    /// <summary>One reference for every dash, null for the plain ones; empty when they cannot be read.</summary>
    private static HandleReference[] ReadDashStyles(ObjectRecord record, int count)
    {
        try
        {
            _ = record.Handles.Read(HandleReferenceKind.HardPointer); // xref block
            return record.Handles.ReadMany((uint)count, HandleReferenceKind.HardPointer);
        }
        catch (DwgException)
        {
            return [];
        }
    }
}
