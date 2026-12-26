using DwgIO.Internal.Container;
using Xunit;

namespace DwgIO.Tests;

/// <summary>Pages are read on demand: memory use, the stream contract and file handles (#37).</summary>
public sealed class OnDemandReadingTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("dwg-on-demand-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static string Fixture => TestFiles.PublicDrawing("primitives-ac1032.dwg");

    private string CopyOfFixture()
    {
        string path = Path.Combine(_folder.FullName, "drawing.dwg");
        File.WriteAllBytes(path, File.ReadAllBytes(Fixture));
        return path;
    }

    [Fact]
    public void Open_LargeDrawingWithoutObjects_StaysFarBelowTheFileSize()
    {
        const long MiB = 1024 * 1024;
        const long Limit = 4 * MiB;
        string path = Path.Combine(_folder.FullName, "large.dwg");
        LargeDrawing.Write(path, File.ReadAllBytes(Fixture), objectPages: 2300);
        long fileSize = new FileInfo(path).Length;
        Assert.True(fileSize > 64 * MiB);
        var options = new DwgReaderOptions { ReadObjects = false };
        var expected = DwgDocument.Open(Fixture, options);

        // Bytes allocated by the thread are an upper bound of its peak managed memory, and unlike the working
        // set they do not depend on the garbage collector or on other tests.
        Check(Allocated(() => DwgDocument.Open(path, options)));
        using (var stream = new CountingStream(path))
        {
            Check(Allocated(() => DwgDocument.Open(stream, path, options)));
            Assert.True(stream.BytesRead < MiB, $"{stream.BytesRead} bytes were read.");
        }

        // The same measurement must notice an input that has to be buffered.
        using var sequential = new SequentialStream(path);
        var buffered = Allocated(() => DwgDocument.Open(sequential, path, options));
        Assert.True(buffered.Bytes > fileSize, $"Buffering {fileSize} bytes allocated only {buffered.Bytes}.");

        void Check((DwgDocument Document, long Bytes) opened)
        {
            Assert.True(opened.Bytes < Limit, $"Opening {fileSize} bytes allocated {opened.Bytes}, limit {Limit}.");
            Assert.Equal(fileSize, opened.Document.FileSize);
            Assert.Equal(expected.Diagnostics, opened.Document.Diagnostics);
            Assert.NotEmpty(opened.Document.Classes);
            Assert.Equal(expected.Classes.Select(c => c.DxfName), opened.Document.Classes.Select(c => c.DxfName));
            Assert.Equal(expected.HeaderVariables!.Variables, opened.Document.HeaderVariables!.Variables);
            Assert.Equal(expected.ReadSection("AcDb:Header"), opened.Document.ReadSection("AcDb:Header"));
        }
    }

    private static (DwgDocument Document, long Bytes) Allocated(Func<DwgDocument> open)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var document = open();
        return (document, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Open_SeekableStream_ReadsFromItsPositionAndLeavesItOpenAtTheEnd()
    {
        byte[] drawing = File.ReadAllBytes(Fixture);
        using var stream = new MemoryStream([.. new byte[17], .. drawing]) { Position = 17 };
        var expected = DwgDocument.Open(Fixture);

        var document = DwgDocument.Open(stream, Fixture);

        Assert.True(stream.CanRead);
        Assert.Equal(stream.Length, stream.Position);
        Assert.Equal(drawing.Length, document.FileSize);
        Assert.Equal(expected.ToJson(), document.ToJson());
        stream.Position = 3; // a later read must not depend on where the caller left the stream
        Assert.Equal(expected.ReadSection("AcDb:Header"), document.ReadSection("AcDb:Header"));
    }

    [Fact]
    public void ReadSection_AfterTheStreamIsClosed_ThrowsAndKeepsDecodedData()
    {
        DwgDocument document;
        using (var stream = File.OpenRead(Fixture))
        {
            document = DwgDocument.Open(stream, Fixture);
        }

        var error = Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Header"));

        Assert.Contains("closed", error.Message, StringComparison.Ordinal);
        Assert.Equal(DwgDocument.Open(Fixture).ToJson(), document.ToJson());
    }

    [Fact]
    public async Task BufferedInputs_AllowLaterReadsAfterTheStreamIsClosed()
    {
        byte[] expected = DwgDocument.Open(Fixture).ReadSection("AcDb:Header");
        DwgDocument sequential, asynchronous;
        using (var stream = new SequentialStream(Fixture))
        {
            sequential = DwgDocument.Open(stream);
        }

        using (var stream = File.OpenRead(Fixture))
        {
            asynchronous = await DwgDocument.OpenAsync(stream);
        }

        Assert.Equal(expected, sequential.ReadSection("AcDb:Header"));
        Assert.Equal(expected, asynchronous.ReadSection("AcDb:Header"));
    }

    [Fact]
    public void ReleaseSectionBuffers_StopsUsingTheStreamWithoutClosingIt()
    {
        using var stream = File.OpenRead(Fixture);
        var document = DwgDocument.Open(stream);

        document.ReleaseSectionBuffers();

        Assert.Contains("released", Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Header")).Message,
            StringComparison.Ordinal);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Open_StreamFailure_IsNotReportedAsDamagedData()
    {
        using var measured = new CountingStream(Fixture);
        DwgDocument.Open(measured);

        // Fail at every read in turn: no failure may turn into a diagnostic and a partial document.
        for (int reads = 0; reads < measured.Reads; reads++)
        {
            using var stream = new CountingStream(Fixture) { FailAfterReads = reads };
            Assert.Equal("device failure", Assert.Throws<IOException>(() => DwgDocument.Open(stream)).Message);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("version")]
    [InlineData("header")]
    [InlineData("truncated")]
    [InlineData("strict")]
    public void Open_Path_NeverKeepsTheFileOpen(string? damage)
    {
        string path = CopyOfFixture();
        byte[] bytes = File.ReadAllBytes(path);
        var options = new DwgReaderOptions();
        switch (damage)
        {
            case "version": "AC1021"u8.CopyTo(bytes); break;
            case "header": bytes[0x80] ^= 0xFF; break;
            case "truncated": Array.Resize(ref bytes, bytes.Length / 2); break;
            case "strict":
                bytes[0x13] = 0xFF; // an unknown codepage is a diagnostic
                options.Strict = true;
                break;
        }

        File.WriteAllBytes(path, bytes);
        if (damage is null)
        {
            var document = DwgDocument.Open(path, options);
            AssertNotOpen(path);
            document.ReadSection("AcDb:Header");
            AssertNotOpen(path);
            Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Absent"));
        }
        else
        {
            Assert.ThrowsAny<DwgException>(() => DwgDocument.Open(path, options));
        }

        AssertNotOpen(path);
    }

    [Fact]
    public void ReadSection_DamagedPage_ClosesTheFile()
    {
        string path = CopyOfFixture();
        byte[] bytes = File.ReadAllBytes(path);
        var container = R2004Container.Parse(new MemoryByteSource(bytes));
        var page = container.PageMap.Find((int)container.SectionMap.FindByName("AcDb:Header")!.Pages[0].PageNumber)!;
        bytes[(int)page.FileOffset] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        var document = DwgDocument.Open(path, new DwgReaderOptions { ReadHeader = false });

        Assert.Contains("page type", Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Header")).Message,
            StringComparison.Ordinal);

        AssertNotOpen(path);
    }

    [Fact]
    public void ReadSection_SeekableStreamShortenedAfterOpen_ThrowsInsteadOfReturningAPartialPage()
    {
        byte[] bytes = File.ReadAllBytes(Fixture);
        using var stream = new MemoryStream(bytes, writable: true);
        var document = DwgDocument.Open(stream);
        var container = R2004Container.Parse(new MemoryByteSource(bytes));
        var page = container.PageMap.Find((int)container.SectionMap.FindByName("AcDb:Header")!.Pages[0].PageNumber)!;

        // Cut the page header so the page lies past the new end although the cached length still covers it.
        stream.SetLength((long)page.FileOffset + 0x10);

        var error = Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Header"));
        Assert.Contains("input ended", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadSection_FileChangedOrRemoved_ThrowsInsteadOfReadingOtherBytes()
    {
        string path = CopyOfFixture();
        DateTime openedAt = File.GetLastWriteTimeUtc(path);
        var document = DwgDocument.Open(path);

        // Same length, so only the write time tells the files apart.
        File.SetLastWriteTimeUtc(path, openedAt.AddMinutes(1));
        Assert.Contains("changed", Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Header")).Message,
            StringComparison.Ordinal);
        AssertNotOpen(path);

        // Same write time, so only the length tells the files apart.
        File.SetLastWriteTimeUtc(path, openedAt);
        document = DwgDocument.Open(path);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            file.SetLength(file.Length + 1);
        }

        File.SetLastWriteTimeUtc(path, openedAt);
        Assert.Contains("changed", Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Header")).Message,
            StringComparison.Ordinal);
        AssertNotOpen(path);

        document = DwgDocument.Open(path);
        File.Delete(path);
        Assert.IsType<FileNotFoundException>(
            Assert.Throws<DwgException>(() => document.ReadSection("AcDb:Header")).InnerException);
    }

    private static void AssertNotOpen(string path)
    {
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void Open_R2000MetadataOnly_ReadsNoMoreForASparseGap()
    {
        byte[] Build(bool gap)
        {
            var builder = new FlatDrawingBuilder("AC1015", 3);
            builder.AddSection(0, new byte[4]);
            builder.AddSection(1, new byte[4]);
            if (gap)
            {
                builder.AddBytes(new byte[8 * 1024 * 1024]);
            }

            builder.AddRecord(0x30, 0x13);
            builder.AddMap();
            return builder.Build();
        }

        string plainPath = Path.Combine(_folder.FullName, "flat.dwg");
        string gapPath = Path.Combine(_folder.FullName, "flat-gap.dwg");
        File.WriteAllBytes(plainPath, Build(gap: false));
        File.WriteAllBytes(gapPath, Build(gap: true));
        var options = new DwgReaderOptions { ReadObjects = false };

        using var plain = new CountingStream(plainPath);
        var plainDoc = DwgDocument.Open(plain, plainPath, options);
        using var gapStream = new CountingStream(gapPath);
        var gapDoc = DwgDocument.Open(gapStream, gapPath, options);

        Assert.Equal(plainDoc.Sections.Select(s => s.Name), gapDoc.Sections.Select(s => s.Name));
        Assert.Equal(plainDoc.Diagnostics, gapDoc.Diagnostics);
        Assert.True(gapStream.BytesRead < 64 * 1024, $"{gapStream.BytesRead} bytes were read.");
        Assert.True(gapStream.BytesRead - plain.BytesRead < 1024,
            $"The gap added {gapStream.BytesRead - plain.BytesRead} bytes to the metadata-only open.");
    }

    [Fact]
    public void Open_R2000MetadataOnly_DoesNotReadEveryRecord()
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        int start = builder.Position;
        for (ulong handle = 0x30; handle < 0x30 + 1000; handle++)
        {
            builder.AddRecord(handle, 0x13);
        }

        int end = builder.Position;
        builder.Map.Reverse(); // the last map entry is not the last record
        builder.AddMap();
        string path = Path.Combine(_folder.FullName, "flat-many.dwg");
        File.WriteAllBytes(path, builder.Build());

        using var stream = new CountingStream(path);
        var document = DwgDocument.Open(stream, path, new DwgReaderOptions { ReadObjects = false });

        Assert.Equal(end - start, document.Sections.Single(s => s.Name == "AcDb:AcDbObjects").Size);
        Assert.True(stream.Reads < 50, $"{stream.Reads} reads.");
    }

    private sealed class CountingStream(string path) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        public int? FailAfterReads { get; init; }

        public int Reads { get; private set; }

        public long BytesRead { get; private set; }

        // In a derived class the span overload of FileStream calls this one.
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Reads == FailAfterReads)
            {
                throw new IOException("device failure");
            }

            Reads++;
            int read = base.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }
    }

    internal sealed class SequentialStream(string path) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    }
}
