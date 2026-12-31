using DwgIO.Dxf;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class BlockTableTests
{
    private const ulong Control = 0x01;
    private const ulong Block = 0x40;
    private const ulong Layout = 0x22;

    private static readonly HashSet<ulong> KnownLayouts = [Layout];

    /// <summary>The block's own references: null, BLOCK, two entities, ENDBLK, two INSERTs, LAYOUT.</summary>
    private static readonly (byte Code, ulong Value)[] BlockReferences =
        [(5, 0), (3, 0x43), (3, 0x44), (3, 0x45), (3, 0x46), (4, 0x47), (4, 0x48), (5, Layout)];

    public static TheoryData<int> SupportedYears => new() { 2004, 2007, 2010, 2013, 2018 };

    public static TheoryData<int, bool, bool> RecordLayouts
    {
        get
        {
            var data = new TheoryData<int, bool, bool>();
            foreach (int year in new[] { 2004, 2007, 2010, 2013, 2018 })
            {
                foreach (bool hasExtensionDictionary in new[] { false, true })
                {
                    data.Add(year, hasExtensionDictionary, false);
                    data.Add(year, hasExtensionDictionary, true);
                }
            }

            return data;
        }
    }

    public static TheoryData<int, bool, bool> ReferenceStates
    {
        get
        {
            var data = new TheoryData<int, bool, bool>();
            foreach (int year in new[] { 2004, 2007, 2010, 2013, 2018 })
            {
                foreach (bool overlay in new[] { false, true })
                {
                    data.Add(year, overlay, false);
                    data.Add(year, overlay, true);
                }
            }

            return data;
        }
    }

    [Theory]
    [InlineData(2010, 0, 2, true)]
    [InlineData(2018, 1, 2, true)]
    [InlineData(2018, 1, 200, false)]
    [InlineData(2018, 2, 2, false)]
    public void SettingsFollowThePreviewWithoutChangingReferences(int year, int mode, byte length, bool valid)
    {
        byte[] payload = BuildBlock(year, BlockReferences, description: "Door", scaling: mode, previewLength: length);
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);
        Assert.Equal(valid ? 6 : (int?)null, record.Info.InsertionUnits);
        Assert.Equal(valid ? false : (bool?)null, record.Info.IsExplodable);
        Assert.Equal(valid ? mode : (int?)null, record.Info.ScalingMode);
        Assert.Equal("Door", record.Info.Description);
        Assert.Equal(Layout, record.Info.LayoutHandle);
    }

    [Fact]
    public void JsonIncludesOnlySavedDescriptions()
    {
        var document = OpenDrawing(strict: true,
            BuildBlock(2018, BlockReferences, name: "A", description: "Window 1200"),
            BuildBlock(2018, BlockReferences, name: "B", handle: 0x41));
        using var output = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(document, output, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = System.Text.Json.JsonDocument.Parse(output.ToArray());
        var blocks = json.RootElement.GetProperty("blocks");
        Assert.Equal("Window 1200", blocks[0].GetProperty("description").GetString());
        Assert.False(blocks[1].TryGetProperty("description", out _));
    }

    [Fact]
    public void ShortInlineDescriptionCannotConsumeTheBlockHandles()
    {
        byte[] payload = BuildBlock(2004, BlockReferences, description: null);
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, 2004, 30, KnownLayouts);
        Assert.Null(record.Info.Description);
        Assert.True(record.Info.HasOwnedEntityList);
        Assert.Equal(Layout, record.Info.LayoutHandle);
        Assert.True(record.IsComplete);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void DescriptionFollowsTheInsertCountWithoutChangingReferences(int year)
    {
        byte[] payload = BuildBlock(year, BlockReferences, description: "Door type B");
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);
        Assert.Equal("Door type B", record.Info.Description);
        Assert.Equal([0x44UL, 0x45UL], record.Info.OwnedEntityHandles);
        Assert.Equal(Layout, record.Info.LayoutHandle);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ADamagedLayoutReferenceDoesNotDropTheDescription(int year)
    {
        // Only the final LAYOUT reference is missing; the name and string stream are intact.
        byte[] payload = BuildBlock(year, BlockReferences[..^1], description: "Door type B");
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);

        Assert.False(record.IsComplete);
        Assert.Equal("Door type B", record.Info.Description);
        Assert.Null(record.Info.LayoutHandle);
        Assert.Equal([0x44UL, 0x45UL], record.Info.OwnedEntityHandles);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ARestoredLayoutReferenceReturnsTheSameDescription(int year)
    {
        byte[] payload = BuildBlock(year, BlockReferences, description: "Door type B");
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);

        Assert.True(record.IsComplete);
        Assert.Equal("Door type B", record.Info.Description);
        Assert.Equal(Layout, record.Info.LayoutHandle);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void AnEarlyHandleFailureDoesNotDropTheDescription(int year)
    {
        // The ENDBLK and LAYOUT references are unreadable; the description is intact in the string and data streams.
        byte[] payload = BuildBlock(year, BlockReferences[..3], description: "Door type B");
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);

        Assert.False(record.IsComplete);
        Assert.False(record.DescriptionDamaged);
        Assert.Equal("Door type B", record.Info.Description);
        Assert.Empty(record.Info.OwnedEntityHandles);
    }

    [Fact]
    public void AnEarlyHandleFailureIsReportedAndKeepsTheDescription()
    {
        byte[] payload = BuildBlock(2018, BlockReferences[..3], description: "Door type B");
        var doc = OpenDrawing(payload);
        Assert.Equal("Door type B", Assert.Single(doc.Blocks).Description);
        Assert.Equal("block 40 @4: not all handle references could be read.", Assert.Single(doc.Diagnostics));
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void AMalformedDescriptionIsOmittedAndReported(int year)
    {
        // The declared length is one code unit longer than the string area holds.
        byte[] damaged = BuildBlock(year, BlockReferences, description: "Door type B", descriptionLength: 12);

        var record = BlockRecordParser.Parse(Info(damaged, BlockRecordParser.BlockRecordTypeCode, Block),
            damaged, year, 30, KnownLayouts);
        Assert.True(record.DescriptionDamaged);
        Assert.Null(record.Info.Description);
        Assert.True(record.IsComplete);
        Assert.Equal([0x44UL, 0x45UL], record.Info.OwnedEntityHandles);
        Assert.Equal(Layout, record.Info.LayoutHandle);

        // An empty description is not damaged.
        byte[] emptyPayload = BuildBlock(year, BlockReferences, description: "");
        var empty = BlockRecordParser.Parse(Info(emptyPayload, BlockRecordParser.BlockRecordTypeCode, Block),
            emptyPayload, year, 30, KnownLayouts);
        Assert.False(empty.DescriptionDamaged);
        Assert.Null(empty.Info.Description);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void AMissingInsertCountTerminatorDoesNotDropTheDescription(int year)
    {
        // Without its zero byte the count does not end inside the body. The description is in the string stream.
        byte[] payload = BuildBlock(year, BlockReferences, description: "Door type B", terminated: false);
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);
        Assert.False(record.DescriptionDamaged);
        Assert.Equal("Door type B", record.Info.Description);
        Assert.Equal([0x44UL, 0x45UL], record.Info.OwnedEntityHandles);

        // The string area still limits the description.
        byte[] overlong = BuildBlock(year, BlockReferences, description: "Door type B", descriptionLength: 12,
            terminated: false);
        var damaged = BlockRecordParser.Parse(Info(overlong, BlockRecordParser.BlockRecordTypeCode, Block),
            overlong, year, 30, KnownLayouts);
        Assert.True(damaged.DescriptionDamaged);
        Assert.Null(damaged.Info.Description);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2018)]
    public void AWideZeroPreviewWithoutTheCountTerminatorDoesNotShiftTheSettings(int year)
    {
        // Two INSERTs, a zero preview with a full-width length, and inches as a full-width short. Without the count
        // terminator the first eight preview bits read as the zero that ends the count, and the shifted tail still
        // ends exactly at the body end. The shifted units would be a byte-form zero, which is not canonical.
        byte[] intact = BuildBlock(year, BlockReferences, description: "Door type B", scaling: 1, units: 1,
            preview: [], previewLength: 0, previewWide: true);
        var stored = BlockRecordParser.Parse(Info(intact, BlockRecordParser.BlockRecordTypeCode, Block),
            intact, year, 30, KnownLayouts);
        Assert.Equal(1, stored.Info.InsertionUnits);
        Assert.Equal(false, stored.Info.IsExplodable);
        Assert.Equal(1, stored.Info.ScalingMode);

        byte[] unterminated = BuildBlock(year, BlockReferences, description: "Door type B", scaling: 1, units: 1,
            preview: [], previewLength: 0, previewWide: true, terminated: false);
        var damaged = BlockRecordParser.Parse(Info(unterminated, BlockRecordParser.BlockRecordTypeCode, Block),
            unterminated, year, 30, KnownLayouts);
        Assert.Equal([0x47UL, 0x48UL], damaged.Inserts.Select(r => r.Target));
        Assert.NotEqual(0, damaged.Info.InsertionUnits);
        Assert.Null(damaged.Info.InsertionUnits);
        Assert.Null(damaged.Info.IsExplodable);
        Assert.Null(damaged.Info.ScalingMode);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void ADamagedPathDoesNotHideTheInsertsOrTheSettings(int year)
    {
        // Only the empty path's declared length is wrong. The count and the typed body are intact; the strings are not.
        byte[] payload = BuildBlock(year, BlockReferences, description: "Door type B", scaling: 1, units: 6,
            pathLength: 256);
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);

        Assert.True(record.DescriptionDamaged);
        Assert.Null(record.Info.Description);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
        Assert.Equal([0x44UL, 0x45UL], record.Info.OwnedEntityHandles);
        Assert.Equal(Layout, record.Info.LayoutHandle);
        Assert.Equal(6, record.Info.InsertionUnits);
        Assert.Equal(false, record.Info.IsExplodable);
        Assert.Equal(1, record.Info.ScalingMode);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2018)]
    public void AnInvalidLayoutCodeKeepsTheStoredSettingsAndIsReported(int year)
    {
        // The LAYOUT slot is fully read; only its reference code is unassigned.
        byte[] payload = BuildBlock(year, [.. BlockReferences[..^1], (7, Layout)], description: "Door type B",
            scaling: 1, units: 6);
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);

        Assert.True(record.IsComplete);
        Assert.True(record.Layout!.Value.IsInvalid);
        Assert.Null(record.Info.LayoutHandle);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
        Assert.Equal(6, record.Info.InsertionUnits);
        Assert.Equal(false, record.Info.IsExplodable);
        Assert.Equal(1, record.Info.ScalingMode);
    }

    [Fact]
    public void AnInvalidLayoutCodeIsReportedInTheDocument()
    {
        byte[] payload = BuildBlock(2018, [.. BlockReferences[..^1], (7, Layout)], description: "Door type B",
            scaling: 1, units: 6);

        var doc = OpenDrawing(payload);

        Assert.Equal(6, Assert.Single(doc.Blocks).InsertionUnits);
        Assert.Contains("block 40 @4: the layout reference is invalid and is ignored.", doc.Diagnostics);
    }

    [Theory]
    [InlineData(21, 0)] // US survey feet exist only from AC1027 on; AC1021 gets the unitless fallback
    [InlineData(24, 0)]
    [InlineData(20, 20)]
    [InlineData(4, 4)]
    public void DxfBlockUnitsAreLimitedToTheAc1021Codes(int units, int dxfUnits)
    {
        byte[] payload = BuildBlock(2018, BlockReferences, name: "Door", description: "Door1", scaling: 1, units: units);
        var doc = OpenDrawing(payload);
        var block = Assert.Single(doc.Blocks);
        Assert.Equal(units, block.InsertionUnits);

        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        Assert.Equal(units, parsed.RootElement.GetProperty("blocks")[0].GetProperty("insertionUnits").GetInt32());

        using var output = new MemoryStream();
        DwgDxfExporter.WriteDrawing(doc, output);
        output.Position = 0;
        var record = Assert.Single(DxfReader.Read(output).Records("BLOCK_RECORD"), r => r.Name == "Door");
        Assert.Equal(dxfUnits, record.Int(70));
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2018)]
    public void AMissingInsertCountTerminatorDoesNotPublishTheTailAsSettings(int year)
    {
        // Two INSERTs, then a four-byte preview. The stored settings are 0/false/1. Without the terminator the unary
        // count runs on into the preview and stops at its zero bytes, and the shifted tail then ends exactly at the
        // body end and decodes to settings that were never stored.
        byte[] preview = [0x66, 0xA7, 0x34, 0x02];
        byte[] intact = BuildBlock(year, BlockReferences, description: "Door type B", scaling: 1, units: 0,
            preview: preview, previewLength: 4);
        var record = BlockRecordParser.Parse(Info(intact, BlockRecordParser.BlockRecordTypeCode, Block),
            intact, year, 30, KnownLayouts);
        Assert.Equal(0, record.Info.InsertionUnits);
        Assert.Equal(false, record.Info.IsExplodable);
        Assert.Equal(1, record.Info.ScalingMode);

        // Without the terminator the same bytes can be read as a shorter count and a shifted tail.
        byte[] unterminated = BuildBlock(year, BlockReferences, description: "Door type B", scaling: 1, units: 0,
            preview: preview, previewLength: 4, terminated: false);
        var damaged = BlockRecordParser.Parse(Info(unterminated, BlockRecordParser.BlockRecordTypeCode, Block),
            unterminated, year, 30, KnownLayouts);
        Assert.Null(damaged.Info.InsertionUnits);
        Assert.Null(damaged.Info.IsExplodable);
        Assert.Null(damaged.Info.ScalingMode);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void SettingsSurviveADamagedDescription(int year)
    {
        // The string stream declares six code units for "Door1". The typed body and the insert count are intact.
        byte[] payload = BuildBlock(year, BlockReferences, description: "Door1", descriptionLength: 6, units: 6,
            scaling: 1);
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, year, 30, KnownLayouts);

        Assert.True(record.DescriptionDamaged);
        Assert.Null(record.Info.Description);
        Assert.Equal(6, record.Info.InsertionUnits);
        Assert.Equal(false, record.Info.IsExplodable);
        Assert.Equal(1, record.Info.ScalingMode);
        Assert.Equal([0x44UL, 0x45UL], record.Info.OwnedEntityHandles);
    }

    [Theory]
    [InlineData(2007, 6)]
    [InlineData(2010, 2)]
    [InlineData(2013, 10)]
    [InlineData(2018, 14)]
    [InlineData(2018, 18)]
    [InlineData(2018, 22)]
    [InlineData(2007, 1)] // the bits left after these units do not form a tail at all
    [InlineData(2018, 4)]
    public void APreviewShorterThanItsLengthPublishesNoSettings(int year, int units)
    {
        byte[] Build(int stored) => BuildBlock(year, BlockReferences, description: "Door", scaling: 1, units: units,
            preview: new byte[stored], previewLength: 44, byteUnits: true);

        byte[] intact = Build(44);
        var control = BlockRecordParser.Parse(Info(intact, BlockRecordParser.BlockRecordTypeCode, Block),
            intact, year, 30, KnownLayouts);
        // When the byte-form value ends in 10, it could be a preview byte followed by compact unitless units.
        bool ambiguous = units % 4 == 2;
        Assert.Equal(ambiguous, control.SettingsDamaged);
        Assert.Equal(ambiguous ? null : (int?)units, control.Info.InsertionUnits);
        Assert.Equal(ambiguous ? null : (bool?)false, control.Info.IsExplodable);
        Assert.Equal(ambiguous ? null : (int?)1, control.Info.ScalingMode);

        // Only the last preview byte is missing; the skip now takes the first eight bits of the units.
        byte[] truncated = Build(43);
        var record = BlockRecordParser.Parse(Info(truncated, BlockRecordParser.BlockRecordTypeCode, Block),
            truncated, year, 30, KnownLayouts);
        Assert.True(record.SettingsDamaged);
        Assert.Null(record.Info.InsertionUnits);
        Assert.Null(record.Info.IsExplodable);
        Assert.Null(record.Info.ScalingMode);
        Assert.Equal("Door", record.Info.Description);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
        Assert.Equal(Layout, record.Info.LayoutHandle);
    }

    [Theory]
    [InlineData(0x00, true)]
    [InlineData(0x3F, true)]
    [InlineData(0x40, false)]
    [InlineData(0x45, false)]
    [InlineData(0x46, true)]
    [InlineData(0xFF, true)]
    public void UnitlessIsPublishedOnlyWhenAShortPreviewCannotProduceIt(int lastByte, bool published)
    {
        byte[] payload = BuildBlock(2018, BlockReferences, scaling: 1, units: 0, preview: [0x28, (byte)lastByte],
            previewLength: 2, byteUnits: true);
        var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
            payload, 2018, 30, KnownLayouts);

        Assert.Equal(!published, record.SettingsDamaged);
        Assert.Equal(published ? 0 : (int?)null, record.Info.InsertionUnits);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2018)]
    public void APreviewLongerThanItsLengthPublishesNoSettings(int year)
    {
        var preview = new byte[45];
        preview[^1] = 0x41;
        byte[] Build(byte length) => BuildBlock(year, BlockReferences, name: "Door", scaling: 1, units: 0,
            preview: preview, previewLength: length, byteUnits: true);

        // The same bytes are ambiguous from either boundary: the final preview byte and compact unitless tag also
        // spell byte-form metres. The explodability bit and scaling byte are unchanged.
        foreach (byte length in new byte[] { 45, 44 })
        {
            byte[] payload = Build(length);
            var record = BlockRecordParser.Parse(Info(payload, BlockRecordParser.BlockRecordTypeCode, Block),
                payload, year, 30, KnownLayouts);
            Assert.Null(record.Info.InsertionUnits);
            Assert.Null(record.Info.IsExplodable);
            Assert.Null(record.Info.ScalingMode);
            Assert.True(record.SettingsDamaged);
            Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
            if (year == 2018)
                AssertInvalidSettings(payload);
        }
    }

    [Fact]
    public void ACompactZeroPreviewLengthKeepsByteFormMetres()
    {
        var doc = OpenDrawing(strict: true, BuildBlock(2018, BlockReferences, name: "Door", scaling: 1,
            units: 6, preview: [], byteUnits: true, compactPreviewLength: true));
        var block = Assert.Single(doc.Blocks);
        Assert.Equal(6, block.InsertionUnits);
        Assert.Equal(false, block.IsExplodable);
        Assert.Equal(1, block.ScalingMode);
    }

    [Theory]
    [InlineData(6, 44, true)]
    [InlineData(6, 45, false)]
    [InlineData(0, 44, true)]
    [InlineData(0, 43, false)]
    public void AnUncompressedBitmapCorroboratesThePreviewBoundary(int units, byte length, bool valid)
    {
        // BITMAPINFOHEADER followed by one 24-bit pixel on a four-byte row. The last row byte can also
        // be read as part of byte-form units when the preview ends one byte early.
        var preview = new byte[44];
        preview[0] = 40;
        preview[4] = preview[8] = preview[12] = 1;
        preview[14] = 24;
        preview[20] = 4;
        preview[^1] = 0x41;
        byte[] payload = BuildBlock(2018, BlockReferences, name: "Door", scaling: 1, units: units,
            preview: preview, previewLength: length, byteUnits: true);

        if (!valid)
        {
            AssertInvalidSettings(payload);
            return;
        }

        var doc = OpenDrawing(strict: true, payload);
        var block = Assert.Single(doc.Blocks);
        Assert.Equal(units, block.InsertionUnits);
        Assert.Equal(false, block.IsExplodable);
        Assert.Equal(1, block.ScalingMode);
    }

    [Fact]
    public void AShortPreviewIsReportedAndKeepsSettingsOutOfJsonAndDxf()
    {
        byte[] payload = BuildBlock(2018, BlockReferences, name: "Door", scaling: 1, units: 6,
            preview: new byte[43], previewLength: 44, byteUnits: true);
        AssertInvalidSettings(payload);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidSettingsAreReportedAfterAZeroLengthPreview(bool compact)
    {
        byte[] Build(int scaling) => BuildBlock(2018, BlockReferences, name: "Door", scaling: scaling, units: 6,
            preview: [], previewLength: 0, byteUnits: compact, compactPreviewLength: compact);

        var valid = OpenDrawing(strict: true, Build(1));
        var block = Assert.Single(valid.Blocks);
        Assert.Equal(6, block.InsertionUnits);
        Assert.Equal(false, block.IsExplodable);
        Assert.Equal(1, block.ScalingMode);
        AssertInvalidSettings(Build(3));
    }

    [Fact]
    public void AReservedPreviewLengthTagIsReported()
    {
        byte[] Build(uint tag) => BuildBlock(2018, BlockReferences, name: "Door", scaling: 1, previewLengthTag: tag);

        var valid = OpenDrawing(strict: true, Build(1));
        Assert.Equal(6, Assert.Single(valid.Blocks).InsertionUnits);
        AssertInvalidSettings(Build(3));
    }

    [Fact]
    public void ATruncatedPreviewLengthIsNotAnAbsentTail()
    {
        byte[] Build(uint tag) => BuildBlock(2018, BlockReferences, name: "Door", previewLengthTag: tag);

        var absent = OpenDrawing(strict: true, Build(2));
        Assert.Empty(absent.Diagnostics);
        Assert.Null(Assert.Single(absent.Blocks).InsertionUnits);
        AssertInvalidSettings(Build(1)); // the tag announces a length byte, but the body ends immediately after it
    }

    private static void AssertInvalidSettings(byte[] payload)
    {
        const string message = "block 40 @4: the stored block settings cannot be confirmed after the preview and are omitted.";
        var doc = OpenDrawing(payload);

        Assert.Equal(message, Assert.Single(doc.Diagnostics));
        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        var block = parsed.RootElement.GetProperty("blocks")[0];
        Assert.False(block.TryGetProperty("insertionUnits", out _));
        Assert.False(block.TryGetProperty("isExplodable", out _));
        Assert.False(block.TryGetProperty("scalingMode", out _));
        using var output = new MemoryStream();
        DwgDxfExporter.WriteDrawing(doc, output);
        output.Position = 0;
        var record = Assert.Single(DxfReader.Read(output).Records("BLOCK_RECORD"), r => r.Name == "Door");
        Assert.False(record.Has(70));
        Assert.False(record.Has(280));
        Assert.False(record.Has(281));
        Assert.Contains(message, Assert.Throws<DwgException>(() => OpenDrawing(strict: true, payload)).Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2007, 256)]
    [InlineData(2010, 12)] // fits the record but not the string area
    [InlineData(2013, 256)]
    [InlineData(2018, 12)]
    [InlineData(2018, 256)]
    public void ADamagedExternalPathKeepsTheBlockItsSettingsAndReferences(int year, int pathLength)
    {
        (byte, ulong)[] references = [(5, 0), (3, 0x43), (3, 0x46), (4, 0x47), (4, 0x48), (5, 0)];
        byte[] Build(int? declared) => BuildBlock(year, references, xrefPath: "A.dwg", scaling: 1, units: 6,
            pathLength: declared);

        byte[] intact = Build(null);
        var control = BlockRecordParser.Parse(Info(intact, BlockRecordParser.BlockRecordTypeCode, Block),
            intact, year, 30, KnownLayouts);
        Assert.False(control.XrefPathDamaged);
        Assert.Equal("A.dwg", control.Info.XrefPath);
        Assert.Equal(6, control.Info.InsertionUnits);

        byte[] damaged = Build(pathLength);
        var record = BlockRecordParser.Parse(Info(damaged, BlockRecordParser.BlockRecordTypeCode, Block),
            damaged, year, 30, KnownLayouts);
        Assert.True(record.XrefPathDamaged);
        Assert.True(record.DescriptionDamaged);
        Assert.True(record.IsComplete);
        Assert.True(record.Info.IsXref);
        Assert.Null(record.Info.XrefPath);
        Assert.Null(record.Info.Description); // its position is lost: the path characters are not read as text
        Assert.Equal(6, record.Info.InsertionUnits);
        Assert.Equal(false, record.Info.IsExplodable);
        Assert.Equal(1, record.Info.ScalingMode);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
    }

    [Fact]
    public void ADamagedExternalPathIsReportedAndTheBlockReachesJsonAndDxf()
    {
        byte[] payload = BuildBlock(2018, [(5, 0), (3, 0x43), (3, 0x46), (4, 0x47), (4, 0x48), (5, 0)],
            name: "Ref", xrefPath: "A.dwg", scaling: 1, units: 6, pathLength: 256);

        var doc = OpenDrawing(payload);

        Assert.Contains("block 40 @4: the stored external reference path cannot be read and is omitted.",
            doc.Diagnostics);
        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        Assert.Equal(6, parsed.RootElement.GetProperty("blocks")[0].GetProperty("insertionUnits").GetInt32());
        using var output = new MemoryStream();
        DwgDxfExporter.WriteDrawing(doc, output);
        output.Position = 0;
        var record = Assert.Single(DxfReader.Read(output).Records("BLOCK_RECORD"), r => r.Name == "Ref");
        Assert.Equal(6, record.Int(70));
        Assert.Throws<DwgException>(() => OpenDrawing(strict: true, payload));
    }

    [Theory]
    [InlineData(0, false, 0, false, true)] // stored zero and false are written, not omitted
    [InlineData(6, true, 1, false, true)]
    [InlineData(6, false, 1, true, true)] // a damaged description keeps the stored settings and is reported
    [InlineData(6, false, 1, false, false)] // no settings stored: the fields are omitted
    public void BlockSettingsReachJsonAndDxfOnlyWhenStored(int units, bool explodable, int scaling,
        bool damagedDescription, bool stored)
    {
        byte[] payload = BuildBlock(2018, BlockReferences, name: "Door", description: "Door1",
            descriptionLength: damagedDescription ? 6 : null, scaling: stored ? scaling : null, units: units,
            explodable: explodable);
        var doc = OpenDrawing(payload);
        var block = Assert.Single(doc.Blocks);
        Assert.Equal(damagedDescription ? null : "Door1", block.Description);
        Assert.Equal(damagedDescription, doc.Diagnostics.Any(d => d.Contains("description", StringComparison.Ordinal)));

        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        var jsonBlock = parsed.RootElement.GetProperty("blocks")[0];
        if (stored)
        {
            Assert.Equal(units, jsonBlock.GetProperty("insertionUnits").GetInt32());
            Assert.Equal(explodable, jsonBlock.GetProperty("isExplodable").GetBoolean());
            Assert.Equal(scaling, jsonBlock.GetProperty("scalingMode").GetInt32());
        }
        else
        {
            Assert.False(jsonBlock.TryGetProperty("insertionUnits", out _));
            Assert.False(jsonBlock.TryGetProperty("isExplodable", out _));
            Assert.False(jsonBlock.TryGetProperty("scalingMode", out _));
        }

        using var output = new MemoryStream();
        DwgDxfExporter.WriteDrawing(doc, output);
        output.Position = 0;
        var record = Assert.Single(DxfReader.Read(output).Records("BLOCK_RECORD"), r => r.Name == "Door");
        if (stored)
        {
            Assert.Equal(units, record.Int(70));
            Assert.Equal(explodable ? 1 : 0, record.Int(280));
            Assert.Equal(scaling, record.Int(281));
        }
        else
        {
            Assert.False(record.Has(70));
            Assert.False(record.Has(280));
            Assert.False(record.Has(281));
        }
    }

    [Fact]
    public void AMalformedDescriptionIsReportedAndFailsStrictMode()
    {
        const string message = "block 40 @4: the stored description cannot be read and is omitted.";
        byte[] damaged = BuildBlock(2018, BlockReferences, description: "Door type B", descriptionLength: 12);

        var doc = OpenDrawing(damaged);
        var block = Assert.Single(doc.Blocks);
        Assert.Null(block.Description);
        Assert.Equal([0x44UL, 0x45UL], block.OwnedEntityHandles);
        Assert.Equal(message, Assert.Single(doc.Diagnostics));
        var error = Assert.Throws<DwgException>(() => OpenDrawing(strict: true, damaged));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);

        // An empty description is not damaged and produces no diagnostic, even in strict mode.
        var empty = OpenDrawing(strict: true, BuildBlock(2018, BlockReferences, description: ""));
        Assert.Empty(empty.Diagnostics);
        Assert.Null(Assert.Single(empty.Blocks).Description);
    }

    [Theory]
    [MemberData(nameof(RecordLayouts))]
    public void BlockRecordFieldsAndReferencesAreReadInStoredOrder(int year, bool hasExtensionDictionary, bool flag64)
    {
        var record = ParseBlock(year, BlockReferences, hasExtensionDictionary, flag64);

        var info = record.Info;
        Assert.Equal(Block, info.Handle);
        Assert.Equal("*U", info.Name);
        Assert.True(info.IsAnonymous);
        Assert.True(info.HasAttributes);
        Assert.False(info.IsXref);
        Assert.False(info.IsXrefOverlay);
        Assert.False(info.IsLoaded);
        Assert.Null(info.XrefPath);
        Assert.Null(info.Description);
        Assert.Equal(new DwgPoint3D(1, -2.5, 0), info.BasePoint);
        Assert.Equal([0x44UL, 0x45UL], info.OwnedEntityHandles);
        Assert.Equal(Layout, info.LayoutHandle);

        Assert.True(record.IsComplete);
        Assert.True(record.IsXrefDependent);
        Assert.Equal(Control, record.CommonHandles.Owner!.Value.Target);
        Assert.Equal(hasExtensionDictionary, record.CommonHandles.ExtensionDictionary is not null);
        Assert.Equal(new HandleReference(3, 0x43, HandleReferenceKind.HardOwner), record.BeginBlock);
        Assert.Equal([0x44UL, 0x45UL], record.OwnedEntities.Select(r => r.Target));
        Assert.Equal(new HandleReference(3, 0x46, HandleReferenceKind.HardOwner), record.EndBlock);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
        Assert.Equal(new HandleReference(5, Layout, HandleReferenceKind.HardPointer), record.Layout);
    }

    [Theory]
    [InlineData((byte)0, false, false)]
    [InlineData((byte)0, false, true)]
    [InlineData((byte)0, true, false)]
    [InlineData((byte)0, true, true)]
    [InlineData((byte)1, true, false)] // stored in paper space
    [InlineData((byte)1, true, true)]
    [InlineData((byte)2, false, false)] // stored in model space
    [InlineData((byte)2, false, true)]
    public void ModelOwnerList_RejectsForeignOwnerEvenWhenLineBodyIsTruncated(byte entityMode, bool foreign, bool truncated)
    {
        // R2010 leaves unlisted records to the DXF writer's independent owner-list check.
        const int year = 2010;
        var stream = PolylineVertexOrderTests.NewObjectStream();
        int blockOffset = stream.BytesUsed;
        byte[] payload = BuildBlock(year, [(5, 0), (3, 0), (3, 0x44), (3, 0x45), (3, 0x46), (5, 0)],
            insertCount: 0, name: "*Model_Space");
        stream.WriteRecord(w =>
        {
            foreach (byte value in payload) w.WriteRawByte(value);
        }, handleSizeBytes: 2);
        int first = AppendLine(0x44, Block, 1, false);
        int second = AppendLine(0x45, foreign ? 0x41UL : Block, 2, truncated, entityMode);
        new EntityRecordBuilder(year, 0x05, 0x46, Block).Build().AppendTo(stream);
        AppendLine(0x47, Block, 3, false);
        var document = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, handles:
            [.. HandleMapTests.CheckedBlock((Block, blockOffset), (4, first - blockOffset), (1, second - first)),
                .. HandleMapTests.CheckedBlock()], magic: "AC1024");
        Assert.True(document.HandleMap!.IsComplete);
        Assert.Contains(document.Objects, o => o.Handle == 0x45);
        Assert.Equal(!truncated, document.Entities.Any(e => e.Handle == 0x45));
        Assert.Contains(document.Entities, e => e.Handle == 0x47);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, output);
        output.Position = 0;
        var lines = DxfReader.Read(output).Entities.Where(e => e.Type == "LINE").ToArray();
        Assert.Contains(lines, e => e.Handle == 0x44 && e.Point(10).X == 1);
        Assert.Equal(foreign, lines.Any(e => e.Handle == 0x47 && e.Point(10).X == 3));
        Assert.Equal(!foreign, result.Skipped.Any(e => e.Handle == 0x47 && e.Reason == DwgDxfSkipReason.Erased));

        int AppendLine(ulong handle, ulong owner, double x, bool noBody, byte mode = 0)
        {
            int offset = stream.BytesUsed;
            var line = new EntityRecordBuilder(year, 0x13, handle, owner, entityMode: mode);
            if (!noBody)
            {
                line.Body.WriteBit(true); // zero Z
                line.Body.WriteRawDouble(x);
                line.Body.WriteTwoBits(0); // end X equals start X
                line.Body.WriteRawDouble(0);
                line.Body.WriteTwoBits(0); // end Y equals start Y
                line.Body.WriteBit(true); // default thickness
                line.Body.WriteBit(true); // default extrusion
            }
            line.Build().AppendTo(stream);
            return offset;
        }
    }

    [Theory]
    [InlineData(3, 0x45, 2, true, 2)] // intact list
    [InlineData(3, 0x45, 1, false, 2)] // only the stored count changes; the next handle is a LINE, not ENDBLK
    [InlineData(7, 0x45, 2, false, 2)] // invalid reference
    [InlineData(3, 0, 2, false, 2)] // null slot within the list
    [InlineData(3, 0x46, 2, false, 2)] // points to the closing ENDBLK
    [InlineData(3, 0x44, 2, false, 2)] // repeated line
    [InlineData(3, 0x49, 2, true, 2)] // readable handle, but no corresponding member
    [InlineData(3, 0, 0, true, 1)] // an explicitly empty list still proves absence
    public void ModelOwnerList_OnlyProvesAbsenceWhenConsistent(byte secondCode, ulong secondTarget, byte ownedCount,
        bool complete, int written)
    {
        const int year = 2010;
        const ulong mapped = 0x44, recovered = 0x45, end = 0x46;
        (byte, ulong)[] owned = ownedCount == 0 ? [] : [(3, mapped), (secondCode, secondTarget)];
        byte[] payload = BuildBlock(year, [(5, 0), (3, 0), .. owned, (3, end), (5, 0)],
            ownedCount: ownedCount, insertCount: 0, name: "*Model_Space");
        var stream = PolylineVertexOrderTests.NewObjectStream();
        int blockOffset = stream.BytesUsed;
        stream.WriteRecord(w =>
        {
            foreach (byte value in payload)
                w.WriteRawByte(value);
        }, handleSizeBytes: 2);
        WriteLine(recovered, 2);
        int lineOffset = stream.BytesUsed;
        WriteLine(mapped, 1);
        new EntityRecordBuilder(year, 0x05, end, Block).Build().AppendTo(stream);
        byte[] handles = [.. HandleMapTests.CheckedBlock((Block, blockOffset), (mapped - Block, lineOffset - blockOffset)),
            .. HandleMapTests.CheckedBlock()];
        var document = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, handles: handles, magic: "AC1024");
        Assert.True(document.HandleMap!.IsComplete);
        Assert.Equal([Block, mapped], document.HandleMap.Entries.Select(e => e.Handle));
        Assert.Equal([recovered, mapped], document.Entities.Where(e => e.Kind == DwgEntityKind.Line).Select(e => e.Handle));

        using var output = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, output);
        Assert.Equal(written, result.Written);
        Assert.Equal(1, result.Merged);
        output.Position = 0;
        var lines = DxfReader.Read(output).Entities.Where(e => e.Type == "LINE").ToArray();
        Assert.Equal(written, lines.Length);
        Assert.Equal((mapped, 1d), (lines[0].Handle, lines[0].Point(10).X));
        if (written == 2)
        {
            Assert.Equal((recovered, 2d), (lines[1].Handle, lines[1].Point(10).X));
            Assert.Empty(result.Skipped);
        }
        else
        {
            var skipped = Assert.Single(result.Skipped);
            Assert.Equal((recovered, DwgDxfSkipReason.Erased), (skipped.Handle, skipped.Reason));
        }

        var block = Assert.Single(document.Blocks);
        Assert.Equal(complete, block.HasOwnedEntityList);
        Assert.Equal(owned.Take(ownedCount).Where(r => r.Item1 != 7 && r.Item2 != 0).Select(r => r.Item2), block.OwnedEntityHandles);
        if (!complete)
            Assert.Contains(document.Diagnostics, d => d.Contains("owner list", StringComparison.Ordinal));
        else
            Assert.Empty(document.Diagnostics);

        void WriteLine(ulong handle, double x)
        {
            var line = new EntityRecordBuilder(year, 0x13, handle, Block);
            line.Body.WriteBit(true); // Z coordinates are zero
            line.Body.WriteRawDouble(x);
            line.Body.WriteTwoBits(0); // end X equals start X
            line.Body.WriteRawDouble(0);
            line.Body.WriteTwoBits(3);
            line.Body.WriteRawDouble(1); // end Y
            line.Body.WriteBit(true); // zero thickness
            line.Body.WriteBit(true); // default extrusion
            line.Build().AppendTo(stream);
        }
    }

    [Theory]
    [MemberData(nameof(ReferenceStates))]
    public void ExternalReferenceKeepsItsPathAndFlags(int year, bool overlay, bool unloaded)
    {
        var record = ParseBlock(year, [(5, 0), (3, 0x43), (3, 0x46), (4, 0x47), (4, 0x48), (5, 0)],
            xrefPath: "R.dwg", overlay: overlay, unloaded: unloaded);

        Assert.True(record.IsComplete);
        Assert.True(record.Info.IsXref);
        Assert.Equal(overlay, record.Info.IsXrefOverlay);
        Assert.Equal(!unloaded, record.Info.IsLoaded);
        Assert.Equal("R.dwg", record.Info.XrefPath);
        Assert.Equal(new DwgPoint3D(1, -2.5, 0), record.Info.BasePoint);
        Assert.Empty(record.Info.OwnedEntityHandles);
        Assert.Equal([0x47UL, 0x48UL], record.Inserts.Select(r => r.Target));
        Assert.Null(record.Info.LayoutHandle);
        Assert.True(record.Layout!.Value.IsNull);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void AnOrdinaryBlockIsNotReportedAsLoaded(int year)
    {
        Assert.False(ParseBlock(year, BlockReferences).Info.IsLoaded);
        Assert.False(ParseBlock(year, BlockReferences, unloaded: true).Info.IsLoaded);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void RelativeAndNullReferencesAreResolved(int year)
    {
        var record = ParseBlock(year,
            [(5, 0), (6, 0), (10, 4), (3, 0), (12, 1), (4, 0x47), (4, 0x48), (5, Layout)]);

        Assert.Equal(0x41UL, record.BeginBlock!.Value.Target);
        Assert.Equal(2, record.OwnedEntities.Count);
        Assert.Equal([0x44UL], record.Info.OwnedEntityHandles);
        Assert.Equal(0x3FUL, record.EndBlock!.Value.Target);
        Assert.Equal(Layout, record.Info.LayoutHandle);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ADanglingLayoutIsKeptOnlyAsAStoredReference(int year)
    {
        var record = ParseBlock(year, [.. BlockReferences[..^1], (5, 0x99)]);

        Assert.True(record.IsComplete);
        Assert.Equal(0x99UL, record.Layout!.Value.Target);
        Assert.Null(record.Info.LayoutHandle);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void MissingReferencesKeepTheDataAndTheReferencesBeforeTheGap(int year)
    {
        for (int count = 0; count < BlockReferences.Length; count++)
        {
            var record = ParseBlock(year, BlockReferences[..count]);

            Assert.False(record.IsComplete);
            Assert.Equal("*U", record.Info.Name);
            Assert.Equal(count > 1, record.BeginBlock is not null);
            Assert.Equal(count > 3 ? 2 : 0, record.OwnedEntities.Count);
            Assert.False(record.Info.HasOwnedEntityList); // the readable prefix is not evidence of absence
            Assert.Equal(count > 4, record.EndBlock is not null);
            Assert.Equal(count > 6 ? 2 : 0, record.Inserts.Count);
            Assert.Null(record.Layout);
            Assert.Null(record.Info.LayoutHandle);
        }
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void AnOwnedCountLargerThanTheRecordReturnsNoEntities(int year)
    {
        var record = ParseBlock(year, BlockReferences, ownedCount: 200);

        Assert.False(record.IsComplete);
        Assert.Equal(0x43UL, record.BeginBlock!.Value.Target);
        Assert.Empty(record.Info.OwnedEntityHandles);
        Assert.False(record.Info.HasOwnedEntityList);
        Assert.Null(record.EndBlock);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ControlSeparatesTheListedRecordsFromModelAndPaperSpace(int year)
    {
        // Drawings saved by AutoCAD can hold a null reference inside the list.
        var control = ParseControl(year, count: 3, (2, 0x40), (2, 0), (2, 0x41), (3, 0x1F), (3, 0x20));

        Assert.True(control.IsComplete);
        Assert.Equal(Control, control.Handle);
        Assert.Equal([0x40UL, 0x41UL], control.Records.Select(r => r.Target));
        Assert.Equal(new HandleReference(3, 0x1F, HandleReferenceKind.HardOwner), control.ModelSpace);
        Assert.Equal(new HandleReference(3, 0x20, HandleReferenceKind.HardOwner), control.PaperSpace);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ADamagedControlKeepsTheReferencesBeforeTheGap(int year)
    {
        var noSpaces = ParseControl(year, count: 1, (2, 0x40));
        Assert.False(noSpaces.IsComplete);
        Assert.Single(noSpaces.Records);
        Assert.Null(noSpaces.ModelSpace);

        var noPaper = ParseControl(year, count: 1, (2, 0x40), (3, 0x1F));
        Assert.False(noPaper.IsComplete);
        Assert.Equal(0x1FUL, noPaper.ModelSpace!.Value.Target);
        Assert.Null(noPaper.PaperSpace);

        var badCount = ParseControl(year, count: 200, (2, 0x40), (3, 0x1F), (3, 0x20));
        Assert.False(badCount.IsComplete);
        Assert.Empty(badCount.Records);
        Assert.Null(badCount.ModelSpace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ContradictoryOrDuplicateSpaceTargetsFallBackToTheUnambiguousNames(bool swapped)
    {
        var control = swapped
            ? ParseControl(2018, count: 2, (2, 0x40), (2, 0x41), (3, 0x31), (3, 0x30))
            : ParseControl(2018, count: 2, (2, 0x40), (2, 0x41), (3, 0x30), (3, 0x30));
        var table = new BlockTable(control,
        [
            Record(0x30, "*Model_Space"), Record(0x31, "*Paper_Space"),
            Record(0x40, "Door"), Record(0x41, "Other"),
        ]);

        Assert.True(control.IsComplete);
        Assert.Equal(0x30UL, table.ModelSpaceHandle);
        Assert.Equal(0x31UL, table.PaperSpaceHandle);
        Assert.Equal(DwgSpace.Model, table.SpaceOf(0x30));
        Assert.Equal(DwgSpace.Paper, table.SpaceOf(0x31));
    }

    [Fact]
    public void ControlDecidesTheSpacesEvenWhenTheNamesDisagree()
    {
        var table = new BlockTable(
            ParseControl(2018, count: 3, (2, 0x30), (2, 0x31), (2, 0x32), (3, 0x1F), (3, 0x20)),
            [
                Record(0x30, "*Model_Space"), Record(0x31, "*Paper_Space", layout: 0x51), Record(0x32, "Door"),
                Record(0x1F, "Renamed", layout: 0x50), Record(0x20, "*Paper_Space", layout: 0x52),
            ]);

        Assert.Equal(0x1FUL, table.ModelSpaceHandle);
        Assert.Equal(0x20UL, table.PaperSpaceHandle);
        Assert.Equal(DwgSpace.Model, table.SpaceOf(0x1F));
        Assert.Equal(DwgSpace.Paper, table.SpaceOf(0x20));
        Assert.Equal(DwgSpace.Paper, table.SpaceOf(0x31)); // the sheet of another layout
        Assert.Equal(DwgSpace.BlockDefinition, table.SpaceOf(0x30));
        Assert.Equal(DwgSpace.BlockDefinition, table.SpaceOf(0x32));
        Assert.Equal(DwgSpace.Unknown, table.SpaceOf(0x99));
        Assert.Equal("Door", table.Find(0x32)!.Info.Name);
        Assert.Null(table.Find(0x99));
    }

    [Theory]
    [InlineData(false, 0, 0)] // no control object
    [InlineData(true, 0, 0)] // null references
    [InlineData(true, 0x98, 0x99)] // dangling references
    public void NamesAreUsedWhenTheControlDoesNotLeadToARecord(bool hasControl, ulong model, ulong paper)
    {
        var control = hasControl ? ParseControl(2018, count: 0, (3, model), (3, paper)) : null;
        var table = new BlockTable(control,
            [Record(0x30, "Door"), Record(0x31, "*PAPER_SPACE0"), Record(0x20, "*Paper_Space"), Record(0x1F, "*MODEL_SPACE")]);

        Assert.Equal(0x1FUL, table.ModelSpaceHandle);
        Assert.Equal(0x20UL, table.PaperSpaceHandle);
        Assert.Equal(DwgSpace.Model, table.SpaceOf(0x1F));
        Assert.Equal(DwgSpace.Paper, table.SpaceOf(0x20));
        Assert.Equal(DwgSpace.Paper, table.SpaceOf(0x31));
        Assert.Equal(DwgSpace.BlockDefinition, table.SpaceOf(0x30));
    }

    [Fact]
    public void ANameSharedBySeveralSheetsDoesNotDecideTheActiveOne()
    {
        var table = new BlockTable(null,
            [Record(0x1F, "*Model_Space"), Record(0x20, "*Paper_Space"), Record(0x21, "*Paper_Space")]);

        Assert.Equal(0x1FUL, table.ModelSpaceHandle);
        Assert.Null(table.PaperSpaceHandle);
        Assert.Equal(DwgSpace.Paper, table.SpaceOf(0x20));
        Assert.Equal(DwgSpace.Paper, table.SpaceOf(0x21));
    }

    [Fact]
    public void ABlockWithUnreadableReferencesIsKeptAndReported()
    {
        const string message = "block 40 @4: not all handle references could be read.";
        byte[] damaged = BuildBlock(2018, BlockReferences[..^1]);

        var doc = OpenDrawing(damaged);

        Assert.Equal(Block, Assert.Single(doc.Blocks).Handle);
        Assert.Equal(message, Assert.Single(doc.Diagnostics));
        var error = Assert.Throws<DwgException>(() => OpenDrawing(strict: true, damaged));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Empty(OpenDrawing(strict: true, BuildBlock(2018, BlockReferences)).Diagnostics);
    }

    [Fact]
    public void AControlWithUnreadableReferencesIsKeptAndReported()
    {
        const string message = "block control 1 @4: not all handle references could be read.";
        byte[] damaged = BuildControl(2018, count: 1, (2, Block), (3, 0x1F));

        var doc = OpenDrawing(damaged);

        Assert.Equal(0x1FUL, doc.BlockTable.Control!.ModelSpace!.Value.Target);
        Assert.Equal(message, Assert.Single(doc.Diagnostics));
        var error = Assert.Throws<DwgException>(() => OpenDrawing(strict: true, damaged));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Empty(OpenDrawing(strict: true, BuildControl(2018, count: 1, (2, Block), (3, 0x1F), (3, 0x20))).Diagnostics);
    }

    /// <summary>An incremental save appends the new copy of a record and leaves the replaced one in the stream.</summary>
    [Fact]
    public void ReplacedCopiesOfBlocksAndTheControlAreLeftOut()
    {
        var doc = OpenDrawing(
            strict: true,
            BuildControl(2018, count: 0, (3, 0x1F), (3, 0x41)),
            BuildBlock(2018, BlockReferences[..^1], name: "Old"), // damaged, but no longer part of the drawing
            BuildBlock(2018, BlockReferences, name: "Other", handle: 0x41),
            BuildBlock(2018, BlockReferences, name: "New"),
            BuildControl(2018, count: 0, (3, 0x1F), (3, Block)));

        Assert.Equal([(0x41UL, "Other"), (Block, "New")], doc.Blocks.Select(b => (b.Handle, b.Name)));
        Assert.Equal(Block, doc.BlockTable.PaperSpaceHandle);
    }

    [Fact]
    public void ReplacedCopiesOfLayoutsAreLeftOut()
    {
        static byte[] Layout(ulong handle, string name) => BuildObject(2018, LayoutParser.LayoutTypeCode, handle,
            hasExtensionDictionary: false, _ => { }, [string.Empty, string.Empty, string.Empty, string.Empty, name], []);

        var doc = OpenDrawing(strict: true, Layout(0x60, "Old"), Layout(0x61, "Other"), Layout(0x60, "New"));

        Assert.Equal([(0x61UL, "Other"), (0x60UL, "New")], doc.Layouts.Select(l => (l.Handle, l.Name)));
    }

    [Fact]
    public void SpacesStayUnknownWithoutControlAndNames()
    {
        var table = new BlockTable(null, [Record(0x30, "Door")]);

        Assert.Null(table.ModelSpaceHandle);
        Assert.Null(table.PaperSpaceHandle);
        Assert.Empty(BlockTable.Empty.Records);
        Assert.Null(BlockTable.Empty.ModelSpaceHandle);
    }

    [Theory]
    [InlineData("primitives-ac1018.dwg")]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void SampleDrawingLinksBothSpacesToTheirEntities(string file)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(file));
        var table = doc.BlockTable;

        Assert.Equal(["*Model_Space", "*Paper_Space"], doc.Blocks.Select(b => b.Name));
        var model = table.Find(table.ModelSpaceHandle!.Value)!.Info;
        var paper = table.Find(table.PaperSpaceHandle!.Value)!.Info;
        Assert.Equal("*Model_Space", model.Name);
        Assert.Equal("*Paper_Space", paper.Name);
        Assert.Equal(["LINE", "ARC", "CIRCLE", "POINT"], TypeNames(doc, model.OwnedEntityHandles));
        Assert.Equal(["VIEWPORT"], TypeNames(doc, paper.OwnedEntityHandles));
        Assert.Equal(doc.Layouts.Single(l => l.IsModelSpace).Handle, model.LayoutHandle);
        Assert.Equal(doc.Layouts.Single(l => !l.IsModelSpace).Handle, paper.LayoutHandle);
    }

    [Fact]
    public void SampleDrawingSeparatesABlockDefinitionFromTheSpaces()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("nonzero-block-base-ac1032.dwg"));

        var marker = Assert.Single(doc.Blocks, b => b.Name == "Marker");
        Assert.Equal(["LINE"], TypeNames(doc, marker.OwnedEntityHandles));
        Assert.Null(marker.LayoutHandle);
        Assert.Equal(DwgSpace.BlockDefinition, doc.BlockTable.SpaceOf(marker.Handle));
        Assert.Equal([marker.Handle], doc.BlockTable.Control!.Records.Select(r => r.Target));
        Assert.Equal(["INSERT", "INSERT"], TypeNames(doc, doc.BlockTable.Find(marker.Handle)!.Inserts.Select(r => r.Target)));
    }

    /// <summary>Control, block, layout and entity records describe the same ownership from both sides.</summary>
    [SkippableFact]
    public void BlockTablesOfAvailableDrawingsAreConsistent()
    {
        var releases = new HashSet<int>();
        foreach (string file in TestFiles.DwgFiles())
        {
            DwgDocument doc;
            try
            {
                doc = DwgDocument.Open(file);
            }
            catch (DwgUnsupportedVersionException)
            {
                continue;
            }

            if (doc.Version.Magic is "AC1012" or "AC1014") continue; // layouts are not read yet (#30)
            releases.Add(doc.Version.Year);
            Assert.DoesNotContain(doc.Diagnostics, d => d.StartsWith("block", StringComparison.Ordinal));
            var typeCodes = new Dictionary<ulong, ushort>();
            foreach (var info in doc.Objects)
            {
                typeCodes.TryAdd(info.Handle, info.TypeCode);
            }

            var table = doc.BlockTable;
            var control = Assert.IsType<BlockControl>(table.Control);
            var header = doc.HeaderVariables!.Handles;
            Assert.True(control.IsComplete);
            Assert.Equal(header.BlockControl, control.Handle);
            Assert.Equal(header.ModelSpaceBlockRecord, table.ModelSpaceHandle);
            Assert.Equal(header.PaperSpaceBlockRecord, table.PaperSpaceHandle);
            Assert.Equal(
                table.Records.Select(r => r.Info.Handle).Order(),
                control.Records.Append(control.ModelSpace!.Value).Append(control.PaperSpace!.Value).Select(r => r.Target).Order());

            var ownerByEntity = new Dictionary<ulong, ulong>();
            foreach (var record in table.Records)
            {
                ulong handle = record.Info.Handle;
                Assert.True(record.IsComplete);
                Assert.Equal(control.Handle, record.CommonHandles.Owner!.Value.Target);
                Assert.Equal(0x04, typeCodes[record.BeginBlock!.Value.Target]);
                Assert.Equal(0x05, typeCodes[record.EndBlock!.Value.Target]);
                Assert.Equal(record.Layout!.Value.TargetOrNull, record.Info.LayoutHandle);
                Assert.Equal(record.Info.LayoutHandle is not null, table.SpaceOf(handle) != DwgSpace.BlockDefinition);
                if (record.Info.LayoutHandle is ulong layout)
                {
                    Assert.Equal(handle, doc.Layouts.Single(l => l.Handle == layout).BlockHeaderHandle);
                }

                foreach (ulong owned in record.Info.OwnedEntityHandles)
                {
                    Assert.True(typeCodes.ContainsKey(owned));
                    ownerByEntity.Add(owned, handle); // throws when two blocks claim one entity
                }
            }

            foreach (var entity in doc.Entities)
            {
                ulong? owner = entity.CommonHandles!.Flags.EntityMode switch
                {
                    1 => table.PaperSpaceHandle,
                    2 => table.ModelSpaceHandle,
                    _ => entity.OwnerHandle,
                };

                // BLOCK and ENDBLK have their own references; vertices and attributes belong to another entity.
                if (entity.TypeCode is not (0x04 or 0x05) && owner is ulong o && table.Find(o) is not null)
                {
                    Assert.Equal(o, ownerByEntity.GetValueOrDefault(entity.Handle));
                }
                else
                {
                    Assert.DoesNotContain(entity.Handle, ownerByEntity.Keys);
                }
            }
        }

        Assert.Superset(new HashSet<int> { 2000, 2004, 2010, 2013, 2018 }, releases);
    }

    private static IEnumerable<string> TypeNames(DwgDocument doc, IEnumerable<ulong> handles) =>
        handles.Select(h => doc.Objects.Single(o => o.Handle == h).TypeName);

    private static BlockRecord Record(ulong handle, string name, ulong? layout = null) => new()
    {
        Info = new DwgBlockInfo { Handle = handle, Name = name, LayoutHandle = layout },
        CommonHandles = new ObjectHandles(),
    };

    /// <summary>Opens an R2018 drawing that holds only the given records.</summary>
    private static DwgDocument OpenDrawing(params byte[][] records) => OpenDrawing(strict: false, records);

    private static DwgDocument OpenDrawing(bool strict, params byte[][] records)
    {
        var stream = PolylineVertexOrderTests.NewObjectStream();
        foreach (byte[] record in records)
        {
            stream.WriteRecord(
                w =>
                {
                    foreach (byte b in record)
                    {
                        w.WriteRawByte(b);
                    }
                },
                handleSizeBytes: 2);
        }

        return PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, strict);
    }

    private static BlockRecord ParseBlock(
        int year, (byte, ulong)[] references, bool hasExtensionDictionary = false, bool flag64 = false,
        string? xrefPath = null, byte ownedCount = 2, byte insertCount = 2, bool overlay = false, bool unloaded = false)
    {
        byte[] payload = BuildBlock(year, references, hasExtensionDictionary, flag64, xrefPath, ownedCount, insertCount,
            overlay: overlay, unloaded: unloaded);
        return BlockRecordParser.Parse(
            Info(payload, BlockRecordParser.BlockRecordTypeCode, Block), payload, year, codepage: 30, KnownLayouts);
    }

    internal static byte[] BuildBlock(
        int year, (byte, ulong)[] references, bool hasExtensionDictionary = false, bool flag64 = false,
        string? xrefPath = null, byte ownedCount = 2, byte insertCount = 2, string name = "*U", ulong handle = Block,
        bool overlay = false, bool unloaded = false, string? description = "", int? descriptionLength = null,
        bool terminated = true, int? scaling = null, byte previewLength = 2, int units = 6, bool explodable = false,
        byte[]? preview = null, int? pathLength = null, bool previewWide = false, bool byteUnits = false,
        bool compactPreviewLength = false, uint? previewLengthTag = null)
    {
        (byte, ulong)[] all = hasExtensionDictionary
            ? [(4, Control), (3, 0x42), .. references]
            : [(4, Control), .. references];
        return BuildObject(year, BlockRecordParser.BlockRecordTypeCode, handle, hasExtensionDictionary, w =>
        {
            WriteInlineString(w, year, name);
            w.WriteBit(flag64);
            if (year < 2007 || !flag64)
            {
                w.WritePackedShortRaw(2); // xref index + 1
            }

            w.WriteBit(true); // xref dependent
            w.WriteBit(true); // anonymous
            w.WriteBit(true); // has attributes
            w.WriteBit(xrefPath is not null);
            w.WriteBit(overlay);
            w.WriteBit(unloaded); // set when an external reference is unloaded
            if (xrefPath is null)
            {
                w.WriteTwoBits(1);
                w.WriteRawByte(ownedCount);
            }

            w.WriteTwoBits(1); // base X = 1
            w.WriteTwoBits(0);
            w.WriteRawDouble(-2.5); // base Y
            w.WriteTwoBits(2); // base Z = 0
            WriteInlineString(w, year, xrefPath ?? string.Empty);
            for (int i = 0; i < insertCount; i++)
            {
                w.WriteRawByte(1); // each non-zero byte stands for one INSERT
            }

            if (terminated)
            {
                w.WriteRawByte(0);
            }

            if (description is null)
            {
                w.WritePackedShortRaw(2); // declares two bytes, only one present before the handles
                w.WriteRawByte(65);
                return;
            }
            WriteInlineString(w, year, description);
            if (scaling is not int mode)
            {
                w.WriteTwoBits(previewLengthTag ?? 2); // no preview or settings
                return;
            }
            if (compactPreviewLength)
            {
                w.WriteTwoBits(2); // compact zero has no length payload
            }
            else if (previewWide)
            {
                w.WriteTwoBits(0); // full-width length
                w.WriteRawUInt32(previewLength);
            }
            else
            {
                w.WriteTwoBits(previewLengthTag ?? 1);
                w.WriteRawByte(previewLength);
            }

            foreach (byte value in preview ?? new byte[] { 123, 234 })
            {
                w.WriteRawByte(value);
            }

            if (!byteUnits)
            {
                w.WritePackedShortRaw((ushort)units);
            }
            else if (units == 0)
            {
                w.WriteTwoBits(2); // the shortest form, as stored by AutoCAD
            }
            else
            {
                w.WriteTwoBits(1);
                w.WriteRawByte((byte)units);
            }

            w.WriteBit(explodable);
            w.WriteRawByte((byte)mode);
        }, [name, xrefPath ?? string.Empty, description ?? string.Empty], all,
            pathLength is null && descriptionLength is null ? null
                : new[] { name.Length, pathLength ?? (xrefPath ?? string.Empty).Length,
                    descriptionLength ?? (description ?? string.Empty).Length });
    }

    private static BlockControl ParseControl(int year, byte count, params (byte, ulong)[] references)
    {
        byte[] payload = BuildControl(year, count, references);
        return BlockControl.Parse(Info(payload, BlockControl.TypeCode, Control), payload, year, codepage: 30);
    }

    internal static byte[] BuildControl(int year, byte count, params (byte, ulong)[] references) =>
        BuildObject(year, BlockControl.TypeCode, Control, hasExtensionDictionary: false, w =>
        {
            w.WriteTwoBits(1);
            w.WriteRawByte(count);
        }, [], [(4, 0), .. references]);

    private static DwgObjectInfo Info(byte[] payload, ushort typeCode, ulong handle) => new()
    {
        StreamOffset = 0,
        SizeBytes = (uint)payload.Length,
        TypeCode = typeCode,
        Handle = handle,
        StreamHandle = new DwgHandle(0, 1, handle),
        BitsStart = 0,
        BitsLength = payload.Length,
    };

    private static void WriteInlineString(RecordBitWriter w, int year, string text)
    {
        if (year < 2007)
        {
            w.WritePackedShortRaw((ushort)text.Length);
            foreach (char c in text)
            {
                w.WriteRawByte((byte)c);
            }
        }
    }

    internal static byte[] BuildObject(int year, ushort typeCode, ulong handle, bool hasExtensionDictionary,
        Action<RecordBitWriter> writeBody, string[] strings, (byte Code, ulong Value)[] references,
        int[]? declaredLengths = null)
    {
        var w = new RecordBitWriter();
        int sizeBit = 0;
        if (year >= 2010)
        {
            w.WriteRawByte(0); // two-byte handle stream size, patched below
            w.WriteRawByte(0);
            w.WriteTwoBits(0);
            w.WriteRawByte((byte)typeCode);
        }
        else
        {
            w.WritePackedShortRaw(typeCode);
            sizeBit = w.BitsUsed;
            w.WriteRawUInt32(0); // object data size, patched below
        }

        w.WriteHandle(0, 1, handle);
        w.WriteTwoBits(2); // no extended data
        w.WriteTwoBits(2); // no reactors
        w.WriteBit(!hasExtensionDictionary);
        if (year >= 2013)
        {
            w.WriteBit(false); // no AcDs data
        }

        writeBody(w);
        if (year >= 2007)
        {
            int stringStart = w.BitsUsed;
            foreach (var (text, index) in strings.Select((text, index) => (text, index)))
            {
                w.WritePackedShortRaw((ushort)(declaredLengths?[index] ?? text.Length));
                foreach (char c in text)
                {
                    w.WriteRawByte((byte)c);
                    w.WriteRawByte(0);
                }
            }

            int stringBits = w.BitsUsed - stringStart;
            if (stringBits > 0)
            {
                w.WriteRawByte((byte)stringBits);
                w.WriteRawByte((byte)(stringBits >> 8));
            }

            w.WriteBit(stringBits > 0);
        }

        int dataEnd = w.BitsUsed;
        foreach (var (code, value) in references)
        {
            byte count = 0;
            while (count < 8 && value >> (8 * count) != 0)
            {
                count++;
            }

            w.WriteHandle(code, count, value);
        }

        if (year >= 2010)
        {
            int handleBits = w.BytesUsed * 8 - dataEnd;
            w.PatchRawByte(0, (byte)(0x80 | (handleBits & 0x7F)));
            w.PatchRawByte(1, (byte)(handleBits >> 7));
        }
        else
        {
            w.PatchRawUInt32(sizeBit, (uint)dataEnd);
        }

        return w.ToArray();
    }
}
