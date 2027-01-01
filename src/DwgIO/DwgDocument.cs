using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;

namespace DwgIO;

/// <summary>
/// An opened Autodesk DWG file parsed without AutoCAD installed.
/// Exposes version info, the named-section catalog and per-section decompressed reads.
/// </summary>
public sealed partial class DwgDocument
{
    private readonly ISectionContainer? _container;
    private readonly bool _verifyChecksums;
    private readonly List<string> _diagnostics = [];
    private ByteSource? _source; // null for a file that is opened again for each later read, and after release
    private ReopenableFile? _file;
    private byte[]? _objectStreamBytes; // only while the constructor decodes the records
    private Dictionary<ulong, (uint EntityMode, ulong? Owner)>? _undecodedEntityOwners;
    private bool _buffersReleased;

    private DwgDocument(
        string path,
        string? sourcePath,
        DrawingInput input,
        DwgFileHeader fileHeader,
        ISectionContainer? container,
        DwgReaderOptions options,
        IReadOnlyList<string>? containerDiagnostics = null)
    {
        Path = path;
        SourcePath = sourcePath;
        _source = input.Source;
        FileSize = input.Size;
        FileHeader = fileHeader;
        _container = container;
        _verifyChecksums = options.VerifyChecksums;
        Version = fileHeader.Version;
        Sections = container is null
            ? []
            : [.. container.SectionMap.Sections.Select(ToSectionInfo)];
        Diagnostics = _diagnostics;
        _diagnostics.AddRange(containerDiagnostics ?? []);
        if (container is R13R15Container flat)
        {
            foreach (string message in flat.ParseDiagnostics)
            {
                AddDiagnostic(message);
            }
        }

        if (container is not null && !DwgCodepage.IsKnown(fileHeader.Codepage))
        {
            AddDiagnostic($"File header: codepage {fileHeader.Codepage} is outside the documented range 0-{DwgCodepage.MaxKnownValue}; "
                + "8-bit strings are decoded as Windows-1252.");
        }

        options.Progress?.Report(new DwgReadProgress("container", Sections.Count, Sections.Count));
        SummaryInfo = container is null || !options.ReadSummaryInfo ? null : ReadOptionalSummaryInfo();

        if (container is not null)
        {
            if (options.ReadMetadata)
            {
                options.Progress?.Report(new DwgReadProgress("metadata"));
                AppInfo = TryReadMetadata("AcDb:AppInfo", b => AppInfoParser.Parse(b, fileHeader.Codepage));
                FileDepList = TryReadMetadata("AcDb:FileDepList", b => FileDepListParser.Parse(b, fileHeader.Codepage));
                Preview = ReadOptionalPreview();
                var history = ReadAppInfoHistory();
                AppInfoHistory = history.Data;
                if (!history.Data.IsEmpty)
                {
                    AppInfoHistoryInfo = SummarizeAppInfoHistory(history.Data, history.CoveredLength);
                }
                RevHistory = TryReadStoredMetadata("AcDb:RevHistory", b => RevHistoryParser.Parse(b));
                AuxHeader = TryReadStoredMetadata("AcDb:AuxHeader", b => AuxHeaderParser.Parse(b, fileHeader.Version.Year));
                Template = TryReadStoredMetadata("AcDb:Template", b => TemplateParser.Parse(b, fileHeader.Version.Year, fileHeader.Codepage));
            }

            if (options.ReadHeader)
            {
                HeaderVariables = ReadOptionalHeader();
            }

            if (options.ReadClasses)
            {
                options.Progress?.Report(new DwgReadProgress("classes"));
                Classes = ReadOptionalClasses();
            }

            if (options.ReadObjects)
            {
                var classesByCode = BuildClassLookup(Classes);
                options.Progress?.Report(new DwgReadProgress("handles"));
                HandleMap = ReadOptionalHandleMap(options.MaxObjectCount);
                options.Progress?.Report(new DwgReadProgress("objects"));
                Objects = ReadOptionalObjects(options.MaxObjectCount, classesByCode, out bool hasUnreachedMapEntries);
                var current = new CurrentRecords(Objects, HandleMap); // without replaced copies
                if (options.ReadLayers || fileHeader.Version.Year >= 2000)
                {
                    var layers = options.ReadLayers
                        ? ReadOptionalLayers(Objects, current, _objectStreamBytes, fileHeader.Version.Year, fileHeader.Codepage, AddDiagnostic)
                        : [];
                    SymbolTables = ReadSymbolTables(layers, current);
                    Layers = SymbolTables.Layers.All; // without the copies of a layer that an incremental save has replaced
                }

                BlockTable = ReadOptionalBlockTable(current);
                Blocks = [.. BlockTable.Records.Select(r => r.Info)];
                if (!options.ReadEntities && fileHeader.Version.Year < 2004 && BlockTable.Records.Any(r => r.NamesOwnedEntities))
                {
                    AddDiagnostic("R13-R2000 block membership is not read with entity decoding off: block entity lists are incomplete.");
                }

                if (fileHeader.Version.Year >= 2000)
                {
                    Linetypes = SymbolTables.Linetypes.All;
                    TextStyles = SymbolTables.TextStyles.All;
                    Layouts = ReadOptionalLayouts(Blocks, current.Values);
                }
                else if (Objects.Any(o => o.TypeCode is SymbolTableParser.LinetypeTypeCode or SymbolTableParser.StyleTypeCode))
                {
                    AddDiagnostic("R13-R14 table records are not read: linetypes and text styles are missing.");
                }

                var layersByHandle = BuildLayerLookup(Layers);
                if (options.ReadEntities)
                {
                    options.Progress?.Report(new DwgReadProgress("entities", 0, Objects.Count));
                    HasReadBlockErasure = Version.Year is 2013 or 2018;
                    // A skipped or unreadable header section is not evidence that its layout dictionary is absent.
                    ulong? headerLayoutDictionary = HeaderVariables?.Handles.LayoutsDictionary;
                    if (headerLayoutDictionary is null && container.SectionMap.FindByName("AcDb:Header") is null)
                    {
                        headerLayoutDictionary = 0;
                    }
                    var erased = ErasedEntities.Find(Version.Year, HandleMap, hasUnreachedMapEntries, current, BlockTable,
                        Layouts, SymbolTables, headerLayoutDictionary, _objectStreamBytes,
                        classesByCode, AddDiagnostic, out bool mapContradicted);
                    IsHandleMapContradicted = mapContradicted;
                    Entities = ReadOptionalEntities(current, classesByCode, layersByHandle, erased);
                    if (fileHeader.Version.Year is >= 2000 and < 2004)
                    {
                        Layouts = ListBlockViewports(Layouts);
                    }

                    // R13 and R14 type-specific entity fields are not decoded in full.
                    if (fileHeader.Version.Year < 2000 && Entities.Count > 0)
                    {
                        AddDiagnostic("R13-R14 entity decoding is incomplete: entity layers, block references and geometry may be missing or wrong.");
                    }

                    options.Progress?.Report(new DwgReadProgress("entities", Entities.Count, Objects.Count));
                }
                else
                {
                    Entities = [];
                }
            }
        }

        (container as R13R15Container)?.ReleaseHandleMapSection(); // kept only for the object inventory above

        if (options.Strict && _diagnostics.Count > 0)
        {
            throw new DwgException($"DWG read produced {_diagnostics.Count} diagnostic(s); first: {_diagnostics[0]}");
        }

        _objectStreamBytes = null;
        if (container is null)
        {
            _source = null; // no section can be read without the maps
        }
        else if (input.File is not null)
        {
            // The caller closes the file now, so an undisposed document never keeps it locked.
            _file = input.File;
            _source = null;
        }

        if (options.ReleaseSectionBuffers)
        {
            ReleaseSectionBuffers();
        }

        options.Progress?.Report(new DwgReadProgress("complete", Entities.Count, Objects.Count));
    }

    /// <summary>Path or caller-supplied document name the drawing was opened with.</summary>
    public string Path { get; }

    /// <summary>Full local file path when opened from disk; null when opened from a stream or in memory.</summary>
    public string? SourcePath { get; }

    /// <summary>Size of the file in bytes.</summary>
    public long FileSize { get; }

    /// <summary>The DWG release identified from the file's version magic.</summary>
    public DwgVersionInfo Version { get; }

    /// <summary>The parsed 128-byte shared file prefix (version, maintenance version, codepage).</summary>
    public DwgFileHeader FileHeader { get; }

    /// <summary>Named sections of the container, in section-map order. R13-R2000 files list their
    /// section locators under the names later releases use, then the thumbnail and the object area.</summary>
    public IReadOnlyList<DwgSectionInfo> Sections { get; }

    /// <summary>The decrypted file header (R2004-family files only).</summary>
    public DwgContainerHeader? ContainerHeader => (_container as R2004Container)?.Header;

    /// <summary>Number of pages in the global page map (R2004 and later files).</summary>
    public int? PageCount => _container?.PageCount;

    /// <summary>Drawing metadata from <c>AcDb:SummaryInfo</c>, when the section exists (R2004 and later files).</summary>
    public DwgSummaryInfo? SummaryInfo { get; }

    /// <summary>Producer information from <c>AcDb:AppInfo</c>, when present.</summary>
    public DwgAppInfo? AppInfo { get; }

    /// <summary>The decompressed AcDb:AppInfoHistory payload when read. It may contain personal data.</summary>
    public ReadOnlyMemory<byte> AppInfoHistory { get; }

    /// <summary>A summary of the history payload when its layout is recognized.</summary>
    public DwgAppInfoHistoryInfo? AppInfoHistoryInfo { get; }

    /// <summary>The save references of <c>AcDb:RevHistory</c>, when present.</summary>
    public DwgRevHistory? RevHistory { get; }

    /// <summary>The auxiliary header of <c>AcDb:AuxHeader</c>, when present (save counters and drawing times).</summary>
    public DwgAuxHeader? AuxHeader { get; }

    /// <summary>The template description of <c>AcDb:Template</c>, when present.</summary>
    public DwgTemplate? Template { get; }

    /// <summary>External file dependencies from <c>AcDb:FileDepList</c>, when present.</summary>
    public DwgFileDepList? FileDepList { get; }

    /// <summary>Embedded thumbnail from <c>AcDb:Preview</c>, when present.</summary>
    public DwgPreview? Preview { get; }

    /// <summary>Reason the thumbnail section could not be read, when reading it failed.</summary>
    public string? PreviewReadError { get; private set; }

    /// <summary>Custom and class-indexed object definitions from <c>AcDb:Classes</c> (codes 500+).</summary>
    public IReadOnlyList<DwgClassInfo> Classes { get; } = [];

    /// <summary>Drawing system variables decoded from <c>AcDb:Header</c>, when present and read.</summary>
    public DwgHeaderVariables? HeaderVariables { get; }

    /// <summary>Handle→offset index from <c>AcDb:Handles</c> (ReadObjects on).</summary>
    public DwgHandleMap? HandleMap { get; }

    /// <summary>
    /// Object inventory from <c>AcDb:AcDbObjects</c> (framing + identity, bodies decode later), including the copies
    /// that an incremental save has replaced.
    /// </summary>
    public IReadOnlyList<DwgObjectInfo> Objects { get; } = [];

    /// <summary>Layer table records decoded from <c>LAYER</c> objects in <c>AcDb:AcDbObjects</c>.</summary>
    public IReadOnlyList<DwgLayerInfo> Layers { get; } = [];

