using System.Buffers;
using System.Globalization;
using System.Text;
using DwgIO.Internal.Parsing;
using DwgIO.Model;

namespace DwgIO.Dxf;

public static partial class DwgDxfExporter
{
    /// <summary>
    /// Writes the whole decoded drawing as ASCII DXF: header variables, tables, blocks, the entities of model space, paper
    /// space and block definitions, and the layouts.
    /// </summary>
    /// <remarks>
    /// The file has version AC1021 (AutoCAD 2007) and is UTF-8 without a byte order mark. Coordinates are written with
    /// all their digits, in drawing units. Entities keep their handles. An entity that cannot be written is left out and
    /// listed in the result; it never stops the export. The output stream remains open.
    /// </remarks>
    /// <param name="document">Drawing read with its objects and entities.</param>
    /// <param name="output">Stream that receives the file.</param>
    /// <returns>What was written and what was left out.</returns>
    public static DwgDxfDrawingResult WriteDrawing(DwgDocument document, Stream output) =>
        WriteDrawing(document, output, escapeSupplementaryCharacters: false);

    /// <summary>Writes the whole decoded drawing as UTF-8 DXF, with optional Unicode compatibility escapes.</summary>
    /// <param name="document">Drawing read with its objects and entities.</param>
    /// <param name="output">Stream that receives the file and remains open.</param>
    /// <param name="escapeSupplementaryCharacters">Write characters outside the basic multilingual plane as pairs of
    /// <c>\U+</c> escapes for the DXF reader in Autodesk Navisworks Manage 2027. Other readers may show literal escapes.</param>
    /// <returns>What was written and what was left out.</returns>
    public static DwgDxfDrawingResult WriteDrawing(DwgDocument document, Stream output, bool escapeSupplementaryCharacters)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);

        // The header comes first but has to name a handle above all others, and an entity can refer to a later one that
        // turns out to be skipped. The first pass only finds these out.
        var drawing = new DrawingWriter(document, escapeSupplementaryCharacters);
        drawing.Write(TextWriter.Null);
        using var writer = new StreamWriter(output, Utf8, bufferSize: 8192, leaveOpen: true) { NewLine = "\r\n" };
        drawing.Write(writer);
        return drawing.Report();
    }

    /// <summary>
    /// Text as a DXF string: control characters become a caret pair and a caret gets a space, because a reader would
    /// combine it with the next character. An unpaired surrogate becomes U+FFFD.
    /// </summary>
    private static string EncodeString(string value, bool escapeSupplementaryCharacters) =>
        EncodeControls(value, encodeCaret: true, escapeSupplementaryCharacters);

    private static string EncodeControls(string value, bool encodeCaret, bool escapeSupplementaryCharacters,
        bool controlsAlreadyEncoded = false)
    {
        StringBuilder? result = null;
        var remaining = value.AsSpan();
        int copied = 0;
        while (!remaining.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(remaining, out var rune, out int consumed);
            string? replacement = status != OperationStatus.Done ? "\uFFFD"
                : escapeSupplementaryCharacters && !rune.IsBmp
                    ? string.Create(CultureInfo.InvariantCulture, $"\\U+{(int)remaining[0]:X4}\\U+{(int)remaining[1]:X4}")
                : !controlsAlreadyEncoded && rune.Value < 0x20 ? "^" + (char)(rune.Value + 0x40)
                : !controlsAlreadyEncoded && rune.Value is 0x7F or 0x85 or 0x2028 or 0x2029 ? " " // some readers end a line here
                : encodeCaret && rune.Value == '^' ? "^ "
                : null;
            if (replacement is not null)
            {
                int offset = value.Length - remaining.Length;
                result ??= new StringBuilder(value.Length + 8);
                result.Append(value.AsSpan(copied, offset - copied)).Append(replacement);
                copied = offset + consumed;
            }

            remaining = remaining[consumed..];
        }

        return result?.Append(value.AsSpan(copied)).ToString() ?? value;
    }

    /// <summary>Writes one drawing. <see cref="Write"/> can run several times and gives the same file each time.</summary>
    private sealed partial class DrawingWriter
    {
        // Handles this large leave no room for new ones and are never real; such an object gets a new handle.
        private const ulong MaxKeptHandle = 1UL << 60;

        private readonly DwgDocument _document;
        private readonly DwgHeaderVariables? _header;
        private readonly bool _escapeSupplementaryCharacters;
        private readonly HashSet<ulong> _usedHandles = [0];

        /// <summary>The current copy of every entity.</summary>
        private readonly List<DwgEntity> _entities = [];
        private readonly Dictionary<ulong, DwgEntity> _entitiesByHandle;
        private readonly HashSet<DwgEntity> _superseded = new(ReferenceEqualityComparer.Instance);

        // Deleted entities whose records the stream still holds, and the handles of the current records.
        private readonly HashSet<DwgEntity> _erased = new(ReferenceEqualityComparer.Instance);
        private HashSet<ulong> _mapped = [];
        private bool _hasCompleteMap;
        private readonly Dictionary<ushort, DwgClassInfo> _classes = [];
        private CurrentRecords? _records;
        private readonly Dictionary<ulong, DwgEntity> _parents = [];
        private readonly Dictionary<ulong, List<DwgEntity>> _attributes = [];

        // Source handles of written entities; complete after the first pass.
        private readonly HashSet<ulong> _written = [];
        private readonly HashSet<ulong> _mergedChildren = [];

        // Entities written as two, which have the source handle on the first part only.
        private readonly HashSet<DwgEntity> _split = new(ReferenceEqualityComparer.Instance);

        // Hatches that follow their boundary entities, and the handles of these hatches by boundary entity.
        private readonly HashSet<DwgEntity> _associative = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<DwgEntity, List<ulong>> _reactors = new(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<DwgEntity, (DwgDxfSkipReason Reason, string Detail)> _skipped = new(ReferenceEqualityComparer.Instance);
        private readonly SortedDictionary<string, int> _writtenByType = new(StringComparer.Ordinal);
        private Groups _dxf = null!;
        private ulong? _lastHandle;

        public DrawingWriter(DwgDocument document, bool escapeSupplementaryCharacters)
        {
            _document = document;
            _header = document.HeaderVariables;
            _escapeSupplementaryCharacters = escapeSupplementaryCharacters;
            _layerNames = new(escapeSupplementaryCharacters);
            _linetypeNames = new(escapeSupplementaryCharacters);
            _styleNames = new(escapeSupplementaryCharacters);
            _blockNames = new(escapeSupplementaryCharacters);
            _entitiesByHandle = CurrentRecords.SelectEntities(document.Entities, document.HandleMap);
            foreach (var definition in document.Classes)
            {
                _classes.TryAdd(definition.ClassNumber, definition);
            }

            FindCurrentEntities();
            ulong highest = 0xFF;
            foreach (ulong handle in document.Objects.Select(o => o.Handle).Concat(document.Entities.Select(e => e.Handle))
                .Concat(document.Layers.Select(l => l.Handle)).Concat(document.Linetypes.Select(l => l.Handle))
                .Concat(document.TextStyles.Select(s => s.Handle)).Concat(document.Blocks.Select(b => b.Handle))
                .Concat(document.Layouts.Select(l => l.Handle)))
            {
                if (handle < MaxKeptHandle)
                {
                    highest = Math.Max(highest, handle);
                }
            }

            _nextPreparedHandle = highest + 1;
            _layerTable = NewPreparedHandle();
            _linetypeTable = NewPreparedHandle();
            _styleTable = NewPreparedHandle();
            _blockTable = NewPreparedHandle();
            _dimStyleTable = NewPreparedHandle();
            _plotStyle = NewPreparedHandle();
            _multiLeaderStyle = NewPreparedHandle();
            PrepareTables();
            PrepareSpaces();
            FindRecursiveReferences();
            foreach (var entity in _entities)
            {
                _entityHandles[entity] = KeepHandle(entity.Handle);
            }
        }

        private readonly Dictionary<DwgEntity, ulong> _entityHandles = new(ReferenceEqualityComparer.Instance);
        private ulong _nextPreparedHandle;

        private ulong NewPreparedHandle() => _nextPreparedHandle++;

        /// <summary>The handle of the drawing when it is still free, otherwise a new one.</summary>
        private ulong KeepHandle(ulong handle) =>
            handle < MaxKeptHandle && _usedHandles.Add(handle) ? handle : NewPreparedHandle();

        public void Write(TextWriter output)
        {
            _skipped.Clear();
            _writtenByType.Clear();
            _mergedChildren.Clear();
            LinkHatches();
            _dxf = new Groups(output)
            {
                NextHandle = _nextPreparedHandle,
                EscapeSupplementaryCharacters = _escapeSupplementaryCharacters,
                Entities = _entitiesByHandle,
            };
            WriteHeader();
            WriteClasses();
            _dxf.Section("TABLES");
            WriteTables();
            _dxf.EndSection();
            _dxf.Section("BLOCKS");
            foreach (var block in _blocks)
            {
                WriteBlock(block);
            }

            _dxf.EndSection();
            _dxf.Section("ENTITIES");
            WriteEntities(_modelSpace);
            WriteEntities(_activePaperSpace);
            _dxf.EndSection();
            _dxf.Section("OBJECTS");
            WriteObjects();
            _dxf.EndSection();
            _dxf.Pair(0, "EOF");
            _lastHandle = _dxf.NextHandle;
        }

        private void FindCurrentEntities()
        {
            if (!_document.IsHandleMapContradicted && _document.HandleMap is { IsComplete: true, Count: > 0 } map)
            {
                _mapped = [.. map.Entries.Select(e => e.Handle)];
                _hasCompleteMap = _mapped.Count == map.Count;
            }
            foreach (var entity in _document.Entities)
            {
                if (entity.Handle == 0 || ReferenceEquals(_entitiesByHandle[entity.Handle], entity))
                {
                    _entities.Add(entity);
                }
                else
                {
                    _superseded.Add(entity);
                }
            }

            foreach (var entity in _entities)
            {
                foreach (var attribute in entity.Attributes)
                {
                    if (attribute.Handle != 0)
                    {
                        _parents.TryAdd(attribute.Handle, entity);
                    }
                }
            }

            foreach (var insert in _entities.Where(e => e.Kind == DwgEntityKind.Insert && e.Handle != 0))
            {
                _attributes[insert.Handle] = [.. insert.Attributes.Where(a => !_superseded.Contains(a)).Distinct()];
            }

            var verifiedLists = new Dictionary<ulong, HashSet<ulong>?>();
            foreach (var entity in _entities)
            {
                if (entity.Kind == DwgEntityKind.Attrib && ParentOf(entity) is { Kind: DwgEntityKind.Insert, Handle: not 0 } insert
                    && !_attributes[insert.Handle].Contains(entity))
                {
                    if (_mapped.Contains(insert.Handle) && IsUnmapped(entity) && OmittedByInsert(insert, entity.Handle))
                    {
                        _erased.Add(entity); // neither the block reference nor the handle map lists it
                    }
                    else
                    {
                        _attributes[insert.Handle].Add(entity);
                    }
                }
            }

            bool OmittedByInsert(DwgEntity insert, ulong handle)
            {
                if (insert.OwnedAttributeHandles is not { } handles)
                {
                    return insert.Insert is { HasAttributes: false };
                }

                if (!verifiedLists.TryGetValue(insert.Handle, out var listed))
                {
                    listed = VerifyAttributeList(insert, handles);
                    verifiedLists.Add(insert.Handle, listed);
                }

                return listed is not null && !listed.Contains(handle);
            }
        }

        private HashSet<ulong>? VerifyAttributeList(DwgEntity insert, ulong[] handles)
        {
            if (!insert.HasCompleteAttributeList || insert.SeqEndHandle is not ulong seqEnd
                || SequenceChild(insert, seqEnd) is not { Kind: DwgEntityKind.SeqEnd } terminator
                || terminator.OwnerHandle != insert.Handle)
            {
                return null;
            }

            var listed = new HashSet<ulong>();
            foreach (ulong handle in handles)
            {
                if (!listed.Add(handle)
                    || !(IsUndecodedMember(handle, insert.Handle, isAttribute: true)
                        || (SequenceChild(insert, handle) is { Kind: DwgEntityKind.Attrib } attribute && attribute.OwnerHandle == insert.Handle)))
                {
                    return null;
                }
            }

            return listed;
        }

        private CurrentRecords Records => _records ??= new(_document.Objects, _document.HandleMap);

        /// <summary>
        /// Whether a listed handle is a current record that could not be decoded. It is still a member of the list, unless
        /// its known type, space or explicit owner contradicts the list. A space selects the same block as for a decoded entity.
        /// </summary>
        private bool IsUndecodedMember(ulong handle, ulong ownerHandle, bool isAttribute) =>
            _mapped.Contains(handle) && !_entitiesByHandle.ContainsKey(handle)
            && _document.UndecodedEntityOwner(handle) switch
            {
                null or (0, null) => true, // not known
                (0, ulong owner) => owner == ownerHandle,
                (1, _) => !isAttribute && ownerHandle == _activePaperSpace.Info?.Handle,
                (2, _) => !isAttribute && ownerHandle == _modelSpace.Info?.Handle,
                _ => false,
            }
            && (!Records.TryGetValue(handle, out var record)
                || (isAttribute ? record.TypeCode == 0x02
                    // ATTRIB, BLOCK, ENDBLK, SEQEND and the vertices are not listed by a block.
                    : DwgObjectTypes.IsEntityInDrawing(record.TypeCode, _classes)
                        && record.TypeCode is not (0x02 or (>= 0x04 and <= 0x06) or (>= 0x0A and <= 0x0E))));

        private bool IsUnmapped(DwgEntity entity) => _hasCompleteMap && entity.Handle != 0 && !_mapped.Contains(entity.Handle);

        /// <summary>The block reference that an attribute belongs to.</summary>
        private DwgEntity? ParentOf(DwgEntity entity) =>
            entity.OwnerHandle is ulong owner && _entitiesByHandle.TryGetValue(owner, out var parent)
                ? parent
                : _parents.GetValueOrDefault(entity.Handle);

        private void Skip(DwgEntity entity, DwgDxfSkipReason reason, string detail) => _skipped.TryAdd(entity, (reason, detail));

        public DwgDxfDrawingResult Report()
        {
            var skipped = new List<DwgDxfSkippedEntity>();
            int merged = 0;
            foreach (var entity in _document.Entities)
            {
                if (_superseded.Contains(entity))
                {
                    _skipped[entity] = (DwgDxfSkipReason.Superseded, "The drawing has another current copy of this entity.");
                }
                else if (_erased.Contains(entity))
                {
                    _skipped[entity] = (DwgDxfSkipReason.Erased, "The entity was deleted; the file still holds its record.");
                }
                else if (entity.Kind is DwgEntityKind.Vertex or DwgEntityKind.SeqEnd or DwgEntityKind.Block or DwgEntityKind.EndBlk)
                {
                    if (IsMerged(entity))
                    {
                        merged++;
                        continue;
                    }

                    Skip(entity, DwgDxfSkipReason.MissingReference, "This record is not part of a written block or entity sequence.");
                }
                else if (entity.Kind == DwgEntityKind.Attrib && !_written.Contains(entity.Handle))
                {
                    Skip(entity, DwgDxfSkipReason.MissingReference, "The block reference it belongs to is not written.");
                }

                if (_skipped.TryGetValue(entity, out var reason))
                {
                    skipped.Add(new(HandleOrNull(entity.Handle), entity.TypeName, reason.Reason, reason.Detail));
                }
            }

            // The reader only decodes the selected record, but the report also accounts for displaced copies.
            var decodedSuperseded = _superseded.Where(e => e.StreamOffset.HasValue).Select(e => (e.Handle, e.StreamOffset)).ToHashSet();
            foreach (var record in _document.Objects)
            {
                if (!DwgObjectTypes.IsEntityInDrawing(record.TypeCode, _classes)
                    || _document.ErasedEntityHandles.Contains(record.Handle)
                    || (_entitiesByHandle.TryGetValue(record.Handle, out var decoded) && decoded.StreamOffset == record.StreamOffset)
                    || decodedSuperseded.Contains((record.Handle, record.StreamOffset)))
                {
                    continue;
                }
                bool displaced = Records.TryGetValue(record.Handle, out var selected) && !ReferenceEquals(record, selected);
                // A synthetic entity can have an inventory entry but no source offset.
                if (!displaced && decoded is { StreamOffset: null })
                {
                    continue;
                }
                skipped.Add(displaced
                    ? new(HandleOrNull(record.Handle), record.TypeName, DwgDxfSkipReason.Superseded, "The drawing has another current copy of this entity.")
                    : new(HandleOrNull(record.Handle), record.TypeName, DwgDxfSkipReason.DecodingFailed,
                        "The record was not decoded; see the diagnostics of the document."));
            }

            return new DwgDxfDrawingResult(new Dictionary<string, int>(_writtenByType, StringComparer.Ordinal), merged, skipped);

            static ulong? HandleOrNull(ulong handle) => handle == 0 ? null : handle;
        }

        private bool IsMerged(DwgEntity entity) =>
            entity.Kind is DwgEntityKind.Block or DwgEntityKind.EndBlk
                ? _delimiters.Contains(entity)
                : _mergedChildren.Contains(entity.Handle);
    }

    /// <summary>Unique names of one table. DXF names are not case-sensitive.</summary>
    private sealed class NameSet(bool escapeSupplementaryCharacters)
    {
        // Names are never released. A generated name also starts its own suffix sequence.
        private readonly Dictionary<string, int> _nextSuffix = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Reserves the name, or one made from it when it is empty or taken.</summary>
        public string Add(string? preferred, string fallback)
        {
            string name = string.IsNullOrWhiteSpace(preferred) ? fallback : EncodeString(preferred.Trim(), escapeSupplementaryCharacters);
            if (_nextSuffix.TryAdd(name, 1))
            {
                return name;
            }

            int suffix = _nextSuffix[name];
            string unique;
            do
            {
                unique = string.Create(CultureInfo.InvariantCulture, $"{name}_{suffix}");
                suffix++;
            }
            while (!_nextSuffix.TryAdd(unique, 1));

            _nextSuffix[name] = suffix;
            return unique;
        }
    }
}
