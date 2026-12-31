using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>What a reference means for its target: whether it owns it and whether the target must be kept.</summary>
internal enum HandleReferenceKind : byte
{
    /// <summary>The record does not say, and the reading field did not supply a kind.</summary>
    Unspecified,
    SoftOwner,
    HardOwner,
    SoftPointer,
    HardPointer,
}

/// <summary>One stored handle reference, resolved against the handle of the record that holds it.</summary>
/// <param name="Code">The stored 4-bit reference code.</param>
/// <param name="Target">Absolute target handle, or 0 for a null or invalid reference.</param>
/// <param name="Kind">Reference kind: from the code when it states one, otherwise from the field.</param>
/// <param name="IsInvalid">Whether the code is unassigned or a relative reference leaves the handle range.</param>
internal readonly record struct HandleReference(byte Code, ulong Target, HandleReferenceKind Kind, bool IsInvalid = false)
{
    public bool IsNull => Target == 0;

    /// <summary>Whether the reference was stored as a distance from the record's own handle.</summary>
    public bool IsRelative => Code is 6 or 8 or 10 or 12;

    /// <summary>The target, or null for a null or invalid reference.</summary>
    public ulong? TargetOrNull => Target == 0 ? null : Target;

    /// <summary>Resolves a raw handle field.</summary>
    /// <param name="raw">The handle field as stored.</param>
    /// <param name="recordHandle">Handle of the record that holds the reference; relative codes count from it.</param>
    /// <param name="fieldKind">Kind of the field. Relative codes do not store one, so it comes from here.</param>
    public static HandleReference Resolve(DwgHandle raw, ulong recordHandle, HandleReferenceKind fieldKind)
    {
        var kind = raw.Code switch
        {
            2 => HandleReferenceKind.SoftOwner,
            3 => HandleReferenceKind.HardOwner,
            4 => HandleReferenceKind.SoftPointer,
            5 => HandleReferenceKind.HardPointer,
            _ => fieldKind,
        };

        // Handle 0 is the null handle, so a relative reference can neither reach it nor wrap around.
        bool valid = raw.Code switch
        {
            0 or 2 or 3 or 4 or 5 => true,
            6 => recordHandle < ulong.MaxValue,
            8 => recordHandle > 1,
            10 => raw.Value <= ulong.MaxValue - recordHandle,
            12 => raw.Value < recordHandle,
            _ => false,
        };

        return new HandleReference(raw.Code, valid ? raw.ResolveTarget(recordHandle) : 0, kind, !valid);
    }
}
