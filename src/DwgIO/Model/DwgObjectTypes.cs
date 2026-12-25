namespace DwgIO.Model;

/// <summary>
/// The fixed object type codes of the DWG format: the name and the entity-or-object flag of every fixed
/// code, following the object type list of the Open Design Specification for .dwg files. Class-defined
/// records (codes 500 and above) are not fixed: their name and flag come from the drawing's class list
/// (see <see cref="DwgClassInfo"/>).
/// </summary>
public static class DwgObjectTypes
{
    private const ushort FirstClassCode = 500;
    private const bool Entity = true;
    private const bool NonEntity = false;

    // One row per code; reserved codes are listed so that their flag is a decision, not a gap.
    private static readonly Dictionary<ushort, (string Name, bool IsEntity)> FixedTypes = new()
    {
        [0x00] = ("UNUSED", NonEntity),
        [0x01] = ("TEXT", Entity),
        [0x02] = ("ATTRIB", Entity),
        [0x03] = ("ATTDEF", Entity),
        [0x04] = ("BLOCK", Entity),
        [0x05] = ("ENDBLK", Entity),
        [0x06] = ("SEQEND", Entity),
        [0x07] = ("INSERT", Entity),
        [0x08] = ("MINSERT", Entity),
        [0x09] = ("RESERVED_09", NonEntity),
        [0x0A] = ("VERTEX_2D", Entity),
        [0x0B] = ("VERTEX_3D", Entity),
        [0x0C] = ("VERTEX_MESH", Entity),
        [0x0D] = ("VERTEX_PFACE", Entity),
        [0x0E] = ("VERTEX_PFACE_FACE", Entity),
        [0x0F] = ("POLYLINE_2D", Entity),
        [0x10] = ("POLYLINE_3D", Entity),
        [0x11] = ("ARC", Entity),
        [0x12] = ("CIRCLE", Entity),
        [0x13] = ("LINE", Entity),
        [0x14] = ("DIMENSION_ORDINATE", Entity),
        [0x15] = ("DIMENSION_LINEAR", Entity),
        [0x16] = ("DIMENSION_ALIGNED", Entity),
        [0x17] = ("DIMENSION_ANG3PT", Entity),
        [0x18] = ("DIMENSION_ANG2LN", Entity),
        [0x19] = ("DIMENSION_RADIUS", Entity),
        [0x1A] = ("DIMENSION_DIAMETER", Entity),
        [0x1B] = ("POINT", Entity),
        [0x1C] = ("3DFACE", Entity),
        [0x1D] = ("POLYLINE_PFACE", Entity),
        [0x1E] = ("POLYLINE_MESH", Entity),
        [0x1F] = ("SOLID", Entity),
        [0x20] = ("TRACE", Entity),
        [0x21] = ("SHAPE", Entity),
        [0x22] = ("VIEWPORT", Entity),
        [0x23] = ("ELLIPSE", Entity),
        [0x24] = ("SPLINE", Entity),
        [0x25] = ("REGION", Entity),
        [0x26] = ("3DSOLID", Entity),
        [0x27] = ("BODY", Entity),
        [0x28] = ("RAY", Entity),
        [0x29] = ("XLINE", Entity),
        [0x2A] = ("DICTIONARY", NonEntity),
        [0x2B] = ("OLEFRAME", Entity),
        [0x2C] = ("MTEXT", Entity),
        [0x2D] = ("LEADER", Entity),
        [0x2E] = ("TOLERANCE", Entity),
        [0x2F] = ("MLINE", Entity),
        [0x30] = ("BLOCK_CONTROL", NonEntity),
        [0x31] = ("BLOCK_RECORD", NonEntity),
        [0x32] = ("LAYER_CONTROL", NonEntity),
        [0x33] = ("LAYER", NonEntity),
        [0x34] = ("STYLE_CONTROL", NonEntity),
        [0x35] = ("STYLE", NonEntity),
        [0x36] = ("RESERVED_36", NonEntity),
        [0x37] = ("RESERVED_37", NonEntity),
        [0x38] = ("LTYPE_CONTROL", NonEntity),
        [0x39] = ("LTYPE", NonEntity),
        [0x3A] = ("RESERVED_3A", NonEntity),
        [0x3B] = ("RESERVED_3B", NonEntity),
        [0x3C] = ("VIEW_CONTROL", NonEntity),
        [0x3D] = ("VIEW", NonEntity),
        [0x3E] = ("UCS_CONTROL", NonEntity),
        [0x3F] = ("UCS", NonEntity),
        [0x40] = ("VPORT_CONTROL", NonEntity),
        [0x41] = ("VPORT", NonEntity),
        [0x42] = ("APPID_CONTROL", NonEntity),
        [0x43] = ("APPID", NonEntity),
        [0x44] = ("DIMSTYLE_CONTROL", NonEntity),
        [0x45] = ("DIMSTYLE", NonEntity),
        [0x46] = ("VX_CONTROL", NonEntity),
        [0x47] = ("VX_TABLE_RECORD", NonEntity),
        [0x48] = ("GROUP", NonEntity),
        [0x49] = ("MLINESTYLE", NonEntity),
        [0x4A] = ("OLE2FRAME", Entity),
        [0x4B] = ("DUMMY", NonEntity),
        [0x4C] = ("LONG_TRANSACTION", NonEntity),
        [0x4D] = ("LWPOLYLINE", Entity),
        [0x4E] = ("HATCH", Entity),
        [0x4F] = ("XRECORD", NonEntity),
        [0x50] = ("PLACEHOLDER", NonEntity),
        [0x51] = ("VBA_PROJECT", NonEntity),
        [0x52] = ("LAYOUT", NonEntity),
        [0x1F2] = ("PROXY_ENTITY", Entity),
        [0x1F3] = ("PROXY_OBJECT", NonEntity),
    };

