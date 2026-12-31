using System.Text;
using System.Text.Json;
using DwgIO.Dxf;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>LWPOLYLINE and the vertex sequence of every POLYLINE kind, from synthetic records and public drawings.</summary>
public class PolylineChainTests
{
    private const ushort Polyline2d = 0x0F;
    private const ushort Polyline3d = 0x10;
    private const ushort PolyfaceMesh = 0x1D;
    private const ushort PolygonMesh = 0x1E;
    private const ushort LwPolyline = 0x4D;
    private const ulong Parent = EntityRecordBuilder.EntityHandle;
    private const ulong SeqEnd = 0x5F;

    private static readonly int[] AllYears = [2004, 2010, 2013, 2018];
    private const string UnreadVertexIds =
        "LWPOLYLINE vertex identifiers are incomplete, invalid or do not match the vertex count";

    public enum Damage
    {
        MissingVertex,
        RepeatedVertex,
        ForeignVertex,
        TruncatedVertex,
        MissingSeqEnd,
        ForeignSeqEnd,
        ImplausibleCount,
    }

    public static TheoryData<int> Years => [.. AllYears];

    public static TheoryData<int, ushort> YearsAndChains
    {
        get
        {
            var data = new TheoryData<int, ushort>();
            foreach (int year in AllYears)
            {
                foreach (ushort type in (ushort[])[Polyline2d, Polyline3d, PolyfaceMesh, PolygonMesh])
                {
                    data.Add(year, type);
                }
            }

            return data;
        }
    }

