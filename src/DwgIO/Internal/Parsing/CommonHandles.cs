namespace DwgIO.Internal.Parsing;

/// <summary>
/// The references every non-entity record starts its handle stream with. A null property is a reference that is
/// not stored (or was not reached); a stored null reference has <see cref="HandleReference.IsNull"/> set.
/// </summary>
internal sealed class ObjectHandles
{
    /// <summary>The owner: the control object of a table entry, the dictionary of a dictionary entry.</summary>
    public HandleReference? Owner { get; private set; }

    public IReadOnlyList<HandleReference> Reactors { get; private set; } = [];

    public HandleReference? ExtensionDictionary { get; private set; }

    /// <summary>Whether every reference was read, so the type-specific ones can follow.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Reads the common references and leaves <paramref name="handles"/> at the first type-specific one.</summary>
    public static ObjectHandles Read(HandleStreamReader handles, uint reactorCount, bool hasExtensionDictionary)
    {
        var result = new ObjectHandles();
        if (!handles.IsAvailable)
        {
            return result;
        }

        try
        {
            result.Owner = handles.Read(HandleReferenceKind.SoftPointer);
            result.Reactors = handles.ReadMany(reactorCount, HandleReferenceKind.SoftPointer);
            result.ExtensionDictionary = hasExtensionDictionary ? handles.Read(HandleReferenceKind.HardOwner) : null;
            result.IsComplete = true;
        }
        catch (DwgException)
        {
            // Keep what was read cleanly; IsComplete stays false.
        }

        return result;
    }
}

/// <summary>Where an entity takes its linetype, plot style or material from (the stored 2-bit flag).</summary>
internal enum EntityPropertySource : byte
{
    ByLayer = 0,
    ByBlock = 1,

    /// <summary>The drawing default; CONTINUOUS for a linetype.</summary>
    Default = 2,

    /// <summary>An explicit reference in the handle stream.</summary>
    Handle = 3,
}

/// <summary>Where the references to the previous and the next entity stand among the common ones.</summary>
internal enum EntityLinkPlacement : byte
{
    /// <summary>
    /// Not stored: R2004 and later do not link entities, and earlier releases leave the links out when the
    /// neighbours have the handles directly before and after the entity's own.
    /// </summary>
    None,

    /// <summary>After the layer and the linetype (R13 and R14).</summary>
    AfterLinetype,

    /// <summary>Before the layer (R2000).</summary>
    BeforeLayer,
}

/// <summary>The fields of the common entity data that decide which references the handle stream holds.</summary>
internal readonly record struct EntityHandleFlags
{
    /// <summary>0 = explicit owner, 1 = paper space, 2 = model space. Only 0 stores an owner reference.</summary>
    public byte EntityMode { get; init; }

    public uint ReactorCount { get; init; }

    public bool HasExtensionDictionary { get; init; }

    public bool HasBookColor { get; init; }

    public EntityLinkPlacement Links { get; init; }

    public EntityPropertySource Linetype { get; init; }

    /// <summary>Stored from R2000; stays <see cref="EntityPropertySource.ByLayer"/> for earlier releases.</summary>
    public EntityPropertySource PlotStyle { get; init; }

    /// <summary>Stored from R2007; stays <see cref="EntityPropertySource.ByLayer"/> for earlier releases.</summary>
    public EntityPropertySource Material { get; init; }

    /// <summary>The visual style flags are stored from R2010.</summary>
    public bool HasFullVisualStyle { get; init; }

    public bool HasFaceVisualStyle { get; init; }

    public bool HasEdgeVisualStyle { get; init; }
}

/// <summary>
/// The references every entity record starts its handle stream with. A null property is a reference that is
/// not stored (or was not reached); a stored null reference has <see cref="HandleReference.IsNull"/> set.
/// </summary>
internal sealed class EntityHandles
{
    /// <summary>The flags the references were read with; they tell why an optional one is absent.</summary>
    public EntityHandleFlags Flags { get; private init; }