    /// <summary>
    /// Linetypes decoded from <c>LTYPE</c> objects, including the <c>ByBlock</c> and <c>ByLayer</c> entries
    /// (requires ReadObjects).
    /// </summary>
    public IReadOnlyList<DwgLinetypeInfo> Linetypes { get; } = [];

    /// <summary>
    /// Text styles decoded from <c>STYLE</c> objects (requires ReadObjects). Shape files used by linetypes are
    /// stored in the same table; <see cref="DwgTextStyleInfo.IsShapeFile"/> tells them apart.
    /// </summary>
    public IReadOnlyList<DwgTextStyleInfo> TextStyles { get; } = [];

    /// <summary>The LAYER, LTYPE and STYLE tables linked through their control objects, and the named dictionaries.</summary>
    internal SymbolTables SymbolTables { get; } = SymbolTables.Empty;

    /// <summary>Block records decoded from <c>BLOCK_RECORD</c> objects in <c>AcDb:AcDbObjects</c>.</summary>
    public IReadOnlyList<DwgBlockInfo> Blocks { get; } = [];

    /// <summary>The records behind <see cref="Blocks"/> with all their references, and which of them are model and paper space.</summary>
    internal BlockTable BlockTable { get; } = BlockTable.Empty;

    /// <summary>
    /// The entity mode of a current entity record whose body could not be decoded, and its explicit owner in mode 0.
    /// Null when the common fields could not be read either.
    /// </summary>
    internal (uint EntityMode, ulong? Owner)? UndecodedEntityOwner(ulong handle) =>
        _undecodedEntityOwners?.TryGetValue(handle, out var owner) == true ? owner : null;

    /// <summary>
    /// Layouts decoded from <c>LAYOUT</c> objects in <c>AcDb:AcDbObjects</c>, without the copies that an incremental
    /// save has replaced.
    /// </summary>
    public IReadOnlyList<DwgLayoutInfo> Layouts { get; } = [];

    /// <summary>
    /// Decoded entities with geometry — requires ReadObjects. There is one per handle, in the order of the object
    /// stream. Replaced copies are left out, and in R2013 and R2018 so are the entities that a complete handle map and
    /// the verified block lists prove erased. An entity whose erasure cannot be proven is kept.
    /// </summary>
    public IReadOnlyList<DwgEntity> Entities { get; } = [];

    internal IReadOnlySet<ulong> ErasedEntityHandles { get; private set; } = System.Collections.Frozen.FrozenSet<ulong>.Empty;
    internal bool IsHandleMapContradicted { get; }
    internal bool HasReadBlockErasure { get; }

    /// <summary>Read diagnostics from opening the document and from explicit calls to <see cref="ReadSection(string)"/>.</summary>
    public IReadOnlyList<string> Diagnostics { get; } = [];

    /// <summary>Creates an in-memory document over a file header and a fixed entity list (tests).</summary>
    internal DwgDocument(string path, DwgFileHeader fileHeader, IReadOnlyList<DwgEntity> entities,
        DwgPreview? preview = null, IReadOnlyList<DwgObjectInfo>? objects = null, IEnumerable<string>? diagnostics = null,
        DwgHeaderVariables? headerVariables = null, IReadOnlyList<DwgLayerInfo>? layers = null,
        IReadOnlyList<DwgBlockInfo>? blocks = null, IReadOnlyList<DwgLayoutInfo>? layouts = null,
        IReadOnlyList<DwgLinetypeInfo>? linetypes = null, IReadOnlyList<DwgTextStyleInfo>? textStyles = null,
        DwgHandleMap? handleMap = null)
    {
        Path = path;
        SourcePath = null;
        FileSize = 0;
        FileHeader = fileHeader;
        Version = fileHeader.Version;
        Sections = [];
        Diagnostics = _diagnostics;
        Entities = entities;
        Preview = preview;
        HeaderVariables = headerVariables;
        Layers = layers ?? [];
        Blocks = blocks ?? [];
        Layouts = layouts ?? [];
        Linetypes = linetypes ?? [];
        TextStyles = textStyles ?? [];
        Objects = objects ?? [];
        HandleMap = handleMap;
        _diagnostics.AddRange(diagnostics ?? []);
    }

    /// <summary>Creates a document over a container built in the tests; reads follow <paramref name="options"/>.</summary>
    internal DwgDocument(
        string path,
        ISectionContainer container,
        DwgFileHeader fileHeader,
        DwgReaderOptions options,
        byte[]? fileBytes = null)
        : this(path, null, DrawingInput.Buffered(fileBytes ?? [], fileBytes?.Length ?? 0, readSectionMap: true), fileHeader, container, options)
    {
    }

