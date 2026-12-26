using DwgIO.Internal.Container;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>Which records the object walk keeps, by handle map entry, CRC and overlap. All streams are synthetic.</summary>
public class ObjectStreamRecordTests
{
    // Listed records.

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // even a valid CRC does not let an unlisted record displace a listed one
    public void LeftoverBytesThatLookLikeARecord_DoNotHideTheListedRecordsTheyCover(bool validCrc)
    {
        byte[] first = Record(1);
        byte[] second = Record(2);
        byte[] leftover = Enclosing(0x99, first, second);
        var stream = new TestStream();
        int start = stream.Add(validCrc ? leftover : Damaged(leftover));
        int secondAt = stream.Length - 2 - second.Length;
        int firstAt = secondAt - first.Length;
        int last = stream.Add(Record(3));

        var (objects, diagnostics) = Walk(stream, (1, firstAt), (2, secondAt), (3, last));

        Assert.Equal([(1UL, firstAt), (2UL, secondAt), (3UL, last)], Places(objects));
        Assert.Equal(2, diagnostics.Count); // the bytes before the covered records and the two after them
        Assert.StartsWith($"object stream: gap at {start}: ", diagnostics[0], StringComparison.Ordinal);
        Assert.Contains($"runs into a record of the handle map; skipped {firstAt - start} bytes", diagnostics[0], StringComparison.Ordinal);
        Assert.StartsWith($"object stream: gap at {last - 2}: ", diagnostics[1], StringComparison.Ordinal);
    }

    [Fact]
    public void UnlistedRecordWithAWrongCrc_BeforeAListedOne_IsDroppedAndReported()
    {
        var stream = new TestStream();
        int damaged = stream.Add(Damaged(Record(0x99)));
        int listed = stream.Add(Record(1));

        var (objects, diagnostics) = Walk(stream, (1, listed));

        Assert.Equal([(1UL, listed)], Places(objects));
        Assert.Equal(
            $"object stream: gap at {damaged}: record with a wrong CRC; skipped {listed - damaged} bytes to the next record and resumed",
            Assert.Single(diagnostics));
    }

    [Fact]
    public void ListedRecordBehindUnreadableBytes_IsReadAtItsMappedOffset()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int gap = stream.Add([0xFF, 0x7F, 0x01, 0x02, 0x03]); // a size far past the stream end
        int second = stream.Add(Record(2));

        var (objects, diagnostics) = Walk(stream, (1, first), (2, second));

