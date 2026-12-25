namespace DwgIO.Internal.Container;

/// <summary>
/// A parsed DWG container with a catalog of named sections, independent of how a release stores its
/// pages.
/// </summary>
internal interface ISectionContainer
{
    /// <summary>Named sections and their page lists.</summary>
    SectionMap SectionMap { get; }

    /// <summary>Number of rows in the page map, gaps included; null when the release has no page map.</summary>
    int? PageCount { get; }

    /// <summary>
    /// Assembles the decompressed bytes of one section. When <paramref name="verifyChecksums"/> is set, a
    /// page checksum mismatch throws. When <paramref name="pageLayout"/> is passed, it receives the section
    /// and file placement of each page.
    /// </summary>
    byte[] ReadSection(
        ByteSource source,
        SectionEntry entry,
        bool verifyChecksums = false,
        Action<string>? reportDiagnostic = null,
        List<SectionPageLayout>? pageLayout = null);
}
