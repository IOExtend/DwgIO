namespace DwgIO.Internal.Parsing;

/// <summary>
/// Clean-room NURBS / B-spline evaluator producing polyline sample points along a <c>SPLINE</c> entity.
/// </summary>
internal static class SplineEvaluator
{
    /// <summary>A curve of a higher degree is shown by its control polygon.</summary>
    internal const int MaxDegree = 100;

    public static List<(double X, double Y, double Z)> Evaluate(
        int degree,
        IReadOnlyList<double> knots,
        IReadOnlyList<(double X, double Y, double Z, double W)> controlPoints,
        bool closed,
        int samplesPerSpan = 8)
    {
        var result = new List<(double X, double Y, double Z)>();
        int n = controlPoints.Count;
        if (n < 2)
        {
            return result;
        }

        // Sampling costs degree² per point, so a damaged degree must not reach it.
        if (degree < 1 || degree > MaxDegree || knots.Count != n + degree + 1)
        {
            foreach (var p in controlPoints)
            {
                result.Add((p.X, p.Y, p.Z));
            }

            return result;
        }

        double uMin = knots[degree];
        double uMax = knots[n];
        if (!double.IsFinite(uMin) || !double.IsFinite(uMax) || uMax <= uMin)
        {
            foreach (var p in controlPoints)
            {
                result.Add((p.X, p.Y, p.Z));
            }

            return result;
        }

        const int maxSteps = 1024;
        const int maxPoints = maxSteps + 1;
        int spans = 0;
        int multiplicity = 1;
        var corners = new List<double>();
        for (int i = degree; i < n; i++)
        {
            if (knots[i + 1] > knots[i])
            {
                spans++;
                // A knot repeated degree times can form a corner. A uniform sample grid
                // alone can miss that point and draw a diagonal across the corner.
                if (multiplicity == degree && knots[i] > uMin && knots[i] < uMax && corners.Count < maxSteps)
                {
                    corners.Add(knots[i]);
                }
            }

            multiplicity = knots[i + 1] == knots[i] ? multiplicity + 1 : 1;
        }

        int steps = Math.Clamp(Math.Max(spans, 1) * samplesPerSpan, 16, maxSteps);
        var parameters = SampleParameters(uMin, uMax, steps, corners);
        if (steps + corners.Count > maxSteps)
        {
            // Keep the uniform grid if the distinct corner samples cannot fit alongside it.
            var combined = parameters.Take(maxPoints + 1).ToArray();
            parameters = combined.Length <= maxPoints ? combined : SampleParameters(uMin, uMax, steps, []);
        }

        foreach (double u in parameters)
        {
            int span = FindSpan(n - 1, degree, u, knots);
            var basis = BasisFunctions(span, u, degree, knots);

            double wx = 0, wy = 0, wz = 0, wSum = 0;
            for (int j = 0; j <= degree; j++)
            {
                int idx = span - degree + j;
                var cp = controlPoints[idx];
                double weight = basis[j] * (cp.W > 0 ? cp.W : 1.0);
                wx += weight * cp.X;
                wy += weight * cp.Y;
                wz += weight * cp.Z;
                wSum += weight;
            }

            if (Math.Abs(wSum) > 1e-12)
            {
                result.Add((wx / wSum, wy / wSum, wz / wSum));
            }
        }

        if (closed && result.Count >= 2)
        {
            var first = result[0];
            var last = result[^1];
            if (Math.Abs(first.X - last.X) > 1e-9 || Math.Abs(first.Y - last.Y) > 1e-9 || Math.Abs(first.Z - last.Z) > 1e-9)
            {
                result.Add(first);
            }
        }

        return result;
    }

    private static IEnumerable<double> SampleParameters(double min, double max, int steps, List<double> corners)
    {
        int corner = 0;
        for (int step = 0; step <= steps; step++)
        {
            double sample = step == steps ? max : min + (max - min) * step / steps;
            while (corner < corners.Count && corners[corner] < sample)
            {
                yield return corners[corner++];
            }

            if (corner < corners.Count && corners[corner] == sample)
            {
                corner++;
            }

            yield return sample;
        }
    }

    private static int FindSpan(int lastControl, int degree, double u, IReadOnlyList<double> knots)
    {
        if (u >= knots[lastControl + 1])
        {
            return lastControl;
        }

        if (u <= knots[degree])
        {
            return degree;
        }

        int low = degree;
        int high = lastControl + 1;
        int mid = (low + high) >> 1;
        while (u < knots[mid] || u >= knots[mid + 1])
        {
            if (u < knots[mid])
            {
                high = mid;
            }
            else
            {
                low = mid;
            }

            mid = (low + high) >> 1;
        }

        return mid;
    }

    private static double[] BasisFunctions(int span, double u, int degree, IReadOnlyList<double> knots)
    {
        var n = new double[degree + 1];
        var left = new double[degree + 1];
        var right = new double[degree + 1];
        n[0] = 1.0;

        for (int j = 1; j <= degree; j++)
        {
            left[j] = u - knots[span + 1 - j];
            right[j] = knots[span + j] - u;
            double saved = 0.0;
            for (int r = 0; r < j; r++)
            {
                double denom = right[r + 1] + left[j - r];
                double temp = Math.Abs(denom) > 1e-18 ? n[r] / denom : 0.0;
                n[r] = saved + right[r + 1] * temp;
                saved = left[j - r] * temp;
            }

            n[j] = saved;
        }

        return n;
    }
}
