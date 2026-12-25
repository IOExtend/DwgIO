using System.Text;
using System.Text.Json;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class JsonValueWriterTests
{
    [Fact]
    public void NumbersAreUnroundedAndNonFiniteOnesBecomeNull()
    {
        int nonFinite = 0;
        string json = Write(writer =>
        {
            nonFinite += DwgJsonExporter.WritePointArray(writer, "p2", new DwgPoint2D(1.23456789012, double.NaN));
            nonFinite += DwgJsonExporter.WritePointArray(writer, "p3", new DwgPoint3D(0, -2, 1e-9));
            nonFinite += DwgJsonExporter.WritePointArrays(writer, "list2", [new DwgPoint2D(1, 2), new DwgPoint2D(3, 4)]);
            nonFinite += DwgJsonExporter.WritePointArrays(writer, "list3", [new DwgPoint3D(1, double.PositiveInfinity, 3)]);
            nonFinite += DwgJsonExporter.WriteNumberArray(writer, "numbers", [0.1234567, double.NegativeInfinity]);
            nonFinite += DwgJsonExporter.WriteNumberArray(writer, "empty", []);
        });

        Assert.Equal(
            """{"p2":[1.23456789012,null],"p3":[0,-2,1E-09],"list2":[[1,2],[3,4]],"list3":[[1,null,3]],"numbers":[0.1234567,null],"empty":[]}""",
            json);
        Assert.Equal(3, nonFinite);
    }

    [Fact]
    public void HandlesAreUppercaseHexAndNullOnesAreOmitted()
    {
        string json = Write(writer =>
        {
            DwgJsonExporter.WriteHandle(writer, "styleHandle", 0x1ABCUL);
            DwgJsonExporter.WriteHandle(writer, "nullHandle", 0UL);
            DwgJsonExporter.WriteHandle(writer, "absentHandle", null);
        });

        Assert.Equal("""{"styleHandle":"1ABC"}""", json);
    }

    [Fact]
    public void NonFiniteValuesAreReportedOncePerEntityAndOnlyWhenPresent()
    {
        var messages = new List<string>();
        var options = new DwgJsonExportOptions { ReportDiagnostic = messages.Add };
        var entity = new DwgEntity { Handle = 0x2F, TypeCode = 0x24, TypeName = "SPLINE", Kind = DwgEntityKind.Spline };

        DwgJsonExporter.ReportNonFiniteValues(options, entity, "spline", 0);
        DwgJsonExporter.ReportNonFiniteValues(options, entity, "spline", 3);

        Assert.Equal(["entity 2F: 3 non-finite spline value(s) written as null"], messages);
    }

    private static string Write(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
