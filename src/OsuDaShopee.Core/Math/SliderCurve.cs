using System.Numerics;
using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Core.Math;

/// <summary>
/// Uniform arc-length parameterized slider path supporting Linear, Bezier (with red-anchor segment
/// splitting), and Catmull-Rom curves.
/// </summary>
public sealed class SliderCurve
{
    private const float DegenerateLengthEpsilon = 1e-4f;
    private const float ResampleSpacingOsuPx = 4.0f;

    private readonly Vector2[] _sampledPoints;
    private readonly float[] _cumLengths;

    private SliderCurve(Vector2[] sampledPoints, float[] cumLengths, float totalLength)
    {
        _sampledPoints = sampledPoints;
        _cumLengths = cumLengths;
        TotalLength = totalLength;
    }

    public float TotalLength { get; }
    public IReadOnlyList<Vector2> SampledPoints => _sampledPoints;

    public static SliderCurve Build(
        SliderCurveType type,
        IReadOnlyList<Vector2> controlPoints,
        double pixelLength)
    {
        if (controlPoints is null || controlPoints.Count == 0)
            return Degenerate(Vector2.Zero);

        Vector2 anchor = Sanitize(controlPoints[0]);
        if (controlPoints.Count == 1 || !double.IsFinite(pixelLength) || pixelLength <= 0.0)
            return Degenerate(anchor);

        List<Vector2> rawPoints = type switch
        {
            SliderCurveType.Linear => BuildLinearRaw(controlPoints),
            SliderCurveType.Bezier => BuildBezierRaw(controlPoints),
            SliderCurveType.CatmullRom => BuildCatmullRaw(controlPoints),
            _ => BuildLinearRaw(controlPoints)
        };

        if (rawPoints.Count < 2)
            return Degenerate(anchor);

        float[] rawCumLengths = new float[rawPoints.Count];
        for (int i = 1; i < rawPoints.Count; i++)
        {
            float seg = Vector2.Distance(rawPoints[i - 1], rawPoints[i]);
            rawCumLengths[i] = rawCumLengths[i - 1] + (float.IsFinite(seg) ? seg : 0f);
        }

        float rawTotal = rawCumLengths[^1];
        if (!float.IsFinite(rawTotal) || rawTotal < DegenerateLengthEpsilon)
            return Degenerate(anchor);

        float targetLength = MathF.Min(rawTotal, (float)pixelLength);
        if (!float.IsFinite(targetLength) || targetLength < DegenerateLengthEpsilon)
            return Degenerate(anchor);

        return ResampleUniform(rawPoints, rawCumLengths, targetLength, anchor);
    }

    public Vector2 PositionAtProgress(double progress01)
    {
        if (_sampledPoints.Length == 0)
            return Vector2.Zero;

        if (_sampledPoints.Length == 1 || TotalLength <= DegenerateLengthEpsilon)
            return _sampledPoints[0];

        if (!double.IsFinite(progress01))
            return _sampledPoints[0];

        double p = System.Math.Clamp(progress01, 0.0, 1.0);
        if (p <= 0.0)
            return _sampledPoints[0];
        if (p >= 1.0)
            return _sampledPoints[^1];

        float target = (float)(p * TotalLength);

        int lo = 0;
        int hi = _cumLengths.Length - 1;
        while (lo + 1 < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_cumLengths[mid] <= target)
                lo = mid;
            else
                hi = mid;
        }