    /// <summary>The explicit owner. Null for entities directly in model or paper space, see <see cref="EntityHandleFlags.EntityMode"/>.</summary>
    public HandleReference? Owner { get; private set; }

    /// <summary>
    /// Whether <see cref="Owner"/> can be relied on: a valid reference was read, or the entity mode says there is none.
    /// </summary>
    public bool IsOwnerKnown { get; private set; }

    public IReadOnlyList<HandleReference> Reactors { get; private set; } = [];

    /// <summary>Releases before R2004 always store it, as a null reference when there is no dictionary.</summary>
    public HandleReference? ExtensionDictionary { get; private set; }

    /// <summary>The entity before this one in its block (before R2004), see <see cref="EntityLinkPlacement"/>.</summary>
    public HandleReference? PreviousEntity { get; private set; }

    /// <summary>The entity after this one in its block (before R2004), see <see cref="EntityLinkPlacement"/>.</summary>
    public HandleReference? NextEntity { get; private set; }

    /// <summary>The DBCOLOR object of a colour-book colour.</summary>
    public HandleReference? BookColor { get; private set; }

    public HandleReference? Layer { get; private set; }

    public HandleReference? Linetype { get; private set; }

    public HandleReference? Material { get; private set; }

    public HandleReference? PlotStyle { get; private set; }

    public HandleReference? FullVisualStyle { get; private set; }

    public HandleReference? FaceVisualStyle { get; private set; }

    public HandleReference? EdgeVisualStyle { get; private set; }

    /// <summary>Whether every reference was read, so the type-specific ones can follow.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>
    /// Reads the common references of an entity and leaves <paramref name="handles"/> at the first type-specific
    /// one. The flags carry every difference between the releases (ODA 20.4.2).
    /// </summary>
    public static EntityHandles Read(HandleStreamReader handles, EntityHandleFlags flags)
    {
        var result = new EntityHandles { Flags = flags };
        if (!handles.IsAvailable)
        {
            return result;
        }

        try
        {
            result.Owner = ReadIf(flags.EntityMode == 0, HandleReferenceKind.SoftPointer);
            result.IsOwnerKnown = result.Owner is not { IsInvalid: true };
            result.Reactors = handles.ReadMany(flags.ReactorCount, HandleReferenceKind.SoftPointer);
            result.ExtensionDictionary = ReadIf(flags.HasExtensionDictionary, HandleReferenceKind.HardOwner);
            ReadLinksIf(flags.Links == EntityLinkPlacement.BeforeLayer);
            result.BookColor = ReadIf(flags.HasBookColor, HandleReferenceKind.HardPointer);
            result.Layer = handles.Read(HandleReferenceKind.HardPointer);
            result.Linetype = ReadIf(flags.Linetype == EntityPropertySource.Handle, HandleReferenceKind.HardPointer);
            ReadLinksIf(flags.Links == EntityLinkPlacement.AfterLinetype);
            result.Material = ReadIf(flags.Material == EntityPropertySource.Handle, HandleReferenceKind.HardPointer);
            result.PlotStyle = ReadIf(flags.PlotStyle == EntityPropertySource.Handle, HandleReferenceKind.HardPointer);
            result.FullVisualStyle = ReadIf(flags.HasFullVisualStyle, HandleReferenceKind.HardPointer);
            result.FaceVisualStyle = ReadIf(flags.HasFaceVisualStyle, HandleReferenceKind.HardPointer);
            result.EdgeVisualStyle = ReadIf(flags.HasEdgeVisualStyle, HandleReferenceKind.HardPointer);
            result.IsComplete = true;
        }
        catch (DwgException)
        {
            // Keep what was read cleanly; IsComplete stays false.
        }

        return result;

        HandleReference? ReadIf(bool stored, HandleReferenceKind kind) => stored ? handles.Read(kind) : null;

        void ReadLinksIf(bool stored)
        {
            result.PreviousEntity ??= ReadIf(stored, HandleReferenceKind.SoftPointer);
            result.NextEntity ??= ReadIf(stored, HandleReferenceKind.SoftPointer);
        }
    }
}
