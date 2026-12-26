using DwgIO.Internal.Container;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class HandleMapTests
{
    private static byte[] BuildSection(params (ulong HandleDelta, long OffsetDelta)[] pairs)
    {
        var payload = new List<byte>();
        foreach (var (handleDelta, offsetDelta) in pairs)
        {
            payload.AddRange(EncodeVarUInt(handleDelta));
            payload.AddRange(EncodeVarInt(offsetDelta));
        }

        return [.. Block([.. payload]), .. Block()];
    }

    /// <summary>One block as AutoCAD stores it: the big-endian size of the size field and the payload, the
    /// payload, then the CRC of both. Without a payload this is the empty block that ends the map.</summary>
    internal static byte[] Block(params byte[] payload)
    {
        int size = payload.Length + 2;
        byte[] block = [(byte)(size >> 8), (byte)size, .. payload];
        ushort crc = DwgCrc.Crc16(0xC0C1, block);
        return [.. block, (byte)(crc >> 8), (byte)crc];
    }

    private static (DwgHandleMap Map, List<string> Diagnostics) Read(byte[] data)
    {
        var diagnostics = new List<string>();
        var map = DwgHandleMap.Parse(data, diagnostics.Add);
        return (map, diagnostics);
    }

    /// <summary>One block of the map, without the empty block that ends it; without pairs, that empty block.</summary>
    internal static byte[] CheckedBlock(params (ulong HandleDelta, long OffsetDelta)[] pairs) => BuildSection(pairs)[..^4];

    private static List<byte> EncodeVarUInt(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value > 0 ? (byte)(b | 0x80) : b);
        }
        while (value > 0);
        return bytes;
    }

    private static List<byte> EncodeVarInt(long value)
    {
        bool negative = value < 0;
        ulong magnitude = (ulong)Math.Abs(value);
        var bytes = new List<byte>();
        while (magnitude > 0x3F)
        {
            bytes.Add((byte)(0x80 | (magnitude & 0x7F)));
            magnitude >>= 7;
        }

        byte last = (byte)magnitude;
        if (negative)
        {
            last |= 0x40;
        }

        bytes.Add(last);
        return bytes;
    }

    [Fact]
    public void Parse_SingleBlock_AbsoluteFirstPair()
    {
        var data = BuildSection((5, 32), (1, 5), (2, 16));

        var map = DwgHandleMap.Parse(data);

        Assert.Equal(3, map.Count);
        Assert.Equal(5UL, map.Entries[0].Handle);
        Assert.Equal(32UL, map.Entries[0].Offset);
        Assert.Equal(6UL, map.Entries[1].Handle);
        Assert.Equal(37UL, map.Entries[1].Offset);
        Assert.Equal(8UL, map.Entries[2].Handle);
        Assert.Equal(53UL, map.Entries[2].Offset);
        Assert.NotNull(map.Find(6));
        Assert.Null(map.Find(999));
    }

    [Fact]
    public void Parse_NegativeOffsetDelta()
    {
        var map = DwgHandleMap.Parse(BuildSection((10, 100), (1, -30)));

        Assert.Equal(11UL, map.Entries[1].Handle);
        Assert.Equal(70UL, map.Entries[1].Offset);
    }

    [Fact]
    public void Parse_EmptyTerminator_Stops()
    {
        // The empty block, then bytes that must be ignored.
        var (map, diagnostics) = Read([.. Block(), 0x00, 0x00, 0xFF, 0xFF, 0xFF]);

        Assert.Empty(map.Entries);
        Assert.Empty(diagnostics);
        Assert.False(map.IsComplete); // a drawing without a single object is not a sound map
    }

    public static TheoryData<string, byte[]> Leftovers => new()
    {
        { "a truncated block", [0x07, 0xF0, 0x01, 0x04] },
        { "a block with handles of the map", Block(5, 9, 1, 2) },
        { "a block with other handles", Block(40, 9) },
        { "negative offsets", Block(1, 0x44, 1, 0x02) },
        { "an unreadable pair", Block(1, 4, 0x81) },
        { "zeros", [0x00, 0x00, 0x00, 0x00] },
        { "one byte", [0x7F] },
    };

    [Theory]
    [MemberData(nameof(Leftovers))]
    public void Parse_BytesAfterTheEndBlock_AreNotPartOfTheMap(string kind, byte[] leftover)
    {
        var (map, diagnostics) = Read([.. BuildSection((5, 32), (1, 5)), .. leftover]);

        Assert.True(diagnostics.Count == 0, $"{kind}: {string.Join("; ", diagnostics)}");
        Assert.Equal([new DwgHandleMapEntry(5, 32), new DwgHandleMapEntry(6, 37)], map.Entries);
        Assert.Equal(32UL, map.Find(5)!.Offset);
        Assert.True(map.IsComplete);
    }

    [Fact]
    public void Parse_SizeZero_EndsTheMapSilently_ButItIsNotComplete()
    {
        var (map, diagnostics) = Read([.. Block(5, 32), 0x00, 0x00, .. Block(1, 4)]);

        Assert.Equal(1, map.Count);
        Assert.Empty(diagnostics);
        Assert.False(map.IsComplete);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // half a size field
    public void Parse_WithoutEndBlock_IsReported(int trailingBytes)
    {
        var (map, diagnostics) = Read([.. Block(5, 32), .. new byte[trailingBytes]]);

        Assert.Equal(1, map.Count);
        Assert.Contains("without an empty end block", Assert.Single(diagnostics), StringComparison.Ordinal);
        Assert.False(map.IsComplete);
    }

    [Fact]
    public void Parse_CutEndBlock_IsReported()
    {
        var (map, diagnostics) = Read([.. Block(5, 32), .. Block()[..3]]);

        Assert.Equal(1, map.Count);
        Assert.Contains("truncated", Assert.Single(diagnostics), StringComparison.Ordinal);
        Assert.False(map.IsComplete);
    }

    [Fact]
    public void Parse_ZeroFilledPartOfABlock_FailsTheChecksumAndKeepsTheEntries()
    {
        byte[] damaged = Block(5, 32, 1, 5, 2, 16);
        Array.Clear(damaged, 4, 2); // the second pair; the block chain stays intact

        var (map, diagnostics) = Read([.. damaged, .. Block(9, 64), .. Block()]);

        Assert.Equal("handle map: block at 0 fails its checksum", Assert.Single(diagnostics));
        Assert.Equal([5UL, 5UL, 7UL, 9UL], map.Entries.Select(e => e.Handle));
        Assert.False(map.IsComplete);
    }

    [Fact]
    public void Parse_EndBlockWithAWrongChecksum_EndsTheMapAndIsReported()
    {
        byte[] end = Block();
        end[^1] ^= 1;

        var (map, diagnostics) = Read([.. Block(5, 32), .. end, .. Block(1, 4)]);

        Assert.Equal(1, map.Count);
        Assert.Equal("handle map: block at 6 fails its checksum", Assert.Single(diagnostics));
        Assert.False(map.IsComplete);
    }

    [Fact]
    public void Parse_UnreadablePair_IsNotComplete()
    {
        var (map, diagnostics) = Read([.. Block(5, 32, 0x81), .. Block()]);

        Assert.Equal(1, map.Count);
        Assert.Contains("unreadable delta pair", Assert.Single(diagnostics), StringComparison.Ordinal);
        Assert.False(map.IsComplete);
    }
}