    // DXF names of the class-defined entities this library decodes. Some writers store such a class with the item
    // class ID of an object, so the name decides for them.
    private static readonly HashSet<string> DecodedEntityClasses = new(StringComparer.Ordinal)
    {
        "MULTILEADER",
        Internal.Parsing.EntityDecoder.ArcDimensionClass,
    };

    /// <summary>Name for a fixed type code: the AutoCAD or table name, <c>RESERVED_XX</c> for a code the
    /// specification leaves blank, <c>Class_XX</c> for a class-defined code and <c>Object_XX</c> for any
    /// other code. <see cref="DwgObjectInfo.TypeName"/> also resolves class names.</summary>
    public static string Name(ushort typeCode) =>
        FixedTypes.TryGetValue(typeCode, out var type)
            ? type.Name
            : typeCode >= FirstClassCode ? $"Class_{typeCode}" : $"Object_{typeCode:X}";

    /// <summary>Tells whether a record of this fixed code is a drawable entity. A code outside the table,
    /// including a class-defined one (500+) whose class is not known here, is not an entity.</summary>
    public static bool IsEntity(ushort typeCode) =>
        FixedTypes.TryGetValue(typeCode, out var type) && type.IsEntity;

    /// <summary>The entity flag of a record in one drawing: a class-defined code takes it from its class,
    /// and is not an entity without one; a class entry never overrides a fixed code. A class whose name is in
    /// <see cref="DecodedEntityClasses"/> is an entity whatever its item class ID.</summary>
    internal static bool IsEntityInDrawing(ushort typeCode, IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode) =>
        IsEntityInDrawing(typeCode, classesByCode, DecodedEntityClasses);

    /// <summary>The same rule with the class names given by the caller.</summary>
    internal static bool IsEntityInDrawing(
        ushort typeCode, IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode, HashSet<string> decodedEntityClasses) =>
        typeCode < FirstClassCode
            ? IsEntity(typeCode)
            : classesByCode is not null && classesByCode.TryGetValue(typeCode, out var cls)
                && (cls.IsEntity || decodedEntityClasses.Contains(cls.DxfName));

    /// <summary>Every fixed type name the table knows, for validating a filter list.</summary>
    public static IReadOnlyCollection<string> KnownNames { get; } =
        [.. FixedTypes.Values.Select(type => type.Name)];
}
