using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;

namespace OsuDaShopee.Core.Generator;

/// <summary>
/// Estimates osu!standard-inspired Star Rating via 400ms strain-section Aim and Speed decay evaluators
/// with angle-change bonuses, slider travel weighting, and geometric peak aggregation (0.9^i).
/// </summary>
public sealed class StarRatingCalculator
{
    private const double SectionLengthMs = 400.0;
    private const double AimDecayBasePerSec = 0.15;
    private const double SpeedDecayBasePerSec = 0.22;
    private const double PeakDecayWeight = 0.9;
    private const double AimStrainScale = 2.0;
    private const double SpeedStrainScale = 0.28;
    private const double AimStarMultiplier = 0.34;
    private const double SpeedStarMultiplier = 0.30;

    public double ComputeStarRating(Beatmap beatmap) =>
        ComputeStarRating(beatmap, playbackRate: 1.0);

    public double ComputeStarRating(Beatmap beatmap, double playbackRate)
    {
        ArgumentNullException.ThrowIfNull(beatmap);

        if (beatmap.Objects is null || beatmap.Objects.Count <= 1)
            return 0.0;

        double safeRate = double.IsFinite(playbackRate) ? System.Math.Clamp(playbackRate, 0.5, 4.0) : 1.0;
        HitObject[] objects = HpSystem.SortObjectsByStartTime(beatmap.Objects);
        float cs = float.IsFinite(beatmap.Cs) ? System.Math.Clamp(beatmap.Cs, 0f, 10f) : 4f;
        double radius = System.Math.Max(8.0, DifficultyMetrics.CircleRadiusOsuPx(cs));
        double csScale = System.Math.Pow(36.48 / radius, 0.25);

        var aimPeaks = new List<double>();
        var speedPeaks = new List<double>();

        double firstStartMs = (double.IsFinite(objects[0].StartTimeMs) ? objects[0].StartTimeMs : 0.0) / safeRate;
        double currentSectionEnd = System.Math.Ceiling(firstStartMs / SectionLengthMs) * SectionLengthMs;
        if (currentSectionEnd <= firstStartMs)
            currentSectionEnd += SectionLengthMs;

        double aimStrain = 0.0;
        double speedStrain = 0.0;
        double lastStrainTimeMs = firstStartMs;
        double currentAimPeak = 0.0;
        double currentSpeedPeak = 0.0;

        for (int i = 1; i < objects.Length; i++)
        {
            HitObject prev = objects[i - 1];
            HitObject curr = objects[i];
            double rawScaledMs = double.IsFinite(curr.StartTimeMs) ? curr.StartTimeMs / safeRate : lastStrainTimeMs;
            double currTimeMs = rawScaledMs >= lastStrainTimeMs
                ? rawScaledMs
                : lastStrainTimeMs;

            int sectionSteps = 0;
            while (currTimeMs > currentSectionEnd)
            {
                aimPeaks.Add(currentAimPeak);
                speedPeaks.Add(currentSpeedPeak);

                double gapSec = System.Math.Max(0.0, (currentSectionEnd - lastStrainTimeMs) / 1000.0);
                currentAimPeak = aimStrain * System.Math.Pow(AimDecayBasePerSec, gapSec);
                currentSpeedPeak = speedStrain * System.Math.Pow(SpeedDecayBasePerSec, gapSec);
                currentSectionEnd += SectionLengthMs;
                sectionSteps++;

                if (sectionSteps >= 64 && currentAimPeak < 1e-6 && currentSpeedPeak < 1e-6)
                {
                    currentSectionEnd = System.Math.Ceiling(currTimeMs / SectionLengthMs) * SectionLengthMs;
                    if (currentSectionEnd < currTimeMs)
                        currentSectionEnd += SectionLengthMs;
                    currentAimPeak = 0.0;
                    currentSpeedPeak = 0.0;
                    break;
                }
            }

            double dtMs = System.Math.Max(50.0, currTimeMs - lastStrainTimeMs);
            double dtSec = dtMs / 1000.0;

            aimStrain *= System.Math.Pow(AimDecayBasePerSec, dtSec);
            speedStrain *= System.Math.Pow(SpeedDecayBasePerSec, dtSec);

            if (curr is not Spinner && prev is not Spinner)
            {
                double jumpDist = SanitizeDistance(prev.Position, curr.Position);
                double sliderTravel = prev is Slider prevSlider && double.IsFinite(prevSlider.PixelLength)
                    ? System.Math.Max(0.0, prevSlider.PixelLength) * System.Math.Max(1, prevSlider.Repeats) * 0.5
                    : 0.0;
                double effectiveDist = jumpDist + 0.5 * sliderTravel;

                double angleBonus = 1.0;
                if (i >= 2 && objects[i - 2] is not Spinner)
                {
                    HitObject prevPrev = objects[i - 2];
                    Vector2 v1 = prev.Position - prevPrev.Position;
                    Vector2 v2 = curr.Position - prev.Position;
                    float l1 = v1.Length();
                    float l2 = v2.Length();
                    if (l1 > 1e-3f && l2 > 1e-3f && float.IsFinite(l1) && float.IsFinite(l2))
                    {
                        double cosTheta = System.Math.Clamp(Vector2.Dot(v1, v2) / (l1 * l2), -1.0, 1.0);
                        double angle = System.Math.Acos(cosTheta);
                        double sinHalf = System.Math.Sin(angle * 0.5);
                        angleBonus = 1.0 + 0.35 * sinHalf * sinHalf;
                    }
                }

                aimStrain += AimStrainScale * (effectiveDist / dtMs) * angleBonus * csScale;

                double speedNoteValue = 1000.0 / dtMs;
                double distFactor = 0.70 + 0.30 * System.Math.Min(1.5, effectiveDist / (2.0 * radius));
                speedStrain += SpeedStrainScale * speedNoteValue * distFactor;
            }

            lastStrainTimeMs = currTimeMs;
            if (aimStrain > currentAimPeak)
                currentAimPeak = aimStrain;
            if (speedStrain > currentSpeedPeak)
                currentSpeedPeak = speedStrain;
        }

        aimPeaks.Add(currentAimPeak);
        speedPeaks.Add(currentSpeedPeak);

        double aimDiff = AggregatePeaks(aimPeaks);
        double speedDiff = AggregatePeaks(speedPeaks);

        double aimRating = System.Math.Sqrt(aimDiff) * AimStarMultiplier;
        double speedRating = System.Math.Sqrt(speedDiff) * SpeedStarMultiplier;

        double starRating = aimRating + speedRating + System.Math.Abs(aimRating - speedRating) * 0.5;
        return double.IsFinite(starRating) && starRating >= 0.0 ? starRating : 0.0;
    }

    private static double AggregatePeaks(List<double> peaks)
    {
        if (peaks.Count == 0)
            return 0.0;

        peaks.Sort(static (a, b) => b.CompareTo(a));
        double sum = 0.0;
        double weight = 1.0;

        for (int i = 0; i < peaks.Count; i++)
        {
            double p = peaks[i];
            if (p <= 0.0 || !double.IsFinite(p))
                break;

            sum += p * weight;
            weight *= PeakDecayWeight;
        }

        return sum;
    }

    private static double SanitizeDistance(Vector2 a, Vector2 b)
    {
        if (!float.IsFinite(a.X) || !float.IsFinite(a.Y) || !float.IsFinite(b.X) || !float.IsFinite(b.Y))
            return 0.0;

        float d = Vector2.Distance(a, b);
        return float.IsFinite(d) ? d : 0.0;
    }
}
