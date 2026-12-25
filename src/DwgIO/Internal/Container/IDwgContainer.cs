namespace DwgIO.Internal.Container;

/// <summary>A parsed DWG container: the section catalog and access to each section's plain bytes.</summary>
internal interface IDwgContainer
{
    /// <summary>The sections of the file under their <c>AcDb:</c> names.</summary>
    SectionMap SectionMap { get; }

    /// <summary>Returns the plain bytes of one section; see the implementations for the checks made.</summary>
    byte[] ReadSection(
        ByteSource source,
        SectionEntry entry,
        bool verifyChecksums = false,
        Action<string>? reportDiagnostic = null,
        List<SectionPageLayout>? pageLayout = null);
}
