using System.Text.Json;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>LEADER and MULTILEADER records, synthetic and from the public drawings.</summary>
public class LeaderEntityTests
{
    private const ushort Leader = 0x2D;
    private const ushort ClassCode = 503;
    private const string MultiLeader = "MULTILEADER";

    public static TheoryData<int> Years => new() { 2004, 2010, 2013, 2018 };

    public static TheoryData<string> Fixtures =>
        new() { "leaders-ac1015.dwg", "leaders-ac1018.dwg", "leaders-ac1024.dwg", "leaders-ac1027.dwg", "leaders-ac1032.dwg" };

    [Theory]
    [MemberData(nameof(Years))]
    public void ALeaderDecodesEveryStoredField(int year)
    {
        var messages = new List<string>();
        var record = LeaderRecord(year);
        var entity = record.Decode(report: messages.Add);

        Assert.Empty(messages);
        Assert.Equal(DwgEntityKind.Leader, entity.Kind);
        Assert.Equal([1.0, 1, 2, 3, 4, 5, 6], entity.Geometry!);
        var leader = Assert.IsType<DwgLeaderData>(entity.Leader);
        Assert.Equal((2, 1), (leader.AnnotationType, leader.PathType));
        Assert.Equal([new(1, 2, 3), new(4, 5, 6)], leader.Points);
        Assert.Equal(new DwgPoint3D(7, 8, 9), leader.Origin);
        Assert.Equal(new DwgPoint3D(0, 0, -1), leader.Extrusion);
        Assert.Equal(new DwgPoint3D(0, 1, 0), leader.XDirection);
        Assert.Equal(new DwgPoint3D(10, 11, 12), leader.BlockOffset);
        Assert.Equal(new DwgPoint3D(13, 14, 15), leader.AnnotationOffset);
        Assert.Equal(year < 2010 ? 2.5 : null, leader.TextBoxHeight);
        Assert.Equal(year < 2010 ? 40.5 : null, leader.TextBoxWidth);
        Assert.True(leader.IsHookLineOnXDirection);
        Assert.False(leader.HasArrowhead);
        Assert.Equal(0x1A1UL, leader.AnnotationHandle);
        Assert.Equal(0x1A2UL, leader.StyleHandle);

        var (reader, strings) = record.OpenBody();
        EntityDecoder.DecodeLeader(reader, strings, year, null, out _);
        Assert.Equal(strings.BodyEndBit, reader.PositionBit);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ALeaderWithoutAnnotationHasNoAnnotationHandle(int year)
    {
        var leader = LeaderRecord(year, annotationHandle: 0).Decode().Leader!;

        Assert.Null(leader.AnnotationHandle);
        Assert.Equal(0x1A2UL, leader.StyleHandle);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ALeaderWithAnUnexpectedTailKeepsItsPathAndReferences(int year)
    {
        foreach (string damage in (string[])["extra", "missing"])
        {
            var messages = new List<string>();
            var entity = LeaderRecord(year, damage: damage).Decode(report: messages.Add);

            Assert.Contains("LEADER fields after the path", Assert.Single(messages));
            Assert.Equal([1.0, 1, 2, 3, 4, 5, 6], entity.Geometry!);
            var leader = entity.Leader!;
            Assert.Equal((2, 1), (leader.AnnotationType, leader.PathType));
            Assert.Equal(2, leader.Points.Count);
            Assert.Null(leader.Origin);
            Assert.Null(leader.AnnotationOffset);
            Assert.Null(leader.TextBoxHeight);
            Assert.Null(leader.IsHookLineOnXDirection);
            Assert.Null(leader.HasArrowhead);
            Assert.Equal(0x1A1UL, leader.AnnotationHandle);
            Assert.Equal(0x1A2UL, leader.StyleHandle);
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ALeaderWithAnImplausiblePointCountIsRejected(int year)
    {
        foreach (uint count in (uint[])[400, 1_000_001, uint.MaxValue])
        {
            var record = LeaderRecord(year, pointCount: count);
            var ex = Assert.Throws<DwgException>(() => record.Decode());
            Assert.Contains("LEADER vertex count", ex.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void MissingLeaderReferencesAreReported(int year)
    {
        var messages = new List<string>();
        var leader = LeaderRecord(year, styleHandle: null).Decode(report: messages.Add).Leader!;

        Assert.Contains("references", Assert.Single(messages));
        Assert.Equal(0x1A1UL, leader.AnnotationHandle);
        Assert.Null(leader.StyleHandle);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnInvalidLeaderReferenceIsReported(int year)
    {
        var record = LeaderRecord(year, annotationCode: 7); // an unassigned reference code
        var messages = new List<string>();
        var entity = record.Decode(report: messages.Add);

        Assert.Contains("invalid object reference", Assert.Single(messages));
        Assert.Equal([1.0, 1, 2, 3, 4, 5, 6], entity.Geometry!);
        Assert.Null(entity.Leader!.AnnotationHandle);
        Assert.Equal(0x1A2UL, entity.Leader.StyleHandle);
        Assert.Throws<DwgException>(() => Open(record, strict: true));
        Assert.Empty(Open(LeaderRecord(year, annotationHandle: 0), strict: true).Diagnostics); // a stored null
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnInvalidMultiLeaderReferenceIsReportedWhicheverItIs(int year)
    {
        foreach (string content in (string[])["text", "block"])
        {
            var intact = new Variant { Content = content, Labels = ["A"] };
            _ = MultiLeaderRecord(year, intact);
            for (int i = 0; i < intact.HandleCount; i++)
            {
                var messages = new List<string>();
                var record = MultiLeaderRecord(year, new() { Content = content, Labels = ["A"], InvalidHandle = i });
                var leader = record.Decode(MultiLeader, messages.Add).MultiLeader!;

                Assert.Contains("invalid object reference", Assert.Single(messages));
                Assert.Single(References(leader), handle => handle is null);
            }
        }

        IEnumerable<ulong?> References(DwgMultiLeaderData leader)
        {
            var references = leader.Roots.SelectMany(root => root.Lines)
                .SelectMany(line => year >= 2010 ? [line.LinetypeHandle, line.ArrowheadHandle] : Array.Empty<ulong?>())
                .Append(leader.Text is { } text ? text.StyleHandle : leader.Block!.BlockHandle)
                .Concat([leader.StyleHandle, leader.LinetypeHandle, leader.ArrowheadHandle, leader.TextStyleHandle, leader.BlockHandle])
                .Concat((leader.Arrowheads ?? []).Select(arrowhead => arrowhead.ArrowheadHandle));
            return references.Concat(leader.BlockLabels.Select(label => label.AttributeDefinitionHandle));
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ALeaderWithIncompleteCommonReferencesIsReported(int year)
    {
        var record = LeaderRecord(year, ownerHandleLength: 15);

        var doc = Open(record);
        var entity = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Leader);

        Assert.Contains("references", Assert.Single(doc.Diagnostics));
        Assert.Equal([1.0, 1, 2, 3, 4, 5, 6], entity.Geometry!);
        Assert.Null(entity.Leader!.AnnotationHandle);
        Assert.Null(entity.Leader.StyleHandle);
        Assert.Throws<DwgException>(() => Open(record, strict: true));
    }

    [Fact]
    public void LeaderJsonHasEveryFieldAndOmitsAbsentOnes()
    {
        var old = Json(LeaderRecord(2004).Decode(), out _).GetProperty("leader");
        Assert.Equal(
            """{"annotationType":2,"pathType":1,"points":[[1,2,3],[4,5,6]],"origin":[7,8,9],"extrusion":[0,0,-1],"xDirection":[0,1,0],"blockOffset":[10,11,12],"annotationOffset":[13,14,15],"textBoxHeight":2.5,"textBoxWidth":40.5,"isHookLineOnXDirection":true,"hasArrowhead":false,"annotationHandle":"1A1","styleHandle":"1A2"}""",
            old.GetRawText());

        var recent = Json(LeaderRecord(2018).Decode(), out _).GetProperty("leader");
        Assert.False(recent.TryGetProperty("textBoxHeight", out _));
        Assert.False(recent.TryGetProperty("textBoxWidth", out _));

        var damaged = Json(LeaderRecord(2018, damage: "extra").Decode(), out _).GetProperty("leader");
        Assert.Equal(
            """{"annotationType":2,"pathType":1,"points":[[1,2,3],[4,5,6]],"annotationHandle":"1A1","styleHandle":"1A2"}""",
            damaged.GetRawText());
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ATextMultiLeaderDecodesEveryStoredField(int year)
    {
        var record = MultiLeaderRecord(year, new() { Content = "text" });
        var messages = new List<string>();
        var entity = record.Decode(MultiLeader, messages.Add);

        Assert.Empty(messages);
        Assert.Equal(DwgEntityKind.MultiLeader, entity.Kind);
        Assert.Null(entity.Geometry);
        Assert.Equal("{\\C1;Note}\\Pline 2", entity.Text);
        Assert.Equal("Note\nline 2", entity.PlainText);
        // The summary is one line, so the stored paragraph break is shown as an escape.
        Assert.Equal("MULTILEADER 50: 3 leader lines \"Note\\nline 2\"", entity.ToString());
        var leader = Assert.IsType<DwgMultiLeaderData>(entity.MultiLeader);
        bool r2010 = year >= 2010;

        // Roots and lines.
        Assert.Equal(2, leader.Roots.Count);
        var root = leader.Roots[0];
        Assert.True(root.IsContentValid);
        Assert.Equal(new DwgPoint3D(100, 101, 102), root.ConnectionPoint);
        Assert.Equal(new DwgPoint3D(103, 104, 105), root.Direction);
        Assert.Equal([new(new(106, 107, 108), new(109, 110, 111))], root.Breaks);
        Assert.Equal((0, 112.0), (root.LeaderIndex, root.LandingDistance));
        Assert.Equal(r2010 ? 1 : null, root.AttachmentDirection);
        Assert.Equal(2, root.Lines.Count);
        Assert.Equal((1, 212.0), (leader.Roots[1].LeaderIndex, leader.Roots[1].LandingDistance));
        Assert.Empty(leader.Roots[1].Breaks);
        var line = root.Lines[1];
        Assert.Equal([new(1, 2, 3), new(4, 5, 6)], line.Points);
        Assert.Equal(2, line.Breaks.Count);
        Assert.Equal(0, line.Breaks[0].SegmentIndex);
        Assert.Equal([new(new(10, 11, 12), new(13, 14, 15)), new(new(16, 17, 18), new(19, 20, 21))], line.Breaks[0].Breaks);
        Assert.Equal(1, line.Breaks[1].SegmentIndex);
        Assert.Equal([new(new(22, 23, 24), new(25, 26, 27))], line.Breaks[1].Breaks);
        Assert.Equal([0, 1, 2], leader.Roots.SelectMany(r => r.Lines).Select(l => l.LineIndex));
        Assert.Equal(r2010 ? 2 : null, line.LeaderType);
        Assert.Equal(r2010 ? new DwgStoredColor(0, 0xC3000005, 0) : null, line.Color);
        Assert.Equal(r2010 ? -2 : null, line.LineWeight);
        Assert.Equal(r2010 ? 3.25 : null, line.ArrowheadSize);
        Assert.Equal(r2010 ? 63u : null, line.OverrideFlags);
        ulong?[] lineHandles = r2010 ? [0x101, 0x201, 0x102, 0x202, 0x103, 0x203] : [null, null, null, null, null, null];
        Assert.Equal(lineHandles, leader.Roots.SelectMany(r => r.Lines).SelectMany(l => new[] { l.LinetypeHandle, l.ArrowheadHandle }));

        // Annotation context.
        Assert.Equal(2.5, leader.ContextScale);
        Assert.Equal(new DwgPoint3D(31, 32, 33), leader.ContentBasePoint);
        Assert.Equal((34.5, 35.5, 36.5), (leader.TextHeight, leader.ContextArrowheadSize, leader.LandingGap));
        Assert.Equal((1, 2, 3, 4), (leader.ContextLeftAttachment, leader.ContextRightAttachment,
            leader.ContextTextAlignment, leader.ContextBlockConnectionType));
        Assert.Equal(new DwgPoint3D(81, 82, 83), leader.BasePoint);
        Assert.Equal(new DwgPoint3D(84, 85, 86), leader.BaseDirection);
        Assert.Equal(new DwgPoint3D(87, 88, 89), leader.BaseVertical);
        Assert.True(leader.IsNormalReversed);
        Assert.Equal(r2010 ? 9 : null, leader.ContextTopAttachment);
        Assert.Equal(r2010 ? 10 : null, leader.ContextBottomAttachment);

        // Text content.
        Assert.Null(leader.Block);
        var text = leader.Text!;
        Assert.Equal("{\\C1;Note}\\Pline 2", text.Label);
        Assert.Equal(new DwgPoint3D(0, 0, 1), text.Normal);
        Assert.Equal(0x301UL, text.StyleHandle);
        Assert.Equal(new DwgPoint3D(41, 42, 43), text.Location);
        Assert.Equal(new DwgPoint3D(44, 45, 46), text.Direction);
        Assert.Equal((0.5, 47.5, 48.5, 1.25), (text.RotationRadians, text.Width, text.Height, text.LineSpacingFactor));
        Assert.Equal((2, 3, 5), (text.LineSpacingStyle, text.Alignment, text.FlowDirection));
        Assert.Equal(new DwgStoredColor(7, 0xC2010203, 1), text.Color);
        Assert.Equal(0x010203u, text.Color.Rgb);
        Assert.Equal(new DwgStoredColor(8, 0xC2040506, 3), text.BackgroundColor);
        Assert.Equal((1.5, 90u), (text.BackgroundScale, text.BackgroundTransparency));
        Assert.True(text.HasBackgroundFill);
        Assert.False(text.HasBackgroundMask);
        Assert.Equal(2, text.ColumnType);
        Assert.True(text.IsHeightAutomatic);
        Assert.Equal((49.5, 50.5), (text.ColumnWidth, text.ColumnGutter));
        Assert.False(text.IsColumnFlowReversed);
        Assert.Equal([51.5, 52.5], text.ColumnSizes);
        Assert.True(text.HasWordBreak);

        AssertEntityFields(leader, year);
        AssertBodyIsReadExactly(record, year);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ABlockMultiLeaderDecodesItsContentAndLabels(int year)
    {
        var record = MultiLeaderRecord(year, new() { Content = "block", Labels = ["first", "", "third"] });
        var messages = new List<string>();
        var entity = record.Decode(MultiLeader, messages.Add);

        Assert.Empty(messages);
        Assert.Null(entity.Text);
        Assert.Equal("MULTILEADER 50: 3 leader lines", entity.ToString());
        var leader = entity.MultiLeader!;
        Assert.Null(leader.Text);
        var block = leader.Block!;
        Assert.Equal(0x302UL, block.BlockHandle);
        Assert.Equal(new DwgPoint3D(0, 1, 0), block.Normal);
        Assert.Equal(new DwgPoint3D(61, 62, 63), block.Location);
        Assert.Equal(new DwgPoint3D(2, 3, 4), block.Scale);
        Assert.Equal(0.75, block.RotationRadians);
        Assert.Equal(new DwgStoredColor(9, 0xC1000000, 0), block.Color);
        Assert.Equal(Enumerable.Range(200, 16).Select(i => (double)i), block.Transform);

        Assert.Equal(["first", "", "third"], leader.BlockLabels.Select(label => label.Text));
        Assert.Equal([0, 1, 2], leader.BlockLabels.Select(label => label.Index));
        Assert.Equal([5.5, 6.5, 7.5], leader.BlockLabels.Select(label => label.Width));
        Assert.Equal([0x501UL, 0x502UL, 0x503UL], leader.BlockLabels.Select(label => label.AttributeDefinitionHandle));

        AssertEntityFields(leader, year);
        AssertBodyIsReadExactly(record, year);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AMultiLeaderWithoutContentKeepsItsLeaders(int year)
    {
        var record = MultiLeaderRecord(year, new() { Content = "none" });
        var entity = record.Decode(MultiLeader);

        Assert.Null(entity.Text);
        Assert.Null(entity.MultiLeader!.Text);
        Assert.Null(entity.MultiLeader.Block);
        Assert.Equal(2, entity.MultiLeader.Roots.Count);
        AssertEntityFields(entity.MultiLeader, year); // its references follow the lines directly
        AssertBodyIsReadExactly(record, year);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ImplausibleMultiLeaderCountsAreRejected(int year)
    {
        foreach (string what in (string[])["root", "landing break", "line", "point", "broken segment", "line break", "column", "block label"])
        {
            foreach (uint count in (uint[])[60_000, 1_000_001, uint.MaxValue])
            {
                var record = MultiLeaderRecord(year, new() { Content = "text", BadCount = (what, count) });
                var ex = Assert.Throws<DwgException>(() => record.Decode(MultiLeader));
                Assert.Contains($"MULTILEADER {what} count ({count})", ex.Message);
            }
        }
    }

    [Fact]
    public void AnImplausibleArrowheadCountIsRejectedBeforeR2010()
    {
        var record = MultiLeaderRecord(2004, new() { Content = "none", BadCount = ("arrowhead", 60_000) });

        var ex = Assert.Throws<DwgException>(() => record.Decode(MultiLeader));

        Assert.Contains("MULTILEADER arrowhead count (60000)", ex.Message);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AMultiLeaderThatDoesNotEndAtItsBodyEndIsRejected(int year)
    {
        foreach (string damage in (string[])["extra", "missing"])
        {
            var record = MultiLeaderRecord(year, new() { Content = "text", Damage = damage });
            var ex = Assert.Throws<DwgException>(() => record.Decode(MultiLeader));
            Assert.Contains("the end of the record body", ex.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void MissingMultiLeaderReferencesAreReported(int year)
    {
        var messages = new List<string>();
        var leader = MultiLeaderRecord(year, new() { Content = "text", OmitLastHandle = true })
            .Decode(MultiLeader, messages.Add).MultiLeader!;

        Assert.Contains("references", Assert.Single(messages));
        Assert.Equal(0x401UL, leader.StyleHandle);
    }

    [Fact]
    public void MultiLeaderJsonFollowsTheModel()
    {
        var entity = MultiLeaderRecord(2018, new() { Content = "text" }).Decode(MultiLeader);
        var json = Json(entity, out var messages);

        Assert.Empty(messages);
        Assert.Equal("MultiLeader", json.GetProperty("kind").GetString());
        Assert.False(json.TryGetProperty("geometry", out _));
        Assert.Equal("Note\nline 2", json.GetProperty("plainText").GetString());
        var leader = json.GetProperty("multiLeader");
        Assert.Equal(
            """{"isContentValid":true,"connectionPoint":[100,101,102],"direction":[103,104,105],"breaks":[{"start":[106,107,108],"end":[109,110,111]}],"leaderIndex":0,"landingDistance":112,"attachmentDirection":1,""",
            leader.GetProperty("roots")[0].GetRawText().Split("\"lines\"")[0]);
        Assert.Equal(
            """{"points":[[1,2,3],[4,5,6]],"breaks":[{"segmentIndex":0,"breaks":[{"start":[10,11,12],"end":[13,14,15]},{"start":[16,17,18],"end":[19,20,21]}]},{"segmentIndex":1,"breaks":[{"start":[22,23,24],"end":[25,26,27]}]}],"lineIndex":1,"leaderType":2,"color":{"colorIndex":0,"packedColor":3271557125,"rgb":5,"colorByte":0},"linetypeHandle":"102","lineWeight":-2,"arrowheadSize":3.25,"arrowheadHandle":"202","overrideFlags":63}""",
            leader.GetProperty("roots")[0].GetProperty("lines")[1].GetRawText());
        Assert.Equal(
            """{"label":"{\\C1;Note}\\Pline 2","normal":[0,0,1],"styleHandle":"301","location":[41,42,43],"direction":[44,45,46],"rotationRadians":0.5,"width":47.5,"height":48.5,"lineSpacingFactor":1.25,"lineSpacingStyle":2,"color":{"colorIndex":7,"packedColor":3254845955,"rgb":66051,"colorByte":1},"alignment":3,"flowDirection":5,"backgroundColor":{"colorIndex":8,"packedColor":3255043334,"rgb":263430,"colorByte":3},"backgroundScale":1.5,"backgroundTransparency":90,"hasBackgroundFill":true,"hasBackgroundMask":false,"columnType":2,"isHeightAutomatic":true,"columnWidth":49.5,"columnGutter":50.5,"isColumnFlowReversed":false,"columnSizes":[51.5,52.5],"hasWordBreak":true}""",
            leader.GetProperty("text").GetRawText());
        Assert.False(leader.TryGetProperty("block", out _));
        Assert.False(leader.TryGetProperty("arrowheads", out _));
        Assert.Equal(
            ["roots", "contextScale", "contentBasePoint", "textHeight", "contextArrowheadSize", "landingGap",
                "contextLeftAttachment", "contextRightAttachment", "contextTextAlignment", "contextBlockConnectionType",
                "text", "basePoint", "baseDirection", "baseVertical", "isNormalReversed", "contextTopAttachment",
                "contextBottomAttachment", "styleHandle", "overrideFlags", "leaderType", "lineColor", "linetypeHandle",
                "lineWeight", "hasLanding", "hasDogleg", "landingDistance", "arrowheadHandle", "arrowheadSize",
                "contentType", "textStyleHandle", "leftAttachment", "rightAttachment", "textAngleType",
                "textAlignmentType", "textColor", "hasTextFrame", "blockHandle", "blockColor", "blockScale",
                "blockRotationRadians", "blockConnectionType", "isAnnotative", "blockLabels", "isTextDirectionNegative",
                "textEditorAlignment", "textAttachmentPoint", "scale", "attachmentDirection", "topAttachment",
                "bottomAttachment", "isExtendedToText"],
            leader.EnumerateObject().Select(member => member.Name));
    }

    [Fact]
    public void BlockMultiLeaderJsonOmitsWhatTheReleaseDoesNotStore()
    {
        var leader = Json(
            MultiLeaderRecord(2004, new() { Content = "block", Labels = ["A"] }).Decode(MultiLeader), out _).GetProperty("multiLeader");

        Assert.Equal(
            """{"blockHandle":"302","normal":[0,1,0],"location":[61,62,63],"scale":[2,3,4],"rotationRadians":0.75,"color":{"colorIndex":9,"packedColor":3238002688,"rgb":0,"colorByte":0},"transform":[200,201,202,203,204,205,206,207,208,209,210,211,212,213,214,215]}""",
            leader.GetProperty("block").GetRawText());
        Assert.Equal(
            """[{"attributeDefinitionHandle":"501","text":"A","index":0,"width":5.5}]""",
            leader.GetProperty("blockLabels").GetRawText());
        Assert.Equal(
            """[{"isDefault":true,"arrowheadHandle":"601"},{"isDefault":false,"arrowheadHandle":"602"}]""",
            leader.GetProperty("arrowheads").GetRawText());
        foreach (string absent in (string[])["text", "attachmentDirection", "topAttachment", "contextTopAttachment", "isExtendedToText"])
        {
            Assert.False(leader.TryGetProperty(absent, out _), absent);
        }

        var line = leader.GetProperty("roots")[0].GetProperty("lines")[0];
        Assert.Equal(["points", "breaks", "lineIndex"], line.EnumerateObject().Select(member => member.Name));
    }

    [Fact]
    public void NonFiniteLeaderValuesAreReportedOncePerEntity()
    {
        var leader = new DwgEntity
        {
            Handle = 0x2F, TypeCode = Leader, TypeName = "LEADER", Kind = DwgEntityKind.Leader,
            Leader = new DwgLeaderData { Points = [new(1, double.NaN, 3)], TextBoxWidth = double.PositiveInfinity },
        };
        var multi = new DwgEntity
        {
            Handle = 0x30, TypeCode = ClassCode, TypeName = MultiLeader, Kind = DwgEntityKind.MultiLeader,
            MultiLeader = new DwgMultiLeaderData { Scale = double.NaN, Block = new() { Transform = [double.NaN] } },
        };

        var json = Json(leader, out var leaderMessages);
        Assert.Equal("[[1,null,3]]", json.GetProperty("leader").GetProperty("points").GetRawText());
        Assert.Equal(["entity 2F: 2 non-finite leader value(s) written as null"], leaderMessages);
        Json(multi, out var multiMessages);
        Assert.Equal(["entity 30: 2 non-finite multiLeader value(s) written as null"], multiMessages);
    }

    [Theory]
    [InlineData(true)] // item class ID 498
    [InlineData(false)] // item class ID 499, stored by some writers
    public void AMultiLeaderIsAnEntityWhateverItsItemClassId(bool isEntityClass)
    {
        var classes = new Dictionary<ushort, DwgClassInfo>
        {
            [ClassCode] = new()
            {
                ClassNumber = ClassCode, AppName = "ACDB_MLEADER_CLASS", CppClassName = "AcDbMLeader",
                DxfName = MultiLeader, ProxyFlags = 0, ItemClassId = (ushort)(isEntityClass ? 498 : 499),
            },
        };

        Assert.True(DwgObjectTypes.IsEntityInDrawing(ClassCode, classes));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void PublicLeadersDecodeWithTheirAuthoredValues(string fileName)
    {
        var drawing = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        int year = drawing.Version.Year;

        Assert.DoesNotContain(drawing.Diagnostics, message => message.StartsWith("entity", StringComparison.OrdinalIgnoreCase));
        var leader = Assert.Single(drawing.Entities, e => e.Kind == DwgEntityKind.Leader).Leader!;
        Assert.Equal((3, 1), (leader.AnnotationType, leader.PathType));
        Assert.Equal([new(10, 20, 0), new(20, 40, 0), new(29, 40, 0)], leader.Points);
        Assert.Equal(leader.Points[0], leader.Origin);
        Assert.Equal(new DwgPoint3D(0, 0, 1), leader.Extrusion);
        Assert.Equal(new DwgPoint3D(0, 1, 0), leader.XDirection);
        Assert.Equal(new DwgPoint3D(0.5, 0.25, 0), leader.BlockOffset);
        Assert.Equal(new DwgPoint3D(1.5, -0.5, 0), leader.AnnotationOffset);
        Assert.Equal(year < 2010 ? 2.75 : null, leader.TextBoxHeight);
        Assert.Equal(year < 2010 ? 18.5 : null, leader.TextBoxWidth);
        Assert.True(leader.IsHookLineOnXDirection);
        Assert.True(leader.HasArrowhead);
        Assert.Null(leader.AnnotationHandle);
        AssertType(drawing, "DIMSTYLE", leader.StyleHandle);

        var multiLeaders = drawing.Entities.Where(e => e.Kind == DwgEntityKind.MultiLeader).ToArray();
        Assert.Equal(2, multiLeaders.Length);
        Assert.All(multiLeaders, e => AssertType(drawing, "MLEADERSTYLE", e.MultiLeader!.StyleHandle));
        Assert.All(multiLeaders, e => AssertType(drawing, "LTYPE", e.MultiLeader!.LinetypeHandle));
        Assert.All(multiLeaders, e => AssertType(drawing, "STYLE", e.MultiLeader!.TextStyleHandle));

        Assert.Equal("Pump P-1\nDN 50", multiLeaders[0].PlainText);
        var text = multiLeaders[0].MultiLeader!;
        Assert.Equal((2u | 1u << 16, 1, 2), (text.OverrideFlags, text.LeaderType, text.ContentType));
        Assert.Equal((35, 4.5, 1.25, 2.0), (text.LineWeight, text.LandingDistance, text.ArrowheadSize, text.Scale));
        Assert.Equal((2.0, 3.5, 2.5, 0.75), (text.ContextScale, text.TextHeight, text.ContextArrowheadSize, text.LandingGap));
        Assert.True(text.HasLanding && text.HasDogleg && text.HasTextFrame);
        Assert.Equal([new(55, 50, 0), new(90, 50, 0)], text.Roots.Select(root => root.ConnectionPoint));
        Assert.Equal([9.0, 7.0], text.Roots.Select(root => root.LandingDistance));
        Assert.Equal([[new(40, 10, 0), new(45, 30, 0)], [new(35, 60, 0)], [new(110, 20, 0)]],
            text.Roots.SelectMany(root => root.Lines).Select(line => line.Points.ToArray()));
        Assert.Equal(new DwgPoint3D(61, 52, 0), text.Text!.Location);
        Assert.Equal((0.125, 24.0, 8.0, 1.1), (text.Text.RotationRadians, text.Text.Width, text.Text.Height, text.Text.LineSpacingFactor));
        AssertType(drawing, "STYLE", text.Text.StyleHandle);

        var block = multiLeaders[1].MultiLeader!;
        Assert.Null(multiLeaders[1].Text);
        Assert.Equal((2, 1, 1.75), (block.LeaderType, block.ContentType, block.ArrowheadSize));
        Assert.Equal(new DwgPoint3D(2, 3, 4), block.BlockScale);
        Assert.Equal(0.5, block.BlockRotationRadians);
        Assert.Equal(new DwgPoint3D(150, 50, 0), block.Block!.Location);
        Assert.Equal(new DwgPoint3D(2, 3, 4), block.Block.Scale);
        Assert.Equal(0.5, block.Block.RotationRadians);
        Assert.Equal("Marker", Assert.Single(drawing.Blocks, b => b.Handle == block.Block.BlockHandle).Name);
        Assert.Equal(block.Block.BlockHandle, block.BlockHandle);
        var label = Assert.Single(block.BlockLabels);
        Assert.Equal(("17", 1, 6.5), (label.Text, label.Index, label.Width));
        AssertType(drawing, "ATTDEF", label.AttributeDefinitionHandle);
    }

    private static DwgDocument Open(EntityRecord record, bool strict = false)
    {
        var stream = new RecordBitWriter();
        record.AppendTo(stream);
        string magic = record.Year switch { 2004 => "AC1018", 2010 => "AC1024", 2013 => "AC1027", _ => "AC1032" };
        return PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, strict, magic: magic);
    }

    private static void AssertType(DwgDocument drawing, string expected, ulong? handle) =>
        Assert.Equal(expected, Assert.Single(drawing.Objects, o => o.Handle == handle).TypeName);

    private static void AssertEntityFields(DwgMultiLeaderData leader, int year)
    {
        bool r2010 = year >= 2010;
        Assert.Equal(0x401UL, leader.StyleHandle);
        Assert.Equal((0x2000_0001u, 2), (leader.OverrideFlags, leader.LeaderType));
        Assert.Equal(new DwgStoredColor(1, 0xC3000001, 0), leader.LineColor);
        Assert.Equal(0x402UL, leader.LinetypeHandle);
        Assert.Equal(-1, leader.LineWeight);
        Assert.True(leader.HasLanding);
        Assert.False(leader.HasDogleg);
        Assert.Equal((71.5, 72.5), (leader.LandingDistance, leader.ArrowheadSize));
        Assert.Equal(0x403UL, leader.ArrowheadHandle);
        Assert.Equal(0x404UL, leader.TextStyleHandle);
        Assert.Equal((2, 5, 6, 1, 7), (leader.ContentType, leader.LeftAttachment, leader.RightAttachment,
            leader.TextAngleType, leader.TextAlignmentType));
        Assert.Equal(new DwgStoredColor(2, 0xC3000002, 0), leader.TextColor);
        Assert.True(leader.HasTextFrame);
        Assert.Equal(0x405UL, leader.BlockHandle);
        Assert.Equal(new DwgStoredColor(3, 0xC3000003, 0), leader.BlockColor);
        Assert.Equal(new DwgPoint3D(73, 74, 75), leader.BlockScale);
        Assert.Equal((0.25, 1), (leader.BlockRotationRadians, leader.BlockConnectionType));
        Assert.True(leader.IsAnnotative);
        Assert.False(leader.IsTextDirectionNegative);
        Assert.Equal((256, 3, 76.5), (leader.TextEditorAlignment, leader.TextAttachmentPoint, leader.Scale));
        Assert.Equal(r2010 ? 1 : null, leader.AttachmentDirection);
        Assert.Equal(r2010 ? 11 : null, leader.TopAttachment);
        Assert.Equal(r2010 ? 12 : null, leader.BottomAttachment);
        Assert.Equal(year >= 2013 ? true : null, leader.IsExtendedToText);
        if (r2010)
        {
            Assert.Null(leader.Arrowheads);
            return;
        }

        Assert.Equal([true, false], leader.Arrowheads!.Select(arrowhead => arrowhead.IsDefault));
        Assert.Equal([0x601UL, 0x602UL], leader.Arrowheads!.Select(arrowhead => arrowhead.ArrowheadHandle));
    }

    private static void AssertBodyIsReadExactly(EntityRecord record, int year)
    {
        var (reader, strings) = record.OpenBody();
        EntityDecoder.DecodeMultiLeader(reader, strings, year, out _);
        Assert.Equal(record.BodyEndBit, strings.BodyEndBit);
        Assert.Equal(record.BodyEndBit, reader.PositionBit);
    }

    private static JsonElement Json(DwgEntity entity, out List<string> messages)
    {
        messages = [];
        var header = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()), MaintenanceVersion = 0, PreviewOffset = 0, Codepage = 0,
        };
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(new DwgDocument("leaders.dwg", header, [entity]), stream,
            new DwgJsonExportOptions { Indented = false, ReportDiagnostic = messages.Add });
        return Assert.Single(JsonDocument.Parse(stream.ToArray()).RootElement.GetProperty("entities").EnumerateArray());
    }

    private static EntityRecord LeaderRecord(
        int year, uint pointCount = 2, string? damage = null, ulong annotationHandle = 0x1A1, ulong? styleHandle = 0x1A2,
        byte? ownerHandleLength = null, byte annotationCode = 5)
    {
        var builder = new EntityRecordBuilder(year, Leader, ownerHandleLength: ownerHandleLength);
        var w = builder.Body;
        w.WriteBit(false);
        Shorts(w, 2, 1); // annotation and path type
        Long(w, pointCount);
        Doubles(w, 1, 2, 3, 4, 5, 6);
        Doubles(w, 7, 8, 9, 0, 0, -1, 0, 1, 0, 10, 11, 12); // origin, extrusion, x direction, block offset
        if (damage != "missing")
        {
            Doubles(w, 13, 14, 15); // annotation offset
        }

        if (year < 2010)
        {
            Doubles(w, 2.5, 40.5); // text box
        }

        w.WriteBit(true); // hook line on x direction
        w.WriteBit(false); // arrowhead
        Shorts(w, 0);
        w.WriteBits(0, 2);
        if (damage == "extra")
        {
            w.WriteBit(true);
        }

        builder.AddHandle(annotationCode, annotationHandle);
        if (styleHandle is { } style)
        {
            builder.AddHandle(5, style);
        }

        return builder.Build();
    }

    /// <summary>What differs from the usual MULTILEADER with two roots and three lines.</summary>
    private sealed class Variant
    {
        public required string Content { get; init; }

        public string[] Labels { get; init; } = [];

        /// <summary>Replaces the first count of the named elements.</summary>
        public (string What, uint Count)? BadCount { get; init; }

        /// <summary>"extra" adds a bit at the end of the body, "missing" leaves out the scale before it.</summary>
        public string? Damage { get; init; }

        public bool OmitLastHandle { get; init; }

        /// <summary>Stores the reference at this position with an unassigned code.</summary>
        public int? InvalidHandle { get; init; }

        /// <summary>The number of references of the built record.</summary>
        public int HandleCount { get; set; }
    }

    private static EntityRecord MultiLeaderRecord(int year, Variant variant)
    {
        var builder = new EntityRecordBuilder(year, ClassCode);
        var w = builder.Body;
        var handles = new List<ulong>();
        string? badCount = variant.BadCount?.What;
        void Count(string what, int count)
        {
            bool replace = badCount == what;
            Long(w, replace ? variant.BadCount!.Value.Count : (uint)count);
            badCount = replace ? null : badCount;
        }

        if (year >= 2010)
        {
            Shorts(w, 2); // version
        }

        int lineIndex = 0;
        Count("root", 2);
        for (int root = 0; root < 2; root++)
        {
            int offset = 100 * (root + 1);
            w.WriteBits(3, 2);
            Doubles(w, offset, offset + 1, offset + 2, offset + 3, offset + 4, offset + 5);
            Count("landing break", 1 - root);
            if (root == 0)
            {
                Doubles(w, 106, 107, 108, 109, 110, 111);
            }

            Long(w, (uint)root);
            Doubles(w, offset + 12);
            Count("line", 2 - root);
            for (int line = root; line < 2; line++)
            {
                Count("point", 2);
                Doubles(w, 1, 2, 3, 4, 5, 6);
                Count("broken segment", 2);
                Long(w, 0);
                Count("line break", 2);
                Doubles(w, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21);
                Long(w, 1);
                Long(w, 1);
                Doubles(w, 22, 23, 24, 25, 26, 27);
                Long(w, (uint)lineIndex++);
                if (year >= 2010)
                {
                    Shorts(w, 2);
                    Color(builder, 0, 0xC3000005);
                    Long(w, unchecked((uint)-2));
                    Doubles(w, 3.25);
                    Long(w, 63);
                    handles.Add((ulong)(0x100 + lineIndex));
                    handles.Add((ulong)(0x200 + lineIndex));
                }
            }

            if (year >= 2010)
            {
                Shorts(w, 1);
            }
        }

        Doubles(w, 2.5, 31, 32, 33, 34.5, 35.5, 36.5);
        Shorts(w, 1, 2, 3, 4);
        w.WriteBit(variant.Content == "text");
        if (variant.Content == "text")
        {
            builder.AddString("{\\C1;Note}\\Pline 2");
            Doubles(w, 0, 0, 1, 41, 42, 43, 44, 45, 46, 0.5, 47.5, 48.5, 1.25);
            Shorts(w, 2);
            Color(builder, 7, 0xC2010203, "Red");
            Shorts(w, 3, 5);
            Color(builder, 8, 0xC2040506, "Blue", "Book");
            Doubles(w, 1.5);
            Long(w, 90);
            w.WriteBits(0b10, 2);
            Shorts(w, 2);
            w.WriteBit(true);
            Doubles(w, 49.5, 50.5);
            w.WriteBit(false);
            Count("column", 2);
            Doubles(w, 51.5, 52.5);
            w.WriteBits(0b10, 2);
            handles.Add(0x301);
        }
        else
        {
            w.WriteBit(variant.Content == "block");
            if (variant.Content == "block")
            {
                Doubles(w, 0, 1, 0, 61, 62, 63, 2, 3, 4, 0.75);
                Color(builder, 9, 0xC1000000);
                Doubles(w, [.. Enumerable.Range(200, 16).Select(i => (double)i)]);
                handles.Add(0x302);
            }
        }

        Doubles(w, 81, 82, 83, 84, 85, 86, 87, 88, 89);
        w.WriteBit(true);
        if (year >= 2010)
        {
            Shorts(w, 9, 10);
        }

        // The entity's own fields.
        Long(w, 0x2000_0001);
        Shorts(w, 2);
        Color(builder, 1, 0xC3000001);
        Long(w, uint.MaxValue);
        w.WriteBits(0b10, 2);
        Doubles(w, 71.5, 72.5);
        Shorts(w, 2, 5, 6, 1, 7);
        Color(builder, 2, 0xC3000002);
        w.WriteBit(true);
        Color(builder, 3, 0xC3000003);
        Doubles(w, 73, 74, 75, 0.25);
        Shorts(w, 1);
        w.WriteBit(true);
        handles.AddRange([0x401, 0x402, 0x403, 0x404, 0x405]);
        if (year < 2010)
        {
            Count("arrowhead", 2);
            w.WriteBits(0b10, 2);
            handles.AddRange([0x601, 0x602]);
        }

        Count("block label", variant.Labels.Length);
        for (int i = 0; i < variant.Labels.Length; i++)
        {
            builder.AddString(variant.Labels[i]);
            Shorts(w, (ushort)i);
            Doubles(w, 5.5 + i);
            handles.Add((ulong)(0x501 + i));
        }

        w.WriteBit(false);
        Shorts(w, 256, 3);
        if (variant.Damage != "missing")
        {
            Doubles(w, 76.5);
        }

        if (year >= 2010)
        {
            Shorts(w, 1, 11, 12);
        }

        if (year >= 2013)
        {
            w.WriteBit(true);
        }

        if (variant.Damage == "extra")
        {
            w.WriteBit(true);
        }

        variant.HandleCount = handles.Count;
        int position = 0;
        foreach (ulong handle in variant.OmitLastHandle ? handles.SkipLast(1) : handles)
        {
            builder.AddHandle((byte)(position++ == variant.InvalidHandle ? 7 : 5), handle);
        }

        return builder.Build();
    }

    private static void Color(EntityRecordBuilder builder, ushort index, uint packed, string? name = null, string? book = null)
    {
        Shorts(builder.Body, index);
        Long(builder.Body, packed);
        builder.Body.WriteRawByte((byte)((name is null ? 0 : 1) | (book is null ? 0 : 2)));
        foreach (string? text in (string?[])[name, book])
        {
            if (text is not null)
            {
                builder.AddString(text);
            }
        }
    }

    private static void Shorts(RecordBitWriter w, params ushort[] values)
    {
        foreach (ushort value in values)
        {
            w.WritePackedShortRaw(value);
        }
    }

    private static void Long(RecordBitWriter w, uint value)
    {
        w.WriteTwoBits(0);
        w.WriteRawUInt32(value);
    }

    private static void Doubles(RecordBitWriter w, params double[] values)
    {
        foreach (double value in values)
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }
}
