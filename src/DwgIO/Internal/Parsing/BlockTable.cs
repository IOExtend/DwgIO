using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// A decoded <c>BLOCK_RECORD</c> with its references as stored. A null reference property was not reached;
/// a stored null reference has <see cref="HandleReference.IsNull"/> set. Targets are not checked for existence.
/// </summary>
internal sealed class BlockRecord
{
    public required DwgBlockInfo Info { get; init; }

    public required ObjectHandles CommonHandles { get; init; }

    /// <summary>Whether the record came from an external reference.</summary>
    public bool IsXrefDependent { get; init; }

    /// <summary>The <c>BLOCK</c> entity.</summary>
    public HandleReference? BeginBlock { get; init; }

    /// <summary>The entities between <c>BLOCK</c> and <c>ENDBLK</c>, in drawing order.</summary>
    public IReadOnlyList<HandleReference> OwnedEntities { get; init; } = [];

    /// <summary>The <c>ENDBLK</c> entity.</summary>
    public HandleReference? EndBlock { get; init; }

    /// <summary>The objects that insert the block. AutoCAD can leave references to erased ones here.</summary>
    public IReadOnlyList<HandleReference> Inserts { get; init; } = [];

    /// <summary>The <c>LAYOUT</c> of a model or paper space block; a null reference for a block definition.</summary>
    public HandleReference? Layout { get; init; }

    /// <summary>Whether every reference was read.</summary>
    public bool IsComplete { get; init; }
}

/// <summary>The decoded <c>BLOCK_CONTROL</c> object, which lists the block records.</summary>
internal sealed class BlockControl
{
    public const ushort TypeCode = 0x30;

    public ulong Handle { get; private init; }

    /// <summary>The non-null references to the records other than <see cref="ModelSpace"/> and <see cref="PaperSpace"/>.</summary>
    public IReadOnlyList<HandleReference> Records { get; private set; } = [];

    public HandleReference? ModelSpace { get; private set; }

    /// <summary>The paper space of the layout that was last active; the other sheets are in <see cref="Records"/>.</summary>
    public HandleReference? PaperSpace { get; private set; }

    /// <summary>Whether every reference was read.</summary>
    public bool IsComplete { get; private set; }

    /// <exception cref="DwgException">The data is truncated. Damaged references do not throw.</exception>
    public static BlockControl Parse(DwgObjectInfo info, byte[] stream, int year, ushort codepage)
    {
        var record = ObjectRecord.Open(info, stream, year, codepage);
        uint count = record.Data.ReadPackedInt(); // excludes model and paper space
        var control = new BlockControl { Handle = info.Handle };
        try
        {
            control.Records = [.. record.Handles.ReadMany(count, HandleReferenceKind.SoftOwner).Where(r => !r.IsNull)];
            control.ModelSpace = record.Handles.Read(HandleReferenceKind.HardOwner);
            control.PaperSpace = record.Handles.Read(HandleReferenceKind.HardOwner);
            control.IsComplete = true;
        }
        catch (DwgException)
        {
            // Keep what was read cleanly; IsComplete stays false.
        }

        return control;
    }
}

/// <summary>The block records of a drawing, with model and paper space told apart from block definitions.</summary>
internal sealed class BlockTable
{
    private const string ModelSpaceName = "*Model_Space";
    private const string PaperSpaceName = "*Paper_Space";

    private readonly Dictionary<ulong, BlockRecord> _byHandle;

    /// <param name="control">The control object, or null when it is missing or unreadable.</param>
    /// <param name="records">The records, in stream order.</param>
    public BlockTable(BlockControl? control, IReadOnlyList<BlockRecord> records)
    {
        Control = control;
        Records = records;
        _byHandle = new Dictionary<ulong, BlockRecord>(records.Count);
        foreach (var record in records)
        {
            _byHandle.TryAdd(record.Info.Handle, record);
        }

        // Names are only a fallback: AutoCAD stores "*Paper_Space" for every sheet, so that name must be unique to count.
        ModelSpaceHandle = Existing(control?.ModelSpace) ?? FindByName(ModelSpaceName).FirstOrDefault()?.Info.Handle;
        PaperSpaceHandle = Existing(control?.PaperSpace)
            ?? (FindByName(PaperSpaceName).Take(2).ToList() is [var only] ? only.Info.Handle : null);
        foreach (var record in records)
        {
            record.Info.Space = SpaceOf(record.Info.Handle);
        }
    }

    public static BlockTable Empty { get; } = new(null, []);

    public BlockControl? Control { get; }

    public IReadOnlyList<BlockRecord> Records { get; }

    /// <summary>Handle of the model space record, or null when there is none.</summary>
    public ulong? ModelSpaceHandle { get; }

    /// <summary>Handle of the active paper space record, or null when there is none or it cannot be told.</summary>
    public ulong? PaperSpaceHandle { get; }

    public BlockRecord? Find(ulong handle) => _byHandle.GetValueOrDefault(handle);

    /// <summary><see cref="DwgSpace.Unknown"/> when there is no such record.</summary>
    public DwgSpace SpaceOf(ulong handle)
    {
        if (Find(handle) is not { } record)
        {
            return DwgSpace.Unknown;
        }

        if (handle == ModelSpaceHandle)
        {
            return DwgSpace.Model;
        }

        return handle == PaperSpaceHandle || record.Info.LayoutHandle is not null
            || record.Info.Name.StartsWith(PaperSpaceName, StringComparison.OrdinalIgnoreCase)
                ? DwgSpace.Paper
                : DwgSpace.BlockDefinition;
    }

    private ulong? Existing(HandleReference? reference) =>
        reference is { } r && _byHandle.ContainsKey(r.Target) ? r.Target : null;

    private IEnumerable<BlockRecord> FindByName(string name) =>
        Records.Where(r => r.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