        float segLen = _cumLengths[hi] - _cumLengths[lo];
        float t = segLen > 1e-6f ? (target - _cumLengths[lo]) / segLen : 0f;
        return Vector2.Lerp(_sampledPoints[lo], _sampledPoints[hi], t);
    }

    public Vector2 PositionAtSpanProgress(double totalSpanProgress, int repeats)
    {
        if (!double.IsFinite(totalSpanProgress))
            return PositionAtProgress(0.0);

        int spanCount = repeats < 1 ? 1 : repeats;
        double total = System.Math.Clamp(totalSpanProgress, 0.0, 1.0);
        double scaled = total * spanCount;

        int spanIndex = (int)System.Math.Floor(scaled);
        double local;
        if (spanIndex >= spanCount)
        {
            spanIndex = spanCount - 1;
            local = 1.0;
        }
        else
        {
            local = scaled - spanIndex;
        }

        if ((spanIndex & 1) == 1)
            local = 1.0 - local;

        return PositionAtProgress(local);
    }

    private static SliderCurve Degenerate(Vector2 anchor) =>
        new([anchor], [0f], 0f);

    private static SliderCurve ResampleUniform(
        List<Vector2> rawPoints,
        float[] rawCumLengths,
        float targetLength,
        Vector2 anchor)
    {
        int sampleCount = System.Math.Max(2, (int)MathF.Ceiling(targetLength / ResampleSpacingOsuPx) + 1);
        float step = targetLength / (sampleCount - 1);

        var sampled = new Vector2[sampleCount];
        var cumLengths = new float[sampleCount];

        int rawIdx = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            float dist = i == sampleCount - 1 ? targetLength : i * step;
            while (rawIdx + 1 < rawCumLengths.Length - 1 && rawCumLengths[rawIdx + 1] < dist)
                rawIdx++;

            float d0 = rawCumLengths[rawIdx];
            float d1 = rawCumLengths[rawIdx + 1];
            float seg = d1 - d0;
            float frac = seg > 1e-6f ? System.Math.Clamp((dist - d0) / seg, 0f, 1f) : 0f;
            sampled[i] = Vector2.Lerp(rawPoints[rawIdx], rawPoints[rawIdx + 1], frac);

            if (i > 0)
                cumLengths[i] = cumLengths[i - 1] + Vector2.Distance(sampled[i - 1], sampled[i]);
        }

        float finalTotal = cumLengths[^1];
        if (!float.IsFinite(finalTotal) || finalTotal < DegenerateLengthEpsilon)
            return Degenerate(anchor);

        return new SliderCurve(sampled, cumLengths, finalTotal);
    }

    private static List<Vector2> BuildLinearRaw(IReadOnlyList<Vector2> controlPoints)
    {
        var points = new List<Vector2>(controlPoints.Count);
        foreach (Vector2 raw in controlPoints)
        {
            Vector2 p = Sanitize(raw);
            if (points.Count == 0 || Vector2.DistanceSquared(points[^1], p) > 1e-8f)
                points.Add(p);
        }
        return points;
    }

    private static List<Vector2> BuildBezierRaw(IReadOnlyList<Vector2> controlPoints)
    {
        var raw = new List<Vector2>();
        int segStart = 0;

        for (int i = 0; i < controlPoints.Count; i++)
        {
            bool atEnd = i == controlPoints.Count - 1;
            bool isRedAnchorBreak = !atEnd &&
                Vector2.DistanceSquared(Sanitize(controlPoints[i]), Sanitize(controlPoints[i + 1])) < 1e-8f;

            if (!atEnd && !isRedAnchorBreak)
                continue;

            AppendBezierSegment(controlPoints, segStart, i, raw);
            segStart = i + 1;
        }

        return raw;
    }

    private static void AppendBezierSegment(
        IReadOnlyList<Vector2> controlPoints,
        int start,
        int end,
        List<Vector2> output)
    {
        int count = end - start + 1;
        if (count <= 0)
            return;

        if (count == 1)
        {
            Vector2 single = Sanitize(controlPoints[start]);
            if (output.Count == 0 || Vector2.DistanceSquared(output[^1], single) > 1e-8f)
                output.Add(single);
            return;
        }

        float polyLen = 0f;
        for (int k = start; k < end; k++)
            polyLen += Vector2.Distance(Sanitize(controlPoints[k]), Sanitize(controlPoints[k + 1]));

        if (polyLen < DegenerateLengthEpsilon)
        {
            Vector2 single = Sanitize(controlPoints[start]);
            if (output.Count == 0 || Vector2.DistanceSquared(output[^1], single) > 1e-8f)
                output.Add(single);
            return;
        }

        int steps = System.Math.Clamp((int)MathF.Ceiling(polyLen / 2f), 24, 512);
        Span<Vector2> work = count <= 128 ? stackalloc Vector2[count] : new Vector2[count];

        for (int s = 0; s <= steps; s++)
        {
            float t = (float)s / steps;
            for (int k = 0; k < count; k++)
                work[k] = Sanitize(controlPoints[start + k]);

            Vector2 pt = EvaluateDeCasteljau(work, t);
            if (output.Count == 0 || Vector2.DistanceSquared(output[^1], pt) > 1e-8f)
                output.Add(pt);
        }
    }

    private static Vector2 EvaluateDeCasteljau(Span<Vector2> work, float t)
    {
        for (int r = 1; r < work.Length; r++)
        {
            for (int i = 0; i < work.Length - r; i++)
                work[i] = Vector2.Lerp(work[i], work[i + 1], t);
        }
        return work[0];
    }

    private static List<Vector2> BuildCatmullRaw(IReadOnlyList<Vector2> controlPoints)
    {
        var distinct = BuildLinearRaw(controlPoints);
        if (distinct.Count < 2)
            return distinct;

        var raw = new List<Vector2>();
        for (int i = 0; i < distinct.Count - 1; i++)
        {
            Vector2 p0 = i > 0 ? distinct[i - 1] : distinct[0];
            Vector2 p1 = distinct[i];
            Vector2 p2 = distinct[i + 1];
            Vector2 p3 = i + 2 < distinct.Count ? distinct[i + 2] : distinct[^1];

            float segChord = Vector2.Distance(p1, p2);
            int steps = System.Math.Clamp((int)MathF.Ceiling(segChord / 2f), 24, 256);

            for (int s = i == 0 ? 0 : 1; s <= steps; s++)
            {
                float t = (float)s / steps;
                float t2 = t * t;
                float t3 = t2 * t;

                Vector2 pt = 0.5f * (
                    2f * p1 +
                    (-p0 + p2) * t +
                    (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                    (-p0 + 3f * p1 - 3f * p2 + p3) * t3);

                raw.Add(pt);
            }
        }

        return raw;
    }

    private static Vector2 Sanitize(Vector2 v) =>
        new(float.IsFinite(v.X) ? v.X : 0f, float.IsFinite(v.Y) ? v.Y : 0f);
}