    /// <summary>
    /// Opens and parses a DWG file. Only the pages that <paramref name="options"/> asks for are read, and the file
    /// is closed before this method returns. <see cref="ReadSection(string)"/> opens it again, so keep the file in
    /// place and unchanged until the last section read.
    /// </summary>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="DwgUnsupportedVersionException">The file's version is not recognised.</exception>
    /// <exception cref="DwgException">The file is corrupt, truncated, exceeds <see cref="DwgReaderOptions.MaxFileBytes"/>,
    /// or triggers <see cref="DwgReaderOptions.Strict"/>.</exception>
    public static DwgDocument Open(string path, DwgReaderOptions? options = null)
    {
        options ??= DwgReaderOptions.Default;
        using var input = OpenFile(path, options);

        try
        {
            return Parse(path, System.IO.Path.GetFullPath(path), input, options);
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    /// <summary>
    /// Reads the decompressed bytes of a named section directly from a DWG.
    /// Only unencrypted sections of AC1021 (R2007) are supported. Their bytes damaged within the limits of the
    /// Reed–Solomon code are repaired, and a repair is accepted only when the stored CRC confirms it. Open the
    /// drawing and use <see cref="ReadSection(string)"/> to see the repairs in <see cref="Diagnostics"/>.
    /// </summary>
    public static byte[] ReadRawSection(string path, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var options = SectionsOnly();
        using var input = OpenFile(path, options);
        try
        {
            return Parse(path, System.IO.Path.GetFullPath(path), input, options)
                .ReadSection(name, input.Source, reportDiagnostic: null);
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    /// <summary>
    /// Reads the stored <c>AcDb:Header</c> variables without decoding objects or opening the drawing.
    /// Values from other sections, such as <c>MEASUREMENT</c> from <c>AcDb:Template</c>, are not read.
    /// </summary>
    /// <exception cref="DwgException">The header section is missing, unreadable or incomplete.</exception>
    public static DwgHeaderVariables ReadStoredHeaderVariables(string path)
    {
        var options = SectionsOnly();
        using var input = OpenFile(path, options);
        try
        {
            var document = Parse(path, System.IO.Path.GetFullPath(path), input, options);
            var header = document.FileHeader;
            var pages = new List<SectionPageLayout>();
            byte[] bytes = document.ReadSection("AcDb:Header", input.Source, document.AddDiagnostic, pages);

            // Do not parse the zero-filled remainder if the section's stored pages are short.
            int stored = CoveredPrefixLength(pages);
            if (stored < bytes.Length)
                bytes = bytes[..stored];

            return HeaderParser.Parse(bytes, header.Version.Year, header.Codepage,
                maintenanceVersion: header.MaintenanceVersion, requireTrailer: true);
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    /// <summary>
    /// Reads the drawing's class table without decoding its objects.
    /// </summary>
    /// <exception cref="DwgException">The class section is missing, unreadable or invalid.</exception>
    public static IReadOnlyList<DwgClassInfo> ReadClassTable(string path)
    {
        var options = SectionsOnly();
        using var input = OpenFile(path, options);
        try
        {
            return Parse(path, System.IO.Path.GetFullPath(path), input, options).ReadClassTableSection(input.Source);
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    /// <summary>Options that parse the container and leave every section unread.</summary>
    private static DwgReaderOptions SectionsOnly() => new()
    {
        ReadHeader = false,
        ReadClasses = false,
        ReadObjects = false,
        ReadMetadata = false,
        ReadSummaryInfo = false,
    };

    private static DrawingInput OpenFile(string path, DwgReaderOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"DWG file not found: {path}", path);
        }

        var info = new FileInfo(path);
        if (info.Length > options.MaxFileBytes)
        {
            throw new DwgException($"DWG file '{path}' is {info.Length} bytes, exceeding MaxFileBytes ({options.MaxFileBytes}).");
        }

        FileStream? stream = null;
        try
        {
            stream = ReopenableFile.OpenShared(path);
            var input = ReadInput(stream, info.Length, options);
            if (input.Source is not StreamByteSource)
            {
                stream.Dispose();
                return input;
            }

            return input with { File = new ReopenableFile(System.IO.Path.GetFullPath(path), stream), Owned = stream };
        }
        catch (Exception ex)
        {
            stream?.Dispose();
            if (ex is not DwgException && IsParseFailure(ex))
            {
                throw Corrupt(ex);
            }

            throw;
        }
    }

    /// <summary>
    /// Opens and parses a DWG from a stream (a network handle, an archive entry, an already-open file). The
    /// results match <see cref="Open(string, DwgReaderOptions?)"/> on the same bytes.
    /// <paramref name="documentName"/> names the document in <see cref="Path"/>, errors and exports (default: "stream").
    /// </summary>
    /// <remarks>
    /// <para>The drawing starts at the current position and extends to the end of the stream, where the position is
    /// left when this method returns. The caller owns the stream; the document never closes it.</para>
    /// <para>From a seekable stream only the needed pages are read, and <see cref="ReadSection(string)"/> reads from
    /// it again. Keep it open and unchanged until the last section read; each such read moves its position, so do
    /// not use the stream from another thread at the same time. Everything decoded by this method stays available
    /// after the stream is closed. <see cref="ReleaseSectionBuffers"/> drops the reference to the stream.</para>
    /// <para>A stream that cannot seek, or whose length is wrong, is read to the end into memory (at most
    /// <see cref="DwgReaderOptions.MaxFileBytes"/>) and can be closed afterwards. With
    /// <see cref="DwgReaderOptions.ReadSectionMap"/> off, only the shared file header is kept.</para>
    /// </remarks>
    /// <exception cref="ArgumentException">The stream cannot be read.</exception>
    /// <exception cref="DwgUnsupportedVersionException">The file's version is not recognised.</exception>
    /// <exception cref="DwgException">The file is corrupt, truncated, or exceeds <see cref="DwgReaderOptions.MaxFileBytes"/>.</exception>
    public static DwgDocument Open(Stream stream, string? documentName = null, DwgReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
        {
            throw new ArgumentException("The stream cannot be read.", nameof(stream));
        }

        options ??= DwgReaderOptions.Default;
        string name = string.IsNullOrEmpty(documentName) ? "stream" : documentName;
        long? expectedLength = stream.CanSeek ? stream.Length - stream.Position : null;
        if (expectedLength is long knownLength && knownLength > options.MaxFileBytes)
        {
            throw new DwgException($"DWG stream '{name}' is {knownLength} bytes, exceeding MaxFileBytes ({options.MaxFileBytes}).");
        }

        try
        {
            var input = ReadInput(stream, expectedLength, options);
            var document = Parse(name, null, input, options);
            (input.Source as StreamByteSource)?.MoveToEnd();
            return document;
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    /// <summary>Opens and parses a DWG file using asynchronous I/O. The whole file is read into memory first, because
    /// parsing is synchronous; use <see cref="Open(string, DwgReaderOptions?)"/> to read only the needed pages.</summary>
    public static async Task<DwgDocument> OpenAsync(
        string path,
        DwgReaderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"DWG file not found: {path}", path);
        }

        options ??= DwgReaderOptions.Default;
        var info = new FileInfo(path);
        if (info.Length > options.MaxFileBytes)
        {
            throw new DwgException($"DWG file '{path}' is {info.Length} bytes, exceeding MaxFileBytes ({options.MaxFileBytes}).");
        }

        DrawingInput input;
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))
            {
                input = await ReadBoundedBytesAsync(stream, options.MaxFileBytes, info.Length, options.ReadSectionMap, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not DwgException and not OperationCanceledException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Parse(path, System.IO.Path.GetFullPath(path), input, options);
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    /// <summary>Opens and parses a DWG from a stream using asynchronous I/O without closing the caller's stream. The
    /// stream is read to the end into memory first, because parsing is synchronous, and can be closed afterwards; use
    /// <see cref="Open(Stream, string?, DwgReaderOptions?)"/> to read only the needed pages.</summary>
    public static async Task<DwgDocument> OpenAsync(
        Stream stream,
        string? documentName = null,
        DwgReaderOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
        {
            throw new ArgumentException("The stream cannot be read.", nameof(stream));
        }

        options ??= DwgReaderOptions.Default;
        string name = string.IsNullOrEmpty(documentName) ? "stream" : documentName;
        long? expectedLength = stream.CanSeek ? stream.Length - stream.Position : null;
        if (expectedLength is long knownLength && knownLength > options.MaxFileBytes)
        {
            throw new DwgException($"DWG stream '{name}' is {knownLength} bytes, exceeding MaxFileBytes ({options.MaxFileBytes}).");
        }

        DrawingInput input;
        try
        {
            input = await ReadBoundedBytesAsync(stream, options.MaxFileBytes, expectedLength, options.ReadSectionMap, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not DwgException and not OperationCanceledException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Parse(name, null, input, options);
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    /// <summary>Releases the raw input (a buffer, or the reference to the caller's stream) when section reads are no
    /// longer needed. Later calls to <see cref="ReadSection(string)"/> throw. The caller's stream is not closed.</summary>
    public void ReleaseSectionBuffers()
    {
        _source = null;
        _file = null;
        _buffersReleased = true;
        foreach (var entity in Entities)
        {
            entity.CommonHandles = null;
        }
    }

    /// <summary>Writes this document as JSON to <paramref name="output"/>.</summary>
    public void SaveJson(Stream output, DwgJsonExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        DwgJsonExporter.Write(this, output, options ?? DwgJsonExportOptions.Default);
    }

    /// <summary>Serializes this document to a JSON string.</summary>
    public string ToJson(DwgJsonExportOptions? options = null)
    {
        using var ms = new MemoryStream();
        SaveJson(ms, options);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private const int SharedHeaderBytes = 128;

    /// <summary>The bytes of one drawing while it is opened. <c>File</c> and <c>Owned</c> are set only when the
    /// drawing is read on demand from a file that this reader opened itself.</summary>
    private sealed record DrawingInput(ByteSource Source, long Size, bool ReadSectionMap) : IDisposable
    {
        public ReopenableFile? File { get; init; }

        public FileStream? Owned { get; init; }

        public static DrawingInput Buffered(byte[] bytes, long size, bool readSectionMap) =>
            new(new MemoryByteSource(bytes), size, readSectionMap);

        public void Dispose() => Owned?.Dispose();
    }

    private static byte[] ReadPrefix(ByteSource source) =>
        source.ReadBytes(0, (int)Math.Min(source.Length, SharedHeaderBytes));

    // Pages are read on demand when the input allows random access. Otherwise it has to be buffered: the page
    // map that locates everything else may be at the end.
    private static DrawingInput ReadInput(Stream stream, long? expectedLength, DwgReaderOptions options)
    {
        if (StreamByteSource.TryCreate(stream) is not { } source)
        {
            return ReadBoundedBytes(stream, options.MaxFileBytes, expectedLength, options.ReadSectionMap);
        }

        if (source.Length > options.MaxFileBytes)
        {
            throw new DwgException($"DWG input exceeds MaxFileBytes ({options.MaxFileBytes} bytes).");
        }

        return new DrawingInput(source, source.Length, options.ReadSectionMap);
    }

    private static int InputCapacity(long? expectedLength, long maxFileBytes, bool readSectionMap) =>
        expectedLength is long len and >= 0
            ? (int)Math.Min(len, Math.Min(maxFileBytes, readSectionMap ? Array.MaxLength : SharedHeaderBytes))
            : readSectionMap ? 0 : SharedHeaderBytes;

    private static DrawingInput ReadBoundedBytes(Stream stream, long maxFileBytes, long? expectedLength, bool readSectionMap)
    {
        int capacity = InputCapacity(expectedLength, maxFileBytes, readSectionMap);
        using var buffer = capacity > 0 ? new MemoryStream(capacity) : new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > maxFileBytes)
            {
                throw new DwgException($"DWG input exceeds MaxFileBytes ({maxFileBytes} bytes).");
            }

            // Still drain and count the stream in header-only mode: reported length is only a hint.
            int keep = readSectionMap ? read : Math.Min(read, SharedHeaderBytes - (int)buffer.Length);
            if (keep > 0)
            {
                buffer.Write(chunk, 0, keep);
            }
        }

        return DrawingInput.Buffered(FinishInputBuffer(buffer), total, readSectionMap);
    }

    private static async Task<DrawingInput> ReadBoundedBytesAsync(
        Stream stream,
        long maxFileBytes,
        long? expectedLength,
        bool readSectionMap,
        CancellationToken cancellationToken)
    {
        int capacity = InputCapacity(expectedLength, maxFileBytes, readSectionMap);
        using var buffer = capacity > 0 ? new MemoryStream(capacity) : new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxFileBytes)
            {
                throw new DwgException($"DWG input exceeds MaxFileBytes ({maxFileBytes} bytes).");
            }

            // Still drain and count the stream in header-only mode: reported length is only a hint.
            int keep = readSectionMap ? read : Math.Min(read, SharedHeaderBytes - (int)buffer.Length);
            if (keep > 0)
            {
                buffer.Write(chunk, 0, keep);
            }
        }

        return DrawingInput.Buffered(FinishInputBuffer(buffer), total, readSectionMap);
    }

    // This buffer is private and never reused. If it is full, its backing array is already the exact input.
    // Keep trimming the array when a reported length was too large or the buffer grew.
    private static byte[] FinishInputBuffer(MemoryStream buffer) =>
        buffer.Length == buffer.Capacity ? buffer.GetBuffer() : buffer.ToArray();

    private static DwgDocument Parse(string path, string? sourcePath, DrawingInput input, DwgReaderOptions options)
    {
        using var _ = DiagnosticSink.Use(options.DiagnosticOutput);
        options.Progress?.Report(new DwgReadProgress("header"));
        var fileHeader = DwgFileHeader.Parse(ReadPrefix(input.Source));

        ISectionContainer? container = null;
        var containerDiagnostics = new List<string>();
        if (input.ReadSectionMap)
        {
            container = fileHeader.Version.Family switch
            {
                DwgContainerFamily.R13R15 => R13R15Container.Parse(input.Source, options.VerifyChecksums,
                    options.MaxDecompressedBytes, options.MaxSectionBytes, options.MaxObjectCount),
                DwgContainerFamily.R2007 => R2007Container.Parse(input.Source, options.MaxSectionBytes,
                    options.MaxDecompressedBytes, options.VerifyChecksums, Report),
                _ => R2004Container.Parse(input.Source, options.MaxDecompressedBytes, options.MaxSectionBytes),
            };
        }

        return new DwgDocument(path, sourcePath, input, fileHeader, container, options, containerDiagnostics);

        void Report(string message)
        {
            containerDiagnostics.Add(message);
            DiagnosticSink.WriteLine(message);
        }
    }

    /// <summary>
    /// Reads and decompresses a named section (e.g. <c>"AcDb:Header"</c>, <c>"AcDb:SummaryInfo"</c>). The pages are
    /// read from the file or the seekable stream the document was opened from, which must still be available.
    /// </summary>
    /// <exception cref="DwgException">The section is missing or damaged, the document was opened without its section
    /// map, the input was released, the stream was closed, or the file was removed or changed.</exception>
    public byte[] ReadSection(string name) => ReadSection(name, AddDiagnostic);

    internal byte[] ReadSection(string name, Action<string>? reportDiagnostic)
    {
        try
        {
            using var file = _file?.Open();
            var source = file is null
                ? _source
                : StreamByteSource.TryCreate(file) ?? throw new IOException("The file no longer allows random access.");
            return ReadSection(name, source, reportDiagnostic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new DwgException($"The drawing can no longer be read: {ex.Message}", ex);
        }
    }

    private byte[] ReadSection(
        string name,
        ByteSource? source,
        Action<string>? reportDiagnostic,
        List<SectionPageLayout>? pageLayout = null)
    {
        var container = _container
            ?? throw new DwgException("The document was opened without its section map (ReadSectionMap = false).");
        if (_buffersReleased || source is null)
        {
            throw new DwgException("Section buffers were released (DwgReaderOptions.ReleaseSectionBuffers = true).");
        }

        var entry = container.SectionMap.FindByName(name)
            ?? throw new DwgException($"Section '{name}' not found. Available: {string.Join(", ", container.SectionMap.Sections.Select(s => s.Name))}");
        try
        {
            return container.ReadSection(source, entry, _verifyChecksums, reportDiagnostic, pageLayout);
        }
        catch (Exception ex) when (ex is not DwgException && IsParseFailure(ex))
        {
            throw Corrupt(ex);
        }
    }

    private IReadOnlyList<DwgClassInfo> ReadClassTableSection(ByteSource source)
    {
        var pageLayout = new List<SectionPageLayout>();
        byte[] bytes = ReadSection("AcDb:Classes", source, AddDiagnostic, pageLayout);
        return ClassesParser.Parse(
            bytes,
            FileHeader.Version.Year,
            FileHeader.Codepage,
            CoveredPrefixLength(pageLayout),
            FileHeader.MaintenanceVersion,
            AddDiagnostic);
    }

    private void AddDiagnostic(string message)
    {
        _diagnostics.Add(message);
        DiagnosticSink.WriteLine(message);
    }

    private void AddEntityDiagnostic(DwgObjectInfo info, string message) =>
        AddDiagnostic($"entity {info.Handle:X} @{info.StreamOffset} ({info.TypeName}, type 0x{info.TypeCode:X}): {message}");

    // Malformed data can surface as these runtime exceptions before a parser check rejects it.
    internal static bool IsParseFailure(Exception ex) =>
        ex is DwgException or ArgumentException or OverflowException or IndexOutOfRangeException or InvalidOperationException;

    private static DwgException Corrupt(Exception ex) =>
        new($"The file is corrupt or truncated: {ex.Message}", ex);

    private DwgSummaryInfo? ReadOptionalSummaryInfo()
    {
        if (!TryGetReadableSection("AcDb:SummaryInfo", out var entry))
        {
            return null;
        }

        return TryParseMetadata("AcDb:SummaryInfo", bytes => SummaryInfoParser.Parse(bytes, FileHeader.Codepage), entry);
    }

    /// <summary>Looks up a named section the reader is expected to parse: present and not encrypted. An
    /// encrypted section is reported once, instead of the data simply going missing.</summary>
    internal bool TryGetReadableSection(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SectionEntry? entry)
    {
        entry = _container!.SectionMap.FindByName(name);
        if (entry is null)
        {
            return false;
        }

        if (entry.Encryption == 1)
        {
            AddDiagnostic($"{name}: the section is encrypted (encryption flag 1) and was skipped; decrypting it is not supported");
            return false;
        }

        return true;
    }

    private DwgHeaderVariables? ReadOptionalHeader()
    {
        if (!TryGetReadableSection("AcDb:Header", out var entry))
        {
            return null;
        }

        try
        {
            return HeaderParser.Parse(
                ReadSectionCore(entry),
                FileHeader.Version.Year,
                FileHeader.Codepage,
                Template?.Measurement,
                FileHeader.MaintenanceVersion);
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            AddDiagnostic($"AcDb:Header: {ex.Message}");
            return null;
        }
    }

    private IReadOnlyList<DwgClassInfo> ReadOptionalClasses()
    {
        if (!TryGetReadableSection("AcDb:Classes", out var entry))
        {
            return [];
        }

        try
        {
            var pageLayout = new List<SectionPageLayout>();
            return ClassesParser.Parse(
                ReadSectionCore(entry, pageLayout),
                FileHeader.Version.Year,
                FileHeader.Codepage,
                CoveredPrefixLength(pageLayout),
                FileHeader.MaintenanceVersion,
                AddDiagnostic);
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            AddDiagnostic($"AcDb:Classes: {ex.Message}");
            return [];
        }
    }

    private static Dictionary<ushort, DwgClassInfo>? BuildClassLookup(IReadOnlyList<DwgClassInfo> classes)
    {
        if (classes.Count == 0)
        {
            return null;
        }

        var map = new Dictionary<ushort, DwgClassInfo>(classes.Count);
        foreach (var cls in classes)
        {
            map.TryAdd(cls.ClassNumber, cls);
        }

        return map;
    }

    private DwgHandleMap? ReadOptionalHandleMap(int maxObjectCount)
    {
        // A map the container rejected is already reported.
        if (_container is R13R15Container { IsHandleMapRejected: true }
            || !TryGetReadableSection("AcDb:Handles", out var entry))
        {
            return null;
        }

        try
        {
            byte[] bytes = _container is R13R15Container flat
                && flat.TryGetHandleMapSection(entry, out var checkedBytes)
                ? checkedBytes
                : ReadSectionCore(entry);
            return _container is R13R15Container r13R15
                ? r13R15.ReadHandleMap(bytes, _source!.Length, AddDiagnostic, maxObjectCount)
                : DwgHandleMap.Parse(bytes, AddDiagnostic, maxObjectCount);
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            AddDiagnostic($"AcDb:Handles: {ex.Message}");
            return null;
        }
    }

    private IReadOnlyList<DwgObjectInfo> ReadOptionalObjects(int maxObjectCount, Dictionary<ushort, DwgClassInfo>? classesByCode,
        out bool hasUnreachedMapEntries)
    {
        hasUnreachedMapEntries = false;
        if (!TryGetReadableSection("AcDb:AcDbObjects", out var entry))
        {
            return [];
        }

        try
        {
            _objectStreamBytes = ReadSectionCore(entry);
            if (_container is R13R15Container flat)
            {
                return HandleMap is null
                    ? []
                    : ObjectStreamWalker.ReadMapped(
                        _objectStreamBytes,
                        HandleMap,
                        flat.ObjectRecordsStartOffset,
                        hasObjectSize: FileHeader.Version.Year >= 2000,
                        _verifyChecksums,
                        AddDiagnostic,
                        classesByCode);
            }

            var objects = ObjectStreamWalker.Walk(
                _objectStreamBytes,
                r2010Plus: FileHeader.Version.Year >= 2010,
                HandleMap?.Entries,
                AddDiagnostic,
                maxObjectCount,
                classesByCode,
                hasObjectSize: FileHeader.Version.Year is >= 2000 and < 2010);
            if (HandleMap is { Count: > 0 } map)
            {
                var missing = FindUnreachedEntries(objects, map);
                if (missing.Count > 0)
                {
                    hasUnreachedMapEntries = true;
                    AddDiagnostic($"AcDb:AcDbObjects: inventory holds {objects.Count} records; {missing.Count} of {map.Count} handle-map entries were unreached; first: handle {missing[0].Handle:X} at {missing[0].Offset}");
                }
            }

            return objects;
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            AddDiagnostic($"AcDb:AcDbObjects: {ex.Message}");
            return [];
        }
    }

    internal static int CountUnreachedObjects(IReadOnlyList<DwgObjectInfo> objects, DwgHandleMap map) =>
        FindUnreachedEntries(objects, map).Count;

    /// <summary>The map entries, in map order, without a record of that handle at that offset.</summary>
    private static List<DwgHandleMapEntry> FindUnreachedEntries(IReadOnlyList<DwgObjectInfo> objects, DwgHandleMap map)
    {
        var reached = objects.Select(o => (o.Handle, (ulong)o.StreamOffset)).ToHashSet();
        return [.. map.Entries.Where(e => !reached.Contains((e.Handle, e.Offset)))];
    }

    /// <summary>
    /// Parses every layer record, including the copies that an incremental save replaced. Problems are
    /// reported only for the copy that <paramref name="current"/> selects for its handle: a replaced copy is
    /// not part of the drawing, so its damage is not a drawing problem.
    /// </summary>
    internal static List<DwgLayerInfo> ReadOptionalLayers(
        IReadOnlyList<DwgObjectInfo> objects, CurrentRecords current, byte[]? stream, int year, ushort codepage, Action<string> report)
    {
        if (stream is null)
        {
            return [];
        }

        var layers = new List<DwgLayerInfo>();
        foreach (var info in objects)
        {
            if (info.TypeCode != LayerParser.LayerTypeCode)
            {
                continue;
            }

            // A replaced copy is still parsed, so the symbol tables can match it by its offset.
            bool isCurrent = current.TryGetValue(info.Handle, out var chosen) && ReferenceEquals(chosen, info);
            try
            {
                layers.Add(LayerParser.Parse(info, stream, year, codepage, isCurrent ? report : null));
            }
            catch (Exception ex) when (IsParseFailure(ex))
            {
                if (isCurrent)
                {
                    report($"layer {info.Handle:X} @{info.StreamOffset}: {ex.Message}");
                }
            }
        }

        return layers;
    }

    private SymbolTables ReadSymbolTables(IReadOnlyList<DwgLayerInfo> layers, CurrentRecords current) => _objectStreamBytes is null
        ? SymbolTables.Empty
        : SymbolTables.Read(
            new SymbolTableSource(Objects, HandleMap, _objectStreamBytes, FileHeader.Version.Year, FileHeader.Codepage, current),
            layers,
            HeaderVariables?.Handles,
            (info, ex) => AddDiagnostic($"{info.TypeName} {info.Handle:X} @{info.StreamOffset}: {ex.Message}"));

    private static Dictionary<ulong, DwgLayerInfo>? BuildLayerLookup(IReadOnlyList<DwgLayerInfo> layers)
    {
        if (layers.Count == 0)
        {
            return null;
        }

        var map = new Dictionary<ulong, DwgLayerInfo>(layers.Count);
        foreach (var layer in layers)
        {
            map.TryAdd(layer.Handle, layer);
        }

        return map;
    }

    private BlockTable ReadOptionalBlockTable(CurrentRecords current)
    {
        if (_objectStreamBytes is null)
        {
            return BlockTable.Empty;
        }

        int year = FileHeader.Version.Year;
        ushort codepage = FileHeader.Codepage;
        var layoutHandles = new HashSet<ulong>();
        foreach (var obj in Objects)
        {
            if (LayoutParser.IsLayout(obj))
            {
                layoutHandles.Add(obj.Handle);
            }
        }

        var records = new List<BlockRecord>();
        foreach (var info in current.Values)
        {
            if (info.TypeCode != BlockRecordParser.BlockRecordTypeCode)
            {
                continue;
            }

            try
            {
                var record = BlockRecordParser.Parse(info, _objectStreamBytes, year, codepage, layoutHandles, current);
                records.Add(record);
                if (record.XrefPathDamaged)
                {
                    AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: the stored external reference path cannot be read and is omitted.");
                }

                if (record.SettingsDamaged)
                {
                    AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: the stored block settings cannot be confirmed after the preview and are omitted.");
                }

                if (record.DescriptionDamaged)
                {
                    AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: the stored description cannot be read and is omitted.");
                }

                if (record.Layout is { IsInvalid: true })
                {
                    AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: the layout reference is invalid and is ignored.");
                }

                if (record.Inserts.Any(r => r.IsInvalid))
                {
                    AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: an insert reference is invalid and is ignored.");
                }

                if (!record.IsComplete)
                {
                    AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: not all handle references could be read.");
                }
                else if (year >= 2004 && !record.Info.IsXref && !record.Info.IsXrefOverlay && !record.Info.HasOwnedEntityList)
                {
                    AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: the owner list or its trailing references are inconsistent.");
                }
            }
            catch (Exception ex) when (IsParseFailure(ex))
            {
                AddDiagnostic($"block {info.Handle:X} @{info.StreamOffset}: {ex.Message}");
            }
        }

        return new BlockTable(ReadOptionalBlockControl(current, _objectStreamBytes, year, codepage), records);
    }

    private BlockControl? ReadOptionalBlockControl(CurrentRecords current, byte[] stream, int year, ushort codepage)
    {
        // The header names the control object; without a usable header the drawing's only one is taken.
        var controls = current.Values.Where(o => o.TypeCode == BlockControl.TypeCode).ToList();
        var info = controls.Find(o => o.Handle == HeaderVariables?.Handles.BlockControl) ?? controls.FirstOrDefault();
        if (info is null)
        {
            return null;
        }

        try
        {
            var control = BlockControl.Parse(info, stream, year, codepage);
            if (!control.IsComplete)
            {
                AddDiagnostic($"block control {info.Handle:X} @{info.StreamOffset}: not all handle references could be read.");
            }

            return control;
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            AddDiagnostic($"block control {info.Handle:X} @{info.StreamOffset}: {ex.Message}");
            return null;
        }
    }

    private List<DwgLayoutInfo> ReadOptionalLayouts(
        IReadOnlyList<DwgBlockInfo> blocks,
        IReadOnlyList<DwgObjectInfo> objects)
    {
        if (_objectStreamBytes is null)
        {
            return [];
        }

        int year = FileHeader.Version.Year;
        ushort codepage = FileHeader.Codepage;
        var blockNames = new Dictionary<ulong, string>(blocks.Count);
        foreach (var b in blocks)
        {
            blockNames.TryAdd(b.Handle, b.Name);
        }

        var viewportHandles = new HashSet<ulong>();
        foreach (var obj in objects)
        {
            if (obj.TypeCode == 0x22)
            {
                viewportHandles.Add(obj.Handle);
            }
        }

        var layouts = new List<DwgLayoutInfo>();
        foreach (var info in objects)
        {
            if (!LayoutParser.IsLayout(info))
            {
                continue;
            }

            try
            {
                layouts.Add(LayoutParser.Parse(info, _objectStreamBytes, year, codepage, blockNames, viewportHandles));
            }
            catch (Exception ex) when (IsParseFailure(ex))
            {
                AddDiagnostic($"layout {info.Handle:X} @{info.StreamOffset}: {ex.Message}");
            }
        }

        return layouts;
    }

    /// <summary>
    /// A layout before R2004 lists no viewports: they are the VIEWPORT entities of its block, the sheet one first.
    /// Keeps the sheet viewport distinct from the last active viewport. The sheet one stays unknown when the stored
    /// entity links broke before any viewport: the first decoded one may then be a floating viewport.
    /// </summary>
    private List<DwgLayoutInfo> ListBlockViewports(IReadOnlyList<DwgLayoutInfo> layouts)
    {
        var viewports = Entities.Where(e => e.Kind == DwgEntityKind.Viewport).Select(e => e.Handle).ToHashSet();
        // Several layouts of a damaged file may name one block.
        var byBlock = new Dictionary<ulong, (ulong? Sheet, ulong[] All, ulong[] Floating)>();
        return [.. layouts.Select(layout =>
        {
            if (layout.BlockHeaderHandle is not ulong block || BlockTable.Find(block) is not { } record)
            {
                return layout;
            }

            if (!byBlock.TryGetValue(block, out var listed))
            {
                ulong[] all = [.. record.Info.OwnedEntityHandles.Where(viewports.Contains)];
                ulong? sheet = record.FirstViewport is ulong first && all.Contains(first) ? first : null;
                listed = (sheet, all, [.. all.Where(h => h != sheet)]);
                byBlock.Add(block, listed);
            }

            return listed.All.Length == 0 ? layout : new DwgLayoutInfo
            {
                Handle = layout.Handle,
                Name = layout.Name,
                BlockHeaderHandle = layout.BlockHeaderHandle,
                OverallViewportHandle = layout.HasActiveViewport ? layout.OverallViewportHandle : listed.Sheet,
                SheetViewportHandle = listed.Sheet,
                ViewportHandles = layout.HasActiveViewport ? listed.All : listed.Floating,
                HasActiveViewport = layout.HasActiveViewport,
                IsSheetViewportUnknown = listed.Sheet is null,
                IsModelSpace = layout.IsModelSpace,
            };
        })];
    }

    private readonly record struct PolylineVertex(double X, double Y, double Z, double Bulge, ulong Handle,
        bool OwnerReadFailed, DwgPoint2D? Widths, byte? Flags, int? Id);

    private List<DwgEntity> ReadOptionalEntities(
        CurrentRecords current,
        Dictionary<ushort, DwgClassInfo>? classesByCode,
        Dictionary<ulong, DwgLayerInfo>? layersByHandle,
        HashSet<ulong>? erased)
    {
        if (_objectStreamBytes is null)
        {
            return [];
        }

        int year = FileHeader.Version.Year;
        var entities = new List<DwgEntity>();
        var polylineVerticesByOwner = new Dictionary<ulong, List<PolylineVertex>>();
        // Decoded 2D vertices whose owner could be read; null means the record stores none.
        var vertexOwners2d = new Dictionary<ulong, ulong?>();
        // Owners of VERTEX_2D records whose body could not be decoded. Their stored ownership is still a backlink.
        var undecodedVertexOwners2d = new List<ulong>();
        // VERTEX_2D and SEQEND records in reserved entity mode 3 state neither an owner nor that none is stored.
        var reservedModeChildren = new HashSet<ulong>();
        Dictionary<ulong, PolylineVertex>? legacyVertices2d = year < 2004 ? [] : null;
        var vertices3d = new Dictionary<ulong, EntityDecoder.Vertex3d>();
        var meshRecords = new Dictionary<ulong, EntityDecoder.MeshRecord>();
        // References of the 3D polylines and meshes; these have no fallback when a sequence is broken.
        var vertexLists3d = new Dictionary<ulong, EntityDecoder.OwnedVertexList>();
        var vertexLists2d = new Dictionary<ulong, EntityDecoder.OwnedVertexList>();
        var seqEndsByHandle = new Dictionary<ulong, ulong?>();
        ulong? activePolylineHandle = null;
        bool hasPolylines = false;

        // Keep the directly unlisted owners separate: the rule follows stored ownership one level only.
        HashSet<ulong>? erasedChildren = null;
        HashSet<ulong>? erasedInsertReferences = null;
        var pendingDiagnostics = erased is null ? null : new List<string>();

        foreach (var info in current.Values)
        {
            bool isEntity = DwgObjectTypes.IsEntityInDrawing(info.TypeCode, classesByCode);
            if (!isEntity)
            {
                continue;
            }
            if (erased?.Contains(info.Handle) == true)
            {
                if (info.TypeCode is 0x07 or 0x08)
                    AddErasedInsertReferences(info);
                ResetPolylineAt(info);
                continue;
            }

            pendingDiagnostics?.Clear();
            try
            {
                var entity = EntityDecoder.Decode(info, _objectStreamBytes, year, out var ownedVertexList, out bool ownerReadFailed,
                    isEntity, layersByHandle, FileHeader.Codepage, Report, current);
                if (IsErasedChild(entity?.OwnerHandle))
                {
                    continue;
                }
                ReportPending();
                if (entity is not null)
                {
                    hasPolylines |= entity.TypeCode is 0x0F or 0x10 or 0x1D or 0x1E;
                    if (entity.TypeCode is 0x06 or 0x0A && entity.CommonHandles?.Flags.EntityMode == 3)
                    {
                        reservedModeChildren.Add(entity.Handle);
                    }
                    if (entity.TypeCode is 0x0F or 0x10)
                    {
                        activePolylineHandle = entity.Handle;
                        if (entity.TypeCode == 0x10 && (ownedVertexList.Handles is not null || ownedVertexList.Failed))
                        {
                            vertexLists3d[entity.Handle] = ownedVertexList;
                        }
                        else if (entity.TypeCode == 0x0F && ownedVertexList.Handles is not null)
                        {
                            vertexLists2d[entity.Handle] = ownedVertexList;
                        }
                    }
                    else if (entity.TypeCode == 0x0B && entity.Geometry is { Length: >= 4 } xyz)
                    {
                        if (!ownerReadFailed)
                        {
                            vertices3d[entity.Handle] = new EntityDecoder.Vertex3d(
                                entity.OwnerHandle, new DwgPoint3D(xyz[0], xyz[1], xyz[2]), entity.Vertex3dFlags);
                        }
                        entity = WithGeometry(entity, null);
                    }
                    else if (entity.TypeCode is 0x0A or 0x0B && entity.Geometry is { Length: >= 4 } vg)
                    {
                        var vertex = new PolylineVertex(vg[0], vg[1], vg[2], vg[3], entity.Handle, ownerReadFailed,
                            entity.LegacyVertex2dWidths, entity.LegacyVertex2dFlags, entity.LegacyVertex2dId);
                        if (legacyVertices2d is not null)
                        {
                            legacyVertices2d[entity.Handle] = vertex;
                        }
                        if (entity.TypeCode == 0x0A && !ownerReadFailed)
                        {
                            vertexOwners2d[entity.Handle] = entity.OwnerHandle;
                        }
                        ulong? owner = entity.OwnerHandle ?? activePolylineHandle;
                        if (owner is ulong ownerKey)
                        {
                            if (!polylineVerticesByOwner.TryGetValue(ownerKey, out var list))
                            {
                                list = [];
                                polylineVerticesByOwner[ownerKey] = list;
                            }

                            list.Add(vertex);
                        }

                        entity = WithGeometry(entity, null);
                    }
                    else if (entity.TypeCode is 0x1D or 0x1E)
                    {
                        vertexLists3d[entity.Handle] = ownedVertexList;
                    }
                    else if (entity.TypeCode is 0x0C or 0x0D or 0x0E)
                    {
                        if (!ownerReadFailed)
                        {
                            var point = entity.Geometry is [var x, var y, var z, _] ? new DwgPoint3D(x, y, z) : default;
                            meshRecords[entity.Handle] = new EntityDecoder.MeshRecord(
                                entity.TypeCode, entity.OwnerHandle, point, entity.Vertex3dFlags, entity.MeshFields);
                        }

                        entity = WithGeometry(entity, null);
                    }
                    else if (entity.TypeCode == 0x06)
                    {
                        if (!ownerReadFailed)
                        {
                            seqEndsByHandle[entity.Handle] = entity.OwnerHandle;
                        }
                        activePolylineHandle = null;
                    }

                    entities.Add(entity);
                }
            }
            catch (Exception ex) when (IsParseFailure(ex))
            {
                ResetPolylineAt(info);
                try
                {
                    var owner = EntityDecoder.ReadOwner(info, _objectStreamBytes, year, current, FileHeader.Codepage);
                    if (IsErasedChild(owner.Owner))
                    {
                        continue;
                    }
                    (_undecodedEntityOwners ??= [])[info.Handle] = owner;
                    if (info.TypeCode == 0x0A && owner.Owner is ulong vertexOwner && vertexOwner != 0)
                        undecodedVertexOwners2d.Add(vertexOwner);
                }
                catch (Exception ownerError) when (IsParseFailure(ownerError))
                {
                    // The common fields can also be damaged. Report the original decode failure below.
                }
                ReportPending();
                AddEntityDiagnostic(info, ex.Message);
            }

            void Report(string message)
            {
                if (pendingDiagnostics is null)
                    AddEntityDiagnostic(info, message);
                else
                    pendingDiagnostics.Add(message);
            }

            void ReportPending()
            {
                if (pendingDiagnostics is null)
                    return;
                foreach (string message in pendingDiagnostics)
                    AddEntityDiagnostic(info, message);
                pendingDiagnostics.Clear();
            }

            bool IsErasedChild(ulong? owner)
            {
                if (owner is not ulong handle || erased?.Contains(handle) != true)
                    return false;
                (erasedChildren ??= []).Add(info.Handle);
                ResetPolylineAt(info);
                return true;
            }
        }

        if (erased is not null)
        {
            DropOwnerlessErasedChildren();
            if (erasedChildren is not null)
                erased.UnionWith(erasedChildren);
            ErasedEntityHandles = erased;
        }

        void AddErasedInsertReferences(DwgObjectInfo info)
        {
            try
            {
                if (EntityDecoder.Decode(info, _objectStreamBytes, year) is { } insert)
                    (erasedInsertReferences ??= []).UnionWith(InsertReferences(insert));
            }
            catch (Exception ex) when (IsParseFailure(ex))
            {
                // An erased record that cannot be read names no children, and its damage is not reported.
            }
        }

        // An ATTRIB or SEQEND that stores no owner belongs to the erased INSERT that names it, unless a retained one does too.
        void DropOwnerlessErasedChildren()
        {
            if (erasedInsertReferences is null)
                return;
            erasedInsertReferences.ExceptWith(entities.Where(e => e.TypeCode is 0x07 or 0x08).SelectMany(InsertReferences));
            entities.RemoveAll(e =>
            {
                bool drop = e is { TypeCode: 0x02 or 0x06, OwnerHandle: null, CommonHandles.IsOwnerKnown: true }
                    && erasedInsertReferences.Contains(e.Handle);
                if (drop)
                    (erasedChildren ??= []).Add(e.Handle);
                return drop;
            });
        }

        static IEnumerable<ulong> InsertReferences(DwgEntity insert) =>
            insert.SeqEndHandle is ulong seqEnd ? [.. insert.OwnedAttributeHandles ?? [], seqEnd] : insert.OwnedAttributeHandles ?? [];

        void ResetPolylineAt(DwgObjectInfo info)
        {
            if (info.TypeCode is 0x0F or 0x10)
                activePolylineHandle = null;
        }

        if (legacyVertices2d is not null)
        {
            var claimedVertices = ResolveStoredSequences(entities, vertexLists2d, vertexLists3d, seqEndsByHandle);
            foreach (var vertices in polylineVerticesByOwner.Values)
            {
                // Physical adjacency must not take an ownerless vertex already claimed by a stored sequence.
                vertices.RemoveAll(v => claimedVertices.Contains(v.Handle));
            }
        }

        if (hasPolylines)
        {
            // A SEQEND without a stored owner is recoverable only when exactly one polyline references it.
            var seqEndClaimOwners = new Dictionary<ulong, ulong>();
            var ambiguousSeqEndClaims = new HashSet<ulong>();
            foreach (var (ownerHandle, references) in vertexLists3d)
            {
                if (references.Failed || references.Handles is null || references.Terminator == 0)
                {
                    continue;
                }

                if (!seqEndClaimOwners.TryAdd(references.Terminator, ownerHandle))
                {
                    ambiguousSeqEndClaims.Add(references.Terminator);
                }
            }

            var claimedSeqEnds = new List<ulong>(seqEndClaimOwners.Keys);
            foreach (ulong seqEndHandle in claimedSeqEnds)
            {
                if (!ambiguousSeqEndClaims.Contains(seqEndHandle)
                    && seqEndsByHandle.TryGetValue(seqEndHandle, out ulong? storedOwner) && storedOwner is null)
                {
                    seqEndsByHandle[seqEndHandle] = seqEndClaimOwners[seqEndHandle];
                }
            }

            // An ownerless 2D SEQEND is recoverable only through a unique reference; a stored
            // owner settles the claim on its own. Keep the established 3D recovery unchanged.
            var twoDimensionalTerminatorClaims = new Dictionary<ulong, int>();
            foreach (var references in vertexLists2d.Values)
            {
                if (!references.Failed && references.Handles is not null && references.Terminator != 0)
                    twoDimensionalTerminatorClaims[references.Terminator] =
                        twoDimensionalTerminatorClaims.GetValueOrDefault(references.Terminator) + 1;
            }

            // For identifiers, count even the stored backlinks of vertices whose bodies failed.
            // They are not valid forward targets, but omitting them makes the ownership evidence incomplete.
            var explicitVertexCounts = new Dictionary<ulong, int>();
            foreach (ulong? owner in vertexOwners2d.Values)
            {
                if (owner is ulong handle)
                    explicitVertexCounts[handle] = explicitVertexCounts.GetValueOrDefault(handle) + 1;
            }
            foreach (ulong owner in undecodedVertexOwners2d)
                explicitVertexCounts[owner] = explicitVertexCounts.GetValueOrDefault(owner) + 1;

            var identifierCandidates = new List<(ulong Owner, ulong[] Handles, ulong Terminator)>();
            var identifierTerminatorClaims = new Dictionary<ulong, int>();
            foreach (var (claimantHandle, references) in vertexLists2d)
            {
                if (references.Failed || references.Handles is not { } handles || references.Terminator == 0
                    || !HasConsistentIdentifierEvidence(claimantHandle, handles)
                    || NamesReservedModeChild([.. handles, references.Terminator]))
                {
                    continue;
                }

                identifierCandidates.Add((claimantHandle, handles, references.Terminator));
                identifierTerminatorClaims[references.Terminator] =
                    identifierTerminatorClaims.GetValueOrDefault(references.Terminator) + 1;
            }

            bool HasConsistentIdentifierEvidence(ulong claimant, ReadOnlySpan<ulong> handles)
            {
                var distinct = new HashSet<ulong>(handles.Length);
                int explicitCount = 0;
                foreach (ulong handle in handles)
                {
                    if (handle == 0 || !vertexOwners2d.TryGetValue(handle, out ulong? owner)
                        || (owner is not null && owner != claimant) || !distinct.Add(handle))
                        return false;
                    if (owner.HasValue)
                        explicitCount++;
                }
                // A forward list cannot omit a stored backlink, but record-order attachments are not evidence.
                return explicitCount == explicitVertexCounts.GetValueOrDefault(claimant);
            }

            // An ownerless vertex named by two valid sequences belongs to neither for identifier purposes.
            var forwardClaims2d = new Dictionary<ulong, int>();
            foreach (var (owner, handles, terminator) in identifierCandidates)
            {
                if (!IsPolyline2dTerminatorValid(owner, terminator, seqEndsByHandle,
                    identifierTerminatorClaims, seqEndClaimOwners))
                    continue;

                foreach (ulong handle in handles)
                {
                    if (vertexOwners2d[handle] is null)
                        forwardClaims2d[handle] = forwardClaims2d.GetValueOrDefault(handle) + 1;
                }
            }

            bool NamesReservedModeChild(ulong[] sequence) => sequence.Any(reservedModeChildren.Contains);

            // Identifiers are withheld for a shared vertex and for a sequence without readable ownership.
            bool IdentifiersWithheld(ulong[] sequence) => NamesReservedModeChild(sequence)
                || sequence.Any(handle => forwardClaims2d.GetValueOrDefault(handle) > 1);

            var sharedReferences = MeshAssembler.SharedReferences(vertexLists3d.Values);
            for (int i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                if (entity.Kind == DwgEntityKind.Polyline3d)
                {
                    if (vertexLists3d.TryGetValue(entity.Handle, out var references))
                    {
                        if (!references.Failed && references.Handles is { } handles
                            && TryAssemblePolyline3d(entity.Handle, entity.Geometry![0], handles, references.Terminator,
                                vertices3d, seqEndsByHandle, out var ordered, out bool fittedVertices))
                        {
                            if (ordered is not null)
                            {
                                entities[i] = WithGeometry(entity, ordered, fittedVertices, [.. handles, references.Terminator]);
                            }
                        }
                        else
                        {
                            AddDiagnostic($"entity {entity.Handle:X}: incomplete or inconsistent 3D polyline vertices");
                        }
                    }

                    continue;
                }

                if (entity.TypeCode is 0x1D or 0x1E)
                {
                    if (!MeshAssembler.TryAssemble(
                        entity, vertexLists3d[entity.Handle], meshRecords, sharedReferences, seqEndsByHandle))
                    {
                        string mesh = entity.TypeCode == 0x1D ? "polyface" : "polygon";
                        AddDiagnostic($"entity {entity.Handle:X}: incomplete or inconsistent {mesh} mesh vertices");
                    }

                    continue;
                }

                if (entity.TypeCode is not (0x0F or 0x10))
                {
                    continue;
                }

                ulong[]? legacyOrder = null;
                ulong legacyTerminator = 0;
                List<PolylineVertex>? verts;
                if (legacyVertices2d is not null && vertexLists2d.TryGetValue(entity.Handle, out var legacyList)
                    && legacyList.Handles is { } legacyHandles)
                {
                    // The stored chain was already validated, including ownership and its terminator.
                    verts = new List<PolylineVertex>(legacyHandles.Length);
                    foreach (ulong handle in legacyHandles)
                    {
                        verts.Add(legacyVertices2d[handle]);
                    }
                    legacyOrder = legacyHandles;
                    legacyTerminator = legacyList.Terminator;
                }
                else
                {
                    polylineVerticesByOwner.TryGetValue(entity.Handle, out verts);
                }

                if (verts is { Count: 1 } && entity.TypeCode == 0x0F && legacyOrder is null
                    && vertexLists2d.TryGetValue(entity.Handle, out var singleList) && !singleList.Failed
                    && singleList.Handles is { Length: 1 } singleHandles && singleHandles[0] == verts[0].Handle
                    && IsPolyline2dTerminatorValid(entity.Handle, singleList.Terminator, seqEndsByHandle,
                        twoDimensionalTerminatorClaims, seqEndClaimOwners)
                    && !verts[0].OwnerReadFailed && verts[0].Widths.HasValue && verts[0].Flags.HasValue
                    && !IdentifiersWithheld([singleHandles[0], singleList.Terminator])
                    && HasConsistentIdentifierEvidence(entity.Handle, singleHandles))
                {
                    // A complete one-vertex sequence keeps its identifier, but has too little geometry to be drawn.
                    entities[i] = WithGeometry(entity, entity.Geometry,
                        polyline2dChildHandles: [singleHandles[0], singleList.Terminator],
                        polyline2dVertexIds: verts[0].Id is int singleId && singleId != 0 ? [singleId] : null);
                    continue;
                }

                if (verts is null || verts.Count < 2)
                {
                    // No geometry is assembled below two vertices. That is an error unless the stored list says the same.
                    if (entity.TypeCode == 0x0F && legacyOrder is null && !(vertexLists2d.TryGetValue(entity.Handle, out var shortList)
                        && !shortList.Failed
                        && shortList.Handles is { } declared
                        && declared.Length == (verts?.Count ?? 0)
                        && IsPolyline2dTerminatorValid(entity.Handle, shortList.Terminator, seqEndsByHandle,
                            twoDimensionalTerminatorClaims, seqEndClaimOwners)
                        && (verts is null || !verts.Exists(v => v.OwnerReadFailed))
                        && AreStoredVertexHandlesComplete(declared, verts)))
                    {
                        AddDiagnostic($"entity {entity.Handle:X}: incomplete or inconsistent 2D polyline vertices");
                    }

                    continue;
                }

                double isClosed = entity.Geometry is { Length: > 0 } ? entity.Geometry[0] : 0.0;
                if (entity.TypeCode == 0x0F)
                {
                    double elevation = entity.Geometry is { Length: > 1 } ? entity.Geometry[1] : verts[0].Z;
                    ulong[]? verifiedChildren = null;
                    ulong? validatedTerminator = null;
                    bool usesStoredOrder = legacyOrder is not null;
                    if (legacyOrder is not null)
                    {
                        validatedTerminator = legacyTerminator;
                        if (verts.All(v => v.Widths.HasValue && v.Flags.HasValue))
                            verifiedChildren = [.. legacyOrder, legacyTerminator];
                    }
                    else if (vertexLists2d.TryGetValue(entity.Handle, out var referenceList)
                        && !referenceList.Failed
                        && referenceList.Handles is { } orderedHandles && orderedHandles.Length == verts.Count
                        && IsPolyline2dTerminatorValid(entity.Handle, referenceList.Terminator, seqEndsByHandle,
                            twoDimensionalTerminatorClaims, seqEndClaimOwners)
                        && !verts.Exists(v => v.OwnerReadFailed))
                    {
                        validatedTerminator = referenceList.Terminator;
                        // Require a complete, distinct stored vertex sequence, rather than
                        // certifying geometry assembled from the fallback record order.
                        var byHandle = new Dictionary<ulong, PolylineVertex>(verts.Count);
                        foreach (var vertex in verts)
                        {
                            if (!byHandle.TryAdd(vertex.Handle, vertex)) break;
                        }
                        var inOrder = new List<PolylineVertex>(verts.Count);
                        foreach (ulong handle in orderedHandles)
                        {
                            if (handle == 0 || !byHandle.Remove(handle, out var vertex))
                                break;
                            inOrder.Add(vertex);
                        }
                        if (inOrder.Count == verts.Count)
                        {
                            verts = inOrder;
                            usesStoredOrder = true;
                            if (verts.All(v => v.Widths.HasValue && v.Flags.HasValue))
                                verifiedChildren = [.. orderedHandles, referenceList.Terminator];
                        }
                    }

                    if (!usesStoredOrder)
                    {
                        AddDiagnostic($"entity {entity.Handle:X}: incomplete or inconsistent 2D polyline vertices, using record order");
                    }

                    var payload = new double[2 + verts.Count * 3];
                    payload[0] = isClosed;
                    payload[1] = elevation;
                    for (int v = 0; v < verts.Count; v++)
                    {
                        int o = 2 + v * 3;
                        payload[o] = verts[v].X;
                        payload[o + 1] = verts[v].Y;
                        payload[o + 2] = verts[v].Bulge;
                    }

                    DwgPoint2D[]? widths = null;
                    if (verts.All(v => v.Widths.HasValue) &&
                        (entity.PolylineDefaultWidths.HasValue || verts.Any(v => v.Widths != new DwgPoint2D(0, 0))))
                    {
                        widths = verts.Select(v => v.Widths!.Value).ToArray();
                    }
                    byte[]? flags = verts.All(v => v.Flags.HasValue) ? verts.Select(v => v.Flags!.Value).ToArray() : null;
                    entities[i] = WithGeometry(entity, payload, legacyPolylineVertexWidths: widths, polyline2dVertexFlags: flags,
                        polyline2dChildHandles: verifiedChildren,
                        polyline2dVertexIds: verifiedChildren is not null && !IdentifiersWithheld(verifiedChildren)
                            && verts.All(v => v.Id.HasValue) && verts.Any(v => v.Id != 0)
                            && HasConsistentIdentifierEvidence(entity.Handle, verifiedChildren.AsSpan(0, verts.Count))
                            ? verts.Select(v => v.Id!.Value).ToArray() : null);
                    if (verifiedChildren is null)
                    {
                        var handles = verts.Select(v => v.Handle);
                        entities[i].AssembledChildHandles = validatedTerminator is ulong terminator ? [.. handles, terminator] : [.. handles];
                    }
                }
                else
                {
                    var payload = new double[1 + verts.Count * 3];
                    payload[0] = isClosed;
                    for (int v = 0; v < verts.Count; v++)
                    {
                        int o = 1 + v * 3;
                        payload[o] = verts[v].X;
                        payload[o + 1] = verts[v].Y;
                        payload[o + 2] = verts[v].Z;
                    }

                    entities[i] = WithGeometry(entity, payload);
                    entities[i].AssembledChildHandles = verts.Select(v => v.Handle).ToArray();
                }
            }
        }

        LinkOwnedAttributes(entities);
        var ambiguousOwners = year < 2004 ? BlockTable.ResolveOwnedEntities(entities, year, AddDiagnostic) : null;
        EntityLinker.Link(entities, SymbolTables, BlockTable, HeaderVariables?.Handles, ambiguousOwners);
        LinkBlockReferences(entities, Blocks, AddDiagnostic, HandleMap);
        return entities;
    }

    /// <summary>
    /// Lists the vertices or attributes of each POLYLINE, INSERT and MINSERT of a release before R2004, which names
    /// only the first and the last one; the ones between are found through the links of the entities.
    /// </summary>
    private HashSet<ulong> ResolveStoredSequences(List<DwgEntity> entities,
        Dictionary<ulong, EntityDecoder.OwnedVertexList> vertexLists2d,
        Dictionary<ulong, EntityDecoder.OwnedVertexList> vertexLists3d,
        Dictionary<ulong, ulong?> seqEndsByHandle)
    {
        var claimedVertices2d = new HashSet<ulong>();
        var owners = entities.Where(e => e.StoredSequence.HasValue || e.Insert is { HasAttributes: true }).ToArray();
        if (owners.Length == 0)
        {
            return claimedVertices2d;
        }
        var byHandle = entities.ToDictionary(e => e.Handle);
        var claims = new Dictionary<ulong, ulong>();
        var accepted = new Dictionary<ulong, IReadOnlyList<ulong>>();
        foreach (var owner in owners)
        {
            if (!EntitySequence.TryFollowStored(owner, byHandle, seqEndsByHandle, FileHeader.Version.Year, out var members))
            {
                continue;
            }
            ulong terminator = owner.SeqEndHandle!.Value;

            // Only complete sequences take part in conflict detection. Retain their claims even when
            // a later conflict excludes them, so a third claimant cannot win by record order.
            bool unique = Claim(terminator);
            foreach (ulong member in members)
            {
                unique &= Claim(member);
                if (owner.TypeCode == 0x0F && byHandle[member].OwnerHandle is null)
                {
                    claimedVertices2d.Add(member);
                }
            }
            if (unique)
            {
                accepted.Add(owner.Handle, members);
            }

            bool Claim(ulong member)
            {
                if (claims.TryAdd(member, owner.Handle)) return true;
                accepted.Remove(claims[member]);
                return false;
            }

        }

        ILookup<ulong?, ulong>? attributesByOwner = null;
        foreach (var owner in owners)
        {
            bool followed = accepted.TryGetValue(owner.Handle, out var members);
            if (owner.TypeCode is 0x07 or 0x08)
            {
                if (!followed)
                {
                    AddDiagnostic($"entity {owner.Handle:X}: the stored attribute sequence cannot be followed; the attribute list may be incomplete or out of order.");
                    // For a legacy insert, a null layer was only accepted on the strength of that sequence.
                    if (FileHeader.Version.Year < 2000 && owner.LayerHandle is null && !owner.LayerUnread)
                        owner.LegacyNullLayerSequenceRejected = true;
                    attributesByOwner ??= entities.Where(e => e.Kind == DwgEntityKind.Attrib).ToLookup(e => e.OwnerHandle, e => e.Handle);
                    members = [.. attributesByOwner[owner.Handle].Distinct()];
                }

                owner.OwnedAttributeHandles = [.. members!];
                owner.HasCompleteAttributeList = followed;
            }
            else if (followed && owner.SeqEndHandle is ulong seqEnd)
            {
                // A sequence that cannot be followed is left unlisted: the assembly of the polyline reports it.
                var lists = owner.TypeCode == 0x0F ? vertexLists2d : vertexLists3d;
                lists[owner.Handle] = new([.. members!], seqEnd, Failed: false);
            }
        }
        return claimedVertices2d;
    }

    /// <summary>Gives each INSERT and MINSERT its block name and ATTRIB entities by following its handle
    /// references. Run after <see cref="LinkOwnedAttributes"/>, which settles the ATTRIB owners.
    /// <paramref name="blocks"/> is null when the block records were not read.</summary>
    internal static void LinkBlockReferences(IReadOnlyList<DwgEntity> entities,
        IReadOnlyList<DwgBlockInfo>? blocks, Action<string> report, DwgHandleMap? handleMap = null)
    {
        var blockNames = new Dictionary<ulong, string>(blocks?.Count ?? 0);
        foreach (var block in blocks ?? [])
        {
            blockNames.TryAdd(block.Handle, block.Name);
        }

        // An anonymous block record is named without its number ("*U"); the BLOCK it owns has it ("*U25").
        var ownedBlockNames = new Dictionary<ulong, string>();
        var children = CurrentRecords.SelectEntities(entities.Where(e => e.Kind is DwgEntityKind.Attrib or DwgEntityKind.SeqEnd), handleMap);
        foreach (var entity in entities)
        {
            if (entity is { Kind: DwgEntityKind.Block, OwnerHandle: ulong record, BlockName: { Length: > 0 } stored })
            {
                ownedBlockNames[record] = stored;
            }
        }

        HashSet<ulong>? entityHandles = null; // only needed to explain an attribute reference that failed
        foreach (var insert in entities)
        {
            if (insert.Kind != DwgEntityKind.Insert)
            {
                continue;
            }

            if (insert.BlockHeaderHandle is not ulong blockHandle)
            {
                report($"entity {insert.Handle:X}: no block record reference");
            }
            else if (blockNames.TryGetValue(blockHandle, out string? name))
            {
                insert.ReferencedBlockName =
                    IsAnonymousBlockName(name) && ownedBlockNames.TryGetValue(blockHandle, out string? numbered)
                        ? numbered
                        : name;
            }
            else if (blocks is not null)
            {
                report($"entity {insert.Handle:X}: block record {blockHandle:X} not found");
            }

            if (insert.OwnedAttributeHandles is not { } handles)
            {
                if (insert.Insert is { HasAttributes: true })
                {
                    report($"entity {insert.Handle:X}: attribute references could not be read");
                }

                continue;
            }

            var attributes = new List<DwgEntity>(handles.Length);
            var listed = new HashSet<ulong>();
            foreach (ulong handle in handles)
            {
                bool first = listed.Add(handle);
                if (first && children.TryGetValue(handle, out var attribute)
                    && attribute.Kind == DwgEntityKind.Attrib && attribute.OwnerHandle == insert.Handle)
                {
                    attributes.Add(attribute);
                }
                else if (first && !(entityHandles ??= entities.Select(e => e.Handle).ToHashSet()).Contains(handle))
                {
                    // Absent from the drawing, or its record failed to decode.
                    report($"entity {insert.Handle:X}: attribute reference {handle:X} not found");
                }
                else
                {
                    report($"entity {insert.Handle:X}: attribute reference {handle:X} is repeated or is not an ATTRIB of this insert");
                }
            }

            insert.Attributes = attributes.AsReadOnly();

            if (insert.SeqEndHandle is not ulong seqEnd || !children.TryGetValue(seqEnd, out var terminator)
                || terminator.Kind != DwgEntityKind.SeqEnd)
            {
                report($"entity {insert.Handle:X}: SEQEND not found");
            }
            else if (terminator.OwnerHandle is ulong owner && owner != insert.Handle)
            {
                report($"entity {insert.Handle:X}: SEQEND {seqEnd:X} belongs to {owner:X}, not to this insert");
            }
        }
    }

    private static bool IsAnonymousBlockName(string name) =>
        name.StartsWith('*')
        && !name.StartsWith("*Model_Space", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith("*Paper_Space", StringComparison.OrdinalIgnoreCase);

    internal static void LinkOwnedAttributes(IReadOnlyList<DwgEntity> entities)
    {
        var ownersByAttribute = new Dictionary<ulong, ulong>();
        foreach (var insert in entities)
        {
            if (insert.OwnedAttributeHandles is not { } handles)
            {
                continue;
            }

            foreach (ulong handle in handles)
            {
                if (handle != 0 && !ownersByAttribute.TryAdd(handle, insert.Handle)
                    && ownersByAttribute[handle] != insert.Handle)
                {
                    ownersByAttribute[handle] = 0; // ambiguous ownership, not adjacency
                }
            }
        }

        if (ownersByAttribute.Count == 0)
        {
            return;
        }

        foreach (var attribute in entities)
        {
            if (attribute.Kind == DwgEntityKind.Attrib && attribute.OwnerHandle is null
                && ownersByAttribute.TryGetValue(attribute.Handle, out ulong owner) && owner != 0)
            {
                attribute.AttributeOwnerHandle = owner;
            }
        }
    }

    internal static bool TryAssemblePolyline3d(ulong owner, double closed, ReadOnlySpan<ulong> handles,
        ulong terminator, IReadOnlyDictionary<ulong, EntityDecoder.Vertex3d> vertices,
        IReadOnlyDictionary<ulong, ulong?> seqEndsByHandle, out double[]? payload, out bool fitted)
    {
        payload = null;
        fitted = false;
        if (handles.Length > vertices.Count
            || !ArePolyline3dReferencesConsistent(owner, handles, terminator, vertices, seqEndsByHandle))
        {
            return false;
        }

        // A complete zero- or one-vertex sequence is valid but has no drawable geometry.
        if (handles.Length < 2)
        {
            return true;
        }

        payload = new double[1 + handles.Length * 3];
        payload[0] = closed;
        for (int i = 0; i < handles.Length; i++)
        {
            var vertex = vertices[handles[i]];
            fitted |= vertex.IsFittedRole;
            int o = 1 + i * 3;
            payload[o] = vertex.Point.X;
            payload[o + 1] = vertex.Point.Y;
            payload[o + 2] = vertex.Point.Z;
        }

        return true;
    }

    internal static bool ArePolyline3dReferencesConsistent(ulong owner, ReadOnlySpan<ulong> handles,
        ulong terminator, IReadOnlyDictionary<ulong, EntityDecoder.Vertex3d> vertices,
        IReadOnlyDictionary<ulong, ulong?> seqEndsByHandle) =>
        AreOwnedReferencesConsistent(owner, handles, terminator, vertices, vertex => vertex.Owner, seqEndsByHandle);

    private static bool IsPolyline2dTerminatorValid(ulong owner, ulong terminator,
        Dictionary<ulong, ulong?> seqEndsByHandle,
        Dictionary<ulong, int> twoDimensionalTerminatorClaims,
        Dictionary<ulong, ulong> seqEndClaimOwners) =>
        terminator != 0
        && seqEndsByHandle.TryGetValue(terminator, out ulong? terminatorOwner)
        && (terminatorOwner == owner
            || (terminatorOwner is null
                && twoDimensionalTerminatorClaims.GetValueOrDefault(terminator) == 1
                && !seqEndClaimOwners.ContainsKey(terminator)));

    /// <summary>
    /// Whether a 2D polyline's stored references name its owned vertices once each, in any order.
    /// </summary>
    private static bool AreStoredVertexHandlesComplete(ReadOnlySpan<ulong> handles,
        List<PolylineVertex>? vertices)
    {
        if (handles.Length != (vertices?.Count ?? 0))
        {
            return false;
        }

        if (handles.Length == 0)
        {
            return true;
        }

        var stored = new HashSet<ulong>(vertices!.Count);
        foreach (var vertex in vertices)
        {
            stored.Add(vertex.Handle);
        }

        var seen = new HashSet<ulong>(handles.Length);
        foreach (ulong handle in handles)
        {
            if (handle == 0 || !seen.Add(handle) || !stored.Contains(handle))
            {
                return false;
            }
        }

        // Equal lengths and distinct references mean every stored vertex is named once.
        return true;
    }

    /// <summary>
    /// Whether every reference of a POLYLINE leads to a different record that belongs to it, and the last one to its SEQEND.
    /// </summary>
    internal static bool AreOwnedReferencesConsistent<T>(ulong owner, ReadOnlySpan<ulong> handles, ulong terminator,
        IReadOnlyDictionary<ulong, T> records, Func<T, ulong?> ownerOf, IReadOnlyDictionary<ulong, ulong?> seqEndsByHandle)
    {
        if (terminator == 0 || !seqEndsByHandle.TryGetValue(terminator, out ulong? seqEndOwner)
            || seqEndOwner is not ulong actualSeqEndOwner || actualSeqEndOwner != owner)
        {
            return false;
        }

        var seen = new HashSet<ulong>();
        foreach (ulong handle in handles)
        {
            if (handle == 0 || !seen.Add(handle) || !records.TryGetValue(handle, out var record)
                || (ownerOf(record) is ulong actual && actual != owner))
            {
                return false;
            }
        }

        return true;
    }

    private static DwgEntity WithGeometry(DwgEntity source, double[]? geometry, bool fitted = false,
        ulong[]? polyline3dChildHandles = null, DwgPoint2D[]? legacyPolylineVertexWidths = null,
        byte[]? polyline2dVertexFlags = null, ulong[]? polyline2dChildHandles = null, int[]? polyline2dVertexIds = null) => new()
    {
        Handle = source.Handle,
        StreamOffset = source.StreamOffset,
        TypeCode = source.TypeCode,
        TypeName = source.TypeName,
        Kind = source.Kind,
        Geometry = geometry,
        PolylineExtrusion = source.PolylineExtrusion,
        LegacyPolylineThickness = source.LegacyPolylineThickness,
        PolylineDefaultWidths = source.PolylineDefaultWidths,
        Polyline2dFlags = source.Polyline2dFlags,
        Polyline2dCurveType = source.Polyline2dCurveType,
        Polyline2dVertexFlags = polyline2dVertexFlags,
        Polyline2dVertexIds = polyline2dVertexIds,
        LegacyPolylineVertexWidths = legacyPolylineVertexWidths,
        IsPolyline3dFitted = source.IsPolyline3dFitted || fitted,
        Polyline3dChildHandles = polyline3dChildHandles,
        Polyline2dChildHandles = polyline2dChildHandles,
        Text = source.Text,
        IsInvisible = source.IsInvisible,
        IsModelSpace = source.IsModelSpace,
        CommonHandles = source.CommonHandles,
        HasVerifiedNullOwner = source.HasVerifiedNullOwner,
        OwnerHandle = source.OwnerHandle,
        BlockHeaderHandle = source.BlockHeaderHandle,
        Viewport = source.Viewport,
        ColorIndex = source.ColorIndex,
        TrueColorRgb = source.TrueColorRgb,
        Transparency = source.Transparency,
        ColorBookHandle = source.ColorBookHandle,
        LineTypeScale = source.LineTypeScale,
        LineWeight = source.LineWeight,
        LayerHandle = source.LayerHandle,
        Layer = source.Layer,
        LayerName = source.LayerName,
        LayerColorIndex = source.LayerColorIndex,
        LayerTrueColorRgb = source.LayerTrueColorRgb,
        LayerUnread = source.LayerUnread,
    };

    private (ReadOnlyMemory<byte> Data, int CoveredLength) ReadAppInfoHistory()
    {
        if (!TryGetReadableSection("AcDb:AppInfoHistory", out var entry))
        {
            return (ReadOnlyMemory<byte>.Empty, 0);
        }

        try
        {
            var pageLayout = new List<SectionPageLayout>();
            byte[] bytes = _container!.ReadSection(_source!, entry, _verifyChecksums, AddDiagnostic, pageLayout);
            return (bytes, CoveredPrefixLength(pageLayout));
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            AddDiagnostic($"AcDb:AppInfoHistory: {ex.Message}");
            return (ReadOnlyMemory<byte>.Empty, 0);
        }
    }

    /// <summary>The number of leading section bytes that stored pages actually fill; a short page leaves a
    /// zero-filled remainder in the section buffer.</summary>
    private static int CoveredPrefixLength(List<SectionPageLayout> pages)
    {
        int covered = 0;
        foreach (var page in pages.OrderBy(p => p.SectionOffset))
        {
            if (page.SectionOffset > covered)
            {
                break;
            }

            covered = Math.Max(covered, page.SectionOffset + page.Length);
        }

        return covered;
    }

    // Only bytes that pages filled are parsed: zero-filled remainder of the declared size is not stored data.
    private DwgAppInfoHistoryInfo? SummarizeAppInfoHistory(ReadOnlyMemory<byte> data, int coveredLength)
    {
        bool complete = coveredLength >= data.Length;
        string coverage = complete
            ? string.Empty
            : $" The stored pages cover {coveredLength} of {data.Length} declared bytes.";
        try
        {
            var info = AppInfoHistoryParser.Parse(data.Span[..Math.Min(coveredLength, data.Length)]);
            if (!complete)
            {
                AddDiagnostic($"AcDb:AppInfoHistory: the history list was not summarized.{coverage}");
                return null;
            }

            return info;
        }
        catch (DwgException ex)
        {
            AddDiagnostic($"AcDb:AppInfoHistory: {ex.Message}{coverage}");
            return null;
        }
    }

    private DwgPreview? ReadOptionalPreview()
    {
        if (!TryGetReadableSection("AcDb:Preview", out var entry))
        {
            if (entry is not null)
            {
                PreviewReadError = _diagnostics[^1];
            }
            return null;
        }

        try
        {
            var pageLayout = new List<SectionPageLayout>();
            var bytes = _container!.ReadSection(_source!, entry, _verifyChecksums, AddDiagnostic, pageLayout);
            return PreviewParser.Parse(bytes, pageLayout);
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            PreviewReadError = $"AcDb:Preview: {ex.Message}";
            AddDiagnostic(PreviewReadError);
            return null;
        }
    }

    private T? TryReadMetadata<T>(string sectionName, Func<byte[], T> parse)
        where T : class
    {
        if (!TryGetReadableSection(sectionName, out var entry))
        {
            return null;
        }

        return TryParseMetadata(sectionName, parse, entry);
    }

    // For sections whose values must all come from stored pages: a short page leaves a zero-filled remainder
    // that would parse as real values. A section with no stored page at all is parsed as zeros, because
    // drawings omit pages that would hold only zeros.
    private T? TryReadStoredMetadata<T>(string sectionName, Func<byte[], T> parse)
        where T : class
    {
        if (!TryGetReadableSection(sectionName, out var entry))
        {
            return null;
        }

        try
        {
            var pageLayout = new List<SectionPageLayout>();
            byte[] bytes = ReadSectionCore(entry, pageLayout);
            int covered = CoveredPrefixLength(pageLayout);
            if (pageLayout.Count > 0 && covered < bytes.Length)
            {
                AddDiagnostic($"{sectionName}: the section is truncated; the stored pages cover {covered} of {bytes.Length} declared bytes.");
                return null;
            }

            return parse(bytes);
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            AddDiagnostic($"{sectionName}: {ex.Message}");
            return null;
        }
    }

    private T? TryParseMetadata<T>(string sectionName, Func<byte[], T> parse, SectionEntry entry)
        where T : class
    {
        try
        {
            return parse(ReadSectionCore(entry));
        }
        catch (Exception ex) when (IsParseFailure(ex))
        {
            // Metadata is best-effort: a malformed section must not fail the whole document.
            AddDiagnostic($"{sectionName}: {ex.Message}");
            return null;
        }
    }

    private byte[] ReadSectionCore(SectionEntry entry, List<SectionPageLayout>? pageLayout = null) =>
        _container!.ReadSection(_source!, entry, _verifyChecksums, AddDiagnostic, pageLayout);

    internal static DwgSectionInfo ToSectionInfo(SectionEntry entry) => new()
    {
        Name = entry.Name,
        Size = (long)Math.Min(entry.Size, long.MaxValue),
        PageCount = (int)entry.PageCount,
        MaxPageSize = entry.MaxPageSize,
        Compression = (int)entry.Compression,
        Encryption = (int)entry.Encryption,
        SectionId = entry.SectionId,
    };
}