    public static TheoryData<int, ushort, Damage> DamagedChains
    {
        get
        {
            var data = new TheoryData<int, ushort, Damage>();
            foreach (int year in (int[])[2004, 2018])
            {
                foreach (ushort type in (ushort[])[Polyline2d, Polyline3d, PolyfaceMesh, PolygonMesh])
                {
                    foreach (var damage in Enum.GetValues<Damage>())
                    {
                        data.Add(year, type, damage);
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [InlineData(Polyline2d, 0, false, 3)]
    [InlineData(Polyline2d, 0, true, 3)]
    [InlineData(Polyline3d, 0x0B, false, 3)]
    [InlineData(Polyline3d, 0x0B, true, 0)]
    [InlineData(PolyfaceMesh, 0x0D, false, 4)]
    [InlineData(PolygonMesh, 0x0C, false, 3)]
    public void WriteDrawing_MergesOnlyChildrenRepresentedInTheDxfSequence(ushort type, ushort extraVertexType, bool missingTerminator,
        int writtenVertices)
    {
        const int year = 2018;
        var records = Chain(year, type, missingTerminator ? Damage.MissingSeqEnd : null, vertexFlags: type == Polyline3d ? (byte)32 : null);
        const ulong extraVertex = 0x60, extraTerminator = 0x61;
        if (extraVertexType != 0)
            records.Add(Vertex(year, extraVertexType, extraVertex, Parent, 4));
        records.Add(new EntityRecordBuilder(year, 0x06, extraTerminator, Parent).Build());
        var decoded = Open(year, records);
        var document = new DwgDocument("synthetic.dwg", decoded.FileHeader, decoded.Entities, blocks:
            [new() { Handle = EntityRecordBuilder.OwnerHandle, Name = "*Model_Space", Space = DwgSpace.Model }]);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, output);
        var lines = Encoding.UTF8.GetString(output.ToArray()).Split("\r\n");
        var entityTypes = lines.Chunk(2).Where(pair => pair[0] == "0").Select(pair => pair[1]).ToArray();
        Assert.Equal(writtenVertices, entityTypes.Count(t => t == "VERTEX"));
        Assert.Equal(writtenVertices == 0 ? 0 : 1, entityTypes.Count(t => t == "SEQEND"));
        Assert.Equal(writtenVertices + (missingTerminator ? 0 : 1), result.Merged);
        Assert.Equal(document.Entities.Count, result.Written + result.Merged + result.Skipped.Count);
        Assert.Contains(result.Skipped, s => s.Handle == extraTerminator && s.Reason == DwgDxfSkipReason.MissingReference);
        if (extraVertexType != 0)
            Assert.Contains(result.Skipped, s => s.Handle == extraVertex && s.Reason == DwgDxfSkipReason.MissingReference);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void APolyfaceMeshHasItsVerticesAndFacesInStoredOrder(int year)
    {
        var doc = Open(year, Chain(year, PolyfaceMesh, reverseRecords: true), strict: true);

        var entity = Assert.Single(doc.Entities, e => e.Handle == Parent);
        Assert.Equal(DwgEntityKind.PolyfaceMesh, entity.Kind);
        Assert.Null(entity.Geometry);
        Assert.Null(entity.PolygonMesh);
        var mesh = Assert.IsType<DwgPolyfaceMeshData>(entity.PolyfaceMesh);
        Assert.Equal(40000, mesh.DeclaredVertexCount); // more than a signed short holds
        Assert.Equal(7, mesh.DeclaredFaceCount);
        Assert.Equal([new(1, 2, 3), new(4, 5, 6), new(7, 8, 9)], mesh.Vertices);
        Assert.Equal([new DwgPolyfaceFace(1, -2, 3, 0)], mesh.Faces);
        Assert.Equal("POLYLINE_PFACE 50: 3 vertices, 1 faces", entity.ToString());

        using var json = JsonDocument.Parse(ToJson(doc));
        Assert.Equal(
            """{"declaredVertexCount":40000,"declaredFaceCount":7,"vertices":[[1,2,3],[4,5,6],[7,8,9]],"faces":[[1,-2,3,0]]}""",
            JsonMember(json, "polyfaceMesh"));
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void APolygonMeshHasItsSettingsVerticesAndVertexFlags(int year)
    {
        var doc = Open(year, Chain(year, PolygonMesh, reverseRecords: true), strict: true);

        var entity = Assert.Single(doc.Entities, e => e.Handle == Parent);
        Assert.Equal(DwgEntityKind.PolygonMesh, entity.Kind);
        Assert.Null(entity.Geometry);
        Assert.Null(entity.PolyfaceMesh);
        var mesh = Assert.IsType<DwgPolygonMeshData>(entity.PolygonMesh);
        Assert.Equal(37, mesh.Flags);
        Assert.Equal(6, mesh.CurveType);
        Assert.Equal(2, mesh.MVertexCount);
        Assert.Equal(3, mesh.NVertexCount);
        Assert.Equal(8, mesh.MDensity);
        Assert.Equal(9, mesh.NDensity);
        Assert.Equal([new(1, 2, 3), new(4, 5, 6), new(7, 8, 9)], mesh.Vertices);
        Assert.Equal(new byte[] { 64, 72, 80 }, mesh.VertexFlags);
        Assert.Equal("POLYLINE_MESH 50: 2 x 3, 3 vertices", entity.ToString());

        using var json = JsonDocument.Parse(ToJson(doc));
        Assert.Equal(
            """{"flags":37,"curveType":6,"mVertexCount":2,"nVertexCount":3,"mDensity":8,"nDensity":9,"vertices":[[1,2,3],[4,5,6],[7,8,9]],"vertexFlags":[64,72,80]}""",
            JsonMember(json, "polygonMesh"));
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public void AnUnsmoothedPolygonMeshNeedsOneVertexPerGridPosition(int vertexCount, bool valid)
    {
        ulong[] references = [.. Enumerable.Range(0, vertexCount).Select(i => 0x51UL + (ulong)i), SeqEnd];
        var records = new List<EntityRecord>
        {
            Header(2018, PolygonMesh, (uint)vertexCount, references, flags: 1, curveType: 0, m: 2, n: 2, mDensity: 2, nDensity: 2),
        };
        for (int i = 0; i < vertexCount; i++)
        {
            records.Add(Vertex(2018, 0x0C, references[i], Parent, i));
        }

        records.Add(End(2018, Parent));

        if (valid)
        {
            var doc = Open(2018, records, strict: true);
            var mesh = Assert.Single(doc.Entities, e => e.Handle == Parent).PolygonMesh!;
            Assert.Equal((2, 2), (mesh.MVertexCount, mesh.NVertexCount));
            Assert.Equal(4, mesh.Vertices.Count);
        }
        else
        {
            var doc = Open(2018, records);
            Assert.Contains("incomplete or inconsistent polygon mesh vertices", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
            var entity = Assert.Single(doc.Entities, e => e.Handle == Parent);
            Assert.Null(entity.PolygonMesh);
            Assert.Throws<DwgException>(() => Open(2018, records, strict: true));
        }
    }

    [Theory]
    [InlineData(1, 0UL, 1)]
    [InlineData(2, 0UL, 0)] // nothing tells which of the two meshes owns the vertices
    [InlineData(2, Parent, 1)] // the stored owner does
    public void AMeshVertexWithoutOwnerNeedsASingleClaimingMesh(int meshes, ulong vertexOwner, int assembled)
    {
        const ulong Second = 0x60, SecondSeqEnd = 0x6F;
        ulong[] vertices = [0x51, 0x52, 0x53, 0x54];
        EntityRecord Grid(ulong handle, ulong seqEnd) => Header(
            2018, PolygonMesh, 4, [.. vertices, seqEnd], flags: 0, curveType: 0, m: 2, n: 2, handle: handle);
        List<EntityRecord> records =
            [Grid(Parent, SeqEnd), .. vertices.Select((handle, i) => Vertex(2018, 0x0C, handle, vertexOwner, i)), End(2018, Parent)];
        if (meshes == 2)
        {
            records.Add(Grid(Second, SecondSeqEnd));
            records.Add(new EntityRecordBuilder(2018, 0x06, SecondSeqEnd, Second).Build());
        }

        var doc = Open(2018, records);

        Assert.Equal(assembled, doc.Entities.Count(e => e.PolygonMesh is not null));
        Assert.Equal(meshes - assembled, doc.Diagnostics.Count);
        Assert.All(doc.Diagnostics,
            d => Assert.EndsWith("incomplete or inconsistent polygon mesh vertices", d, StringComparison.Ordinal));
        if (assembled < meshes)
        {
            Assert.Throws<DwgException>(() => Open(2018, records, strict: true));
        }
    }

    [Theory]
    [MemberData(nameof(YearsAndChains))]
    public void VerticesAreListedAsVertices(int year, ushort type)
    {
        var doc = Open(year, Chain(year, type), strict: true);

        var children = doc.Entities.Where(e => e.OwnerHandle == Parent && e.Kind != DwgEntityKind.SeqEnd).ToArray();
        Assert.Equal(type == PolyfaceMesh ? 4 : 3, children.Length);
        Assert.All(children, e =>
        {
            Assert.Equal(DwgEntityKind.Vertex, e.Kind);
            Assert.Null(e.Geometry);
        });
    }

    [Theory]
    [MemberData(nameof(YearsAndChains))]
    public void AnEmptyChainIsNotAnError(int year, ushort type)
    {
        var doc = Open(year, [Header(year, type, 0, [SeqEnd]), End(year, Parent)], strict: true);

        var entity = Assert.Single(doc.Entities, e => e.Handle == Parent);
        switch (type)
        {
            case Polyline2d:
                Assert.Equal([1, 5], entity.Geometry!);
                break;
            case Polyline3d:
                Assert.Equal([1], entity.Geometry!);
                break;
            case PolyfaceMesh:
                Assert.Empty(entity.PolyfaceMesh!.Vertices);
                Assert.Empty(entity.PolyfaceMesh.Faces);
                break;
            default:
                Assert.Empty(entity.PolygonMesh!.Vertices);
                Assert.Empty(entity.PolygonMesh.VertexFlags);
                break;
        }
    }

    public enum ShortDamage
    {
        OneVertexMissingSeqEnd,
        OneVertexForeignSeqEnd,
        OneVertexForeignReference,
        EmptyMissingSeqEnd,
    }

    [Theory]
    [InlineData(2004, false)]
    [InlineData(2004, true)]
    [InlineData(2010, false)]
    [InlineData(2010, true)]
    [InlineData(2013, false)]
    [InlineData(2013, true)]
    [InlineData(2018, false)]
    [InlineData(2018, true)]
    public void AOneVertexPolyline2dChainIsNotAnError(int year, bool ownerlessSeqEnd)
    {
        var records = new List<EntityRecord>
        {
            Header(year, Polyline2d, 1, [0x51, SeqEnd]),
            Vertex(year, 0x0A, 0x51, Parent, 0),
            End(year, ownerlessSeqEnd ? 0 : Parent),
        };

        var doc = Open(year, records, strict: true);

        Assert.Empty(doc.Diagnostics);
        var entity = Assert.Single(doc.Entities, e => e.Handle == Parent);
        Assert.Equal([1, 5], entity.Geometry!);
    }

    [Theory]
    [InlineData(2004, ShortDamage.OneVertexMissingSeqEnd)]
    [InlineData(2004, ShortDamage.OneVertexForeignSeqEnd)]
    [InlineData(2004, ShortDamage.OneVertexForeignReference)]
    [InlineData(2004, ShortDamage.EmptyMissingSeqEnd)]
    [InlineData(2018, ShortDamage.OneVertexMissingSeqEnd)]
    [InlineData(2018, ShortDamage.OneVertexForeignSeqEnd)]
    [InlineData(2018, ShortDamage.OneVertexForeignReference)]
    [InlineData(2018, ShortDamage.EmptyMissingSeqEnd)]
    public void ADamagedShortPolyline2dChainIsReported(int year, ShortDamage damage)
    {
        var records = ShortChain(year, damage);

        var doc = Open(year, records);

        Assert.Equal("entity 50: incomplete or inconsistent 2D polyline vertices", Assert.Single(doc.Diagnostics));
        Assert.Equal([1, 5], Assert.Single(doc.Entities, e => e.Handle == Parent).Geometry!);
        Assert.Throws<DwgException>(() => Open(year, records, strict: true));
    }

    [Theory]
    [MemberData(nameof(DamagedChains))]
    public void ADamagedChainKeepsThePolylineAndIsReportedOnce(int year, ushort type, Damage damage)
    {
        var doc = Open(year, Chain(year, type, damage));

        string kind = type switch
        {
            Polyline2d => "2D polyline",
            Polyline3d => "3D polyline",
            PolyfaceMesh => "polyface mesh",
            _ => "polygon mesh",
        };
        Assert.Single(doc.Diagnostics,
            d => d.StartsWith($"entity 50: incomplete or inconsistent {kind} vertices", StringComparison.Ordinal));
        Assert.Equal(damage == Damage.TruncatedVertex ? 2 : 1, doc.Diagnostics.Count); // the vertex itself is reported too
        var entity = Assert.Single(doc.Entities, e => e.Handle == Parent);
        Assert.Null(entity.PolyfaceMesh);
        Assert.Null(entity.PolygonMesh);
        if (type == Polyline3d)
        {
            Assert.Equal([1], entity.Geometry!);
        }
        else if (type == Polyline2d)
        {
            // The vertices that name this polyline as their owner, in record order.
            double[] expected = damage is Damage.MissingVertex or Damage.ForeignVertex or Damage.TruncatedVertex
                ? [1, 5, 1, 2, 0.5, 7, 8, 0.5]
                : [1, 5, 1, 2, 0.5, 4, 5, 0.5, 7, 8, 0.5];
            Assert.Equal(expected, entity.Geometry!);
        }
        else
        {
            Assert.Null(entity.Geometry);
        }
    }

    [Theory]
    [InlineData(PolyfaceMesh, 0x0C)]
    [InlineData(PolyfaceMesh, 0x0B)]
    [InlineData(PolygonMesh, 0x0D)]
    [InlineData(PolygonMesh, 0x0E)]
    public void AMeshWithARecordOfAnotherVertexTypeIsReported(ushort type, ushort recordType)
    {
        var records = Chain(2018, type);
        records[2] = Vertex(2018, recordType, 0x52, Parent, 1);

        var doc = Open(2018, records);

        Assert.Contains("incomplete or inconsistent", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        var entity = Assert.Single(doc.Entities, e => e.Handle == Parent);
        Assert.Null(entity.PolyfaceMesh);
        Assert.Null(entity.PolygonMesh);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(-3, true)]
    [InlineData(4, false)]
    [InlineData(-4, false)]
    [InlineData(short.MinValue, false)]
    public void AFaceIndexMustLeadToAVertex(short index, bool valid)
    {
        var records = Chain(2018, PolyfaceMesh);
        records[4] = Face(2018, 0x54, Parent, 1, 2, index, 0);

        var doc = Open(2018, records);

        Assert.Equal(valid ? 0 : 1, doc.Diagnostics.Count);
        Assert.Equal(valid, Assert.Single(doc.Entities, e => e.Handle == Parent).PolyfaceMesh is not null);
    }

    [Fact]
    public void ASeqEndWithoutOwnerIsAcceptedForTheOnlyMeshThatNamesIt()
    {
        var records = Chain(2018, PolygonMesh);
        records[^1] = End(2018, 0);

        var doc = Open(2018, records, strict: true);

        Assert.Equal(3, Assert.Single(doc.Entities, e => e.Handle == Parent).PolygonMesh!.Vertices.Count);
    }

    [Theory]
    [InlineData(PolyfaceMesh, "polyfaceMesh")]
    [InlineData(PolygonMesh, "polygonMesh")]
    public void NonFiniteMeshCoordinatesAreWrittenAsNullAndReportedOnce(ushort type, string member)
    {
        var records = Chain(2018, type);
        records[2] = Vertex(2018, type == PolyfaceMesh ? (ushort)0x0D : (ushort)0x0C, 0x52, Parent, 1, double.NaN);
        var doc = Open(2018, records, strict: true);
        var messages = new List<string>();

        using var json = JsonDocument.Parse(ToJson(doc, messages.Add));

        Assert.Contains("[null,5,6]", JsonMember(json, member), StringComparison.Ordinal);
        Assert.Equal($"entity 50: 1 non-finite {member} value(s) written as null", Assert.Single(messages));
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void EveryMeshBodyEndsWhereTheRecordSaysItEnds(int year)
    {
        Check(Header(year, PolyfaceMesh, 3, []), (r, end) => EntityDecoder.DecodePolyfaceMesh(r, year, end, out _, out _));
        Check(Header(year, PolygonMesh, 3, []), (r, end) => EntityDecoder.DecodePolygonMesh(r, year, end, out _, out _));
        Check(Face(year, 0x54, Parent, 1, -2, 3, 0), (r, end) => EntityDecoder.DecodePolyfaceFace(r, end, out _));
        Check(Vertex(year, 0x0D, 0x51, Parent, 0), (r, end) => EntityDecoder.DecodeVertex3d(r, end, false, out _));

        static void Check(EntityRecord record, Action<BitReaderMsb, int> decode)
        {
            var (reader, strings) = record.OpenBody();
            decode(reader, strings.BodyEndBit);
            Assert.Equal(record.BodyEndBit, reader.PositionBit);
            Assert.Equal(record.BodyEndBit, strings.BodyEndBit);
        }
    }

    [Theory]
    [InlineData(2004, PolyfaceMesh)]
    [InlineData(2018, PolyfaceMesh)]
    [InlineData(2004, PolygonMesh)]
    [InlineData(2018, PolygonMesh)]
    public void ATruncatedMeshHeaderIsRejected(int year, ushort type)
    {
        var builder = new EntityRecordBuilder(year, type);
        builder.Body.WritePackedShortRaw(4);

        var error = Assert.Throws<DwgException>(() => builder.Build().Decode());

        Assert.Contains("crosses the end of the record body", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnLwPolylineBodyEndsWhereTheRecordSaysItEnds(int year)
    {
        var record = LwRecord(year, points: 3, bulges: 3, widths: 3);
        var (reader, strings) = record.OpenBody();
        var messages = new List<string>();

        var (_, geometry) = EntityDecoder.DecodeLwPolyline(
            reader, year, strings.BodyEndBit, messages.Add, out _, out var appearance);

        Assert.Equal(record.BodyEndBit, reader.PositionBit);
        Assert.Empty(messages);
        Assert.Equal([1, 5, 1, 2, 0.5, 4, 5, 1.5, 7, 8, 2.5], geometry);
        Assert.Equal([new(0, 0.25), new(1, 1.25), new(2, 2.25)], appearance!.VertexWidths!);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnLwPolylineWithoutVerticesIsNotAnError(int year)
    {
        var messages = new List<string>();

        var entity = LwRecord(year, points: 0, bulges: 0, widths: 0).Decode(report: messages.Add);

        Assert.Equal([1, 5], entity.Geometry!);
        Assert.Empty(messages);
    }

    [Theory]
    [InlineData(2, 3, "LWPOLYLINE stores 2 bulges for 3 vertices")]
    [InlineData(4, 3, "LWPOLYLINE stores 4 bulges for 3 vertices")]
    [InlineData(3, 2, "LWPOLYLINE stores 2 width pairs for 3 vertices")]
    [InlineData(3, 100000, "LWPOLYLINE stores 100000 width pairs for 3 vertices")]
    public void AnLwPolylineReportsCountsThatDifferFromItsVertexCount(int bulges, int widths, string message)
    {
        foreach (int year in AllYears)
        {
            var messages = new List<string>();

            var entity = LwRecord(year, 3, bulges, widths, storedWidths: Math.Min(widths, 3)).Decode(report: messages.Add);

            // From R2010 the record has identifiers, which need the whole width array to be located.
            bool idsWithheld = year >= 2010 && widths != 3;
            Assert.Equal(idsWithheld ? [UnreadVertexIds, message] : [message], messages);
            Assert.Equal(year >= 2010 && !idsWithheld, entity.LwPolylineVertexIds is not null);
            Assert.Equal([1, 5, 1, 2, 0.5, 4, 5, 1.5, 7, 8, bulges < 3 ? 0 : 2.5], entity.Geometry!);
            Assert.Equal(widths == 3, entity.PolylineVertexWidths is not null);
        }
    }

    [Fact]
    public void AnLwPolylineReportsWidthsThatEndEarly()
    {
        foreach (int year in AllYears)
        {
            var messages = new List<string>();

            var entity = LwRecord(year, 3, 3, 3, storedWidths: 1).Decode(report: messages.Add);

            const string widthsUnread = "LWPOLYLINE vertex widths could not be read";
            Assert.Equal(year >= 2010 ? [UnreadVertexIds, widthsUnread] : [widthsUnread], messages);
            Assert.Null(entity.LwPolylineVertexIds);
            Assert.Null(entity.PolylineVertexWidths);
            Assert.Equal(11, entity.Geometry!.Length);
        }
    }

    [Theory]
    [InlineData(900000, 3, "vertex count (900000)")]
    [InlineData(int.MaxValue, 3, "vertex count (2147483647)")]
    [InlineData(3, 900000, "bulge count (900000)")]
    public void AnLwPolylineCountThatCannotFitIsRejected(int points, int bulges, string message)
    {
        foreach (int year in AllYears)
        {
            var record = LwRecord(year, points, bulges, widths: 0, storedPoints: 3, storedBulges: 3);
            Assert.Contains(message, Assert.Throws<DwgException>(() => record.Decode()).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnLwPolylineWithTruncatedVerticesIsRejected()
    {
        foreach (int year in AllYears)
        {
            var record = LwRecord(year, 3, 0, 0, storedPoints: 1);
            Assert.Throws<DwgException>(() => record.Decode());
        }
    }

    [Theory]
    [InlineData("polylines-ac1018.dwg")]
    [InlineData("polylines-ac1032.dwg")]
    public void PublicDrawingHasTheAuthoredPolylines(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));

        Assert.DoesNotContain(doc.Diagnostics, d => d.StartsWith("entity", StringComparison.Ordinal));
        var light = Entity(LwPolyline);
        Assert.Equal([1, 5, 1, 2, 0.25, 11, 3, -0.5, 12, 14, 0], light.Geometry!);
        Assert.Equal(0.5, light.PolylineThickness);
        Assert.Equal([new(0.1, 0.2), new(0.3, 0.4), new(0.5, 0.6)], light.PolylineVertexWidths!);
        var flat = Entity(Polyline2d);
        Assert.Equal([0, 6, 21, 2, 0.75, 31, 4, 0], flat.Geometry!);
        Assert.Equal([new(0.7, 0.8), new(0.9, 1.1)], flat.PolylineVertexWidths!);
        Assert.Equal([1, 41, 1, 2, 51, 3, 4, 52, 13, 5], Entity(Polyline3d).Geometry!);

        var polyface = Entity(PolyfaceMesh).PolyfaceMesh!;
        Assert.Equal(5, polyface.DeclaredVertexCount);
        Assert.Equal(3, polyface.DeclaredFaceCount);
        Assert.Equal([new(61, 1, 0), new(71, 2, 0), new(72, 12, 0), new(62, 11, 0), new(66, 6, 8)], polyface.Vertices);
        Assert.Equal([new(1, -2, 3, 4), new(1, 2, 5, 0), new(2, 3, 5, 0)], polyface.Faces);

        var polygon = Entity(PolygonMesh).PolygonMesh!;
        Assert.Equal(49, polygon.Flags); // polygon mesh, closed in both directions
        Assert.Equal((3, 2, 7, 9), (polygon.MVertexCount, polygon.NVertexCount, polygon.MDensity, polygon.NDensity));
        Assert.Equal([new(81, 1, 0), new(81, 6, 0.5), new(91, 1, 1), new(91, 6, 1.5), new(101, 1, 2), new(101, 6, 2.5)], polygon.Vertices);
        Assert.Equal(Enumerable.Repeat((byte)64, 6), polygon.VertexFlags);

        DwgEntity Entity(ushort typeCode) => Assert.Single(doc.Entities, e => e.TypeCode == typeCode);
    }

    // Short 2D chains below the two-vertex rendering minimum.
    private static List<EntityRecord> ShortChain(int year, ShortDamage damage)
    {
        uint count = damage == ShortDamage.EmptyMissingSeqEnd ? 0u : 1u;
        List<ulong> references = damage == ShortDamage.OneVertexForeignReference
            ? [0x99, SeqEnd]
            : count == 0 ? [SeqEnd] : [0x51, SeqEnd];
        List<EntityRecord> records = [Header(year, Polyline2d, count, references)];
        if (count == 1)
        {
            records.Add(Vertex(year, 0x0A, 0x51, Parent, 0));
        }

        if (damage == ShortDamage.OneVertexForeignSeqEnd)
        {
            records.Add(End(year, 0x60));
        }
        else if (damage is not (ShortDamage.OneVertexMissingSeqEnd or ShortDamage.EmptyMissingSeqEnd))
        {
            records.Add(End(year, Parent));
        }

        return records;
    }

    // The header, three vertices 51 to 53, the face 54 of a polyface mesh, then SEQEND.
    private static List<EntityRecord> Chain(int year, ushort type, Damage? damage = null, bool reverseRecords = false, byte? vertexFlags = null)
    {
        List<ulong> references = type == PolyfaceMesh ? [0x51, 0x52, 0x53, 0x54, SeqEnd] : [0x51, 0x52, 0x53, SeqEnd];
        uint count = damage == Damage.ImplausibleCount ? 0x7FFFFFFF : (uint)references.Count - 1;
        if (damage == Damage.RepeatedVertex)
        {
            references[1] = references[0];
        }

        ushort vertexType = type switch { Polyline2d => 0x0A, Polyline3d => 0x0B, PolyfaceMesh => 0x0D, _ => 0x0C };
        var children = new List<EntityRecord>();
        for (int i = 0; i < 3; i++)
        {
            if (i == 1 && damage == Damage.MissingVertex)
            {
                continue;
            }

            ulong owner = i == 1 && damage == Damage.ForeignVertex ? 0x60UL : Parent;
            children.Add(Vertex(year, vertexType, 0x51 + (ulong)i, owner, i,
                truncated: i == 1 && damage == Damage.TruncatedVertex, flags: vertexFlags));
        }

        if (type == PolyfaceMesh)
        {
            children.Add(Face(year, 0x54, Parent, 1, -2, 3, 0));
        }

        if (reverseRecords)
        {
            children.Reverse();
        }

        List<EntityRecord> records = [Header(year, type, count, references), .. children];
        if (damage != Damage.MissingSeqEnd)
        {
            records.Add(End(year, damage == Damage.ForeignSeqEnd ? 0x60UL : Parent));
        }

        return records;
    }

    private static EntityRecord Header(int year, ushort type, uint ownedCount, IEnumerable<ulong> references,
        int flags = 37, int curveType = 6, int m = 2, int n = 3, int mDensity = 8, int nDensity = 9, ulong handle = Parent)
    {
        var builder = new EntityRecordBuilder(year, type, handle);
        var w = builder.Body;
        switch (type)
        {
            case Polyline2d:
                w.WritePackedShortRaw(1); // closed
                w.WritePackedShortRaw(0); // curve type
                WriteDoubles(w, 0, 0); // default widths
                w.WriteBit(true); // no thickness
                WriteDoubles(w, 5); // elevation
                w.WriteBit(true); // default normal
                break;
            case Polyline3d:
                w.WriteRawByte(0); // curve type
                w.WriteRawByte(1); // closed
                break;
            case PolyfaceMesh:
                WriteShorts(w, 40000, 7);
                break;
            default:
                WriteShorts(w, flags, curveType, m, n, mDensity, nDensity);
                break;
        }

        WriteLong(w, ownedCount);
        foreach (ulong reference in references)
        {
            builder.AddHandle(3, reference);
        }

        return builder.Build();
    }

    private static EntityRecord Vertex(int year, ushort type, ulong handle, ulong owner, int index,
        double? x = null, bool truncated = false, byte? flags = null)
    {
        var builder = new EntityRecordBuilder(year, type, handle, owner);
        var w = builder.Body;
        w.WriteRawByte(flags ?? (byte)(64 + 8 * index));
        WriteDoubles(w, x ?? 1 + 3 * index, 2 + 3 * index);
        if (truncated)
        {
            return builder.Build();
        }

        WriteDoubles(w, 3 + 3 * index);
        if (type == 0x0A)
        {
            WriteDoubles(w, 0, 0, 0.5); // widths and bulge
            if (year >= 2010)
            {
                WriteLong(w, 0); // vertex identifier
            }

            WriteDoubles(w, 0); // tangent
        }

        return builder.Build();
    }

    private static EntityRecord Face(int year, ulong handle, ulong owner, params short[] indices)
    {
        var builder = new EntityRecordBuilder(year, 0x0E, handle, owner);
        WriteShorts(builder.Body, Array.ConvertAll(indices, i => (int)i));
        return builder.Build();
    }

    private static EntityRecord End(int year, ulong owner) => new EntityRecordBuilder(year, 0x06, SeqEnd, owner).Build();

    private static EntityRecord LwRecord(int year, int points, int bulges, int widths,
        int? storedPoints = null, int? storedBulges = null, int? storedWidths = null)
    {
        var builder = new EntityRecordBuilder(year, LwPolyline);
        var w = builder.Body;
        bool hasIds = year >= 2010 && storedPoints is null; // identifiers would be read as the missing vertices
        int flags = 0x208 | (bulges > 0 ? 0x10 : 0) | (widths > 0 ? 0x20 : 0) | (hasIds ? 0x400 : 0);
        w.WritePackedShortRaw((ushort)flags);
        WriteDoubles(w, 5); // elevation
        WriteLong(w, (uint)points);
        if (bulges > 0)
        {
            WriteLong(w, (uint)bulges);
        }

        int ids = storedPoints ?? points;
        if (hasIds)
        {
            WriteLong(w, (uint)ids);
        }

        if (widths > 0)
        {
            WriteLong(w, (uint)widths);
        }

        for (int i = 0; i < ids; i++)
        {
            if (i > 0)
            {
                w.WriteTwoBits(3); // the full number follows
            }

            w.WriteRawDouble(1 + 3 * i);
            if (i > 0)
            {
                w.WriteTwoBits(3);
            }

            w.WriteRawDouble(2 + 3 * i);
        }

        for (int i = 0; i < (storedBulges ?? bulges); i++)
        {
            WriteDoubles(w, i + 0.5);
        }

        for (int i = 0; hasIds && i < ids; i++)
        {
            WriteLong(w, (uint)i);
        }

        for (int i = 0; i < (storedWidths ?? widths); i++)
        {
            WriteDoubles(w, i, i + 0.25);
        }

        return builder.Build();
    }

    private static DwgDocument Open(int year, IEnumerable<EntityRecord> records, bool strict = false)
    {
        var stream = PolylineVertexOrderTests.NewObjectStream();
        foreach (var record in records)
        {
            record.AppendTo(stream);
        }

        string magic = year switch { 2004 => "AC1018", 2010 => "AC1024", 2013 => "AC1027", _ => "AC1032" };
        return PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, strict, magic: magic);
    }

    private static string ToJson(DwgDocument doc, Action<string>? report = null)
    {
        using var output = new MemoryStream();
        DwgJsonExporter.Write(doc, output, new DwgJsonExportOptions { ReportDiagnostic = report });
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static string JsonMember(JsonDocument json, string member)
    {
        var entity = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray(),
            e => e.GetProperty("handle").GetString() == "50");
        return JsonSerializer.Serialize(entity.GetProperty(member));
    }

    private static void WriteShorts(RecordBitWriter w, params int[] values)
    {
        foreach (int value in values)
        {
            w.WritePackedShortRaw(unchecked((ushort)value));
        }
    }

    private static void WriteLong(RecordBitWriter w, uint value)
    {
        w.WriteTwoBits(0);
        w.WriteRawUInt32(value);
    }

    private static void WriteDoubles(RecordBitWriter w, params double[] values)
    {
        foreach (double value in values)
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }
}
