using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>Resolves the stored references of decoded entities to linetypes, owning blocks and spaces.</summary>
internal static class EntityLinker
{
    /// <summary>A reference that leads nowhere leaves its property null, or <see cref="DwgSpace.Unknown"/>.</summary>
    public static void Link(IReadOnlyList<DwgEntity> entities, SymbolTables tables, BlockTable blocks, DwgHeaderHandles? header,
        IReadOnlySet<ulong>? ambiguousPaperOwners = null)
    {
        var linetypes = tables.Linetypes;
        var byLayer = linetypes.Find(linetypes.Control?.ByLayer) ?? FindLinetype(header?.ByLayerLinetype, "ByLayer");
        var byBlock = linetypes.Find(linetypes.Control?.ByBlock) ?? FindLinetype(header?.ByBlockLinetype, "ByBlock");
        var continuous = FindLinetype(header?.ContinuousLinetype, "Continuous");

        var byHandle = new Dictionary<ulong, DwgEntity>(entities.Count);
        foreach (var entity in entities)
        {
            byHandle[entity.Handle] = entity; // of copies left by an incremental save, the last is the current one
        }

        var sheetByEntity = new Dictionary<ulong, ulong>();
        foreach (var block in blocks.Records.Select(r => r.Info).Where(b => b.Space == DwgSpace.Paper))
        {
            foreach (ulong owned in block.OwnedEntityHandles)
            {
                sheetByEntity.TryAdd(owned, block.Handle);
            }
        }

        foreach (var entity in entities)
        {
            if (entity.CommonHandles is not { } common)
            {
                continue;
            }

            LinkLinetype(entity, common);
            entity.Space = SpaceOf(entity);
            entity.SpaceOwnerHandle = common.Flags.EntityMode switch
            {
                // The mode does not name the sheet, so the sheet that lists the entity goes first.
                1 when ambiguousPaperOwners?.Contains(entity.Handle) == true => null,
                1 => sheetByEntity.TryGetValue(entity.Handle, out ulong sheet) ? sheet : blocks.PaperSpaceHandle,
                2 => blocks.ModelSpaceHandle,
                _ => null,
            };
        }

        DwgLinetypeInfo? FindLinetype(ulong? handle, string name) => linetypes.Find(handle ?? 0)
            ?? linetypes.Records.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        void LinkLinetype(DwgEntity entity, EntityHandles common)
        {
            var assigned = common.Flags.Linetype switch
            {
                EntityPropertySource.ByLayer => byLayer,
                EntityPropertySource.ByBlock => byBlock,
                EntityPropertySource.Default => continuous,
                _ => linetypes.Find(common.Linetype),
            };
            entity.Linetype = assigned;

            // A stored reference can also lead to the ByLayer or ByBlock record.
            entity.LinetypeSource = common.Flags.Linetype switch
            {
                EntityPropertySource.ByLayer => DwgLinetypeSource.ByLayer,
                EntityPropertySource.ByBlock => DwgLinetypeSource.ByBlock,
                EntityPropertySource.Default => DwgLinetypeSource.Continuous,
                _ when assigned is not null && assigned == byLayer => DwgLinetypeSource.ByLayer,
                _ when assigned is not null && assigned == byBlock => DwgLinetypeSource.ByBlock,
                _ => DwgLinetypeSource.Explicit,
            };
            entity.EffectiveLinetype = entity.LinetypeSource == DwgLinetypeSource.ByLayer
                ? linetypes.Find(entity.Layer?.References?.Linetype)
                : assigned;
        }

        DwgSpace SpaceOf(DwgEntity entity)
        {
            // A vertex or attribute is where the entity that owns it is. Ownership goes no deeper, so this also
            // ends a cycle in a damaged drawing.
            for (int level = 0; level < 2; level++)
            {
                switch (entity.CommonHandles?.Flags.EntityMode)
                {
                    case 1:
                        return DwgSpace.Paper;
                    case 2:
                        return DwgSpace.Model;
                }

                if (entity.OwnerHandle is not ulong owner)
                {
                    break;
                }

                if (blocks.Find(owner) is not null)
                {
                    return blocks.SpaceOf(owner);
                }

                if (!byHandle.TryGetValue(owner, out var parent))
                {
                    break;
                }

                entity = parent;
            }

            return DwgSpace.Unknown;
        }
    }
}
