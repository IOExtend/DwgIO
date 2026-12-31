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

    /// <summary>The first entity of the block, stored before R2004; null when the release lists every owner.</summary>
    public HandleReference? FirstEntity { get; init; }

    /// <summary>The last entity of the block, stored before R2004; null when the release lists every owner.</summary>
    public HandleReference? LastEntity { get; init; }

    /// <summary>Whether the record names first and last entities instead of listing every owned one.</summary>
    public bool NamesOwnedEntities => FirstEntity is { IsNull: false } || LastEntity is { IsNull: false };

    /// <summary>The entities between <c>BLOCK</c> and <c>ENDBLK</c>, in drawing order.</summary>
    public IReadOnlyList<HandleReference> OwnedEntities { get; init; } = [];

    /// <summary>The <c>ENDBLK</c> entity.</summary>
    public HandleReference? EndBlock { get; init; }

    /// <summary>Whether the stored description could not be read; the block keeps its references without it.</summary>
    public bool DescriptionDamaged { get; init; }

    /// <summary>Whether the stored external reference path of an R2007 or later record could not be read.</summary>
    public bool XrefPathDamaged { get; init; }

    /// <summary>Whether a preview is declared but the block settings after it cannot be established.</summary>
    public bool SettingsDamaged { get; init; }

    /// <summary>Whether the stored legacy sequence failed reference framing or delimiter checks.</summary>
    public bool SequenceRejected { get; init; }

    /// <summary>The objects that insert the block. AutoCAD can leave references to erased ones here.</summary>
    public IReadOnlyList<HandleReference> Inserts { get; init; } = [];

    /// <summary>The <c>LAYOUT</c> of a model or paper space block; a null reference for a block definition.</summary>
    public HandleReference? Layout { get; init; }

    /// <summary>Whether every reference was read.</summary>
    public bool IsComplete { get; init; }

    /// <summary>
    /// The first VIEWPORT reached along the stored entity links of a release before R2004; null when they broke
    /// before one.
    /// </summary>
    public ulong? FirstViewport { get; set; }
}

/// <summary>The decoded <c>BLOCK_CONTROL</c> object, which lists the block records.</summary>
internal sealed class BlockControl
{
    public const ushort TypeCode = 0x30;

    public ulong Handle { get; private init; }

