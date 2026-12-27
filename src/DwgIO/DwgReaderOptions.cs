namespace DwgIO;

/// <summary>Options controlling what <see cref="DwgDocument.Open(string, DwgReaderOptions?)"/> reads and keeps.</summary>
public sealed class DwgReaderOptions
{
    internal const long DefaultMaxFileBytes = 512L * 1024 * 1024;
    internal const long DefaultMaxSectionBytes = 512L * 1024 * 1024;
    internal const long DefaultMaxDecompressedBytes = 2L * 1024 * 1024 * 1024;
    internal const int DefaultMaxObjectCount = 1 << 21;

    private long _maxFileBytes = DefaultMaxFileBytes;
    private long _maxSectionBytes = DefaultMaxSectionBytes;
    private long _maxDecompressedBytes = DefaultMaxDecompressedBytes;
    private int _maxObjectCount = DefaultMaxObjectCount;

    /// <summary>Options with every default value.</summary>
    public static DwgReaderOptions Default { get; } = new();

    /// <summary>Parse the page map and section map (default: true).</summary>
    public bool ReadSectionMap { get; set; } = true;

    /// <summary>
    /// Verify data-page checksums while reading sections and throw
    /// <see cref="DwgException"/> on a mismatch (default: false). For AC1021 (R2007), opening the drawing also
    /// throws on a CRC mismatch in the file header, page map or section map; otherwise it is a diagnostic.
    /// </summary>
    public bool VerifyChecksums { get; set; }

    /// <summary>Parse the <c>AcDb:SummaryInfo</c> section when present (default: true).</summary>
    public bool ReadSummaryInfo { get; set; } = true;

    /// <summary>Parse metadata sections: AppInfo, FileDepList, Preview, RevHistory, AuxHeader, Template (default: true).</summary>
    public bool ReadMetadata { get; set; } = true;

    /// <summary>Parse drawing system variables from <c>AcDb:Header</c> (default: true).
    /// If a stored header is skipped, R2013/R2018 paper-space entities without a stored owner are not inferred to be erased.
    /// </summary>
    public bool ReadHeader { get; set; } = true;

    /// <summary>Parse the <c>AcDb:Classes</c> section to resolve class names and entity flags (default: true).</summary>
    public bool ReadClasses { get; set; } = true;

    /// <summary>
    /// Decompress <c>AcDb:Handles</c> + <c>AcDb:AcDbObjects</c> and build the
    /// handle→offset index and object inventory (default: true).
    /// </summary>
    public bool ReadObjects { get; set; } = true;

    /// <summary>Decode entity bodies (common preamble + geometry for LINE/CIRCLE/ARC/POINT)
    /// into <see cref="DwgDocument.Entities"/> (default: true; requires ReadObjects).</summary>
    public bool ReadEntities { get; set; } = true;

    /// <summary>Decode <c>LAYER</c> table records from <c>AcDb:AcDbObjects</c> into
    /// <see cref="DwgDocument.Layers"/> and resolve entity layers, BYLAYER colours and BYLAYER linetypes (default: true; requires ReadObjects).</summary>
    public bool ReadLayers { get; set; } = true;

    /// <summary>
    /// Throw <see cref="DwgException"/> when opening the document records any diagnostic warning
    /// (default: false; diagnostics are collected in <see cref="DwgDocument.Diagnostics"/>).
    /// </summary>
    public bool Strict { get; set; }

    /// <summary>
    /// Drop the raw input (a buffer, or the reference to the caller's stream or file) once
    /// <see cref="DwgDocument.Open(string, DwgReaderOptions?)"/> finishes parsing (default: false).
    /// Enable for consumers such as scene adapters that do not call <see cref="DwgDocument.ReadSection(string)"/>
    /// after opening.
    /// </summary>
    public bool ReleaseSectionBuffers { get; set; }

    /// <summary>
    /// Positive ceiling on the input file or stream size in bytes (default: 512 MiB). Exceeding it makes
    /// <see cref="DwgDocument.Open(string, DwgReaderOptions?)"/> throw <see cref="DwgException"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned value is zero or negative.</exception>
    public long MaxFileBytes
    {
        get => _maxFileBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxFileBytes = value;
        }
    }

    /// <summary>
    /// Positive ceiling on the decompressed size of any single section in bytes (default: 512 MiB).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned value is zero or negative.</exception>
    public long MaxSectionBytes
    {
        get => _maxSectionBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxSectionBytes = value;
        }
    }

    /// <summary>
    /// Positive ceiling on the total decompressed section bytes across one document (default: 2 GiB).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned value is zero or negative.</exception>
    public long MaxDecompressedBytes
    {
        get => _maxDecompressedBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxDecompressedBytes = value;
        }
    }

    /// <summary>
    /// Positive ceiling on the number of object records and handle-map entries decoded from one drawing (default: 2,097,152).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The assigned value is zero or negative.</exception>
    public int MaxObjectCount
    {
        get => _maxObjectCount;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxObjectCount = value;
        }
    }

    /// <summary>
    /// Receives phase updates from <see cref="DwgDocument.Open(string, DwgReaderOptions?)"/> synchronously on the reading
    /// thread in phase order. Avoid <see cref="Progress{T}"/> when ordered synchronous delivery is required.
    /// </summary>
    public IProgress<DwgReadProgress>? Progress { get; set; }

    /// <summary>Optional destination for diagnostic messages while opening a drawing. Null keeps the library silent.</summary>
    public TextWriter? DiagnosticOutput { get; set; }
}
