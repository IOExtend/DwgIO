namespace DwgIO.Model;

/// <summary>
/// One class entry from the <c>AcDb:Classes</c> section defining a custom or class-indexed object type
/// (codes 500 and above).
/// </summary>
public sealed class DwgClassInfo
{
    /// <summary>Class type code assigned in this drawing (500 and above).</summary>
    public required ushort ClassNumber { get; init; }

    /// <summary>AutoCAD proxy capability flags.</summary>
    public required ushort ProxyFlags { get; init; }

    /// <summary>Application name (e.g. <c>ObjectDBX Classes</c>).</summary>
    public required string AppName { get; init; }

    /// <summary>C++ class name (e.g. <c>AcDbLayout</c>).</summary>
    public required string CppClassName { get; init; }

    /// <summary>DXF record name (e.g. <c>LAYOUT</c>).</summary>
    public required string DxfName { get; init; }

    /// <summary>Whether the class was a zombie when saved.</summary>
    public bool WasZombie { get; init; }

    /// <summary>Base class identifier: <c>0x1F2</c> (498) for drawable entities, <c>0x1F3</c> (499) for non-entity objects.</summary>
    public required ushort ItemClassId { get; init; }

    /// <summary>True when <see cref="ItemClassId"/> is <c>0x1F2</c> (drawable entity).</summary>
    public bool IsEntity => ItemClassId == 0x1F2;

    /// <summary>Number of instances declared in the class table (R2004+).</summary>
    public uint InstanceCount { get; init; }

    /// <summary>DWG version that introduced the class.</summary>
    public uint DwgVersion { get; init; }

    /// <summary>Maintenance version that introduced the class.</summary>
    public uint MaintVersion { get; init; }

    /// <summary>Resolved display name: <see cref="DxfName"/> when non-empty, else <see cref="CppClassName"/>.</summary>
    public string DisplayName => !string.IsNullOrEmpty(DxfName)
        ? DxfName
        : !string.IsNullOrEmpty(CppClassName) ? CppClassName : $"Class_{ClassNumber}";

    /// <summary>Short summary of class number and DXF/C++ name.</summary>
    public override string ToString() => $"{ClassNumber} {DisplayName} ({CppClassName})";
}
