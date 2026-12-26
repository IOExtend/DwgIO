using System.Buffers.Binary;
using Xunit;

namespace DwgIO.Tests;

/// <summary>DwgDocument.Open(Stream): identical results to Open(path) on the same bytes (#37).</summary>
public class OpenStreamTests
{
    private static byte[] CraftedFile()
    {
        // The negative-page-map-offset file of InputHardeningTests: a parseable header that fails cleanly.
        var bytes = new byte[0x100];
        "AC1018"u8.CopyTo(bytes);
        var block = new byte[Internal.Cipher.DwgCipher.HeaderBlockLength];
        "AcFssFcAJMB"u8.CopyTo(block);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x54), 0xFFFF_FFFF_7FFF_FF00);
        Internal.Cipher.DwgCipher.XorHeaderBlock(block);
        block.CopyTo(bytes, 0x80);
        return bytes;
    }

    [Fact]
    public void Open_Stream_SameCleanFailureAsPath()
    {
        var bytes = CraftedFile();
        string path = Path.Combine(Path.GetTempPath(), $"dwgio-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(path, bytes);
        try
        {
            var pathException = Assert.Throws<DwgException>(() => DwgDocument.Open(path));

            using var stream = new MemoryStream(bytes);
            var streamException = Assert.Throws<DwgException>(() => DwgDocument.Open(stream, "crafted.dwg"));

            Assert.Equal(pathException.Message, streamException.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Open_Stream_UnsupportedVersion_SameFailureAsPath()
    {
        var bytes = new byte[0x80];
        "AC1015"u8.CopyTo(bytes);
        string path = Path.Combine(Path.GetTempPath(), $"dwgio-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(path, bytes);
        try
        {
            var pathException = Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(path));

            using var stream = new MemoryStream(bytes);
            var streamException = Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(stream));

            // The message names the source (the path or "stream"); the rest is identical.
            Assert.Equal(Core(pathException.Message), Core(streamException.Message));

        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class NonReadableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanRead => false;
    }

    [Fact]
    public void Open_Stream_NotReadable_Throws()
    {
        using var stream = new NonReadableStream([1, 2, 3]);
        Assert.Throws<ArgumentException>(() => DwgDocument.Open(stream));
    }

    [Fact]
    public void Open_Stream_Empty_ThrowsCleanly()
    {
        using var stream = new MemoryStream([]);
        Assert.Throws<DwgException>(() => DwgDocument.Open(stream));
    }

    [Fact]
    public void Open_Stream_DefaultName_IsStream()
    {
        // A header that parses far enough to name the document: the unsupported-version path reports the name.
        var bytes = new byte[0x80];
        "AC1015"u8.CopyTo(bytes);
        using var stream = new MemoryStream(bytes);

        var ex = Assert.Throws<DwgUnsupportedVersionException>(() => DwgDocument.Open(stream));

        Assert.Contains("stream", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-17)]
    [InlineData(0)]
    [InlineData(17)]
    public async Task Open_UsesActualBytesWhenStreamLengthIsAHint(int lengthOffset)
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        byte[] bytes = File.ReadAllBytes(path);
        var expected = DwgDocument.Open(path);
        using var syncStream = new LengthHintStream(bytes, lengthOffset);
        using var asyncStream = new LengthHintStream(bytes, lengthOffset);

        Check(DwgDocument.Open(syncStream, path));
        Check(await DwgDocument.OpenAsync(asyncStream, path));

        void Check(DwgDocument document)
        {
            Assert.Equal(bytes.Length, document.FileSize);
            Assert.Equal(expected.Diagnostics, document.Diagnostics);
            Assert.Equal(expected.ToJson(), document.ToJson());
            Assert.Equal(expected.ReadSection("AcDb:Header"), document.ReadSection("AcDb:Header"));
        }
    }

    [Fact]
    public void Open_HeaderOnly_DoesNotAllocateAFileSizedBuffer()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        byte[] bytes = File.ReadAllBytes(path);
        var options = new DwgReaderOptions { ReadSectionMap = false };
        var expected = DwgDocument.Open(path, options);
        Array.Resize(ref bytes, 16 * 1024 * 1024);
        using var stream = new MemoryStream(bytes);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var actual = DwgDocument.Open(stream, options: options);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 2 * 1024 * 1024, $"Header-only open allocated {allocated} bytes.");
        Assert.Equal(bytes.Length, actual.FileSize);
        Assert.Equal(bytes.Length, stream.Position);
        Assert.Equal(expected.FileHeader.Codepage, actual.FileHeader.Codepage);
        Assert.Equal(expected.FileHeader.MaintenanceVersion, actual.FileHeader.MaintenanceVersion);
        Assert.Equal(expected.FileHeader.PreviewOffset, actual.FileHeader.PreviewOffset);
        Assert.Empty(actual.Sections);
        Assert.Throws<DwgException>(() => actual.ReadSection("AcDb:Header"));
    }

    [Fact]
    public async Task OpenAsync_HeaderOnly_DrainsPositionedStreamAndChecksActualSize()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        byte[] bytes = File.ReadAllBytes(path);
        byte[] framed = new byte[bytes.Length + 17];
        bytes.CopyTo(framed, 17);
        var options = new DwgReaderOptions { ReadSectionMap = false, MaxFileBytes = bytes.Length };
        using var stream = new LengthHintStream(framed, -7) { Position = 17 };
        var fromStream = await DwgDocument.OpenAsync(stream, path, options);
        var fromPath = await DwgDocument.OpenAsync(path, options);
        Assert.Equal(fromPath.ToJson(), fromStream.ToJson());
        Assert.Equal(bytes.Length, fromStream.FileSize);
        Assert.Equal(framed.Length, stream.Position);

        stream.Position = 17;
        options.MaxFileBytes--;
        await Assert.ThrowsAsync<DwgException>(() => DwgDocument.OpenAsync(stream, path, options));
    }

    private sealed class LengthHintStream(byte[] bytes, int lengthOffset) : MemoryStream(bytes)
    {
        public override long Length => base.Length + lengthOffset;
    }

    private static string Core(string message) => message[(message.IndexOf(": ", StringComparison.Ordinal) + 2)..];

    [Theory]
    [MemberData(nameof(DwgFixtureTests.Releases), MemberType = typeof(DwgFixtureTests))]
    [Trait("Category", "Fixtures")]
    public void Open_Stream_MatchesPath_OnEveryAvailableDrawing(string release) => DwgFixtureTests.CheckAll(release, path =>
    {
        using var stream = File.OpenRead(path);
        CheckSame(DwgDocument.Open(path), DwgDocument.Open(stream, path));

        // A stream that cannot seek is buffered as a whole, so it checks the on-demand reads independently.
        using var sequential = new OnDemandReadingTests.SequentialStream(path);
        CheckSame(DwgDocument.Open(path), DwgDocument.Open(sequential, path));
        return true;
    }, "a readable container");

    private static void CheckSame(DwgDocument expected, DwgDocument actual)
    {
        using var expectedJson = new MemoryStream();
        using var actualJson = new MemoryStream();
        Json.DwgJsonExporter.Write(expected, expectedJson, Json.DwgJsonExportOptions.Default);
        Json.DwgJsonExporter.Write(actual, actualJson, Json.DwgJsonExportOptions.Default);

        Assert.Equal(expected.Diagnostics, actual.Diagnostics);
        Assert.True(expectedJson.GetBuffer().AsSpan(0, (int)expectedJson.Length)
            .SequenceEqual(actualJson.GetBuffer().AsSpan(0, (int)actualJson.Length)));
        foreach (var section in expected.Sections)
        {
            Assert.Equal(Read(expected, section.Name), Read(actual, section.Name));
        }

        static string Read(DwgDocument document, string section)
        {
            try
            {
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(document.ReadSection(section)));
            }
            catch (DwgException ex)
            {
                return ex.Message;
            }
        }
    }
}
