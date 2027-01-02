using System.Globalization;
using DwgIO.Model;

namespace DwgIO.Dxf;

public static partial class DwgDxfExporter
{
    private sealed partial class DrawingWriter
    {
        // Handles that no other part of the file refers to are assigned while writing; these are referred to.
        private readonly ulong _layerTable, _linetypeTable, _styleTable, _blockTable, _dimStyleTable;
        private readonly ulong _plotStyle, _multiLeaderStyle;

        private readonly NameSet _layerNames, _linetypeNames, _styleNames, _blockNames;
        private readonly List<(DwgLayerInfo Layer, string Name, ulong Handle)> _layers = [];
        private readonly List<(DwgLinetypeInfo Linetype, string Name, ulong Handle)> _linetypes = [];
        private readonly List<(DwgTextStyleInfo Style, string Name, ulong Handle)> _styles = [];
        private readonly Dictionary<ulong, int> _layerIndexByHandle = [];
        private readonly Dictionary<ulong, string> _linetypesByHandle = [];
        private readonly Dictionary<string, string> _layersByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, (string Name, ulong Handle, bool IsShapeFile)> _stylesByHandle = [];

        private readonly List<Space> _blocks = [];
        private readonly Dictionary<ulong, Space> _blocksByHandle = [];
        private readonly HashSet<DwgEntity> _delimiters = new(ReferenceEqualityComparer.Instance); // BLOCK and ENDBLK records in use
        private readonly List<DwgEntity> _orphans = [];
        private readonly HashSet<DwgEntity> _recursive = new(ReferenceEqualityComparer.Instance);
        private Space _modelSpace = null!, _activePaperSpace = null!;
        private int _viewports;

        private const string ByLayer = "ByLayer", ByBlock = "ByBlock", Continuous = "Continuous", Standard = "Standard";

        /// <summary>A block record with its block and entities; <see cref="Layout"/> is set for model and paper space.</summary>
        private sealed class Space(string name, ulong record, ulong begin, ulong end)
        {
            public string Name { get; } = name;
            public ulong Record { get; } = record;
            public ulong Begin { get; } = begin;
            public ulong End { get; } = end;
            public DwgBlockInfo? Info { get; init; }
            public DwgSpace Kind { get; init; } = DwgSpace.BlockDefinition;
            public (string Name, ulong Handle)? Layout { get; set; }

            /// <summary>The viewport of the sheet itself, which has the number 1.</summary>
            public DwgEntity? SheetViewport { get; set; }

            /// <summary>Source handle of the viewport that was active last: the sheet viewport or a floating one.</summary>
            public ulong? LastActiveViewport { get; set; }

            private List<DwgEntity> _entities = [];
            private HashSet<DwgEntity>? _entitySet;

            public List<DwgEntity> Entities
            {
                get => _entities;
                set
                {
                    _entities = value;
                    _entitySet = null;
                }
            }

            /// <summary>The entities of the space as a set, built on first lookup so repeated membership checks do not scan the sheet.</summary>
            public bool Contains(DwgEntity entity) =>
                (_entitySet ??= new(_entities, ReferenceEqualityComparer.Instance)).Contains(entity);
        }

