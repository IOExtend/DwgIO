using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

public static partial class DwgJsonExporter
{
    private static void WriteSpline(Utf8JsonWriter writer, DwgEntity entity, DwgJsonExportOptions options)
    {
        if (entity.Spline is not { } spline)
        {
            return;
        }

        writer.WriteStartObject("spline");
        writer.WriteNumber("degree", spline.Degree);
        writer.WriteBoolean("isRational", spline.IsRational);
        writer.WriteBoolean("isClosed", spline.IsClosed);
        writer.WriteBoolean("isPeriodic", spline.IsPeriodic);
        int nonFinite = WriteNumberArray(writer, "knots", spline.Knots);
        nonFinite += WritePointArrays(writer, "controlPoints", spline.ControlPoints);
        if (spline.Weights is { } weights)
        {
            nonFinite += WriteNumberArray(writer, "weights", weights);
        }

        if (spline.KnotTolerance is double knotTolerance)
        {
            nonFinite += WriteNumberOrNull(writer, "knotTolerance", knotTolerance);
        }

        if (spline.ControlTolerance is double controlTolerance)
        {
            nonFinite += WriteNumberOrNull(writer, "controlTolerance", controlTolerance);
        }

        nonFinite += WritePointArrays(writer, "fitPoints", spline.FitPoints);
        if (spline.FitTolerance is double fitTolerance)
        {
            nonFinite += WriteNumberOrNull(writer, "fitTolerance", fitTolerance);
        }

        if (spline.StartTangent is { } startTangent)
        {
            nonFinite += WritePointArray(writer, "startTangent", startTangent);
        }

        if (spline.EndTangent is { } endTangent)
        {
            nonFinite += WritePointArray(writer, "endTangent", endTangent);
        }

        if (spline.SplineFlags is uint splineFlags)
        {
            writer.WriteNumber("splineFlags", splineFlags);
        }

        if (spline.KnotParameterization is uint knotParameterization)
        {
            writer.WriteNumber("knotParameterization", knotParameterization);
        }

        writer.WriteEndObject();
        ReportNonFiniteValues(options, entity, "spline", nonFinite);
    }
}
