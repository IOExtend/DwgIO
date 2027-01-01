using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using DwgIO.Dxf;
using DwgIO.Internal.Cipher;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class PolylineVertexOrderTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void ReadsOnlyCompleteVertexReferencesInStoredOrder(byte declaredCount)
    {
        var (payload, info) = BuildPolyline3dPayload([0x35, 0x36, 0x31], 0x34, declaredCount);
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, payload, 2018, out var references, out _));
        Assert.Equal(DwgEntityKind.Polyline3d, entity.Kind);
        Assert.NotNull(entity.Geometry);
        Assert.Equal([1.0], entity.Geometry);
        ulong[]? expectedHandles = declaredCount switch
        {
            2 => [0x35UL, 0x36UL],
            3 => [0x35UL, 0x36UL, 0x31UL],
            _ => null,
        };
        ulong expectedTerminator = declaredCount switch
        {
            2 => 0x31UL,
            3 => 0x34UL,
            _ => 0UL,
        };
        Assert.Equal(expectedHandles, references.Handles);
        Assert.Equal(expectedTerminator, references.Terminator);
        Assert.Equal(declaredCount == 4, references.Failed);
    }

    [Fact]
    public void Polyline3dCountMustEndBeforeTheHandleStream()
    {
        var (intactPayload, intactInfo) = BuildPolyline3dPayload([0x35, 0x36], 0x34, 2);
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(intactInfo, intactPayload, 2018, out var references, out _));
        Assert.Equal(DwgEntityKind.Polyline3d, entity.Kind);
        Assert.Equal([0x35UL, 0x36UL], references.Handles!);
        Assert.Equal(0x34UL, references.Terminator);
        Assert.False(references.Failed);

        var (shortPayload, shortInfo) = BuildPolyline3dPayload([0x35, 0x36], 0x34, 2, omitLastCountBit: true);
        var error = Assert.Throws<DwgException>(() => EntityDecoder.Decode(shortInfo, shortPayload, 2018, out _, out _));
        Assert.Contains("handle stream", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Polyline3dUsesReferenceOrderNotVertexHandleOrder()
    {
        Assert.True(DwgDocument.TryAssemblePolyline3d(9, 1, [12, 14, 10, 11], 0x20, Vertices(), SeqEnds(9), out var payload, out bool fitted));

        Assert.NotNull(payload);
        Assert.False(fitted);
        Assert.Equal([1, 2, 7, 3, 4, 0, 0, 0, 1, 9, 1, -1, 2], payload);
    }

    [Fact]
    public void Polyline3dRejectsMissingDuplicateAndForeignVertexReferences()
    {
        var vertices = Vertices();
        var seqEnds = SeqEnds(9);
        Assert.True(DwgDocument.TryAssemblePolyline3d(9, 0, [12, 14], 0x20, vertices, seqEnds, out var payload, out _));
        Assert.NotNull(payload);
        Assert.True(DwgDocument.TryAssemblePolyline3d(9, 0, [12], 0x20, vertices, seqEnds, out var single, out _));
        Assert.Null(single); // Valid ownership is distinct from having a drawable polyline.
        Assert.False(DwgDocument.TryAssemblePolyline3d(9, 0, [12, 99], 0x20, vertices, seqEnds, out _, out _));
        Assert.False(DwgDocument.TryAssemblePolyline3d(9, 0, [12, 12], 0x20, vertices, seqEnds, out _, out _));
        Assert.False(DwgDocument.TryAssemblePolyline3d(9, 0, [12, 13], 0x20, vertices, seqEnds, out _, out _));
        Assert.False(DwgDocument.TryAssemblePolyline3d(9, 0, [12, 14], 0x20, vertices, SeqEnds(19), out _, out _));
        Assert.False(DwgDocument.TryAssemblePolyline3d(9, 0, [12, 14], 0x21, vertices, seqEnds, out _, out _));
        Assert.False(DwgDocument.TryAssemblePolyline3d(9, 0, [12, 14], 0, vertices, seqEnds, out _, out _));
    }

    [Fact]
    public void Polyline3dVerticesKeepTheirOwnTransparencyInBothDxfExports()
    {
        // The vertex records are stored in reverse, so only the header's child order places the values.
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x34], layer: 0, omitOwner: true, transparency: 0x02000096);
        WriteVertex3d(stream, 0x32, 4, 5, 6);
        WriteVertex3d(stream, 0x31, 1, 2, 3, transparency: 0x02000040);
        WriteSeqEnd(stream, 0x34, 0x30);
        var doc = OpenSyntheticObjectStream(stream, strict: true);

        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(doc, output);
            else DwgDxfExporter.Write(doc, output);
            var records = DxfEntities(Encoding.UTF8.GetString(output.ToArray()));

            var header = Assert.Single(records, record => record[0].Single() == "POLYLINE");
            Assert.Equal("33554582", Assert.Single(header[440]));
            var vertices = records.Where(record => record[0].Single() == "VERTEX").ToArray();
            Assert.Equal(["1", "4"], vertices.Select(vertex => vertex[10].Single()));
            Assert.Equal("33554496", Assert.Single(vertices[0][440]));
            Assert.Empty(vertices[1][440]);
        }
    }

    [Fact]
    public void DocumentAssemblesPolyline3dOnlyWithItsSeqEnd()
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(stream, 0x32, 4, 5, 6);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteSeqEnd(stream, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(stream, strict: true);

        Assert.Empty(doc.Diagnostics);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0], polyline.Geometry!);
    }

    [Fact]
    public void UnderDeclaredPolyline3dCountIsRejectedAtDocumentLevel()
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x33, 0x34]);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteVertex3d(stream, 0x32, 4, 5, 6);
        WriteVertex3d(stream, 0x33, 7, 8, 9);
        WriteSeqEnd(stream, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(stream);

        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("incomplete or inconsistent 3D polyline vertices", diagnostic, StringComparison.Ordinal);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Fact]
    public void OmittedSeqEndReferenceWarnsAndFailsStrictAtDocumentLevel()
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 3, [0x31, 0x32, 0x33]);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteVertex3d(stream, 0x32, 4, 5, 6);
        WriteVertex3d(stream, 0x33, 7, 8, 9);
        WriteSeqEnd(stream, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(stream);

        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("incomplete or inconsistent 3D polyline vertices", diagnostic, StringComparison.Ordinal);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Fact]
    public void MissingVertexReferenceWarnsAndFailsStrictAtDocumentLevel()
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x99, 0x34]);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteSeqEnd(stream, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(stream);

        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("incomplete or inconsistent 3D polyline vertices", diagnostic, StringComparison.Ordinal);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Fact]
    public void DocumentRejectsPolyline3dCountCrossingIntoHandleStream()
    {
        var intact = NewObjectStream();
        WritePolyline3d(intact, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(intact, 0x31, 1, 2, 3);
        WriteVertex3d(intact, 0x32, 4, 5, 6);
        WriteSeqEnd(intact, 0x34, 0x30);
        var control = OpenSyntheticObjectStream(intact);
        Assert.Empty(control.Diagnostics);
        Assert.Equal([1.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0],
            Assert.Single(control.Entities, e => e.Kind == DwgEntityKind.Polyline3d).Geometry!);

        var shortCount = NewObjectStream();
        WritePolyline3d(shortCount, 2, [0x31, 0x32, 0x34], omitLastCountBit: true);
        WriteVertex3d(shortCount, 0x31, 1, 2, 3);
        WriteVertex3d(shortCount, 0x32, 4, 5, 6);
        WriteSeqEnd(shortCount, 0x34, 0x30);
        var doc = OpenSyntheticObjectStream(shortCount);
        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("handle stream", diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(shortCount, strict: true));
    }

    [Fact]
    public void Vertex3dBodyCrossingHandleStreamIsRejected()
    {
        var intact = NewObjectStream();
        WritePolyline3d(intact, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(intact, 0x31, 1, 2, 3);
        WriteVertex3d(intact, 0x32, 4, 5, 6);
        WriteSeqEnd(intact, 0x34, 0x30);
        var control = OpenSyntheticObjectStream(intact);
        Assert.Empty(control.Diagnostics);
        Assert.Equal([1.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0],
            Assert.Single(control.Entities, e => e.Kind == DwgEntityKind.Polyline3d).Geometry!);

        var crossing = NewObjectStream();
        WritePolyline3d(crossing, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(crossing, 0x31, 1, 2, 3, omitLastZBit: true);
        WriteVertex3d(crossing, 0x32, 4, 5, 6);
        WriteSeqEnd(crossing, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(crossing);

        Assert.Contains(doc.Diagnostics, d => d.Contains("handle stream", StringComparison.Ordinal));
        Assert.DoesNotContain(doc.Entities, e => e.Handle == 0x31);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(crossing, strict: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Vertex3dWithZeroHandleStreamSizeIsRejected(bool omitLastZBit)
    {
        // With the size intact, a position that runs one bit into the handle stream is rejected (see above).
        // Zeroing the size must not turn the whole record into the data area: Z = 131072 would read back as 2.
        var intact = NewObjectStream();
        WritePolyline3d(intact, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(intact, 0x31, 1, 2, 131072);
        WriteVertex3d(intact, 0x32, 4, 5, 6);
        WriteSeqEnd(intact, 0x34, 0x30);
        var control = OpenSyntheticObjectStream(intact, strict: true);
        Assert.Empty(control.Diagnostics);
        Assert.Equal([1.0, 1.0, 2.0, 131072.0, 4.0, 5.0, 6.0],
            Assert.Single(control.Entities, e => e.Kind == DwgEntityKind.Polyline3d).Geometry!);

        var zeroed = NewObjectStream();
        WritePolyline3d(zeroed, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(zeroed, 0x31, 1, 2, 131072, omitLastZBit: omitLastZBit, zeroHandleStream: true);
        WriteVertex3d(zeroed, 0x32, 4, 5, 6);
        WriteSeqEnd(zeroed, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(zeroed);

        Assert.Contains(doc.Diagnostics, d => d.Contains("handle stream", StringComparison.Ordinal));
        Assert.DoesNotContain(doc.Entities, e => e.Handle == 0x31);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(zeroed, strict: true));
    }

    [Theory]
    [InlineData(5000UL, false)]
    [InlineData(5000UL, true)]
    [InlineData(0UL, false)]
    [InlineData(0UL, true)]
    public void Vertex3dHandleStreamSizeMustFitTheRecord(ulong declaredHandleStreamBits, bool omitLastZBit)
    {
        var (intactPayload, intactInfo) = BuildVertex3dPayload(131072, handleStreamBits: null);
        var intact = Assert.IsType<DwgEntity>(EntityDecoder.Decode(intactInfo, intactPayload, 2018));
        Assert.Equal([1.0, 2.0, 131072.0, 0.0], intact.Geometry!);

        var (payload, info) = BuildVertex3dPayload(131072, declaredHandleStreamBits, omitLastZBit);
        var error = Assert.Throws<DwgException>(() => EntityDecoder.Decode(info, payload, 2018));
        Assert.Contains("handle stream", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void UnderDeclaredPolyline3dCountBelowRenderingMinimumIsRejected(byte declaredCount)
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, declaredCount, [0x31, 0x32, 0x33, 0x34]);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteVertex3d(stream, 0x32, 4, 5, 6);
        WriteVertex3d(stream, 0x33, 7, 8, 9);
        WriteSeqEnd(stream, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(stream);

        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("incomplete or inconsistent 3D polyline vertices", diagnostic, StringComparison.Ordinal);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ConsistentPolyline3dBelowRenderingMinimumStaysNonDrawable(byte declaredCount)
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, declaredCount, declaredCount == 0 ? [0x34] : [0x31, 0x34]);
        if (declaredCount == 1)
        {
            WriteVertex3d(stream, 0x31, 1, 2, 3);
        }

        WriteSeqEnd(stream, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(stream, strict: true);

        Assert.Empty(doc.Diagnostics);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void UnreadableCommonHandleStreamFailsPolyline3dReferences(bool zeroHandleStream, bool badOwnerLength)
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x34],
            zeroHandleStream: zeroHandleStream, badOwnerLength: badOwnerLength);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteVertex3d(stream, 0x32, 4, 5, 6);
        WriteSeqEnd(stream, 0x34, 0x30);

        var doc = OpenSyntheticObjectStream(stream);

        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("incomplete or inconsistent 3D polyline vertices", diagnostic, StringComparison.Ordinal);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0], polyline.Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Fact]
    public void Polyline3dReferencesAcceptLegitimatelyAbsentChildOwners()
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x34]);
        WriteEntityRecord(stream, 0x06, 0x34, 0, 0x22, _ => { }, [], omitOwner: true);
        WriteVertex3d(stream, 0x31, 1, 2, 3, owner: 0);
        WriteVertex3d(stream, 0x32, 4, 5, 6, omitOwner: true);

        var doc = OpenSyntheticObjectStream(stream, strict: true);
        Assert.Empty(doc.Diagnostics);
        Assert.Equal([1.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0],
            Assert.Single(doc.Entities, e => e.Handle == 0x30).Geometry!);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void UnreadableChildOwnerFailsPolyline3dReferences(bool corruptSeqEnd, bool zeroHandleStream)
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteVertex3d(stream, 0x32, 4, 5, 6,
            owner: corruptSeqEnd ? 0x30UL : 0x40UL, badOwnerLength: !corruptSeqEnd);
        WriteEntityRecord(stream, 0x06, 0x34, corruptSeqEnd ? 0x40UL : 0x30UL, 0x22, _ => { }, [],
            zeroHandleStream: zeroHandleStream, badOwnerLength: corruptSeqEnd && !zeroHandleStream);

        var doc = OpenSyntheticObjectStream(stream);
        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("incomplete or inconsistent 3D polyline vertices", diagnostic, StringComparison.Ordinal);
        Assert.Equal([1.0], Assert.Single(doc.Entities, e => e.Handle == 0x30).Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Theory]
    [InlineData(true, 7)] // unassigned code
    [InlineData(false, 7)]
    [InlineData(true, 12)] // relative reference before the first handle
    [InlineData(false, 12)]
    public void AnInvalidChildOwnerIsNotTreatedAsAbsent(bool corruptSeqEnd, byte code)
    {
        const ulong value = 0x7F;
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x34]);
        WriteVertex3d(stream, 0x31, 1, 2, 3);
        WriteVertex3d(stream, 0x32, 4, 5, 6,
            owner: corruptSeqEnd ? 0x30UL : value, ownerCode: corruptSeqEnd ? (byte)4 : code);
        WriteEntityRecord(stream, 0x06, 0x34, corruptSeqEnd ? value : 0x30UL, 0x22, _ => { }, [],
            ownerCode: corruptSeqEnd ? code : (byte)4);

        var doc = OpenSyntheticObjectStream(stream);

        var diagnostic = Assert.Single(doc.Diagnostics);
        Assert.Contains("incomplete or inconsistent 3D polyline vertices", diagnostic, StringComparison.Ordinal);
        Assert.Equal([1.0], Assert.Single(doc.Entities, e => e.Handle == 0x30).Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Fact]
    public void MissingSeqEndOwnerIsRecoveredFromUniqueReferenceInAnyStreamOrder()
    {
        static RecordBitWriter Build(bool moveFirstSeqEndAfterSecondHeader)
        {
            var stream = NewObjectStream();
            WritePolyline3d(stream, 2, [0x31, 0x32, 0x34], handle: 0x30);
            WriteVertex3d(stream, 0x31, 1, 2, 3, owner: 0x30);
            WriteVertex3d(stream, 0x32, 4, 5, 6, owner: 0x30);
            if (!moveFirstSeqEndAfterSecondHeader)
            {
                WriteSeqEnd(stream, 0x34, 0);
            }

            WritePolyline3d(stream, 2, [0x41, 0x42, 0x44], handle: 0x40);
            if (moveFirstSeqEndAfterSecondHeader)
            {
                WriteSeqEnd(stream, 0x34, 0);
            }

            WriteVertex3d(stream, 0x41, 7, 8, 9, owner: 0x40);
            WriteVertex3d(stream, 0x42, 10, 11, 12, owner: 0x40);
            WriteSeqEnd(stream, 0x44, 0x40);
            return stream;
        }

        foreach (bool moved in new[] { false, true })
        {
            var doc = OpenSyntheticObjectStream(Build(moved), strict: true);

            Assert.Empty(doc.Diagnostics);
            Assert.Equal([1.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0],
                Assert.Single(doc.Entities, e => e.Handle == 0x30).Geometry!);
            Assert.Equal([1.0, 7.0, 8.0, 9.0, 10.0, 11.0, 12.0],
                Assert.Single(doc.Entities, e => e.Handle == 0x40).Geometry!);
        }
    }

    [Fact]
    public void AmbiguousMissingSeqEndOwnerIsDiagnosedConsistently()
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 2, [0x31, 0x32, 0x34], handle: 0x30);
        WritePolyline3d(stream, 2, [0x41, 0x42, 0x34], handle: 0x40);
        WriteVertex3d(stream, 0x31, 1, 2, 3, owner: 0x30);
        WriteVertex3d(stream, 0x32, 4, 5, 6, owner: 0x30);
        WriteVertex3d(stream, 0x41, 7, 8, 9, owner: 0x40);
        WriteVertex3d(stream, 0x42, 10, 11, 12, owner: 0x40);
        WriteSeqEnd(stream, 0x34, 0);

        var doc = OpenSyntheticObjectStream(stream);

        Assert.Equal(2, doc.Diagnostics.Count);
        Assert.All(doc.Diagnostics, d =>
            Assert.Contains("incomplete or inconsistent 3D polyline vertices", d, StringComparison.Ordinal));
        Assert.Equal([1.0], Assert.Single(doc.Entities, e => e.Handle == 0x30).Geometry!);
        Assert.Equal([1.0], Assert.Single(doc.Entities, e => e.Handle == 0x40).Geometry!);
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Fact]
    public void Polyline3dReferencesBelowRenderingMinimumMustMatchOwnerAndSeqEnd()
    {
        var vertices = Vertices();
        var seqEnds = SeqEnds(9);
        Assert.True(DwgDocument.ArePolyline3dReferencesConsistent(9, [12], 0x20, vertices, seqEnds));
        Assert.False(DwgDocument.ArePolyline3dReferencesConsistent(9, [12], 0x21, vertices, seqEnds));
        Assert.False(DwgDocument.ArePolyline3dReferencesConsistent(9, [12], 0x31, vertices, seqEnds));
        Assert.False(DwgDocument.ArePolyline3dReferencesConsistent(9, [12, 14], 0x20, vertices,
            new Dictionary<ulong, ulong?> { [0x20] = null }));
    }

    [Theory]
    [InlineData(1, 32, 32)]
    [InlineData(2, 32, 32)]
    [InlineData(0, 40, 48)]
    [InlineData(0, 33, 32)]
    [InlineData(1, 40, 48)]
    public void DocumentKeepsPolyline3dFitMarkersAndDxfExportReportsFittedPolylinesAsUnsupported(
        byte splineFlags, byte fittedVertexFlags, byte frameFlags)
    {
        static RecordBitWriter Build(byte polylineSplineFlags, byte vertexRoleFlags, byte frameRoleFlags)
        {
            var stream = NewObjectStream();
            WritePolyline3d(stream, 8, [0x51, 0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x5A],
                handle: 0x50, layer: 0, splineFlags: polylineSplineFlags, closedFlags: 0, omitOwner: true);
            // Five fitted vertices and three frame control points.
            WriteVertex3d(stream, 0x51, 0, 0, 0, owner: 0x50, flags: vertexRoleFlags);
            WriteVertex3d(stream, 0x52, 2, 4, 0, owner: 0x50, flags: vertexRoleFlags);
            WriteVertex3d(stream, 0x53, 4, 6, 0, owner: 0x50, flags: vertexRoleFlags);
            WriteVertex3d(stream, 0x54, 6, 6, 0, owner: 0x50, flags: vertexRoleFlags);
            WriteVertex3d(stream, 0x55, 8, 4, 0, owner: 0x50, flags: vertexRoleFlags);
            WriteVertex3d(stream, 0x56, 0, 0, 0, owner: 0x50, flags: frameRoleFlags);
            WriteVertex3d(stream, 0x57, 5, 12, 0, owner: 0x50, flags: frameRoleFlags);
            WriteVertex3d(stream, 0x58, 10, 0, 0, owner: 0x50, flags: frameRoleFlags);
            WriteSeqEnd(stream, 0x5A, 0x50);
            // A genuinely non-model-space entity, unrelated to the polyline.
            WriteEntityRecord(stream, 0x13, 0x60, 0x1C, 0x22, p =>
            {
                p.WriteBit(true); // z is zero
                p.WriteRawDouble(1);
                p.WriteTwoBits(0); // end x = start x
                p.WriteRawDouble(2);
                p.WriteTwoBits(0); // end y = start y
                p.WriteBit(true); // thickness 0
                p.WriteBit(true); // default extrusion
            }, []);
            return stream;
        }

        var fitted = OpenSyntheticObjectStream(Build(splineFlags, fittedVertexFlags, frameFlags), strict: true);
        var control = OpenSyntheticObjectStream(Build(0, 32, 32), strict: true);
        Assert.Empty(fitted.Diagnostics);
        Assert.Empty(control.Diagnostics);

        var fittedPolyline = Assert.Single(fitted.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        var controlPolyline = Assert.Single(control.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.False(Assert.Single(fitted.Entities, e => e.TypeCode == 0x13).IsModelSpace);
        Assert.True(fittedPolyline.IsPolyline3dFitted);
        Assert.False(controlPolyline.IsPolyline3dFitted);
        Assert.Equal(controlPolyline.Geometry, fittedPolyline.Geometry);
        Assert.Equal(8, (fittedPolyline.Geometry!.Length - 1) / 3);

        using var fittedStream = new MemoryStream();
        var fittedResult = DwgDxfExporter.Write(fitted, fittedStream);
        Assert.Equal(0, fittedResult.Written);
        Assert.Equal(0, fittedResult.Invalid);
        Assert.Equal(10, fittedResult.OutsideModelSpace);
        Assert.Equal(DwgEntityKind.Polyline3d, Assert.Single(fittedResult.UnsupportedByKind).Key);
        Assert.Equal(1, fittedResult.UnsupportedByKind[DwgEntityKind.Polyline3d]);
        string fittedText = Encoding.UTF8.GetString(fittedStream.ToArray());
        Assert.DoesNotContain("\r\nPOLYLINE\r\n", fittedText, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\nVERTEX\r\n", fittedText, StringComparison.Ordinal);

        using var controlStream = new MemoryStream();
        var controlResult = DwgDxfExporter.Write(control, controlStream);
        Assert.Equal(1, controlResult.Written);
        Assert.Equal(0, controlResult.Invalid);
        Assert.Equal(1, controlResult.OutsideModelSpace);
        Assert.Empty(controlResult.UnsupportedByKind);
        string controlText = Encoding.UTF8.GetString(controlStream.ToArray());
        Assert.Contains("\r\nPOLYLINE\r\n", controlText, StringComparison.Ordinal);
        Assert.Equal(8, controlText.Split("\r\nVERTEX\r\n").Length - 1);
    }

    [Theory]
    [InlineData(false, false, false, 0)] // control: explicit owners on every child
    [InlineData(true, false, false, 0)] // SEQEND stored owner recovered from the polyline's reference
    [InlineData(true, true, false, 0)] // every child stored owner is zero
    [InlineData(false, false, true, 2)] // an unreferenced vertex and SEQEND stay unexported records
    [InlineData(true, true, true, 2)]
    public void DxfExportConsumesExactlyTheAssembledPolyline3dChildRecords(
        bool zeroSeqEndOwner, bool zeroVertexOwners, bool addUnreferencedChildren, int expectedOutsideModelSpace)
    {
        var stream = NewObjectStream();
        WritePolyline3d(stream, 3, [0x51, 0x52, 0x53, 0x54], handle: 0x50, layer: 0, closedFlags: 1, omitOwner: true);
        ulong vertexOwner = zeroVertexOwners ? 0UL : 0x50UL;
        WriteVertex3d(stream, 0x51, 1, 2, 3, owner: vertexOwner);
        WriteVertex3d(stream, 0x52, 4, 5, 6, owner: vertexOwner);
        WriteVertex3d(stream, 0x53, 7, 8, 9, owner: vertexOwner);
        WriteSeqEnd(stream, 0x54, zeroSeqEndOwner ? 0UL : 0x50UL);
        if (addUnreferencedChildren)
        {
            // Same explicit owner as the polyline, but not in its stored reference list.
            WriteVertex3d(stream, 0x55, 10, 11, 12, owner: 0x50);
            WriteSeqEnd(stream, 0x56, 0x50);
        }

        var doc = OpenSyntheticObjectStream(stream, strict: true);
        Assert.Empty(doc.Diagnostics);
        var polyline = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Polyline3d);
        Assert.Equal([1.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0], polyline.Geometry!);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Empty(result.UnsupportedByKind);
        Assert.Equal(expectedOutsideModelSpace, result.OutsideModelSpace);
        string text = Encoding.UTF8.GetString(output.ToArray());
        Assert.Equal(3, text.Split("\r\nVERTEX\r\n").Length - 1);
        Assert.Equal(1, text.Split("\r\nSEQEND\r\n").Length - 1);
    }

    [Theory]
    [InlineData(false, true, 0)]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 1)]
    [InlineData(true, true, 2)]
    public void LegacyPolylineReadsOnlyCompleteStoredReferenceOrder(bool reverseRecords, bool validTerminator, int invalidId)
    {
        var stream = NewObjectStream();
        WriteEntityRecord(stream, 0x0F, 0x50, 0, 0, p =>
        {
            p.WritePackedShortRaw(133); // Closed, spline-fit and continuous linetype.
            p.WritePackedShortRaw(6); // Cubic spline fit.
            p.WriteTwoBits(0); p.WriteRawDouble(0.75); // Default start width.
            p.WriteTwoBits(0); p.WriteRawDouble(1.25); // Default end width.
            p.WriteBit(true); // Default thickness.
            p.WriteTwoBits(0); p.WriteRawDouble(5); // Elevation.
            p.WriteBit(true); // Default OCS normal.
            p.WriteTwoBits(1); p.WriteRawByte(3);
        }, [0x51, 0x52, 0x53, 0x54], omitOwner: true);

        var vertices = new (ulong Handle, double X, double Y, double Bulge, double WidthStart, double WidthEnd)[]
        {
            (0x51, 1, 2, 0.4, -0.5, 0.5), (0x52, 4, 2, -0.15, 0.125, 0.875), (0x53, 4, 3, 0.25, 0, 0),
        };
        if (reverseRecords)
            Array.Reverse(vertices);

        foreach (var v in vertices)
        {
            WriteEntityRecord(stream, 0x0A, v.Handle, 0x50, 0, p =>
            {
                p.WriteRawByte(v.Handle == 0x51 ? (byte)16 : v.Handle == 0x52 ? (byte)8 : (byte)0);
                p.WriteTwoBits(0); p.WriteRawDouble(v.X);
                p.WriteTwoBits(0); p.WriteRawDouble(v.Y);
                p.WriteTwoBits(2); // Z.
                p.WriteTwoBits(0); p.WriteRawDouble(v.WidthStart);
                if (v.WidthStart >= 0) { p.WriteTwoBits(0); p.WriteRawDouble(v.WidthEnd); }
                p.WriteTwoBits(0); p.WriteRawDouble(v.Bulge);
                if (v.Handle == 0x51)
                {
                    p.WriteTwoBits(0);
                    foreach (byte part in BitConverter.GetBytes(-50000)) p.WriteRawByte(part);
                }
                else if (v.Handle == 0x52) p.WriteTwoBits(invalidId == 1 ? 3u : 2u);
                else { p.WriteTwoBits(1); p.WriteRawByte(7); }
                p.WriteTwoBits(2); // No tangent.
                if (invalidId == 2 && v.Handle == 0x52) p.WriteBit(false); // Surplus body bit.
            }, []);
        }
        WriteSeqEnd(stream, 0x54, validTerminator ? 0x50UL : 0x60UL);

        var doc = OpenSyntheticObjectStream(stream, strict: validTerminator && invalidId == 0);
        if (invalidId == 0)
            AssertRecordOrderReported(doc, validTerminator ? [] : [0x50]);
        else
            Assert.Contains("VERTEX_2D identifier", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        var poly = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        double[] expected = validTerminator
            ? [1, 5, 1, 2, 0.4, 4, 2, -0.15, 4, 3, 0.25]
            : [1, 5, 4, 3, 0.25, 4, 2, -0.15, 1, 2, 0.4];
        Assert.Equal(expected, poly.Geometry!);
        Assert.Equal(new DwgPoint2D(0.75, 1.25), poly.PolylineDefaultWidths);
        DwgPoint2D[] expectedWidths = validTerminator
            ? [new(0.5, 0.5), new(0.125, 0.875), new(0, 0)]
            : [new(0, 0), new(0.125, 0.875), new(0.5, 0.5)];
        Assert.Equal(expectedWidths, poly.PolylineVertexWidths);
        using var output = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, output, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = System.Text.Json.JsonDocument.Parse(output.ToArray());
        var row = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "POLYLINE_2D");
        Assert.Equal(validTerminator && invalidId == 0, row.TryGetProperty("polyline2dVertexIds", out var ids));
        if (validTerminator && invalidId == 0)
        {
            Assert.Equal(new int[] { -50000, 0, 7 }, poly.Polyline2dVertexIds);
            Assert.Equal(poly.Polyline2dVertexIds, ids.EnumerateArray().Select(id => id.GetInt32()));
        }
        else Assert.Null(poly.Polyline2dVertexIds);
        Assert.Equal(133u, poly.Polyline2dFlags);
        Assert.Equal(6u, poly.Polyline2dCurveType);
        Assert.Equal(validTerminator ? new byte[] { 16, 8, 0 } : new byte[] { 0, 8, 16 }, poly.Polyline2dVertexFlags);
    }

    [Fact]
    public void LegacyPolylineVertexBodyCrossingHandleStreamIsRejectedWithDiagnostic()
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, shortBulge: true);
        WriteLegacyVertex2d(stream, 0x53, 0x50, 4, 3, 0.25);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream);

        Assert.Equal(2, doc.Diagnostics.Count);
        Assert.Contains("entity 50: incomplete or inconsistent 2D polyline vertices", doc.Diagnostics[1], StringComparison.Ordinal);
        string diagnostic = doc.Diagnostics[0];
        Assert.Contains("entity 52", diagnostic, StringComparison.Ordinal);
        Assert.Contains("VERTEX_2D body crosses the handle stream boundary", diagnostic, StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Entities, e => e.Handle == 0x52);
        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        Assert.Null(polyline.Polyline2dChildHandles);
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 3, 0.25], polyline.Geometry!);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(new KeyValuePair<DwgEntityKind, int>(DwgEntityKind.Polyline, 1),
            Assert.Single(result.UnsupportedByKind));
        Assert.Empty(DxfEntities(Encoding.UTF8.GetString(output.ToArray())));
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true));
    }

    [Fact]
    public void LegacyPolylineCountBorrowingHandleBitKeepsRecordOrder()
    {
        static RecordBitWriter Build(bool omitLastCountBit)
        {
            var stream = NewObjectStream();
            WriteEntityRecord(stream, 0x0F, 0x50, 0, 0, p =>
            {
                p.WritePackedShortRaw(1); // Closed.
                p.WritePackedShortRaw(0); // No curve fitting.
                p.WriteTwoBits(2); // Default start/end widths.
                p.WriteTwoBits(2);
                p.WriteBit(true); // Default thickness.
                p.WriteTwoBits(0); p.WriteRawDouble(5); // Elevation.
                p.WriteBit(true); // Default OCS normal.
                p.WriteTwoBits(1); // Owned vertex count is a byte.
                if (omitLastCountBit)
                {
                    p.WriteBits(1, 7); // Count 3 with its last bit left to the handle stream.
                }
                else
                {
                    p.WriteRawByte(3);
                }
            }, [0x51, 0x52, 0x53, 0x54], omitOwner: true, layerCode: 8);
            // Handle code 8 starts with a 1 bit, so the short count borrows it and reads back as 3.

            WriteLegacyVertices(stream, reverse: true);
            WriteSeqEnd(stream, 0x54, 0x50);
            return stream;
        }

        var control = OpenSyntheticObjectStream(Build(omitLastCountBit: false), strict: true);
        Assert.Empty(control.Diagnostics);
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15, 4, 3, 0.25],
            Assert.Single(control.Entities, e => e.TypeCode == 0x0F).Geometry!);

        var doc = OpenSyntheticObjectStream(Build(omitLastCountBit: true));
        AssertRecordOrderReported(doc, 0x50);
        Assert.Equal([1, 5, 4, 3, 0.25, 4, 2, -0.15, 1, 2, 0.4],
            Assert.Single(doc.Entities, e => e.TypeCode == 0x0F).Geometry!);
    }

    [Theory]
    [InlineData(false, false, true)] // Control: explicit owners allow stored order.
    [InlineData(true, false, true)] // A successfully read null owner still allows stored order.
    [InlineData(false, true, false)] // An unreadable vertex owner keeps record order.
    public void LegacyPolylineUnreadableVertexOwnerKeepsRecordOrder(
        bool omitMiddleOwner, bool badMiddleOwnerLength, bool expectStoredOrder)
    {
        var stream = NewObjectStream();
        WriteEntityRecord(stream, 0x0F, 0x50, 0, 0, p =>
        {
            p.WritePackedShortRaw(1); // Closed.
            p.WritePackedShortRaw(0); // No curve fitting.
            p.WriteTwoBits(2); // Default start/end widths.
            p.WriteTwoBits(2);
            p.WriteBit(true); // Default thickness.
            p.WriteTwoBits(0); p.WriteRawDouble(5); // Elevation.
            p.WriteBit(true); // Default OCS normal.
            p.WriteTwoBits(1); p.WriteRawByte(3);
        }, [0x51, 0x52, 0x53, 0x54], omitOwner: true);
        WriteLegacyVertices(stream, reverse: true, badMiddleOwnerLength, omitMiddleOwner);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream, strict: expectStoredOrder);
        AssertRecordOrderReported(doc, expectStoredOrder ? [] : [0x50]);
        double[] expected = expectStoredOrder
            ? [1, 5, 1, 2, 0.4, 4, 2, -0.15, 4, 3, 0.25]
            : [1, 5, 4, 3, 0.25, 4, 2, -0.15, 1, 2, 0.4];
        Assert.Equal(expected, Assert.Single(doc.Entities, e => e.TypeCode == 0x0F).Geometry!);
    }

    [Fact]
    public void OwnerlessLegacySeqEndWithUniqueClaimUsesStoredOrderAndExports()
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, layer: 0);
        WriteLegacyVertices(stream, reverse: true);
        WriteSeqEnd(stream, 0x54, 0);

        var doc = OpenSyntheticObjectStream(stream, strict: true);

        Assert.Empty(doc.Diagnostics);
        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15, 4, 3, 0.25], polyline.Geometry!);
        Assert.Equal(new ulong[] { 0x51, 0x52, 0x53, 0x54 }, polyline.Polyline2dChildHandles);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(0, result.OutsideModelSpace);
        Assert.Empty(result.UnsupportedByKind);
        var records = DxfEntities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(["POLYLINE", "VERTEX", "VERTEX", "VERTEX", "SEQEND"],
            records.Select(r => r[0].Single()));
        Assert.Equal(new double[] { 1, 4, 4 },
            records.Skip(1).Take(3).Select(r => double.Parse(r[10].Single(), CultureInfo.InvariantCulture)));
        Assert.Equal(new double[] { 2, 2, 3 },
            records.Skip(1).Take(3).Select(r => double.Parse(r[20].Single(), CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitLegacySeqEndOwnerKeepsStoredOrderWhenAlsoClaimed(bool claimedByPolyline3d)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, layer: 0);
        if (claimedByPolyline3d)
        {
            WritePolyline3d(stream, 2, [0x61, 0x62, 0x54], handle: 0x60);
            WriteVertex3d(stream, 0x61, 10, 11, 12, owner: 0x60);
            WriteVertex3d(stream, 0x62, 13, 14, 15, owner: 0x60);
        }
        else
        {
            WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x61, 0x62, 0x63, 0x54], layer: 0);
            WriteLegacyVertex2d(stream, 0x61, 0x60, 10, 11, 0);
            WriteLegacyVertex2d(stream, 0x62, 0x60, 12, 13, 0);
            WriteLegacyVertex2d(stream, 0x63, 0x60, 14, 15, 0);
        }

        WriteLegacyVertices(stream, reverse: true);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream);
        var polyline = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15, 4, 3, 0.25], polyline.Geometry!);
        Assert.Equal(new ulong[] { 0x51, 0x52, 0x53, 0x54 }, polyline.Polyline2dChildHandles);
        if (claimedByPolyline3d)
        {
            Assert.Contains(doc.Diagnostics,
                d => d.Contains("incomplete or inconsistent 3D polyline vertices", StringComparison.Ordinal));
        }
        else
        {
            AssertRecordOrderReported(doc, 0x60);
        }

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);
        Assert.Equal(1, result.Written);
        var records = DxfEntities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(["POLYLINE", "VERTEX", "VERTEX", "VERTEX", "SEQEND"],
            records.Select(r => r[0].Single()));
        Assert.Equal(new double[] { 1, 4, 4 },
            records.Skip(1).Take(3).Select(r => double.Parse(r[10].Single(), CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void OwnerlessLegacySeqEndClaimedByAnotherPolyline2dKeepsRecordOrder()
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, layer: 0);
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x61, 0x62, 0x63, 0x54], layer: 0);
        WriteLegacyVertices(stream, reverse: true);
        WriteLegacyVertex2d(stream, 0x61, 0x60, 10, 11, 0);
        WriteLegacyVertex2d(stream, 0x62, 0x60, 12, 13, 0);
        WriteLegacyVertex2d(stream, 0x63, 0x60, 14, 15, 0);
        WriteSeqEnd(stream, 0x54, 0);

        var doc = OpenSyntheticObjectStream(stream);

        AssertRecordOrderReported(doc, 0x50, 0x60);
        var first = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        Assert.Equal([1, 5, 4, 3, 0.25, 4, 2, -0.15, 1, 2, 0.4], first.Geometry!);
        Assert.Null(first.Polyline2dChildHandles);
        var second = Assert.Single(doc.Entities, e => e.Handle == 0x60);
        Assert.Equal([1, 5, 10, 11, 0, 12, 13, 0, 14, 15, 0], second.Geometry!);
        Assert.Null(second.Polyline2dChildHandles);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(new KeyValuePair<DwgEntityKind, int>(DwgEntityKind.Polyline, 2),
            Assert.Single(result.UnsupportedByKind));
        Assert.Equal(7, result.OutsideModelSpace);
        Assert.Empty(DxfEntities(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OwnerlessLegacySeqEndClaimedByPolyline3dKeepsRecordOrder(int threeDimensionalClaimants)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, layer: 0);
        for (int i = 0; i < threeDimensionalClaimants; i++)
        {
            ulong parent = 0x60UL + (ulong)(i * 0x10);
            ulong first = parent + 1;
            ulong second = parent + 2;
            WritePolyline3d(stream, 2, [first, second, 0x54], handle: parent);
            WriteVertex3d(stream, first, 10 + i * 10, 11, 12, owner: parent);
            WriteVertex3d(stream, second, 13 + i * 10, 14, 15, owner: parent);
        }

        WriteLegacyVertices(stream, reverse: true);
        WriteSeqEnd(stream, 0x54, 0);

        var doc = OpenSyntheticObjectStream(stream);
        var polyline = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        Assert.Equal([1, 5, 4, 3, 0.25, 4, 2, -0.15, 1, 2, 0.4], polyline.Geometry!);
        Assert.Null(polyline.Polyline2dChildHandles);
        if (threeDimensionalClaimants == 1)
        {
            AssertRecordOrderReported(doc, 0x50);
        }
        else
        {
            Assert.Equal(3, doc.Diagnostics.Count);
            Assert.Equal(2, doc.Diagnostics.Count(d =>
                d.Contains("incomplete or inconsistent 3D polyline vertices", StringComparison.Ordinal)));
            Assert.Single(doc.Diagnostics, d => d.Contains("entity 50: incomplete or inconsistent 2D", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyPolylineWithIncompleteOrForeignTerminatedSequenceIsUnsupportedAndNotConsumed(bool incomplete)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, layer: 0);
        if (incomplete)
        {
            WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4);
            WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15);
        }
        else
        {
            WriteLegacyVertices(stream, reverse: true);
        }

        WriteSeqEnd(stream, 0x54, incomplete ? 0x50UL : 0x60UL);

        var doc = OpenSyntheticObjectStream(stream);

        AssertRecordOrderReported(doc, 0x50);
        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        Assert.Null(polyline.Polyline2dChildHandles);
        double[] expected = incomplete
            ? [1, 5, 1, 2, 0.4, 4, 2, -0.15]
            : [1, 5, 4, 3, 0.25, 4, 2, -0.15, 1, 2, 0.4];
        Assert.Equal(expected, polyline.Geometry!);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(new KeyValuePair<DwgEntityKind, int>(DwgEntityKind.Polyline, 1),
            Assert.Single(result.UnsupportedByKind));
        Assert.Equal(incomplete ? 3 : 4, result.OutsideModelSpace);
        Assert.Empty(DxfEntities(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Theory]
    [InlineData(-1.0, 0.0, 0.0, 0.0, 0.0)]
    [InlineData(0.0, -1.0, 0.0, 0.0, 0.0)]
    [InlineData(double.NaN, 0.0, 0.0, 0.0, 0.0)]
    [InlineData(0.0, double.PositiveInfinity, 0.0, 0.0, 0.0)]
    [InlineData(0.0, 0.0, 0.0, 0.0, -1.0)]
    [InlineData(0.0, 0.0, 0.0, 0.0, double.NaN)]
    [InlineData(0.0, 0.0, 0.0, double.PositiveInfinity, 0.0)]
    [InlineData(0.0, 0.0, double.NaN, 0.0, 0.0)]
    [InlineData(0.0, 0.0, double.PositiveInfinity, 0.0, 0.0)]
    public void LegacyPolylineRejectsNegativeAndNonFiniteWidthsAndThickness(
        double defaultStartWidth, double defaultEndWidth, double thickness, double vertexStartWidth, double vertexEndWidth)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0,
            defaultWidths: (defaultStartWidth, defaultEndWidth), thickness: thickness, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4,
            startWidth: vertexStartWidth, endWidth: vertexEndWidth);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15,
            startWidth: vertexStartWidth, endWidth: vertexEndWidth);
        WriteLegacyVertex2d(stream, 0x53, 0x50, 4, 3, 0.25,
            startWidth: vertexStartWidth, endWidth: vertexEndWidth);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream, strict: true);

        Assert.Empty(doc.Diagnostics);
        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        Assert.NotNull(polyline.Polyline2dChildHandles);

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);
        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(result.UnsupportedByKind);
        Assert.Empty(DxfEntities(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Theory]
    [InlineData((byte)13, 60)]
    [InlineData((byte)30, -2)]
    [InlineData((byte)31, -3)]
    public void ReassembledPolylinesKeepTheHeaderLineWeight(byte storedWeight, short expectedWeight)
    {
        var twoD = NewObjectStream();
        WriteLegacyPolyline2d(twoD, 0x50, storedWeight);
        WriteLegacyVertices(twoD, reverse: false);
        WriteSeqEnd(twoD, 0x54, 0x50);

        var twoDDoc = OpenSyntheticObjectStream(twoD, strict: true);
        Assert.Empty(twoDDoc.Diagnostics);
        var assembled2d = Assert.Single(twoDDoc.Entities, e => e.TypeCode == 0x0F);
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15, 4, 3, 0.25], assembled2d.Geometry!);
        Assert.Equal(expectedWeight, assembled2d.LineWeight!.Value);

        var threeD = NewObjectStream();
        WritePolyline3d(threeD, 2, [0x31, 0x32, 0x34], lineWeight: storedWeight, omitOwner: true);
        WriteVertex3d(threeD, 0x31, 1, 2, 3, omitOwner: true);
        WriteVertex3d(threeD, 0x32, 4, 5, 6, omitOwner: true);
        WriteSeqEnd(threeD, 0x34, 0x30);

        var threeDDoc = OpenSyntheticObjectStream(threeD, strict: true);
        Assert.Empty(threeDDoc.Diagnostics);
        var assembled3d = Assert.Single(threeDDoc.Entities, e => e.TypeCode == 0x10);
        Assert.Equal([1.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0], assembled3d.Geometry!);
        Assert.Equal(expectedWeight, assembled3d.LineWeight!.Value);

        // The assembled 3D polyline is exported as POLYLINE; its header keeps the decoded lineweight.
        var exportDoc = new DwgDocument("synthetic.dwg", threeDDoc.FileHeader, threeDDoc.Entities,
            layers: [new DwgLayerInfo { Handle = 0x22, Name = "0" }]);
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(exportDoc, output);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var records = DxfEntities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(["POLYLINE", "VERTEX", "VERTEX", "SEQEND"], records.Select(r => r[0].Single()));
        Assert.Equal(expectedWeight.ToString(CultureInfo.InvariantCulture), records[0][370].Single());
    }

    /// <summary>An incremental save appends the new copy of a record and leaves the replaced one in the stream.</summary>
    [Fact]
    public void ReplacedCopiesOfEntitiesAreLeftOut()
    {
        ulong[] children = [0x51, 0x52, 0x53, 0x54];
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: children, storedFlags: 0, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 9, 9, 0);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15);
        WriteLegacyVertex2d(stream, 0x53, 0x50, 4, 3, 0.25);
        WriteSeqEnd(stream, 0x54, 0x50);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4);
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: children, storedFlags: 1, layer: 0);

        var doc = OpenSyntheticObjectStream(stream, strict: true);

        Assert.Equal([0x52UL, 0x53, 0x54, 0x51, 0x50], doc.Entities.Select(e => e.Handle));
        // The polyline's vertex list, not the place of the new copy in the stream, orders the vertices.
        var polyline = doc.Entities[^1];
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15, 4, 3, 0.25], polyline.Geometry!);
        Assert.Equal(children, polyline.Polyline2dChildHandles);
    }

    [Theory]
    [InlineData("AC1027")]
    [InlineData("AC1032")]
    public void VerifiedSingleVertexPolylineKeepsItsIdentifierWithoutBeingDrawable(string magic)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x54], declaredCount: 1, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream, strict: true, magic: magic);

        Assert.Empty(doc.Diagnostics);
        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        Assert.Equal([1, 5], polyline.Geometry!);
        Assert.Equal([0x51UL, 0x54UL], polyline.Polyline2dChildHandles!);
        int[] expectedIds = [7];
        Assert.Equal(expectedIds, polyline.Polyline2dVertexIds);

        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        var row = Assert.Single(parsed.RootElement.GetProperty("entities").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "POLYLINE_2D");
        Assert.Equal([7], row.GetProperty("polyline2dVertexIds").EnumerateArray().Select(id => id.GetInt32()));

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, output);
        Assert.Equal(0, result.Written);
        Assert.Empty(DxfEntities(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Theory]
    [InlineData("AC1027")]
    [InlineData("AC1032")]
    public void CountBorrowingTheStringsFlagIsNotCertifiedAsChildEvidence(string magic)
    {
        DwgDocument Open(bool omitLastCountBit)
        {
            var stream = NewObjectStream();
            WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0,
                omitLastCountBit: omitLastCountBit);
            WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7);
            WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0);
            WriteSeqEnd(stream, 0x54, 0x50);
            return OpenSyntheticObjectStream(stream, magic: magic);
        }

        var control = Open(omitLastCountBit: false);
        Assert.Empty(control.Diagnostics);
        var intact = Assert.Single(control.Entities, e => e.TypeCode == 0x0F);
        Assert.Equal([0x51UL, 0x52UL, 0x54UL], intact.Polyline2dChildHandles!);
        int[] expectedIds = [7, 0];
        Assert.Equal(expectedIds, intact.Polyline2dVertexIds);

        var doc = Open(omitLastCountBit: true);
        AssertRecordOrderReported(doc, 0x50);
        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15], polyline.Geometry!);
        Assert.Null(polyline.Polyline2dChildHandles);
        Assert.Null(polyline.Polyline2dVertexIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnerlessVerticesClaimedByTwoHeadersWithholdTheirIdentifiers(bool explicitOwner)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: !explicitOwner);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: !explicitOwner);
        WriteSeqEnd(stream, 0x54, 0x50);
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x52, 0x51, 0x64], declaredCount: 2, layer: 0);
        WriteSeqEnd(stream, 0x64, 0x60);

        var doc = OpenSyntheticObjectStream(stream);

        var first = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        var second = Assert.Single(doc.Entities, e => e.Handle == 0x60);
        Assert.Null(second.Polyline2dVertexIds);
        if (explicitOwner)
        {
            // The vertices name the first header as their owner, which settles the competing claim.
            int[] expectedIds = [7, 0];
            Assert.Equal(expectedIds, first.Polyline2dVertexIds);
        }
        else
        {
            Assert.Null(first.Polyline2dVertexIds);
        }
    }

    [Fact]
    public void SecondHeaderWithForeignSeqEndDoesNotWithholdSharedVertexIdentifiers()
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
        WriteSeqEnd(stream, 0x54, 0x50);
        // The second header names the same vertices, but its SEQEND belongs to another polyline.
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x52, 0x51, 0x64], declaredCount: 2, layer: 0);
        WriteSeqEnd(stream, 0x64, 0x70);

        var doc = OpenSyntheticObjectStream(stream);

        var first = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        Assert.Equal([0x51UL, 0x52UL, 0x54UL], first.Polyline2dChildHandles!);
        int[] expectedIds = [7, 0];
        Assert.Equal(expectedIds, first.Polyline2dVertexIds);
        Assert.Null(Assert.Single(doc.Entities, e => e.Handle == 0x60).Polyline2dVertexIds);
    }

    [Fact]
    public void SecondHeaderWithRepeatedVertexReferenceDoesNotWithholdSharedVertexIdentifiers()
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
        WriteSeqEnd(stream, 0x54, 0x50);
        // The second list names the first vertex twice, so it does not claim any vertex.
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x51, 0x51, 0x64], declaredCount: 2, layer: 0);
        WriteSeqEnd(stream, 0x64, 0x60);

        var doc = OpenSyntheticObjectStream(stream);

        var first = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        int[] expectedIds = [7, 0];
        Assert.Equal(expectedIds, first.Polyline2dVertexIds);
    }

    /// <summary>
    /// A second header names one of the first polyline's ownerless vertices, then <paramref name="other"/>,
    /// and ends at <paramref name="terminator"/>. Only a list that could be its own sequence competes for the vertex.
    /// </summary>
    [Theory]
    [InlineData(0x51UL, 0x64UL, true)] // Its own SEQEND and both shared vertices.
    [InlineData(0x61UL, 0x64UL, true)] // A vertex that names the second header as its owner.
    [InlineData(0x61UL, 0x65UL, true)] // An ownerless SEQEND that no other header names.
    [InlineData(0x51UL, 0x99UL, false)] // Missing SEQEND.
    [InlineData(0x51UL, 0x61UL, false)] // The terminator is a vertex.
    [InlineData(0x99UL, 0x64UL, false)] // Missing vertex.
    [InlineData(0x65UL, 0x64UL, false)] // The vertex reference is a SEQEND.
    [InlineData(0x71UL, 0x64UL, false)] // Another polyline's vertex.
    [InlineData(0x72UL, 0x64UL, false)] // The vertex owner cannot be read.
    public void OnlyStructurallyValidSecondHeaderWithholdsSharedVertexIdentifiers(
        ulong other, ulong terminator, bool competes)
    {
        var stream = NewObjectStream();
        // Written before any header, so record order attaches none of these to the first polyline.
        if (other == 0x61 || terminator == 0x61)
            WriteLegacyVertex2d(stream, 0x61, 0x60, 6, 1, 0);
        WriteLegacyVertex2d(stream, 0x71, 0x70, 7, 1, 0);
        WriteLegacyVertex2d(stream, 0x72, 0x60, 8, 1, 0, badOwnerLength: true);
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
        WriteSeqEnd(stream, 0x54, 0x50);
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x52, other, terminator], declaredCount: 2, layer: 0);
        WriteSeqEnd(stream, 0x64, 0x60);
        WriteSeqEnd(stream, 0x65, 0);

        var doc = OpenSyntheticObjectStream(stream);

        AssertVerifiedFirstPolyline(doc, competes ? null : [7, 0]);
    }

    [Theory]
    [InlineData(null, true)] // B is the only claimant of its SEQEND.
    [InlineData(0x99UL, true)] // C names B's SEQEND but its vertex is missing.
    [InlineData(0x71UL, false)] // C has a valid vertex list, so B's SEQEND is disputed.
    public void OnlyValidVertexListsDisputeAnOwnerlessSeqEnd(ulong? thirdVertex, bool competes)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
        WriteSeqEnd(stream, 0x54, 0x50);
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x52, 0x61, 0x64], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x61, 0x60, 6, 1, 0);
        WriteSeqEnd(stream, 0x64, 0);
        if (thirdVertex is ulong handle)
        {
            WriteLegacyPolyline2d(stream, 0x70, 0, childHandles: [handle, 0x64], declaredCount: 1, layer: 0);
            WriteLegacyVertex2d(stream, 0x71, 0x70, 7, 1, 0);
        }

        var doc = OpenSyntheticObjectStream(stream);
        int[]? expectedIds = competes ? null : [7, 0];
        AssertVerifiedFirstPolyline(doc, expectedIds);
    }

    [Theory]
    [InlineData("AC1027", true, false)]
    [InlineData("AC1032", true, false)]
    [InlineData("AC1027", false, true)]
    [InlineData("AC1032", false, true)]
    public void PolylineBodyWithoutClearStringsMarkerIsNotCertifiedForIdentifiers(string magic, bool extraBit, bool stringsFlag)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0,
            extraBodyBit: extraBit, stringsFlag: stringsFlag);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream, magic: magic);

        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        // The geometry keeps its record-order fallback; the unverified identifiers and list are withheld.
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15], polyline.Geometry!);
        Assert.Null(polyline.Polyline2dChildHandles);
        Assert.Null(polyline.Polyline2dVertexIds);
        AssertRecordOrderReported(doc, 0x50);
        AssertJsonVertexIds(doc, null);
    }

    [Theory]
    [InlineData("AC1027")]
    [InlineData("AC1032")]
    public void IntactPolylineBodyWithClearMarkerKeepsItsIdentifiers(string magic)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream, magic: magic);

        Assert.Empty(doc.Diagnostics);
        AssertVerifiedFirstPolyline(doc, [7, 0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TruncatedVertexStillCountsAsBacklinkAgainstCompetingList(bool truncated)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
        WriteSeqEnd(stream, 0x54, 0x50);
        // The second header lists one explicitly owned vertex and omits the other one it owns.
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x52, 0x61, 0x64], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x61, 0x60, 6, 1, 0);
        WriteLegacyVertex2d(stream, 0x62, 0x60, 8, 1, 0.5, shortBulge: truncated);
        WriteSeqEnd(stream, 0x64, 0x60);

        var doc = OpenSyntheticObjectStream(stream);

        if (truncated)
            Assert.Equal(0x60UL, Assert.NotNull(doc.UndecodedEntityOwner(0x62)).Owner);
        Assert.Null(Assert.Single(doc.Entities, e => e.Handle == 0x60).Polyline2dVertexIds);
        AssertVerifiedFirstPolyline(doc, [7, 0]);
    }

    [Theory]
    [InlineData(false, 0x50UL)]
    [InlineData(true, 0x50UL)]
    [InlineData(true, 0x60UL)]
    public void UnlistedVertexWithholdsIdentifiersWithoutChangingStoredOrderOfReadableVertices(bool truncated, ulong owner)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], storedFlags: 0, declaredCount: 2, layer: 0);
        // The two listed vertices appear in reverse physical order.
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7);
        WriteLegacyVertex2d(stream, 0x62, owner, 8, 1, 0.5, shortBulge: truncated);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream);
        var first = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        int[]? expectedIds = owner == 0x50 ? null : [7, 0];
        Assert.Equal(expectedIds, first.Polyline2dVertexIds);
        AssertJsonVertexIds(doc, expectedIds);
        if (!truncated)
        {
            Assert.Null(first.Polyline2dChildHandles);
            AssertRecordOrderReported(doc, 0x50);
            return;
        }

        Assert.Equal(owner, Assert.NotNull(doc.UndecodedEntityOwner(0x62)).Owner);
        double[] expectedGeometry = [0, 5, 1, 2, 0.4, 4, 2, -0.15];
        Assert.Equal(expectedGeometry, first.Geometry!);
        Assert.StartsWith("entity 62 @", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        Assert.Equal([0x51UL, 0x52UL, 0x54UL], first.Polyline2dChildHandles!);

        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        var row = Assert.Single(parsed.RootElement.GetProperty("entities").EnumerateArray(),
            e => e.GetProperty("handle").GetString() == "50");
        Assert.Equal(expectedGeometry, row.GetProperty("geometry").EnumerateArray().Select(n => n.GetDouble()));

        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(doc, output);
            else DwgDxfExporter.Write(doc, output);
            var records = DxfEntities(Encoding.UTF8.GetString(output.ToArray()));
            Assert.Single(records, record => record[0].Single() == "POLYLINE");
            var vertices = records.Where(record => record[0].Single() == "VERTEX").ToArray();
            Assert.Equal(["1", "4"], vertices.Select(vertex => vertex[10].Single()));
            Assert.Equal(["2", "2"], vertices.Select(vertex => vertex[20].Single()));
            Assert.Equal(0.4, double.Parse(Assert.Single(vertices[0][42]), CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData(false, false, true)] // The omitted vertex is attached by record order only.
    [InlineData(true, false, false)] // B omits a vertex whose stored owner is B.
    [InlineData(true, true, true)] // B lists its explicitly owned vertex.
    public void CompetingVertexListMustIncludeExplicitBacklinks(bool explicitOwner, bool listed, bool competes)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
        WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
        WriteSeqEnd(stream, 0x54, 0x50);
        WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: listed ? [0x52, 0x61, 0x64] : [0x52, 0x64],
            declaredCount: listed ? (byte)2 : (byte)1, layer: 0);
        WriteLegacyVertex2d(stream, 0x61, 0x60, 6, 1, 0, omitOwner: !explicitOwner);
        WriteSeqEnd(stream, 0x64, 0x60);

        var doc = OpenSyntheticObjectStream(stream);
        int[]? expectedIds = competes ? null : [7, 0];
        AssertVerifiedFirstPolyline(doc, expectedIds);
    }

    [Theory]
    [InlineData((ushort)0x0F)] // POLYLINE_2D
    [InlineData((ushort)0x10)] // POLYLINE_3D
    [InlineData((ushort)0x1D)] // POLYLINE_PFACE
    [InlineData((ushort)0x1E)] // POLYLINE_MESH
    public void ReservedOwnedCountTagDoesNotClaimASeqEnd(ushort type)
    {
        foreach (bool reserved in new[] { false, true })
        {
            var stream = NewObjectStream();
            WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
            WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
            WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
            WriteSeqEnd(stream, 0x54, 0x50);
            // The second header competes for a vertex of the first one and ends at an ownerless SEQEND.
            WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x52, 0x61, 0x64], declaredCount: 2, layer: 0);
            WriteLegacyVertex2d(stream, 0x61, 0x60, 6, 1, 0);
            WriteSeqEnd(stream, 0x64, 0);
            // The third one owns nothing. An empty count (tag 10) claims that SEQEND too; tag 11 is not a count.
            uint countTag = reserved ? 3u : 2u;
            if (type == 0x0F)
            {
                WriteLegacyPolyline2d(stream, 0x70, 0, childHandles: [0x64], layer: 0, countTag: countTag);
            }
            else
            {
                WriteEntityRecord(stream, type, 0x70, 0, 0, p =>
                {
                    // Spline and closure flags, or the mesh fields, all zero.
                    if (type == 0x10)
                    {
                        p.WriteRawByte(0);
                        p.WriteRawByte(0);
                    }

                    int meshFields = type == 0x1D ? 2 : type == 0x1E ? 6 : 0;
                    for (int i = 0; i < meshFields; i++) p.WriteTwoBits(2);
                    p.WriteTwoBits(countTag);
                }, [0x64], omitOwner: true);
            }

            var doc = OpenSyntheticObjectStream(stream);

            AssertVerifiedFirstPolyline(doc, reserved ? null : [7, 0]);
        }
    }

    [Theory]
    [InlineData(0x51UL)] // First vertex.
    [InlineData(0x52UL)] // Second vertex.
    [InlineData(0x54UL)] // SEQEND.
    public void ReservedEntityModeIsNotIdentifierOwnershipEvidence(ulong record)
    {
        foreach (bool reserved in new[] { false, true })
        {
            var stream = NewObjectStream();
            WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
            // The control stores a null owner in mode 0; mode 3 stores no owner slot at all.
            WriteLegacyVertex2d(stream, 0x51, record == 0x51 ? 0UL : 0x50, 1, 2, 0.4, vertexId: 7,
                reservedMode: reserved && record == 0x51);
            WriteLegacyVertex2d(stream, 0x52, record == 0x52 ? 0UL : 0x50, 4, 2, -0.15, vertexId: 0,
                reservedMode: reserved && record == 0x52);
            WriteSeqEnd(stream, 0x54, record == 0x54 ? 0UL : 0x50, reservedMode: reserved && record == 0x54);

            var doc = OpenSyntheticObjectStream(stream, strict: true);

            Assert.Empty(doc.Diagnostics);
            AssertVerifiedFirstPolyline(doc, reserved ? null : [7, 0]);
        }
    }

    [Theory]
    [InlineData(0x61UL)] // The competing list's own vertex.
    [InlineData(0x64UL)] // Its SEQEND.
    public void ListWithAReservedEntityModeRecordDoesNotWithholdSharedVertexIdentifiers(ulong record)
    {
        foreach (bool reserved in new[] { false, true })
        {
            var stream = NewObjectStream();
            WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x52, 0x54], declaredCount: 2, layer: 0);
            WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, omitOwner: true);
            WriteLegacyVertex2d(stream, 0x52, 0x50, 4, 2, -0.15, vertexId: 0, omitOwner: true);
            WriteSeqEnd(stream, 0x54, 0x50);
            WriteLegacyPolyline2d(stream, 0x60, 0, childHandles: [0x52, 0x61, 0x64], declaredCount: 2, layer: 0);
            WriteLegacyVertex2d(stream, 0x61, record == 0x61 ? 0UL : 0x60, 6, 1, 0, vertexId: 9,
                reservedMode: reserved && record == 0x61);
            WriteSeqEnd(stream, 0x64, record == 0x64 ? 0UL : 0x60, reservedMode: reserved && record == 0x64);

            var doc = OpenSyntheticObjectStream(stream);

            AssertVerifiedFirstPolyline(doc, reserved ? [7, 0] : null);
            Assert.Null(Assert.Single(doc.Entities, e => e.Handle == 0x60).Polyline2dVertexIds);
        }
    }

    [Theory]
    [InlineData(0x51UL)] // The vertex.
    [InlineData(0x54UL)] // SEQEND.
    public void SingleVertexPolylineWithAReservedEntityModeRecordHasNoIdentifiers(ulong record)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x54], declaredCount: 1, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 7, reservedMode: record == 0x51);
        WriteSeqEnd(stream, 0x54, 0x50, reservedMode: record == 0x54);

        var doc = OpenSyntheticObjectStream(stream, strict: true);

        Assert.Empty(doc.Diagnostics);
        Assert.Null(Assert.Single(doc.Entities, e => e.TypeCode == 0x0F).Polyline2dVertexIds);
        AssertJsonVertexIds(doc, null);
    }

    private static void AssertVerifiedFirstPolyline(DwgDocument doc, int[]? expectedIds)
    {
        var first = Assert.Single(doc.Entities, e => e.Handle == 0x50);
        Assert.Equal([0x51UL, 0x52UL, 0x54UL], first.Polyline2dChildHandles!);
        Assert.Equal([1, 5, 1, 2, 0.4, 4, 2, -0.15], first.Geometry!);
        Assert.Equal(expectedIds, first.Polyline2dVertexIds);
        AssertJsonVertexIds(doc, expectedIds);
    }

    private static void AssertJsonVertexIds(DwgDocument doc, int[]? expectedIds)
    {
        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        var row = Assert.Single(parsed.RootElement.GetProperty("entities").EnumerateArray(),
            e => e.GetProperty("handle").GetString() == "50");
        Assert.Equal(expectedIds is not null, row.TryGetProperty("polyline2dVertexIds", out var ids));
        if (expectedIds is not null)
            Assert.Equal(expectedIds, ids.EnumerateArray().Select(id => id.GetInt32()));
    }

    [Theory]
    [InlineData("AC1027")]
    [InlineData("AC1032")]
    public void VerifiedSingleVertexPolylineWithZeroIdentifierHasNoIdentifiers(string magic)
    {
        var stream = NewObjectStream();
        WriteLegacyPolyline2d(stream, 0x50, 0, childHandles: [0x51, 0x54], declaredCount: 1, layer: 0);
        WriteLegacyVertex2d(stream, 0x51, 0x50, 1, 2, 0.4, vertexId: 0);
        WriteSeqEnd(stream, 0x54, 0x50);

        var doc = OpenSyntheticObjectStream(stream, strict: true, magic: magic);

        Assert.Empty(doc.Diagnostics);
        var polyline = Assert.Single(doc.Entities, e => e.TypeCode == 0x0F);
        Assert.Equal([0x51UL, 0x54UL], polyline.Polyline2dChildHandles!);
        Assert.Null(polyline.Polyline2dVertexIds);

        using var json = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(doc, json, DwgIO.Json.DwgJsonExportOptions.Default);
        using var parsed = System.Text.Json.JsonDocument.Parse(json.ToArray());
        var row = Assert.Single(parsed.RootElement.GetProperty("entities").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "POLYLINE_2D");
        Assert.False(row.TryGetProperty("polyline2dVertexIds", out _));
    }

    private static void AssertRecordOrderReported(DwgDocument doc, params ulong[] handles) =>
        Assert.Equal(
            handles.Select(h => $"entity {h:X}: incomplete or inconsistent 2D polyline vertices, using record order"),
            doc.Diagnostics);

    internal static void WriteLegacyPolyline2d(RecordBitWriter stream, ulong handle, byte lineWeight,
        ulong[]? childHandles = null, ulong owner = 0, bool omitOwner = true,
        ushort storedFlags = 1, ushort curveType = 0, byte declaredCount = 3,
        (double Start, double End)? defaultWidths = null, double? thickness = null, ulong layer = 0x22,
        bool omitLastCountBit = false, bool extraBodyBit = false, bool stringsFlag = false, uint? countTag = null)
    {
        childHandles ??= [0x51, 0x52, 0x53, 0x54];
        WriteEntityRecord(stream, 0x0F, handle, owner, layer, p =>
        {
            p.WritePackedShortRaw(storedFlags);
            p.WritePackedShortRaw(curveType);
            if (defaultWidths is { } widths)
            {
                p.WriteTwoBits(0); p.WriteRawDouble(widths.Start);
                p.WriteTwoBits(0); p.WriteRawDouble(widths.End);
            }
            else
            {
                p.WriteTwoBits(2); // Default start width.
                p.WriteTwoBits(2); // Default end width.
            }

            if (thickness is { } value)
            {
                p.WriteBit(false);
                p.WriteTwoBits(0); p.WriteRawDouble(value);
            }
            else
            {
                p.WriteBit(true); // Default thickness.
            }

            p.WriteTwoBits(0); p.WriteRawDouble(5); // Elevation.
            p.WriteBit(true); // Default OCS normal.
            p.WriteTwoBits(countTag ?? 1);
            if (countTag.HasValue)
            {
                // A bare tag without a payload.
            }
            else if (omitLastCountBit)
            {
                // The count's low bit is absent; the reader takes the strings flag bit in its place.
                p.WriteBits((ulong)(declaredCount >> 1), 7);
            }
            else
            {
                p.WriteRawByte(declaredCount); // Owned vertex count is a byte.
            }
            if (extraBodyBit) p.WriteBit(false); // A surplus typed-body bit before the strings flag.
        }, childHandles, omitOwner: omitOwner, lineWeight: lineWeight, stringsFlag: stringsFlag);
    }

    internal static void WriteLegacyVertex2d(RecordBitWriter stream, ulong handle, ulong owner,
        double x, double y, double bulge, byte flags = 0, double startWidth = 0, double endWidth = 0,
        bool badOwnerLength = false, bool omitOwner = false, bool shortBulge = false, int? vertexId = 0,
        bool reservedMode = false)
    {
        WriteEntityRecord(stream, 0x0A, handle, owner, 0, p =>
        {
            p.WriteRawByte(flags);
            p.WriteTwoBits(0); p.WriteRawDouble(x);
            p.WriteTwoBits(0); p.WriteRawDouble(y);
            p.WriteTwoBits(2); // Z.
            if (startWidth == 0 && endWidth == 0)
            {
                p.WriteTwoBits(2); p.WriteTwoBits(2); // Widths.
            }
            else
            {
                p.WriteTwoBits(0); p.WriteRawDouble(startWidth);
                p.WriteTwoBits(0); p.WriteRawDouble(endWidth);
            }

            p.WriteTwoBits(0); // Bulge.
            if (shortBulge)
            {
                byte[] bytes = BitConverter.GetBytes(bulge);
                for (int i = 0; i < 7; i++)
                {
                    p.WriteRawByte(bytes[i]);
                }
            }
            else
            {
                p.WriteRawDouble(bulge);
            }

            if (vertexId is int id)
            {
                // Tag 0 is a full signed word, tag 1 a byte; zero uses tag 2.
                if (id == 0)
                {
                    p.WriteTwoBits(2);
                }
                else
                {
                    p.WriteTwoBits(1); p.WriteRawByte((byte)id);
                }
            }
            else
            {
                p.WriteTwoBits(3); // Reserved encoding.
            }
            p.WriteTwoBits(2); // No tangent.
        }, [], badOwnerLength: badOwnerLength, omitOwner: omitOwner || reservedMode, reservedMode: reservedMode);
    }

    private static List<ILookup<int, string>> DxfEntities(string text)
    {
        string[] lines = text.Split("\r\n");
        int start = Array.FindIndex(lines, line => line == "ENTITIES") + 1;
        Assert.True(start > 0);
        var records = new List<ILookup<int, string>>();
        while (lines[start + 1] != "ENDSEC")
        {
            int end = start + 2;
            while (lines[end] != "0")
            {
                end += 2;
            }

            records.Add(Enumerable.Range(0, (end - start) / 2)
                .Select(i => (Code: int.Parse(lines[start + 2 * i], CultureInfo.InvariantCulture),
                    Value: lines[start + 2 * i + 1]))
                .ToLookup(pair => pair.Code, pair => pair.Value));
            start = end;
        }

        return records;
    }

    private static void WriteLegacyVertices(RecordBitWriter stream, bool reverse,
        bool badMiddleOwnerLength = false, bool omitMiddleOwner = false)
    {
        var vertices = new (ulong Handle, double X, double Y, double Bulge)[]
        {
            (0x51, 1, 2, 0.4), (0x52, 4, 2, -0.15), (0x53, 4, 3, 0.25),
        };
        if (reverse)
        {
            Array.Reverse(vertices);
        }

        foreach (var v in vertices)
        {
            bool middle = v.Handle == 0x52;
            WriteLegacyVertex2d(stream, v.Handle, 0x50, v.X, v.Y, v.Bulge,
                badOwnerLength: middle && badMiddleOwnerLength, omitOwner: middle && omitMiddleOwner);
        }
    }

    private static (byte[] Payload, DwgObjectInfo Info) BuildPolyline3dPayload(
        ulong[] vertexHandles, ulong terminator, byte declaredCount, bool omitLastCountBit = false)
    {
        var w = new RecordBitWriter();
        w.WriteRawByte(0); // Handle stream length, filled below.
        w.WriteTwoBits(0);
        w.WriteRawByte(0x10);
        w.WriteHandle(0, 0);
        w.WriteTwoBits(2); // No extended data.
        w.WriteBit(false); // No graphics.
        w.WriteTwoBits(0); // Explicit owner.
        w.WriteTwoBits(2); // No reactors.
        w.WriteBit(true); // No extension dictionary.
        w.WriteBit(false); // No AcDs data.
        w.WritePackedShortTag3();
        w.WriteTwoBits(1); // Linetype scale 1.
        w.WriteTwoBits(0); // Default linetype.
        w.WriteTwoBits(0); // Default plotstyle.
        w.WriteTwoBits(0); // Default material.
        w.WriteRawByte(0);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteTwoBits(2);
        w.WriteRawByte(0);
        w.WriteRawByte(0); // Spline flags.
        w.WriteRawByte(1); // Closed.
        w.WriteTwoBits(1); // Owned-object count is a byte here.
        if (omitLastCountBit)
        {
            w.WriteBits((ulong)(declaredCount >> 1), 7);
        }
        else
        {
            w.WriteRawByte(declaredCount);
        }

        int start = w.BitsUsed;
        w.WriteRawByte(0x41); w.WriteRawByte(0x20); // Owner.
        w.WriteRawByte(0x51); w.WriteRawByte(0x22); // Layer.
        foreach (ulong vertexHandle in vertexHandles)
        {
            w.WriteHandle(3, 1, vertexHandle);
        }

        w.WriteHandle(3, 1, terminator);
        byte[] payload = w.ToArray();
        payload[0] = (byte)(payload.Length * 8 - start);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = 2, TypeCode = 0x10, Handle = 0x30,
            StreamHandle = new DwgHandle(0, 1, 0x30), BitsStart = 0, BitsLength = payload.Length,
        };
        return (payload, info);
    }

    private static (byte[] Payload, DwgObjectInfo Info) BuildVertex3dPayload(
        double z, ulong? handleStreamBits, bool omitLastZBit = false)
    {
        var w = new RecordBitWriter();
        // The handle-stream size is a variable-length integer: a value of 128 bits or more takes two bytes.
        bool twoByteSize = handleStreamBits >= 0x80;
        w.WriteRawByte(0); // Handle stream length, filled below.
        if (twoByteSize)
        {
            w.WriteRawByte(0);
        }

        w.WriteTwoBits(0);
        w.WriteRawByte(0x0B);
        w.WriteHandle(0, 0);
        w.WriteTwoBits(2); // No extended data.
        w.WriteBit(false); // No graphics.
        w.WriteTwoBits(0); // Explicit owner.
        w.WriteTwoBits(2); // No reactors.
        w.WriteBit(true); // No extension dictionary.
        w.WriteBit(false); // No AcDs data.
        w.WritePackedShortTag3();
        w.WriteTwoBits(1); // Linetype scale 1.
        w.WriteTwoBits(0); // Default linetype.
        w.WriteTwoBits(0); // Default plotstyle.
        w.WriteTwoBits(0); // Default material.
        w.WriteRawByte(0);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteTwoBits(2);
        w.WriteRawByte(0);
        w.WriteRawByte(0); // Flags.
        w.WriteTwoBits(0);
        w.WriteRawDouble(1);
        w.WriteTwoBits(0);
        w.WriteRawDouble(2);
        w.WriteTwoBits(0);
        byte[] zBytes = BitConverter.GetBytes(z);
        for (int i = 0; i < (omitLastZBit ? 7 : 8); i++)
        {
            w.WriteRawByte(zBytes[i]);
        }

        if (omitLastZBit)
        {
            w.WriteBits((ulong)(zBytes[7] >> 1), 7);
        }

        int start = w.BitsUsed;
        w.WriteRawByte(0x41); w.WriteRawByte(0x20); // Owner.
        w.WriteRawByte(0x51); w.WriteRawByte(0x22); // Layer.
        byte[] payload = w.ToArray();
        ulong bits = handleStreamBits ?? (ulong)(payload.Length * 8 - start);
        if (twoByteSize)
        {
            payload[0] = (byte)(0x80 | (bits & 0x7F));
            payload[1] = (byte)(bits >> 7);
        }
        else
        {
            payload[0] = (byte)bits;
        }

        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = 2, TypeCode = 0x0B, Handle = 0x31,
            StreamHandle = new DwgHandle(0, 1, 0x31), BitsStart = 0, BitsLength = payload.Length,
        };
        return (payload, info);
    }

    internal static RecordBitWriter NewObjectStream()
    {
        var stream = new RecordBitWriter();
        stream.WriteRawByte(0xCA);
        stream.WriteRawByte(0x0D);
        stream.WriteRawByte(0);
        stream.WriteRawByte(0);
        return stream;
    }

    private static void WriteEntityRecord(
        RecordBitWriter stream,
        ushort typeCode,
        ulong handle,
        ulong ownerHandle,
        ulong layerHandle,
        Action<RecordBitWriter> writeBody,
        ulong[] extraHandles,
        bool zeroHandleStream = false,
        bool badOwnerLength = false,
        bool omitOwner = false,
        byte layerCode = 5,
        byte lineWeight = 0,
        byte ownerCode = 4,
        uint? transparency = null,
        bool stringsFlag = false,
        bool reservedMode = false)
    {
        int handleCount = (omitOwner ? 0 : 1) + 1 + extraHandles.Length;
        int handleSizeBytes = handleCount * 16 < 0x80 ? 1 : 2;
        stream.WriteRecord(p =>
        {
            for (int i = 0; i < handleSizeBytes; i++)
            {
                p.WriteRawByte(0); // Handle stream length, filled below.
            }

            p.WriteTwoBits(0);
            p.WriteRawByte((byte)typeCode);
            p.WriteHandle(0, 1, handle);
            p.WriteTwoBits(2); // No extended data.
            p.WriteBit(false); // No graphics.
            p.WriteTwoBits(reservedMode ? 3u : omitOwner ? 2u : 0u); // Reserved, model space or explicit owner.
            p.WriteTwoBits(2); // No reactors.
            p.WriteBit(true); // No extension dictionary.
            p.WriteBit(false); // No AcDs data.
            if (transparency is uint word)
            {
                p.WritePackedShortRaw(0x2100); // Colour BYLAYER, followed by a transparency word.
                p.WriteTwoBits(0);
                p.WriteRawUInt32(word);
            }
            else
            {
                p.WritePackedShortTag3();
            }

            p.WriteTwoBits(1); // Linetype scale 1.
            p.WriteTwoBits(0); // Default linetype.
            p.WriteTwoBits(0); // Default plotstyle.
            p.WriteTwoBits(0); // Default material.
            p.WriteRawByte(0);
            p.WriteBit(false);
            p.WriteBit(false);
            p.WriteBit(false);
            p.WriteTwoBits(2);
            p.WriteRawByte(lineWeight);
            writeBody(p);
            // No string stream; from R2007 this flag ends the typed body. Only a malformed test record sets it.
            if (typeCode is 0x0A or 0x0F or 0x1D or 0x1E) p.WriteBit(stringsFlag);
            int handleStart = p.BitsUsed;
            if (!omitOwner)
            {
                p.WriteHandle(ownerCode, 1, ownerHandle);
                if (badOwnerLength)
                {
                    p.PatchBits(handleStart + 4, 9, 4);
                }
            }

            p.WriteHandle(layerCode, 1, layerHandle);
            foreach (ulong extra in extraHandles)
            {
                p.WriteHandle(3, 1, extra);
            }

            int bits = zeroHandleStream ? 0 : p.BytesUsed * 8 - handleStart;
            for (int i = 0; i < handleSizeBytes; i++)
            {
                byte b = (byte)(bits & 0x7F);
                bits >>= 7;
                if (i < handleSizeBytes - 1)
                {
                    b |= 0x80;
                }

                p.PatchRawByte(i, b);
            }
        }, handleSizeBytes);
    }

    private static void WritePolyline3d(RecordBitWriter stream, byte declaredCount, ulong[] handles,
        bool omitLastCountBit = false, ulong handle = 0x30, ulong owner = 0x20, ulong layer = 0x22,
        bool zeroHandleStream = false, bool badOwnerLength = false, byte splineFlags = 0,
        byte closedFlags = 1, bool omitOwner = false, byte lineWeight = 0, uint? transparency = null)
    {
        WriteEntityRecord(stream, 0x10, handle, owner, layer, p =>
        {
            p.WriteRawByte(splineFlags);
            p.WriteRawByte(closedFlags);
            p.WriteTwoBits(1); // Owned-object count is a byte here.
            if (omitLastCountBit)
            {
                p.WriteBits((ulong)(declaredCount >> 1), 7);
            }
            else
            {
                p.WriteRawByte(declaredCount);
            }
        }, handles, zeroHandleStream, badOwnerLength, omitOwner, lineWeight: lineWeight, transparency: transparency);
    }

    private static void WriteVertex3d(RecordBitWriter stream, ulong handle, double x, double y, double z,
        ulong owner = 0x30, bool omitLastZBit = false, bool zeroHandleStream = false,
        bool badOwnerLength = false, bool omitOwner = false, byte flags = 0, byte ownerCode = 4,
        uint? transparency = null)
    {
        WriteEntityRecord(stream, 0x0B, handle, owner, 0x22, p =>
        {
            p.WriteRawByte(flags);
            p.WriteTwoBits(0);
            p.WriteRawDouble(x);
            p.WriteTwoBits(0);
            p.WriteRawDouble(y);
            p.WriteTwoBits(0);
            if (omitLastZBit)
            {
                byte[] bytes = BitConverter.GetBytes(z);
                for (int i = 0; i < 7; i++)
                {
                    p.WriteRawByte(bytes[i]);
                }

                p.WriteBits((ulong)(bytes[7] >> 1), 7);
            }
            else
            {
                p.WriteRawDouble(z);
            }
        }, [], zeroHandleStream, badOwnerLength, omitOwner, ownerCode: ownerCode, transparency: transparency);
    }

    internal static void WriteSeqEnd(RecordBitWriter stream, ulong handle, ulong owner, bool reservedMode = false) =>
        WriteEntityRecord(stream, 0x06, handle, owner, 0x22, _ => { }, [], omitOwner: reservedMode,
            reservedMode: reservedMode);

    /// <summary>Opens a drawing with the object stream and optional handle map and header sections.</summary>
    internal static DwgDocument OpenSyntheticObjectStream(
        RecordBitWriter stream, bool strict = false, byte[]? handles = null, string magic = "AC1032",
        bool readEntities = true, bool encryptedHandles = false, int maxObjectCount = DwgReaderOptions.DefaultMaxObjectCount,
        byte[]? header = null, bool readHeader = true) =>
        OpenSyntheticObjectStream(stream.ToArray(), strict, handles, magic, readEntities, encryptedHandles,
            maxObjectCount, header, readHeader);

    internal static DwgDocument OpenSyntheticObjectStream(
        byte[] stream, bool strict = false, byte[]? handles = null, string magic = "AC1032",
        bool readEntities = true, bool encryptedHandles = false, int maxObjectCount = DwgReaderOptions.DefaultMaxObjectCount,
        byte[]? header = null, bool readHeader = true)
    {
        var file = new List<byte>();
        var pages = new List<PageMapEntry>();
        var sections = new List<SectionEntry>();
        AddSection("AcDb:AcDbObjects", stream);
        if (handles is not null)
        {
            AddSection("AcDb:Handles", handles, encryptedHandles);
        }
        if (header is not null)
        {
            AddSection("AcDb:Header", header);
        }

        void AddSection(string name, byte[] content, bool encrypted = false)
        {
            int number = pages.Count + 1;
            var page = new byte[0x20 + content.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(page, DataPageHeader.ExpectedPageType);
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(4), (uint)number);
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(8), (uint)content.Length);
            DwgCipher.UnmaskPageHeader(page.AsSpan(0, 0x20), (uint)file.Count);
            content.CopyTo(page.AsSpan(0x20));
            pages.Add(new PageMapEntry { Number = number, Size = (uint)page.Length, FileOffset = (ulong)file.Count, IsGap = false });
            sections.Add(new SectionEntry
            {
                Name = name,
                Size = (ulong)content.Length,
                PageCount = 1,
                MaxPageSize = (uint)content.Length,
                Compression = 1,
                SectionId = (uint)number,
                Encryption = encrypted ? 1U : 0U,
                Pages = [new PageRef { PageNumber = (uint)number, DataSize = (uint)content.Length, StartOffset = 0 }],
            });
            file.AddRange(page);
        }

        var fileHeader = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic(Encoding.ASCII.GetBytes(magic)),
            MaintenanceVersion = header is not null ? (byte)6 : (byte)0, // Match the synthetic header builder's size words.
            PreviewOffset = 0,
            Codepage = 30,
        };

        var container = new R2004Container
        {
            Header = new DwgContainerHeader
            {
                FileHeader = fileHeader,
                SecurityFlags = 0,
                SummaryInfoOffset = 0,
                VbaProjectOffset = 0,
                FileId = "AcFssFcAJMB",
                LastPageNumber = 0,
                LastPageEndOffset = 0,
                BackupHeaderOffset = 0,
                GapCount = 0,
                PageCount = 0,
                PageMapPageNumber = 0,
                PageMapOffset = 0,
                SectionMapPageNumber = 0,
                PageTableLength = 0,
                GapTableLength = 0,
                StoredCrc32 = 0,
                HeaderCrcValid = true,
            },
            PageMap = new PageMap
            {
                Entries = pages,
            },
            SectionMap = new SectionMap { Sections = sections },
            MaxDecompressedBytes = 1L << 30,
        };

        return new DwgDocument(
            "synthetic.dwg",
            container,
            fileHeader,
            new DwgReaderOptions
            {
                ReadSummaryInfo = false,
                ReadMetadata = false,
                ReadHeader = header is not null && readHeader,
                ReadClasses = false,
                ReadEntities = readEntities,
                MaxObjectCount = maxObjectCount,
                Strict = strict,
            },
            [.. file]);
    }

    private static Dictionary<ulong, EntityDecoder.Vertex3d> Vertices() => new()
    {
        [10] = new(9, new(0, 1, 9), 32),
        [11] = new(9, new(1, -1, 2), 32),
        [12] = new(9, new(2, 7, 3), 32),
        [13] = new(19, new(3, 1, 2), 32),
        [14] = new(null, new(4, 0, 0), 32),
    };

    private static Dictionary<ulong, ulong?> SeqEnds(ulong owner) => new()
    {
        [0x20] = owner,
    };
}