        Assert.Equal([(1UL, first), (2UL, second)], Places(objects));
        Assert.StartsWith($"object stream: gap at {gap}: record of 32767 bytes runs past the stream end; skipped 5 bytes",
            Assert.Single(diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void ListedRecordWithAWrongCrc_IsKeptAndReported()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int damaged = stream.Add(Damaged(Record(0xAB)));
        int last = stream.Add(Damaged(Record(3)));

        var (objects, diagnostics) = Walk(stream, (1, first), (0xAB, damaged), (3, last));

        Assert.Equal([(1UL, first), (0xABUL, damaged), (3UL, last)], Places(objects));
        Assert.Equal($"object stream: 2 records have a wrong CRC and are kept; first: handle AB at {damaged}", Assert.Single(diagnostics));
    }

    [Fact]
    public void SoundUnlistedRecordOverADamagedMapMatch_KeepsItsPlace()
    {
        byte[] inner = Damaged(Record(8));
        byte[] sound = Enclosing(7, inner);
        var stream = new TestStream();
        int soundAt = stream.Add(sound);
        int innerAt = stream.Length - 2 - inner.Length;
        int last = stream.Add(Record(9));

        var (objects, diagnostics) = Walk(stream, (8, innerAt), (9, last));

        Assert.Equal([(7UL, soundAt), (9UL, last)], Places(objects));
        Assert.Empty(diagnostics);
        Assert.Equal(1, DwgDocument.CountUnreachedObjects(objects, Map((8, innerAt), (9, last))));
    }

    [Theory]
    [InlineData(3, false, true, false)]
    [InlineData(3, true, true, false)] // the freed slot also goes to a record before the replacement
    [InlineData(3, true, true, true)] // one freed slot: keep the earlier of the two candidates
    [InlineData(2, false, false, false)]
    [InlineData(2, true, false, false)] // one freed slot is not enough when the listed records already exceed the cap
    [InlineData(int.MaxValue, false, true, false)]
    public void RecordOverTwoDamagedMapMatches_ReplacesBoth(int maxRecords, bool unlistedFirst, bool keepsUnlisted, bool extraUnlisted)
    {
        byte[] first = Damaged(Record(8));
        byte[] second = Damaged(Record(10));
        var stream = new TestStream();
        byte[] candidate = Record(6);
        int unlisted = unlistedFirst ? stream.Add(candidate) : -1;
        if (extraUnlisted)
        {
            stream.Add(Record(5));
        }

        int sound = stream.Add(Enclosing(7, first, second));
        int secondAt = stream.Length - 2 - second.Length;
        int firstAt = secondAt - first.Length;
        if (!unlistedFirst)
        {
            unlisted = stream.Add(candidate);
        }

        int last = stream.Add(Record(9));
        var diagnostics = new List<string>();

        var objects = ObjectStreamWalker.Walk(stream.ToArray(), r2010Plus: true,
            Map((8, firstAt), (10, secondAt), (9, last)).Entries, diagnostics.Add, maxRecords);

        (ulong, int)[] expected = !keepsUnlisted ? [(7, sound), (9, last)]
            : unlistedFirst ? [(6, unlisted), (7, sound), (9, last)] : [(7, sound), (6, unlisted), (9, last)];
        Assert.Equal(expected, Places(objects));
        Assert.Equal(keepsUnlisted && !extraUnlisted ? [] : [$"object stream: stopped after reaching MaxObjectCount ({maxRecords})"], diagnostics);
    }

    [Fact]
    public void SoundRecordOverADamagedMapMatch_ReplacesItAfterTheLimitWasReached()
    {
        byte[] inner = Damaged(Record(8));
        var stream = new TestStream();
        int first = stream.Add(Record(5));
        stream.Add(Record(6));
        int sound = stream.Add(Enclosing(7, inner));
        int innerAt = stream.Length - 2 - inner.Length;
        int last = stream.Add(Record(9));
        var diagnostics = new List<string>();

        var objects = ObjectStreamWalker.Walk(
            stream.ToArray(), r2010Plus: true, Map((8, innerAt), (9, last)).Entries, diagnostics.Add, maxRecords: 3);

        Assert.Equal([(5UL, first), (7UL, sound), (9UL, last)], Places(objects));
        Assert.Equal("object stream: stopped after reaching MaxObjectCount (3)", Assert.Single(diagnostics));
    }

    [Fact]
    public void RecordWithHandleZero_DoesNotReplaceADamagedMapMatch()
    {
        byte[] inner = Damaged(Record(8));
        var stream = new TestStream();
        int outer = stream.Add(Enclosing(0, inner));
        int innerAt = stream.Length - 2 - inner.Length;
        int last = stream.Add(Record(9));

        var (objects, diagnostics) = Walk(stream, (8, innerAt), (9, last));

        Assert.Equal([(8UL, innerAt), (9UL, last)], Places(objects));
        Assert.StartsWith($"object stream: gap at {outer}: ", diagnostics[0], StringComparison.Ordinal);
    }

    [Fact]
    public void RecordThatRunsIntoASoundListedRecord_DoesNotReplaceADamagedOne()
    {
        byte[] damaged = Damaged(Record(8));
        byte[] sound = Record(2);
        var stream = new TestStream();
        stream.Add(Enclosing(7, damaged, sound));
        int soundAt = stream.Length - 2 - sound.Length;
        int damagedAt = soundAt - damaged.Length;

        var (objects, _) = Walk(stream, (8, damagedAt), (2, soundAt));

        Assert.Equal([(8UL, damagedAt), (2UL, soundAt)], Places(objects));
    }

    [Fact]
    public void GapBeforeAReplacingRecord_EndsWhereThatRecordStarts()
    {
        byte[] inner = Damaged(Record(8));
        var stream = new TestStream();
        int damaged = stream.Add(Damaged(Record(0x98)));
        int sound = stream.Add(Enclosing(7, inner));
        int innerAt = stream.Length - 2 - inner.Length;
        int last = stream.Add(Record(9));

        var (objects, diagnostics) = Walk(stream, (8, innerAt), (9, last));

        Assert.Equal([(7UL, sound), (9UL, last)], Places(objects));
        Assert.Equal(
            $"object stream: gap at {damaged}: record with a wrong CRC; skipped {sound - damaged} bytes to the next record and resumed",
            Assert.Single(diagnostics));
    }

    [Fact]
    public void DamagedListedRecord_GivesWayToASoundOneItRunsOver()
    {
        byte[] inner = Record(2);
        var stream = new TestStream();
        int damaged = stream.Add(Damaged(Enclosing(1, inner)));
        int sound = stream.Length - 2 - inner.Length;

        var (objects, diagnostics) = Walk(stream, (1, damaged), (2, sound));

        Assert.Equal([(2UL, sound)], Places(objects));
        Assert.StartsWith($"object stream: gap at {damaged}: ", Assert.Single(diagnostics), StringComparison.Ordinal);
        Assert.Equal(1, DwgDocument.CountUnreachedObjects(objects, Map((1, damaged), (2, sound))));
    }

    [Fact]
    public void DamagedListedRecord_GivesWayToASoundOneAroundIt()
    {
        byte[] inner = Record(2);
        byte[] damaged = Damaged(Record(3));
        var stream = new TestStream();
        int outer = stream.Add(Enclosing(1, inner, damaged));
        int damagedAt = stream.Length - 2 - damaged.Length;
        int innerAt = damagedAt - inner.Length;

        // The sound record in between ends before the damaged one, the outer one does not.
        var (objects, diagnostics) = Walk(stream, (1, outer), (2, innerAt), (3, damagedAt));

        Assert.Equal([(1UL, outer), (2UL, innerAt)], Places(objects));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void TwoDamagedListedRecords_TheOneThatRunsOverTheOtherIsDropped()
    {
        byte[] inner = Damaged(Record(2));
        var stream = new TestStream();
        int outer = stream.Add(Damaged(Enclosing(1, inner)));
        int innerAt = stream.Length - 2 - inner.Length;

        var (objects, diagnostics) = Walk(stream, (1, outer), (2, innerAt));

        Assert.Equal([(2UL, innerAt)], Places(objects));
        Assert.Contains(diagnostics, d => d.Contains($"first: handle 2 at {innerAt}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleListedTwice_OnlyTheSoundCopyIsKept(bool soundFirst)
    {
        byte[] sound = Record(1);
        var stream = new TestStream();
        int first = stream.Add(soundFirst ? sound : Damaged(sound));
        int second = stream.Add(soundFirst ? Damaged(sound) : sound);

        var (objects, _) = Walk(stream, (1, first), (1, second));

        Assert.Equal([(1UL, soundFirst ? first : second)], Places(objects));
    }

    [Fact]
    public void HandleListedTwice_BothSoundCopiesAreKept()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int second = stream.Add(Record(1));

        var (objects, diagnostics) = Walk(stream, (1, second), (1, first));

        Assert.Equal([(1UL, first), (1UL, second)], Places(objects));
        Assert.Empty(diagnostics);
    }

    // Unlisted records.

    [Fact]
    public void SoundUnlistedRecord_IsKeptWithoutADiagnostic()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int unlisted = stream.Add(Record(0x99));
        int second = stream.Add(Record(2));
        int tail = stream.Add(Record(0x9A));

        var (objects, diagnostics) = Walk(stream, (1, first), (2, second));

        Assert.Equal([(1UL, first), (0x99UL, unlisted), (2UL, second), (0x9AUL, tail)], Places(objects));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void SoundUnlistedRecord_BehindADamagedOne_IsFound()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int damaged = stream.Add(Damaged(Record(0x98)));
        int unlisted = stream.Add(Record(0x99));
        int last = stream.Add(Record(2));

        var (objects, diagnostics) = Walk(stream, (1, first), (2, last));

        Assert.Equal([(1UL, first), (0x99UL, unlisted), (2UL, last)], Places(objects));
        Assert.StartsWith($"object stream: gap at {damaged}: record with a wrong CRC; skipped {unlisted - damaged} bytes",
            Assert.Single(diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void UnlistedRecordWithHandleZero_IsDropped()
    {
        var stream = new TestStream();
        int zero = stream.Add(Record(0));
        int listed = stream.Add(Record(1));

        var (objects, diagnostics) = Walk(stream, (1, listed));

        Assert.Equal([(1UL, listed)], Places(objects));
        Assert.StartsWith($"object stream: gap at {zero}: record with handle 0;", Assert.Single(diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordWithAnotherHandleThanItsMapEntry_CountsAsUnlisted(bool damaged)
    {
        var stream = new TestStream();
        int other = stream.Add(damaged ? Damaged(Record(0x99)) : Record(0x99));
        int listed = stream.Add(Record(1));

        var (objects, diagnostics) = Walk(stream, (5, other), (1, listed));

        Assert.Equal(damaged ? [(1UL, listed)] : [(0x99UL, other), (1UL, listed)], Places(objects));
        Assert.Equal(damaged ? 1 : 0, diagnostics.Count);
        Assert.Equal(1, DwgDocument.CountUnreachedObjects(objects, Map((5, other), (1, listed))));
    }

    [Fact]
    public void RecordWithAnotherHandleThanItsMapEntry_IsFoundBehindUnreadableBytes()
    {
        var stream = new TestStream();
        stream.Add([0xFF, 0x7F, 0x01]);
        int other = stream.Add(Record(0x99));

        var (objects, _) = Walk(stream, (5, other));

        Assert.Equal([(0x99UL, other)], Places(objects));
    }

    [Theory]
    [InlineData(0x98, true, false, "record with a wrong CRC")]
    [InlineData(0, false, false, "record with handle 0")]
    [InlineData(0x98, false, true, "runs into a record of the handle map")]
    public void RecordWithAnotherHandleThanItsMapEntry_IsFoundInsideARejectedOne(
        ulong outerHandle, bool damaged, bool coversListed, string reason)
    {
        byte[] inner = Record(0x99);
        byte[] listed = Record(1);
        byte[] outer = coversListed ? Enclosing(outerHandle, inner, listed) : Enclosing(outerHandle, inner);
        var stream = new TestStream();
        int outerAt = stream.Add(damaged ? Damaged(outer) : outer);
        int innerAt = stream.Length - 2 - inner.Length - (coversListed ? listed.Length : 0);
        int listedAt = coversListed ? innerAt + inner.Length : stream.Add(listed);

        var (objects, diagnostics) = Walk(stream, (5, innerAt), (1, listedAt));

        Assert.Equal([(0x99UL, innerAt), (1UL, listedAt)], Places(objects));
        Assert.StartsWith($"object stream: gap at {outerAt}: ", diagnostics[0], StringComparison.Ordinal);
        Assert.Contains($"{reason}; skipped {innerAt - outerAt} bytes", diagnostics[0], StringComparison.Ordinal);
    }

    [Fact]
    public void DamagedTail_IsReportedOnce_AndAZeroTailIsNot()
    {
        var damaged = new TestStream();
        int listed = damaged.Add(Record(1));
        int tail = damaged.Add(Damaged(Record(0x98)));
        damaged.Add(Damaged(Record(0x99)));
        damaged.Add(new byte[6]);

        Assert.Equal($"object stream: stopped at {tail}: record with a wrong CRC", Assert.Single(Walk(damaged, (1, listed)).Diagnostics));

        var padded = new TestStream();
        listed = padded.Add(Record(1));
        padded.Add(new byte[6]);

        Assert.Empty(Walk(padded, (1, listed)).Diagnostics);
    }

    // Offsets and overlaps.

    [Fact]
    public void UnusableOffsets_AreIgnored()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int second = stream.Add(Record(2));
        ulong length = (ulong)stream.Length;
        DwgHandleMapEntry[] entries =
        [
            new(10, 0), new(11, 3), new(12, length - 2), new(13, length - 1), new(14, length), new(15, length + 100),
            new(16, (ulong)int.MaxValue + 1), new(17, (1UL << 32) + (ulong)first), new(18, ulong.MaxValue),
            new(1, (ulong)first), new(2, (ulong)second),
        ];

        var diagnostics = new List<string>();
        var objects = ObjectStreamWalker.Walk(stream.ToArray(), r2010Plus: true, entries, diagnostics.Add);

        Assert.Equal([(1UL, first), (2UL, second)], Places(objects));
        Assert.Empty(diagnostics);
        Assert.Equal(9, DwgDocument.CountUnreachedObjects(objects, new DwgHandleMap { Entries = entries }));
    }

    [Fact]
    public void OffsetOfTheStreamMarker_IsNotARecord()
    {
        // Read as a record, the marker and this size prefix give 3530 bytes and handle 0, as in the map entry.
        var stream = new TestStream();
        int at = stream.Add(Record(1, bodyBytes: 0x0E00 - 6));

        var (objects, diagnostics) = Walk(stream, (0, 0));

        Assert.Equal([(1UL, at)], Places(objects));
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    public void StreamWithoutRoomForARecord_IsEmpty(int length)
    {
        byte[] data = new byte[] { 0xCA, 0x0D, 0, 0, 0x7F }[..length];

        Assert.Empty(ObjectStreamWalker.Walk(data, r2010Plus: true, [new(1, 0), new(2, 4)]));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 1)]
    public void TwoEntriesWithOneOffset_GiveOneListedRecord(ulong firstHandle, ulong secondHandle)
    {
        var stream = new TestStream();
        int at = stream.Add(Damaged(Record(1))); // kept only as a listed record

        var (objects, _) = Walk(stream, (firstHandle, at), (secondHandle, at));

        Assert.Equal([(1UL, at)], Places(objects));
    }

    [Fact]
    public void StrayOffsetInsideAListedRecord_DoesNotRemoveIt()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1, bodyBytes: 40));
        int second = stream.Add(Record(2));

        var (objects, diagnostics) = Walk(stream, (1, first), (7, first + 9), (2, second));

        Assert.Equal([(1UL, first), (2UL, second)], Places(objects));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void OverlappingSoundListedRecords_AreBothKeptInOffsetOrder()
    {
        byte[] inner = Record(2);
        var stream = new TestStream();
        int outer = stream.Add(Enclosing(1, inner));
        int innerAt = stream.Length - 2 - inner.Length;
        int last = stream.Add(Record(3));

        var (objects, diagnostics) = Walk(stream, (3, last), (2, innerAt), (1, outer));

        Assert.Equal([(1UL, outer), (2UL, innerAt), (3UL, last)], Places(objects));
        Assert.Empty(diagnostics);
    }

    // Limits.

    [Fact]
    public void MaxRecords_LeavesRoomForTheListedRecords()
    {
        var stream = new TestStream();
        int unlisted = stream.Add(Record(0x98));
        stream.Add(Record(0x99));
        int first = stream.Add(Record(1));
        stream.Add(Record(0x9A));
        int second = stream.Add(Record(2));

        var diagnostics = new List<string>();
        var objects = ObjectStreamWalker.Walk(
            stream.ToArray(), r2010Plus: true, Map((1, first), (2, second)).Entries, diagnostics.Add, maxRecords: 3);

        Assert.Equal([(0x98UL, unlisted), (1UL, first), (2UL, second)], Places(objects));
        Assert.Equal("object stream: stopped after reaching MaxObjectCount (3)", Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MaxRecords_DoesNotScanTheDiscardedTailOrGaps(bool laterListed)
    {
        byte[] first = Record(1);
        byte[] unlisted = Record(3);
        byte[] last = Record(2);
        var stream = new TestStream();
        int firstAt = stream.Add(first);
        for (int i = 0; i < 500_000; i++)
        {
            stream.Add(unlisted);
        }

        int lastAt = laterListed ? stream.Add(last) : -1;
        var map = laterListed ? Map((1, firstAt), (2, lastAt)) : Map((1, firstAt));
        int maxRecords = map.Entries.Count;
        var diagnostics = new List<string>();
        var walker = new ObjectStreamWalker(stream.ToArray(), r2010Plus: true, diagnostics.Add);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var objects = walker.Run(map.Entries, maxRecords);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(laterListed ? [(1UL, firstAt), (2UL, lastAt)] : [(1UL, firstAt)], Places(objects));
        Assert.Equal($"object stream: stopped after reaching MaxObjectCount ({maxRecords})", Assert.Single(diagnostics));
        Assert.InRange(allocated, 0, 32 * 1024);
        Assert.Equal(first.Length - 2L + unlisted.Length - 2L + (laterListed ? last.Length - 2L : 0), walker.CrcBytesRead);
    }

    [Fact]
    public void NestedListedRecords_StayWithinTheCrcLimit()
    {
        const int Count = 300;
        byte[] nested = Record(1);
        var fromEnd = new List<(ulong Handle, int Distance)> { (1, nested.Length) };
        for (ulong handle = 2; handle <= Count; handle++)
        {
            nested = Enclosing(handle, nested);
            for (int i = 0; i < fromEnd.Count; i++)
            {
                fromEnd[i] = (fromEnd[i].Handle, fromEnd[i].Distance + 2); // the CRC of the new outer record
            }

            fromEnd.Add((handle, nested.Length));
        }

        var stream = new TestStream();
        int outer = stream.Add(nested);
        int length = stream.Length;
        var map = Map([.. fromEnd.Select(r => (r.Handle, length - r.Distance))]);
        var diagnostics = new List<string>();
        var walker = new ObjectStreamWalker(stream.ToArray(), r2010Plus: true, diagnostics.Add);

        var objects = walker.Run(map.Entries);

        Assert.InRange(walker.CrcBytesRead, length, 4L * length);
        Assert.Equal(((ulong)Count, outer), Places(objects)[0]);
        Assert.Contains("the CRC check stopped at its limit", Assert.Single(diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void ReadMapped_NestedListedRecords_StayWithinTheCrcLimit()
    {
        const int Count = 100, Step = 16;
        byte[] data = new byte[Count * Step + 16];
        for (int i = 0; i < Count; i++)
        {
            // Type 0, a zero object size and handle i + 1; every record reaches the end of the data.
            int pos = i * Step, size = data.Length - pos - 4, handle = i + 1;
            byte[] header = [(byte)size, (byte)(size >> 8), 0x80, 0, 0, 0, 0, (byte)(0x40 | (handle >> 2)), (byte)(handle << 6)];
            header.CopyTo(data, pos);
        }

        var diagnostics = new List<string>();
        ObjectStreamWalker.ReadMapped(data, Map([.. Enumerable.Range(0, Count).Select(i => ((ulong)i + 1, i * Step))]),
            startOffset: 0, hasObjectSize: true, verifyChecksums: true, diagnostics.Add);

        Assert.Contains("the CRC check stopped at its limit", diagnostics[0], StringComparison.Ordinal);
    }

    // No map, sound streams and record layouts.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutMapEntries_TheSequenceIsKeptUpToTheFirstUnreadableRecord(bool emptyMap)
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int damaged = stream.Add(Damaged(Record(2)));
        int zero = stream.Add(Record(0));
        int stop = stream.Add([0xFF, 0x7F, 0x01]);
        stream.Add(Record(3));

        var diagnostics = new List<string>();
        var objects = ObjectStreamWalker.Walk(stream.ToArray(), r2010Plus: true, emptyMap ? [] : null, diagnostics.Add);

        Assert.Equal([(1UL, first), (2UL, damaged), (0UL, zero)], Places(objects));
        Assert.Equal(
            [
                $"object stream: stopped at {stop}: record of 32767 bytes runs past the stream end",
                $"object stream: 1 records have a wrong CRC and are kept; first: handle 2 at {damaged}",
            ],
            diagnostics);
    }

    [Fact]
    public void MapWithOnlyUnusableOffsets_KeepsTheSequenceLikeAnAbsentMap()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int damaged = stream.Add(Damaged(Record(2)));
        int zero = stream.Add(Record(0));
        int stop = stream.Add([0xFF, 0x7F, 0x01]);
        stream.Add(Record(3));

        DwgHandleMapEntry[] entries = [new(1, 0), new(2, (ulong)stream.Length - 2), new(3, (ulong)stream.Length)];
        var diagnostics = new List<string>();
        var objects = ObjectStreamWalker.Walk(stream.ToArray(), r2010Plus: true, entries, diagnostics.Add);

        Assert.Equal([(1UL, first), (2UL, damaged), (0UL, zero)], Places(objects));
        Assert.Equal(
            [
                $"object stream: stopped at {stop}: record of 32767 bytes runs past the stream end",
                $"object stream: 1 records have a wrong CRC and are kept; first: handle 2 at {damaged}",
            ],
            diagnostics);
        Assert.Equal(3, DwgDocument.CountUnreachedObjects(objects, new DwgHandleMap { Entries = entries }));
    }

    [Fact]
    public void SoundStream_GivesTheSameRecordsWithAndWithoutAMap()
    {
        var stream = new TestStream();
        int first = stream.Add(Record(1));
        int second = stream.Add(Record(2, bodyBytes: 300));
        int third = stream.Add(Record(3));

        var (mapped, diagnostics) = Walk(stream, (3, third), (1, first), (2, second));
        var walker = new ObjectStreamWalker(stream.ToArray(), r2010Plus: true, diagnostics.Add);
        var sequential = walker.Run(mapEntries: null);

        Assert.Equal(3, mapped.Count);
        Assert.Equal(sequential, mapped);
        Assert.Empty(diagnostics);
        Assert.Equal(stream.Length - 4 - 3 * 2, walker.CrcBytesRead); // one pass over everything but the CRCs
    }

    [Theory]
    [InlineData(2004, 8)]
    [InlineData(2004, 40_000)] // a two-word size prefix
    [InlineData(2007, 8)]
    [InlineData(2010, 8)]
    [InlineData(2010, 40_000)]
    [InlineData(2018, 8)]
    public void CrcIsCheckedInEveryRecordLayout(int year, int bodyBytes)
    {
        byte[] record = Record(0x99, bodyBytes, year);
        var stream = new TestStream();
        int sound = stream.Add(record);
        stream.Add(Damaged(record));
        int listed = stream.Add(Record(1, bodyBytes, year));

        var diagnostics = new List<string>();
        var objects = ObjectStreamWalker.Walk(stream.ToArray(), year >= 2010, Map((1, listed)).Entries,
            diagnostics.Add, hasObjectSize: year < 2010);

        Assert.Equal([(0x99UL, sound), (1UL, listed)], Places(objects));
        Assert.All(objects, o => Assert.Equal(0x13, o.TypeCode));
        Assert.Contains("record with a wrong CRC", Assert.Single(diagnostics), StringComparison.Ordinal);
    }

    // Whole drawings.

    [Fact]
    public void Document_ListsTheRealEntityAndNotTheLeftoverBytesOverIt()
    {
        byte[] line = LineRecord();
        var stream = PolylineVertexOrderTests.NewObjectStream();
        foreach (byte b in Damaged(Enclosing(0x99, line)))
        {
            stream.WriteRawByte(b);
        }

        int lineAt = stream.BytesUsed - 2 - line.Length;

        var doc = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, handles: HandleSection((EntityRecordBuilder.EntityHandle, lineAt)));

        Assert.Equal(EntityRecordBuilder.EntityHandle, Assert.Single(doc.Entities).Handle);
        Assert.Equal(lineAt, Assert.Single(doc.Objects).StreamOffset);
        Assert.DoesNotContain(doc.Diagnostics, d => d.Contains("unreached", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void DxfReportsThePhysicalLineCopyNotSelectedByTheHandleMap(int selected, bool duplicate)
    {
        const ulong handle = EntityRecordBuilder.EntityHandle, owner = EntityRecordBuilder.OwnerHandle;
        var stream = PolylineVertexOrderTests.NewObjectStream();
        byte[] block = BlockTableTests.BuildBlock(2018, [(5, 0), (3, 0), (3, handle), (3, 0), (5, 0)],
            ownedCount: 1, insertCount: 0, name: "*Model_Space", handle: owner);
        stream.WriteRecord(w =>
        {
            foreach (byte b in block) w.WriteRawByte(b);
        }, handleSizeBytes: 2);
        var offsets = new List<int>();
        for (int i = 0; i < (duplicate ? 2 : 1); i++)
        {
            offsets.Add(stream.BytesUsed);
            foreach (byte b in LineRecord(1 + i))
            {
                stream.WriteRawByte(b);
            }
        }

        var doc = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, handles: HandleSection((handle, offsets[selected])));
        Assert.Equal(offsets.Select(o => (long)o), doc.Objects.Where(o => o.Handle == handle).Select(o => o.StreamOffset));
        Assert.Equal(1.0 + selected, Assert.Single(doc.Entities).Geometry![0]);

        using var output = new MemoryStream();
        var result = DwgIO.Dxf.DwgDxfExporter.WriteDrawing(doc, output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Merged);
        if (duplicate)
        {
            var skipped = Assert.Single(result.Skipped);
            Assert.Equal((handle, "LINE", DwgIO.Dxf.DwgDxfSkipReason.Superseded), (skipped.Handle!.Value, skipped.TypeName, skipped.Reason));
        }
        else
        {
            Assert.Empty(result.Skipped);
        }
    }

    [Fact]
    public void Document_KeepsADamagedListedEntity_AndStrictFails()
    {
        var stream = PolylineVertexOrderTests.NewObjectStream();
        int at = stream.BytesUsed;
        foreach (byte b in Damaged(LineRecord()))
        {
            stream.WriteRawByte(b);
        }

        byte[] handles = HandleSection((EntityRecordBuilder.EntityHandle, at));

        var doc = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, handles: handles);

        Assert.Equal(EntityRecordBuilder.EntityHandle, Assert.Single(doc.Entities).Handle);
        Assert.Contains("wrong CRC and are kept", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        Assert.Throws<DwgException>(() => PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, strict: true, handles));
    }

    [Fact]
    public void Document_WithOnlyUnusableMapOffsets_KeepsADamagedEntityAndReportsUnreachedEntries()
    {
        var stream = PolylineVertexOrderTests.NewObjectStream();
        int at = stream.BytesUsed;
        foreach (byte b in Damaged(LineRecord()))
        {
            stream.WriteRawByte(b);
        }

        var doc = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, handles: HandleSection((0x1F, 2), (0x20, 3)));

        Assert.Equal(EntityRecordBuilder.EntityHandle, Assert.Single(doc.Entities).Handle);
        Assert.Equal(at, Assert.Single(doc.Objects).StreamOffset);
        Assert.Contains(doc.Diagnostics, d => d.Contains("wrong CRC and are kept", StringComparison.Ordinal));
        Assert.Contains(doc.Diagnostics, d => d.Contains("2 of 2 handle-map entries were unreached; first: handle 1F at 2", StringComparison.Ordinal));
        Assert.Contains("handle map: incomplete; 1 entities it does not list are kept and may be erased", doc.Diagnostics);
    }

    [Fact]
    public void Document_NamesTheFirstUnreachedMapEntry()
    {
        var stream = PolylineVertexOrderTests.NewObjectStream();
        int at = stream.BytesUsed;
        foreach (byte b in LineRecord())
        {
            stream.WriteRawByte(b);
        }

        var doc = PolylineVertexOrderTests.OpenSyntheticObjectStream(
            stream, handles: HandleSection((0x1F, 2), (EntityRecordBuilder.EntityHandle, at), (0x60, 1)));

        Assert.EndsWith("2 of 3 handle-map entries were unreached; first: handle 1F at 2",
            Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    /// <summary>One sound LINE-typed record without a decodable body.</summary>
    private static byte[] Record(ulong handle, int bodyBytes = 8, int year = 2018) =>
        Record(handle, year, [.. Enumerable.Repeat((byte)0x55, bodyBytes)]);

    /// <summary>A sound record whose last bytes before its CRC are the given records.</summary>
    private static byte[] Enclosing(ulong handle, params byte[][] inner) =>
        Record(handle, 2018, [.. inner.SelectMany(bytes => bytes)]);

    private static byte[] Record(ulong handle, int year, byte[] body)
    {
        var writer = new RecordBitWriter();
        writer.WriteRecord(p =>
        {
            if (year >= 2010)
            {
                p.WriteRawByte(0); // handle-stream size
                p.WriteTwoBits(2); // the type follows as two bytes
                p.WriteRawByte(0x13);
                p.WriteRawByte(0);
            }
            else
            {
                p.WritePackedShortRaw(0x13);
                p.WriteRawUInt32(0); // object size
            }

            p.WriteHandle(0, 2, handle);
            p.WriteBits(0, 6); // the header takes 2 bits more than whole bytes
            foreach (byte b in body)
            {
                p.WriteRawByte(b);
            }
        }, handleSizeBytes: year >= 2010 ? 1 : 0);
        return writer.ToArray();
    }

    private static byte[] Damaged(byte[] record)
    {
        byte[] damaged = [.. record];
        damaged[^1] ^= 0xFF;
        return damaged;
    }

    /// <summary>A LINE that the reader decodes, with <see cref="EntityRecordBuilder.EntityHandle"/>.</summary>
    private static byte[] LineRecord(double startX = 1.0)
    {
        var builder = new EntityRecordBuilder(2018, 0x13);
        builder.Body.WriteBit(true); // z is zero
        builder.Body.WriteRawDouble(startX);
        builder.Body.WriteTwoBits(0); // end x = start x
        builder.Body.WriteRawDouble(2.0);
        builder.Body.WriteTwoBits(0); // end y = start y
        builder.Body.WriteBit(true); // no thickness
        builder.Body.WriteBit(true); // default extrusion
        byte[] payload = builder.Build().Payload;
        var writer = new RecordBitWriter();
        writer.WriteRecord(p =>
        {
            foreach (byte b in payload)
            {
                p.WriteRawByte(b);
            }
        }, handleSizeBytes: 3);
        return writer.ToArray();
    }

    /// <summary>An AcDb:Handles section with one block per entry, then the empty end block.</summary>
    private static byte[] HandleSection(params (ulong Handle, int Offset)[] entries)
    {
        var section = new List<byte>();
        foreach (var (handle, offset) in entries)
        {
            AddBlock([(byte)handle, (byte)(0x80 | (offset & 0x7F)), (byte)(offset >> 7)]);
        }

        AddBlock([]);
        return [.. section];

        void AddBlock(byte[] payload)
        {
            byte[] block = [0, (byte)(payload.Length + 2), .. payload];
            ushort crc = DwgCrc.Crc16(0xC0C1, block);
            section.AddRange([.. block, (byte)(crc >> 8), (byte)crc]);
        }
    }

    private static DwgHandleMap Map(params (ulong Handle, int Offset)[] entries) =>
        new() { Entries = [.. entries.Select(e => new DwgHandleMapEntry(e.Handle, (ulong)e.Offset))] };

    private static (IReadOnlyList<DwgObjectInfo> Objects, List<string> Diagnostics) Walk(
        TestStream stream, params (ulong Handle, int Offset)[] entries)
    {
        var diagnostics = new List<string>();
        return (ObjectStreamWalker.Walk(stream.ToArray(), r2010Plus: true, Map(entries).Entries, diagnostics.Add), diagnostics);
    }

    private static (ulong Handle, int Offset)[] Places(IReadOnlyList<DwgObjectInfo> objects) =>
        [.. objects.Select(o => (o.Handle, (int)o.StreamOffset))];

    /// <summary>An object stream that starts with its four-byte marker.</summary>
    private sealed class TestStream
    {
        private readonly List<byte> _bytes = [0xCA, 0x0D, 0, 0];

        public int Length => _bytes.Count;

        public byte[] ToArray() => [.. _bytes];

        /// <summary>Appends the bytes and returns their offset.</summary>
        public int Add(byte[] bytes)
        {
            int start = _bytes.Count;
            _bytes.AddRange(bytes);
            return start;
        }
    }
}