    /// <summary>The references to other records, including invalid references but excluding stored nulls.</summary>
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
            control.Records = [.. record.Handles.ReadMany(count, HandleReferenceKind.SoftOwner).Where(r => !r.IsNull || r.IsInvalid)];
            control.ModelSpace = record.Handles.Read(HandleReferenceKind.HardOwner);
            control.PaperSpace = record.Handles.Read(HandleReferenceKind.HardOwner);
            control.IsComplete = year >= 2000 || (record.Data.RemainingBits == 0 && record.CommonHandles.IsComplete
                && control.Records.All(r => !r.IsInvalid && r.Kind == HandleReferenceKind.SoftOwner)
                && control.ModelSpace is { IsInvalid: false, Kind: HandleReferenceKind.HardOwner }
                && control.PaperSpace is { IsInvalid: false, Kind: HandleReferenceKind.HardOwner }
                && record.Handles.MaxRemaining == 0);
            if (!control.IsComplete && year < 2000)
            {
                control.Records = [];
                control.ModelSpace = control.PaperSpace = null;
            }
        }
        catch (DwgException)
        {
            // Keep what was read cleanly on newer releases. In a legacy record a partial
            // list does not prove which of its final references names a space.
            if (year < 2000)
            {
                control.Records = [];
                control.ModelSpace = control.PaperSpace = null;
            }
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
        var controlModel = Existing(control?.ModelSpace);
        var controlPaper = Existing(control?.PaperSpace);
        bool controlSpacesValid = !(controlModel is ulong modelTarget && controlPaper is ulong paperTarget
                && modelTarget == paperTarget)
            && !(controlModel is ulong m && Find(m) is { } modelRecord && IsPaperSpaceName(modelRecord.Info.Name))
            && !(controlPaper is ulong p && Find(p) is { } paperRecord && IsModelSpaceName(paperRecord.Info.Name));
        ModelSpaceHandle = (controlSpacesValid ? controlModel : null) ?? FindByName(ModelSpaceName).FirstOrDefault()?.Info.Handle;
        PaperSpaceHandle = (controlSpacesValid ? controlPaper : null)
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

    /// <summary>
    /// Fills in the owned entities of blocks whose release names only their first and last entities, by following
    /// the stored links between the decoded entities.
    /// </summary>
    /// <param name="entities">Decoded entities of the drawing.</param>
    /// <param name="year">Release year of the drawing.</param>
    /// <param name="report">Receives diagnostics for broken or conflicting sequences.</param>
    /// <returns>Entities without a stored owner that more than one sequence claims, so their block cannot be inferred.</returns>
    public IReadOnlySet<ulong>? ResolveOwnedEntities(IReadOnlyList<DwgEntity> entities, int year, Action<string> report)
    {
        var byHandle = new Dictionary<ulong, DwgEntity>(entities.Count);
        foreach (var entity in entities)
        {
            byHandle[entity.Handle] = entity;
        }

        List<BlockRecord>? broken = null;
        Dictionary<ulong, ulong>? claims = null;
        HashSet<ulong>? ambiguous = null;
        foreach (var record in Records)
        {
            if (record.Info.OwnedEntityHandles.Count > 0 || (!record.NamesOwnedEntities && !record.SequenceRejected))
            {
                continue;
            }

            if (record.SequenceRejected)
            {
                (broken ??= []).Add(record);
                continue;
            }

            if (!TryResolveOwnedEntities(record, byHandle, year, out var handles))
            {
                (broken ??= []).Add(record);
                report($"block {record.Info.Handle:X}: the stored entity sequence cannot be followed; the entity list may be incomplete or out of order.");
                continue;
            }

            claims ??= [];
            foreach (ulong handle in handles)
            {
                if (byHandle[handle].OwnerHandle is not null)
                {
                    continue; // the walk checked it against this block
                }

                if (!claims.TryAdd(handle, record.Info.Handle) && claims[handle] != record.Info.Handle)
                {
                    (ambiguous ??= []).Add(handle);
                }
            }

            record.Info.SetOwnedEntityHandles(handles);
        }

        if (broken is not null)
        {
            // Match the owners EntityLinker will assign. Wait for every intact sequence before falling back
            // to the active paper sheet, and do not claim an entity that two intact sequences disputed.
            var byOwner = entities.Where(e => e.Kind is not (DwgEntityKind.Block or DwgEntityKind.EndBlk))
                .ToLookup(e => e.OwnerHandle ?? (e.CommonHandles?.Flags.EntityMode switch
                {
                    1 when claims?.ContainsKey(e.Handle) != true => PaperSpaceHandle,
                    2 => ModelSpaceHandle,
                    _ => null,
                }), e => e.Handle);
            foreach (var record in broken)
            {
                record.Info.SetOwnedEntityHandles([.. byOwner[record.Info.Handle]]);
            }
        }

        if (ambiguous is not null)
        {
            foreach (var record in Records)
            {
                if (record.Info.OwnedEntityHandles.Any(ambiguous.Contains))
                {
                    record.Info.SetOwnedEntityHandles([.. record.Info.OwnedEntityHandles.Where(h => !ambiguous.Contains(h))]);
                }
            }
            report($"ambiguous block membership: {ambiguous.Count} entity handle(s) without a stored owner are claimed by multiple blocks; first: {ambiguous.First():X}.");
        }

        // Keep R2000's sequence membership without changing the entity's own owner or space.
        if (year < 2000 && claims is not null)
        {
            foreach (var (handle, owner) in claims)
            {
                if (ambiguous?.Contains(handle) == true
                    || !byHandle.TryGetValue(handle, out var entity)
                    || !CanInferLegacyOwner(entity))
                {
                    continue;
                }

                entity.ResolvedOwnerHandle = owner;
            }
        }

        return ambiguous;
    }

    private static bool CanInferLegacyOwner(DwgEntity entity) => entity.OwnerHandle is null
        && entity.HasVerifiedNullOwner && !entity.LegacyNullLayerSequenceRejected;

    private static bool TryResolveOwnedEntities(BlockRecord record, Dictionary<ulong, DwgEntity> byHandle, int year,
        out IReadOnlyList<ulong> handles)
    {
        handles = [];
        if (record.FirstEntity is not { IsNull: false } first || record.LastEntity is not { IsNull: false } last)
        {
            return false;
        }

        // Only mode 0 stores an owner. Modes 1 and 2 state the space instead, without naming the paper sheet, and
        // the owner is assigned after this walk. Mode 3 is reserved: it states neither, so it proves no membership.
        return EntitySequence.TryFollow(first.Target, last.Target, byHandle, Belongs, out handles);

        bool Belongs(DwgEntity entity)
        {
            bool belongs = entity.CommonHandles?.Flags.EntityMode switch
            {
                0 => year < 2000
                    ? entity.OwnerHandle == record.Info.Handle || CanInferLegacyOwner(entity)
                    : EntitySequence.IsOwnedBy(entity, record.Info.Handle),
                1 => record.Info.Space == DwgSpace.Paper,
                2 => record.Info.Space == DwgSpace.Model,
                _ => false,
            };
            // Only the links give the stored order, and it holds as far as they can be followed.
            if (belongs && entity.Kind == DwgEntityKind.Viewport)
            {
                record.FirstViewport ??= entity.Handle;
            }

            return belongs;
        }
    }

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

    private static bool IsModelSpaceName(string name) =>
        name.Equals(ModelSpaceName, StringComparison.OrdinalIgnoreCase);

    private static bool IsPaperSpaceName(string name) =>
        name.StartsWith(PaperSpaceName, StringComparison.OrdinalIgnoreCase);
}
