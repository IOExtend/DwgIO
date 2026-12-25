namespace DwgIO.Model;

/// <summary>A colour as stored in type-specific entity data (a CMC field), without its optional names.</summary>
/// <param name="ColorIndex">Stored AutoCAD colour index.</param>
/// <param name="PackedColor">Stored colour value, including its high-byte colour method.</param>
/// <param name="ColorByte">Additional raw colour byte.</param>
public sealed record DwgStoredColor(ushort ColorIndex, uint PackedColor, byte ColorByte)
{
    /// <summary>The low 24 bits of the packed colour value (RGB for true colours).</summary>
    public uint Rgb => PackedColor & 0xFFFFFF;
}