        private void PrepareTables()
        {
            // The control objects of the drawing come first, so records that the drawing no longer lists cannot take a name
            // from one that it does list.
            var tables = _document.SymbolTables;
            foreach (var linetype in tables.Linetypes.Records.Concat(_document.Linetypes))
            {
                AddLinetype(linetype);
            }

            foreach (string name in (string[])[ByBlock, ByLayer, Continuous])
            {
                AddLinetype(new DwgLinetypeInfo { Handle = 0, Name = name });
            }

            foreach (var style in tables.TextStyles.Records.Concat(_document.TextStyles))
            {
                AddStyle(style);
            }

            AddStyle(new DwgTextStyleInfo { Handle = 0, Name = Standard, FontFile = "txt", WidthFactor = 1 });

            foreach (var layer in tables.Layers.Records.Concat(_document.Layers))
            {
                AddLayer(layer);
            }

            AddLayer(new DwgLayerInfo { Handle = 0, Name = "0" });
            foreach (var entity in _entities)
            {
                if (entity.LayerName is { } name && !_layerIndexByHandle.ContainsKey(entity.LayerHandle ?? 0))
                {
                    AddLayer(new DwgLayerInfo { Handle = 0, Name = name });
                }
            }

            void AddLinetype(DwgLinetypeInfo linetype)
            {
                if (linetype.Handle != 0 && _linetypesByHandle.ContainsKey(linetype.Handle))
                {
                    return;
                }

                // The three built-in linetypes exist once, whatever their capitalization.
                string? existing = linetype.Name.ToUpperInvariant() switch
                {
                    "BYLAYER" or "BYBLOCK" or "CONTINUOUS" => _linetypes.Select(l => l.Name)
                        .FirstOrDefault(n => n.Equals(linetype.Name, StringComparison.OrdinalIgnoreCase)),
                    _ => null,
                };
                if (existing is null)
                {
                    existing = _linetypeNames.Add(linetype.Name, "LINETYPE");
                    _linetypes.Add((linetype, existing, KeepHandle(linetype.Handle)));
                }

                _linetypesByHandle.TryAdd(linetype.Handle, existing);
            }

            void AddStyle(DwgTextStyleInfo style)
            {
                if ((style.Handle != 0 && _stylesByHandle.ContainsKey(style.Handle))
                    || (style.Handle == 0 && _styles.Exists(s => s.Name.Equals(style.Name, StringComparison.OrdinalIgnoreCase))))
                {
                    return;
                }

                // A shape file has no name; its file name identifies it.
                string name = style.IsShapeFile ? "" : _styleNames.Add(style.Name, "STYLE");
                ulong handle = KeepHandle(style.Handle);
                _styles.Add((style, name, handle));
                _stylesByHandle.TryAdd(style.Handle, (name, handle, style.IsShapeFile));
            }

            void AddLayer(DwgLayerInfo layer)
            {
                if ((layer.Handle != 0 && _layerIndexByHandle.ContainsKey(layer.Handle))
                    || (layer.Handle == 0 && _layersByName.ContainsKey(layer.Name)))
                {
                    return;
                }

                string name = _layerNames.Add(layer.Name, "LAYER");
                _layers.Add((layer, name, KeepHandle(layer.Handle)));
                _layersByName.TryAdd(layer.Name, name);
                if (layer.Handle != 0)
                {
                    _layerIndexByHandle.Add(layer.Handle, _layers.Count - 1);
                }
            }
        }

