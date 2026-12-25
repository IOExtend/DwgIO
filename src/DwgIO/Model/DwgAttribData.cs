namespace DwgIO.Model;

/// <summary>
/// Metadata carried by an <c>ATTRIB</c> (<c>0x02</c>) or <c>ATTDEF</c> (<c>0x03</c>) attribute entity.
/// </summary>
public sealed class DwgAttribData
{
    /// <summary>Attribute tag name (DXF group 2).</summary>
    public string Tag { get; init; } = string.Empty;

    /// <summary>Optional attribute prompt string (populated on <c>ATTDEF</c>, DXF group 3).</summary>
    public string? Prompt { get; init; }

    /// <summary>Raw AutoCAD attribute flags (1 = invisible, 2 = constant, 4 = verify, 8 = preset).</summary>
    public int Flags { get; init; }

    /// <summary>The value comes from the MTEXT embedded in a multiline R2018+ attribute, so it can hold MTEXT codes.</summary>
    internal bool HasMTextValue { get; init; }

    /// <summary>True when the attribute is marked invisible (DXF 70 bit 1).</summary>
    public bool IsInvisible => (Flags & 1) != 0;

    /// <summary>True when the attribute is constant (DXF 70 bit 2).</summary>
    public bool IsConstant => (Flags & 2) != 0;
}
