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
        "AC1021"u8.CopyTo(bytes);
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
        "AC1021"u8.CopyTo(bytes);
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

    private sealed class LengthHintStream(byte[] bytes, int lengthOffset) : MemoryStream(bytes)
    {
        public override long Length => base.Length + lengthOffset;
    }

    private static string Core(string message) => message[(message.IndexOf(": ", StringComparison.Ordinal) + 2)..];

    [SkippableFact]
    public void Open_Stream_MatchesPath_OnEveryAvailableDrawing() => DwgFixtureTests.CheckAll(path =>
    {
        var fromPath = DwgDocument.Open(path);
        using var stream = File.OpenRead(path);
        var fromStream = DwgDocument.Open(stream, path);
        using var fileJson = new MemoryStream();
        using var streamJson = new MemoryStream();
        Json.DwgJsonExporter.Write(fromPath, fileJson, Json.DwgJsonExportOptions.Default);
        Json.DwgJsonExporter.Write(fromStream, streamJson, Json.DwgJsonExportOptions.Default);

        Assert.Equal(fromPath.Diagnostics, fromStream.Diagnostics);
        Assert.True(fileJson.GetBuffer().AsSpan(0, (int)fileJson.Length)
            .SequenceEqual(streamJson.GetBuffer().AsSpan(0, (int)streamJson.Length)));
        return true;
    }, "a readable container");
}