        private void PrepareSpaces()
        {
            var blocks = _document.Blocks.DistinctBy(b => b.Handle).ToList();
            var begins = ByOwner(DwgEntityKind.Block);
            var ends = ByOwner(DwgEntityKind.EndBlk);
            var model = Choose(DwgSpace.Model, _header?.Handles.ModelSpaceBlockRecord);
            var paper = Choose(DwgSpace.Paper, _header?.Handles.PaperSpaceBlockRecord);
            _modelSpace = AddSpace("*Model_Space", model, DwgSpace.Model);
            _activePaperSpace = AddSpace("*Paper_Space", paper, DwgSpace.Paper);

            int sheet = 0;
            foreach (var block in blocks.Where(b => b.Space == DwgSpace.Paper && b != paper))
            {
                AddSpace(string.Create(CultureInfo.InvariantCulture, $"*Paper_Space{sheet++}"), block, DwgSpace.Paper);
            }

            // The record of an anonymous block has no number. The BLOCK entity it owns usually stores the full name; a
            // copy of a dynamic block can store the name of the block it was made from instead.
            var fullNames = begins.Where(b => b.Value.BlockName is { Length: > 0 }).ToDictionary(b => b.Key, b => b.Value.BlockName!);

            var definitions = blocks.Where(b => b.Space != DwgSpace.Paper && b != model)
                .Select(b => (Block: b, Name: b.Name.StartsWith('*') && fullNames.TryGetValue(b.Handle, out string? full)
                    && full.StartsWith(b.Name, StringComparison.OrdinalIgnoreCase) ? full : b.Name))
                .Select(b => (b.Block, b.Name, IsUnnumbered: b.Name.Length > 1 && b.Name[0] == '*' && !char.IsAsciiDigit(b.Name[^1])));
            int number = 0;
            var names = blocks.Select(b => fullNames.GetValueOrDefault(b.Handle, b.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (block, stored, isUnnumbered) in definitions)
            {
                string name = stored;
                while (isUnnumbered && !names.Add(name = string.Create(CultureInfo.InvariantCulture, $"{stored}{++number}")))
                {
                    // Another block of the drawing has this name.
                }

                AddSpace(name, block, DwgSpace.BlockDefinition);
            }

            NameLayouts();
            AssignEntities();

            Dictionary<ulong, DwgEntity> ByOwner(DwgEntityKind kind) =>
                _entities.Where(e => e.Kind == kind && e.OwnerHandle is not null)
                    .DistinctBy(e => e.OwnerHandle).ToDictionary(e => e.OwnerHandle!.Value);

            DwgBlockInfo? Choose(DwgSpace space, ulong? preferred) =>
                blocks.Find(b => b.Space == space && b.Handle == preferred) ?? blocks.Find(b => b.Space == space);

            Space AddSpace(string name, DwgBlockInfo? block, DwgSpace kind)
            {
                ulong source = block?.Handle ?? 0;
                var space = new Space(_blockNames.Add(name, "BLOCK"), KeepHandle(source),
                    KeepHandle(Delimiter(begins)), KeepHandle(Delimiter(ends)))
                {
                    Info = block,
                    Kind = kind,
                };
                _blocks.Add(space);
                if (block is not null)
                {
                    _blocksByHandle[block.Handle] = space;
                }

                return space;

                ulong Delimiter(Dictionary<ulong, DwgEntity> records)
                {
                    if (block is null || !records.TryGetValue(source, out var record))
                    {
                        return 0;
                    }

                    _delimiters.Add(record);
                    return record.Handle;
                }
            }
        }

        private void NameLayouts()
        {
            var names = new NameSet(_escapeSupplementaryCharacters);
            _modelSpace.Layout = (names.Add("Model", "Model"), KeepHandle(LayoutOf(_modelSpace)?.Handle ?? 0));
            foreach (var space in _blocks.Where(b => b.Kind == DwgSpace.Paper))
            {
                var layout = LayoutOf(space);
                space.Layout = (names.Add(layout?.Name, "Layout"), KeepHandle(layout?.Handle ?? 0));
            }
        }

        private DwgLayoutInfo? LayoutOf(Space space) => space.Info is not { } block ? null
            : _document.Layouts.FirstOrDefault(l => l.BlockHeaderHandle == block.Handle)
                ?? _document.Layouts.FirstOrDefault(l => l.Handle != 0 && l.Handle == block.LayoutHandle);

        private void AssignEntities()
        {
            foreach (var entity in _entities)
            {
                if (entity.Kind is DwgEntityKind.Vertex or DwgEntityKind.SeqEnd or DwgEntityKind.Block or DwgEntityKind.EndBlk
                    || (entity.Kind == DwgEntityKind.Attrib && ParentOf(entity) is { Kind: DwgEntityKind.Insert, Handle: not 0 }))
                {
                    continue; // written with the entity or block it belongs to
                }

                var space = entity.OwnerHandle is ulong owner && _blocksByHandle.TryGetValue(owner, out var block) ? block
                    : entity.IsModelSpace || entity.Space == DwgSpace.Model ? _modelSpace
                    : entity.Space == DwgSpace.Paper ? _activePaperSpace
                    : null;
                if (space is null || entity.Kind == DwgEntityKind.Attrib)
                {
                    _orphans.Add(entity);
                }
                else
                {
                    space.Entities.Add(entity);
                }
            }

            // The block record lists the entities in drawing order, the object stream does not.
            foreach (var space in _blocks)
            {
                var order = new Dictionary<ulong, int>();
                foreach (ulong handle in space.Info?.OwnedEntityHandles ?? [])
                {
                    order.TryAdd(handle, order.Count);
                }

                // The R2013/R2018 reader already checked block erasure against the raw records.
                // For other drawings, trust absence only if every slot names a member (possibly undecoded).
                if (!_document.HasReadBlockErasure
                    && space.Info is { HasOwnedEntityList: true } info && _mapped.Contains(info.Handle)
                    && (order.Count == 0 || space.Entities.Count(e => order.ContainsKey(e.Handle)
                        && (e.OwnerHandle is null || e.OwnerHandle == info.Handle))
                        + order.Keys.Count(h => IsUndecodedMember(h, info.Handle, isAttribute: false)) == order.Count))
                {
                    _erased.UnionWith(space.Entities.Where(e => (e.OwnerHandle is null || e.OwnerHandle == info.Handle)
                        && !order.ContainsKey(e.Handle) && IsUnmapped(e)));
                }
                space.Entities = [.. space.Entities.Where(e => !_erased.Contains(e))
                    .OrderBy(e => order.GetValueOrDefault(e.Handle, int.MaxValue))];
            }

            foreach (var space in _blocks.Where(b => b.Kind == DwgSpace.Paper))
            {
                FindSheetViewport(space);
            }
        }

        /// <summary>
        /// Tells the viewport of the sheet from the one that was active last. A layout stores the active one first, which can
        /// be empty, and then a list of all its viewports that starts with the sheet viewport.
        /// </summary>
        private void FindSheetViewport(Space space)
        {
            if (LayoutOf(space) is not { } layout)
            {
                return;
            }

            var viewports = space.Entities.Where(e => e.Kind == DwgEntityKind.Viewport && e.Handle != 0).ToList();
            ulong? first = layout.OverallViewportHandle;
            space.LastActiveViewport = layout.LastActiveViewportHandle;
            if (layout.IsSheetViewportUnknown)
            {
                return; // the conventions below could number a floating viewport as the sheet
            }
            if (layout.SheetViewportHandle is ulong sheetViewport)
            {
                space.SheetViewport = viewports.Find(v => v.Handle == sheetViewport);
                return;
            }
            // Layouts supplied without an explicit sheet handle can still use the legacy reference convention.
            if ((!layout.HasActiveViewport && first is not null) || layout.ViewportHandles.Count > 0)
            {
                ulong? sheet = layout.HasActiveViewport ? layout.ViewportHandles[0] : first;
                space.SheetViewport = viewports.Find(v => v.Handle == sheet);
                return;
            }

            // Without a layout list, the sheet is the first viewport in the block's stored order. Object-stream
            // order is not a substitute: more than one viewport can show its paper coordinates at 1:1. An entity
            // before it that was not decoded can be the sheet viewport itself.
            if (space.Info is { OwnedEntityHandles.Count: > 0 } block && viewports.Count > 0
                && block.OwnedEntityHandles.Contains(viewports[0].Handle)
                && block.OwnedEntityHandles.TakeWhile(h => h != viewports[0].Handle).All(_entitiesByHandle.ContainsKey))
            {
                space.SheetViewport = viewports[0];
                return;
            }

            var matches = viewports.Where(v => ShowsItsSheet(v.Viewport)).Take(2).ToArray();
            space.SheetViewport = matches.Length == 1 ? matches[0]
                : viewports.Count == 1 && viewports[0].Handle == first ? viewports[0] : null;

            static bool ShowsItsSheet(DwgViewportData? view) =>
                view is { Height: > 0 }
                && Math.Abs(view.ViewHeight - view.Height) <= 1e-6 * view.Height
                && Math.Abs(view.ViewCenter.X - view.Center.X) <= 1e-6 * view.Height
                && Math.Abs(view.ViewCenter.Y - view.Center.Y) <= 1e-6 * view.Height;
        }

        /// <summary>The block that an entity shows.</summary>
        private Space? ShownBlock(DwgEntity entity) => entity.Kind switch
        {
            DwgEntityKind.Insert or DwgEntityKind.Dimension => Find(entity.BlockHeaderHandle),
            DwgEntityKind.MultiLeader => Find(entity.MultiLeader?.Block?.BlockHandle ?? entity.MultiLeader?.BlockHandle),
            _ => null,
        };

        private Space? Find(ulong? block) => _blocksByHandle.GetValueOrDefault(block ?? 0);

        private static bool IsZeroScale(DwgPoint3D scale) => scale.X == 0 || scale.Y == 0 || scale.Z == 0;

        private static bool HasInvalidArrayCounts(DwgEntity entity, DwgInsertData insert) =>
            entity.TypeCode == 0x08 &&
            (insert.ColumnCount is < 1 or > short.MaxValue || insert.RowCount is < 1 or > short.MaxValue);

        /// <summary>Finds the references that make a damaged block contain itself. A reader would never finish drawing it.</summary>
        private void FindRecursiveReferences()
        {
            var open = new HashSet<Space>();
            var done = new HashSet<Space>();
            var path = new Stack<(Space Block, int Next)>();
            foreach (var start in _blocks)
            {
                if (!done.Contains(start))
                {
                    open.Add(start);
                    path.Push((start, 0));
                }

                while (path.TryPop(out var step))
                {
                    if (step.Next == step.Block.Entities.Count)
                    {
                        open.Remove(step.Block);
                        done.Add(step.Block);
                        continue;
                    }

                    path.Push((step.Block, step.Next + 1));
                    var entity = step.Block.Entities[step.Next];
                    // A reference with invalid scale or array counts is skipped anyway, so it cannot make its block recurse.
                    if (entity.Kind == DwgEntityKind.Insert && entity.Insert is { } insert &&
                        (IsZeroScale(insert.Scale) || HasInvalidArrayCounts(entity, insert))
                        || ShownBlock(entity) is not { } shown)
                    {
                        continue;
                    }

                    if (open.Contains(shown))
                    {
                        _recursive.Add(entity);
                    }
                    else if (!done.Contains(shown))
                    {
                        open.Add(shown);
                        path.Push((shown, 0));
                    }
                }
            }
        }

        private string LayerNameOf(DwgEntity entity) =>
            entity.LayerHandle is ulong handle && _layerIndexByHandle.TryGetValue(handle, out int index) ? _layers[index].Name
                : _layersByName.GetValueOrDefault(entity.LayerName ?? "0", "0");

        /// <summary>Null when the entity takes the linetype of its layer, which DXF does not store.</summary>
        private string? LinetypeNameOf(DwgEntity entity) => entity.LinetypeSource switch
        {
            DwgLinetypeSource.ByBlock => BuiltInLinetype(ByBlock),
            DwgLinetypeSource.Continuous => BuiltInLinetype(Continuous),
            DwgLinetypeSource.Explicit when entity.Linetype is { } linetype => _linetypesByHandle.GetValueOrDefault(linetype.Handle),
            _ => null,
        };

        private (string Name, ulong Handle) StyleOf(ulong? handle)
        {
            if (_stylesByHandle.TryGetValue(handle ?? 0, out var style) && !style.IsShapeFile)
            {
                return (style.Name, style.Handle);
            }

            var standard = _styles.Find(s => s.Name.Equals(Standard, StringComparison.OrdinalIgnoreCase));
            return (standard.Name, standard.Handle);
        }

        private void WriteTables()
        {
            WriteViewportTable();

            BeginTable("LTYPE", _linetypeTable, _linetypes.Count);
            foreach (var (linetype, name, handle) in _linetypes)
            {
                WriteLinetype(linetype, name, handle);
            }

            _dxf.Pair(0, "ENDTAB");
            BeginTable("LAYER", _layerTable, _layers.Count);
            foreach (var (layer, name, handle) in _layers)
            {
                WriteLayer(layer, name, handle);
            }

            _dxf.Pair(0, "ENDTAB");
            BeginTable("STYLE", _styleTable, _styles.Count);
            foreach (var (style, name, handle) in _styles)
            {
                WriteStyle(style, name, handle);
            }

            _dxf.Pair(0, "ENDTAB");
            BeginTable("VIEW", _dxf.NewHandle(), 0);
            _dxf.Pair(0, "ENDTAB");
            BeginTable("UCS", _dxf.NewHandle(), 0);
            _dxf.Pair(0, "ENDTAB");

            ulong applications = _dxf.NewHandle();
            BeginTable("APPID", applications, 1);
            BeginRecord("APPID", _dxf.NewHandle(), applications, "AcDbRegAppTableRecord");
            _dxf.Pair(2, "ACAD");
            _dxf.Pair(70, 0);
            _dxf.Pair(0, "ENDTAB");

            BeginTable("DIMSTYLE", _dimStyleTable, 1);
            _dxf.Pair(100, "AcDbDimStyleTable");
            WriteDimensionStyle();
            _dxf.Pair(0, "ENDTAB");

            BeginTable("BLOCK_RECORD", _blockTable, _blocks.Count);
            foreach (var block in _blocks)
            {
                BeginRecord("BLOCK_RECORD", block.Record, _blockTable, "AcDbBlockTableRecord");
                _dxf.Pair(2, block.Name);
                _dxf.Handle(340, block.Layout?.Handle ?? 0);
                if (block.Info?.InsertionUnits is >= 0 and <= 24)
                {
                    // AC1021 defines no US survey codes; the unitless code stands in for them, as in $INSUNITS.
                    _dxf.Pair(70, block.Info.InsertionUnits.Value <= (int)DwgInsUnits.Parsecs
                        ? block.Info.InsertionUnits.Value
                        : (int)DwgInsUnits.Unitless);
                }
                if (block.Info?.IsExplodable is bool explodable) _dxf.Pair(280, explodable ? 1 : 0);
                if (block.Info?.ScalingMode is 0 or 1) _dxf.Pair(281, block.Info.ScalingMode.Value);
            }

            _dxf.Pair(0, "ENDTAB");
        }

        private void BeginTable(string name, ulong handle, int count) =>
            _dxf.Table(name, handle.ToString("X", CultureInfo.InvariantCulture), count);

        private void BeginRecord(string type, ulong handle, ulong table, string subclass, int handleCode = 5)
        {
            _dxf.Pair(0, type);
            _dxf.Handle(handleCode, handle);
            _dxf.Handle(330, table);
            _dxf.Pair(100, "AcDbSymbolTableRecord");
            _dxf.Pair(100, subclass);
        }

        /// <summary>One model space view that shows the stored extents.</summary>
        private void WriteViewportTable()
        {
            const double aspect = 1.5;
            double x = 0, y = 0, height = 1000;
            if (_header is { } header)
            {
                double width = header.ExtMax.X - header.ExtMin.X, depth = header.ExtMax.Y - header.ExtMin.Y;
                double needed = Math.Max(depth, width / aspect) * 1.05;
                // An empty drawing stores extents that are turned inside out.
                if (width >= 0 && depth >= 0 && needed > 0 && double.IsFinite(needed))
                {
                    (x, y, height) = (header.ExtMin.X + width / 2, header.ExtMin.Y + depth / 2, needed);
                }
            }

            ulong table = _dxf.NewHandle();
            BeginTable("VPORT", table, 1);
            BeginRecord("VPORT", _dxf.NewHandle(), table, "AcDbViewportTableRecord");
            _dxf.Pair(2, "*Active");
            _dxf.Pair(70, 0);
            _dxf.Point(10, new DwgPoint2D(0, 0));
            _dxf.Point(11, new DwgPoint2D(1, 1));
            _dxf.Point(12, new DwgPoint2D(x, y));
            _dxf.Point(13, new DwgPoint2D(0, 0));
            _dxf.Point(14, new DwgPoint2D(10, 10));
            _dxf.Point(15, new DwgPoint2D(10, 10));
            _dxf.Vector(16, 0, 0, 1);
            _dxf.Vector(17, 0, 0, 0);
            _dxf.Pair(40, height);
            _dxf.Pair(41, aspect);
            _dxf.Pair(42, 50.0);
            _dxf.Pair(43, 0.0);
            _dxf.Pair(44, 0.0);
            _dxf.Pair(50, 0.0);
            _dxf.Pair(51, 0.0);
            _dxf.Pair(71, 0);
            _dxf.Pair(72, 100);
            _dxf.Pair(73, 1);
            _dxf.Pair(74, 3);
            _dxf.Pair(75, 0);
            _dxf.Pair(76, 0);
            _dxf.Pair(77, 0);
            _dxf.Pair(78, 0);
            _dxf.Pair(0, "ENDTAB");
        }

        private void WriteLinetype(DwgLinetypeInfo linetype, string name, ulong handle)
        {
            BeginRecord("LTYPE", handle, _linetypeTable, "AcDbLinetypeTableRecord");
            _dxf.Pair(2, name);
            _dxf.Pair(70, linetype.IsXrefDependent ? 48 : 0);
            _dxf.Text(3, linetype.Description);
            _dxf.Pair(72, 65);
            var dashes = double.IsFinite(linetype.PatternLength) && linetype.Dashes.All(d => double.IsFinite(d.Length)) ? linetype.Dashes : [];
            _dxf.Pair(73, dashes.Count);
            _dxf.Pair(40, dashes.Count == 0 ? 0 : linetype.PatternLength);
            foreach (var dash in dashes)
            {
                _dxf.Pair(49, dash.Length);
                // Without its text, style or shape file the element stays as a plain dash or gap.
                bool isComplete = _stylesByHandle.TryGetValue(dash.TextStyleHandle ?? 0, out var style)
                    && ((dash.HasText && dash.Text is not null) || dash.HasShape)
                    && double.IsFinite(dash.Scale + dash.RotationRadians + dash.Offset.X + dash.Offset.Y);
                _dxf.Pair(74, isComplete ? dash.Flags & 7 : 0); // AC1021 has no flag for upright text
                if (!isComplete)
                {
                    continue;
                }

                _dxf.Pair(75, dash.ShapeNumber ?? 0);
                _dxf.Handle(340, style.Handle);
                _dxf.Pair(46, dash.Scale);
                _dxf.Angle(50, WritableAngle(dash.RotationRadians));
                _dxf.Pair(44, dash.Offset.X);
                _dxf.Pair(45, dash.Offset.Y);
                if (dash.HasText)
                {
                    _dxf.Text(9, dash.Text!);
                }
            }
        }

        private void WriteLayer(DwgLayerInfo layer, string name, ulong handle)
        {
            BeginRecord("LAYER", handle, _layerTable, "AcDbLayerTableRecord");
            _dxf.Pair(2, name);
            _dxf.Pair(70, (layer.IsFrozen ? 1 : 0) | (layer.IsFrozenInNewViewports ? 2 : 0) | (layer.IsLocked ? 4 : 0)
                | (layer.IsXrefDependent ? 48 : 0));
            _dxf.Pair(62, (layer.IsOff ? -1 : 1) * (layer.ColorIndex is >= 1 and <= 255 ? layer.ColorIndex : 7));
            if (layer.TrueColorRgb is <= 0xFFFFFF and uint rgb)
            {
                _dxf.Pair(420, (int)rgb);
            }

            string? linetype = layer.References?.Linetype is { } reference ? _linetypesByHandle.GetValueOrDefault(reference.Target) : null;
            _dxf.Pair(6, linetype is null || linetype == BuiltInLinetype(ByLayer) || linetype == BuiltInLinetype(ByBlock)
                ? BuiltInLinetype(Continuous)
                : linetype);
            if (!layer.IsPlottable)
            {
                _dxf.Pair(290, 0);
            }

            _dxf.Pair(370, layer.LineWeight >= 0 ? layer.LineWeight : -3);
            _dxf.Handle(390, _plotStyle);
        }

        private void WriteStyle(DwgTextStyleInfo style, string name, ulong handle)
        {
            BeginRecord("STYLE", handle, _styleTable, "AcDbTextStyleTableRecord");
            _dxf.Pair(2, name);
            _dxf.Pair(70, (style.IsShapeFile ? 1 : 0) | (style.IsVertical ? 4 : 0) | (style.IsXrefDependent ? 48 : 0));
            _dxf.Pair(40, style.FixedHeight >= 0 && double.IsFinite(style.FixedHeight) ? style.FixedHeight : 0.0);
            _dxf.Pair(41, style.WidthFactor > 0 && double.IsFinite(style.WidthFactor) ? style.WidthFactor : 1.0);
            _dxf.Angle(50, WritableAngle(style.ObliqueAngleRadians));
            _dxf.Pair(71, (style.IsBackward ? 2 : 0) | (style.IsUpsideDown ? 4 : 0));
            _dxf.Pair(42, style.LastHeight > 0 && double.IsFinite(style.LastHeight) ? style.LastHeight : 2.5);
            _dxf.Text(3, style.FontFile);
            _dxf.Text(4, style.BigFontFile);
        }

        private void WriteBlock(Space block)
        {
            bool isPaper = block.Kind == DwgSpace.Paper;
            var info = block.Info;
            var basePoint = block.Kind == DwgSpace.BlockDefinition && info is not null ? info.BasePoint : default;
            if (!double.IsFinite(basePoint.X + basePoint.Y + basePoint.Z))
            {
                basePoint = default;
            }

            BeginBlockRecord("BLOCK", block.Begin);
            _dxf.Pair(100, "AcDbBlockBegin");
            _dxf.Pair(2, block.Name);
            _dxf.Pair(70, block.Kind != DwgSpace.BlockDefinition || info is null ? 0
                : (info.IsAnonymous || block.Name.StartsWith('*') ? 1 : 0) | (info.HasAttributes ? 2 : 0)
                    | (info.IsXref || info.IsXrefOverlay ? 4 : 0) | (info.IsXrefOverlay ? 8 : 0));
            _dxf.Point(10, basePoint);
            _dxf.Pair(3, block.Name);
            _dxf.Text(1, info is { IsXref: true } or { IsXrefOverlay: true } ? info.XrefPath ?? "" : "");

            // The description is optional: it is omitted when its encoded form does not fit a DXF string group.
            // The complete text remains in the JSON output.
            if (info?.Description is { Length: > 0 } description
                && Utf8.GetByteCount(EncodeString(description, _escapeSupplementaryCharacters)) <= TextGroupByteLimit)
            {
                _dxf.Text(4, description);
            }

            // The entities of model space and the active sheet are in the ENTITIES section.
            if (block != _modelSpace && block != _activePaperSpace)
            {
                WriteEntities(block);
            }

            BeginBlockRecord("ENDBLK", block.End);
            _dxf.Pair(100, "AcDbBlockEnd");

            void BeginBlockRecord(string type, ulong handle)
            {
                _dxf.Pair(0, type);
                _dxf.Handle(5, handle);
                _dxf.Handle(330, block.Record);
                _dxf.Pair(100, "AcDbEntity");
                if (isPaper)
                {
                    _dxf.Pair(67, 1);
                }

                _dxf.Pair(8, "0");
            }
        }
    }
}
