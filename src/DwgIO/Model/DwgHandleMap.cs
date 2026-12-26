using DwgIO.Internal.Container;

namespace DwgIO.Model;

/// <summary>One row of the handle map: absolute handle → offset into AcDb:AcDbObjects.</summary>
/// <param name="Handle">Absolute object handle.</param>
/// <param name="Offset">Byte offset of the object record in the decompressed object stream.</param>
public sealed record DwgHandleMapEntry(ulong Handle, ulong Offset);

/// <summary>
/// The handle→offset index from the <c>AcDb:Handles</c> section: a sequence of blocks,
/// each a big-endian u16 size, pairs of variable-length deltas and a 2-byte CRC,
/// ended by an empty block (size 2: only the CRC). What the section holds after that
/// block is not part of the map. Both running totals reset per block, so a block's
/// first pair is absolute.
/// </summary>
public sealed class DwgHandleMap
{
    internal const int DefaultMaxEntries = 1 << 22;

    private const ushort BlockCrcSeed = 0xC0C1;

    private Dictionary<ulong, DwgHandleMapEntry>? _byHandle;

    /// <summary>Map rows in file order.</summary>
    public required IReadOnlyList<DwgHandleMapEntry> Entries { get; init; }

    /// <summary>Number of rows in the map.</summary>
    public int Count => Entries.Count;

    /// <summary>True when nothing of the map is known to be lost: it has rows, its empty end block was
    /// read, every block passed its checksum and no row was skipped or dropped.</summary>
    internal bool IsComplete { get; init; }

    /// <summary>Looks up the AcDbObjects offset of an object handle.</summary>
    public DwgHandleMapEntry? Find(ulong handle)
    {
        _byHandle ??= Entries.ToDictionary(e => e.Handle, e => e);
        return _byHandle.TryGetValue(handle, out var entry) ? entry : null;
    }

    /// <summary>Parses the decompressed <c>AcDb:Handles</c> section. Where the parse stops early, or an entry
    /// is dropped, a message goes to <paramref name="diagnostic"/> instead of vanishing.</summary>
    internal static DwgHandleMap Parse(byte[] data, Action<string>? diagnostic = null, int maxEntries = DefaultMaxEntries)
    {
        var entries = new List<DwgHandleMapEntry>();
        int pos = 0;
        int dropped = 0;
        bool ended = false;     // an end of the map was found, or why it stops is already reported
        bool damaged = false;   // a checksum failed or a pair was unreadable
        bool complete = false;
        while (pos + 2 <= data.Length)
        {
            int blockSize = (data[pos] << 8) | data[pos + 1];
            pos += 2;
            if (blockSize == 0)
            {
                ended = true; // a zero-filled gap looks like this too, so the map does not count as complete
                break;
            }

            if (blockSize < 2 || pos + blockSize > data.Length)
            {
                // Keep the rows read so far and report the loss instead of failing the open.
                Report(diagnostic, $"handle map: block at {pos - 2} is truncated ({blockSize} declared, {data.Length - pos} present); the map ends here");
                ended = true;
                break;
            }

            // Payload without the trailing 2-byte CRC; the CRC also covers the size field.
            int payloadEnd = pos + blockSize - 2;
            if (DwgCrc.Crc16(BlockCrcSeed, data.AsSpan(pos - 2, blockSize)) != ((data[payloadEnd] << 8) | data[payloadEnd + 1]))
            {
                damaged = true;
                Report(diagnostic, $"handle map: block at {pos - 2} fails its checksum");
            }

            if (blockSize == 2)
            {
                // The empty block ends the map. Bytes left by an earlier, longer map can follow it.
                ended = true;
                complete = !damaged && dropped == 0 && entries.Count > 0;
                break;
            }

            // Deltas accumulate from zero per block.
            ulong lastHandle = 0;
            long lastOffset = 0;
            var reader = new BitReaderMsb(data[pos..payloadEnd]);
            while (reader.RemainingBits >= 8)
            {
                ulong handleDelta;
                long offsetDelta;
                try
                {
                    handleDelta = reader.ReadVarUInt();
                    offsetDelta = reader.ReadVarInt();
                }
                catch (DwgException ex)
                {
                    damaged = true;
                    Report(diagnostic, $"handle map: block at {pos - 2}: unreadable delta pair after {entries.Count} entries ({ex.Message}); the rest of the block is skipped");
                    break;
                }

                damaged |= handleDelta == 0 || handleDelta > ulong.MaxValue - lastHandle; // a repeated handle or a wrap
                lastHandle += handleDelta;
                lastOffset += offsetDelta;
                if (lastOffset < 0)
                {
                    dropped++;
                    Report(diagnostic, $"handle map: entry {lastHandle} has the negative offset {lastOffset} and is dropped");
                    continue;
                }

                if (entries.Count >= maxEntries)
                {
                    throw new DwgException("Handle map exceeds the entry cap; file is malformed.");
                }

                entries.Add(new DwgHandleMapEntry(lastHandle, (ulong)lastOffset));
            }

            pos += blockSize;
        }

        if (!ended)
        {
            Report(diagnostic, "handle map: the section ends without an empty end block");
        }

        if (dropped > 0)
        {
            Report(diagnostic, $"handle map: {dropped} of {dropped + entries.Count} entries were dropped");
        }

        return new DwgHandleMap { Entries = entries, IsComplete = complete };
    }

    private static void Report(Action<string>? diagnostic, string message) => diagnostic?.Invoke(message);
}
