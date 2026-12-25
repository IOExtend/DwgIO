namespace DwgIO.Internal.Container;

/// <summary>Random access to the bytes of a drawing, so that a page is read only when it is needed.</summary>
internal abstract class ByteSource
{
    /// <summary>Size of the drawing in bytes.</summary>
    public abstract long Length { get; }

    /// <summary>Fills <paramref name="destination"/> with the bytes at <paramref name="offset"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The range is not inside the drawing.</exception>
    /// <exception cref="IOException">The underlying storage could not be read.</exception>
    public void Read(long offset, Span<byte> destination)
    {
        // Offsets come from the file and may be negative or wrap around.
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Length - destination.Length);
        ReadCore(offset, destination);
    }

    /// <summary>Returns <paramref name="count"/> bytes at <paramref name="offset"/>. Callers check the range against
    /// <see cref="Length"/> first, so that a size from a damaged file is not allocated.</summary>
    public byte[] ReadBytes(long offset, int count)
    {
        var bytes = new byte[count];
        Read(offset, bytes);
        return bytes;
    }

    protected abstract void ReadCore(long offset, Span<byte> destination);
}

/// <summary>A drawing that is already in memory.</summary>
internal sealed class MemoryByteSource(byte[] bytes) : ByteSource
{
    public override long Length => bytes.Length;

    protected override void ReadCore(long offset, Span<byte> destination) =>
        bytes.AsSpan((int)offset, destination.Length).CopyTo(destination);
}

/// <summary>A drawing in a seekable stream, from the position the stream had to its end. Does not own the stream.</summary>
internal sealed class StreamByteSource : ByteSource
{
    private readonly object _gate = new();
    private readonly Stream _stream;
    private readonly long _origin;

    private StreamByteSource(Stream stream, long origin, long length)
    {
        _stream = stream;
        _origin = origin;
        Length = length;
    }

    public override long Length { get; }

    /// <summary>
    /// Returns a source for <paramref name="stream"/>, or null with the position unchanged when the stream cannot
    /// seek or does not end where its length says; such a stream has to be read sequentially.
    /// </summary>
    public static StreamByteSource? TryCreate(Stream stream)
    {
        if (!stream.CanSeek)
        {
            return null;
        }

        long origin = stream.Position;
        long length = stream.Length - origin;
        if (length < 0)
        {
            return null;
        }

        // The last byte must exist and nothing may follow it.
        int expected = length > 0 ? 1 : 0;
        stream.Position = origin + length - expected;
        Span<byte> tail = stackalloc byte[2];
        if (stream.ReadAtLeast(tail, tail.Length, throwOnEndOfStream: false) != expected)
        {
            stream.Position = origin;
            return null;
        }

        return new StreamByteSource(stream, origin, length);
    }

    /// <summary>Leaves the stream at the end of the drawing, where a sequential read would have left it.</summary>
    public void MoveToEnd() => _stream.Position = _origin + Length;

    protected override void ReadCore(long offset, Span<byte> destination)
    {
        int read;
        lock (_gate)
        {
            try
            {
                _stream.Position = _origin + offset;
                read = _stream.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false);
            }
            catch (ObjectDisposedException ex)
            {
                // An InvalidOperationException, which would pass for damaged data.
                throw new IOException("The stream was closed.", ex);
            }
        }

        if (read < destination.Length)
        {
            throw new DwgException($"The input ended at byte {offset + read}; it held {Length} bytes when it was opened.");
        }
    }
}

/// <summary>A drawing file that is not kept open; it is opened again for each later section read.</summary>
internal sealed class ReopenableFile
{
    private readonly string _path;
    private readonly long _length;
    private readonly DateTime _lastWriteUtc;

    public ReopenableFile(string path, FileStream stream)
    {
        _path = path;
        _length = stream.Length;
        _lastWriteUtc = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
    }

    /// <summary>Opens the file for reading; the caller disposes the stream.</summary>
    /// <exception cref="IOException">The file is missing, locked or no longer the one that was parsed.</exception>
    public FileStream Open()
    {
        var stream = OpenShared(_path);
        try
        {
            // Offsets parsed from the old contents would return wrong bytes without any error.
            if (stream.Length != _length || File.GetLastWriteTimeUtc(stream.SafeFileHandle) != _lastWriteUtc)
            {
                throw new IOException($"The file '{_path}' changed after the drawing was opened.");
            }

            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
}
