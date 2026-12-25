using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// LEADER bodies.
internal static partial class EntityDecoder
{
    private static (DwgEntityKind, double[]) DecodeLeader(BitReaderMsb reader)
    {
        _ = reader.ReadBit(); // unknown_bit_1
        _ = reader.ReadPackedShort(); // annot_type
        uint pathType = reader.ReadPackedShort();
        uint numPoints = reader.ReadPackedInt();
        if (numPoints > MaxPolylineVertices)
        {
            throw new DwgException($"LEADER vertex count ({numPoints}) exceeds safety cap.");
        }

        var payload = new double[1 + (int)numPoints * 3];
        payload[0] = pathType;
        for (int i = 0; i < (int)numPoints; i++)
        {
            int o = 1 + i * 3;
            payload[o] = reader.ReadPackedDouble();
            payload[o + 1] = reader.ReadPackedDouble();
            payload[o + 2] = reader.ReadPackedDouble();
        }

        return (DwgEntityKind.Leader, payload);
    }

    /// <summary>Annotation and dimension style references; not decoded yet (#28).</summary>
    private static void ReadLeaderHandles(HandleStreamReader handles)
    {
    }
}
