using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Core.Gameplay;

/// <summary>
/// Pure osu!standard difficulty conversions for CS, AR (TimePreempt / TimeFadeIn),
/// Approach Circle scale/fade interpolation (4.0x -> 1.0x), OD Hit Windows, and score multiplier.
/// </summary>
public static class DifficultyMetrics
{
    public const float ApproachCircleStartScale = 4.0f;
    public const float ApproachCircleEndScale = 1.0f;
    public const float ApproachCircleMaxAlpha = 0.90f;

    public static float CircleRadiusOsuPx(float cs) => 54.4f - 4.48f * cs;

    /// <summary>
    /// Computes osu!standard TimePreempt (ms) from Approach Rate (AR):
    /// AR &lt; 5: 1800 - 120 * AR; AR &gt;= 5: 1200 - 150 * (AR - 5).
    /// </summary>
    public static double PreemptMs(float ar)
    {
        double clamped = float.IsFinite(ar) ? System.Math.Clamp(ar, 0.0, 11.0) : 5.0;
        return clamped < 5.0
            ? 1800.0 - 120.0 * clamped
            : 1200.0 - 150.0 * (clamped - 5.0);
    }

    /// <summary>
    /// Computes osu!standard TimeFadeIn (ms) from Approach Rate (AR):
    /// AR &lt; 5: 1200 - 80 * AR; AR &gt;= 5: 800 - 100 * (AR - 5).
    /// </summary>
    public static double FadeInMs(float ar)
    {
        double clamped = float.IsFinite(ar) ? System.Math.Clamp(ar, 0.0, 11.0) : 5.0;
        return clamped < 5.0
            ? 1200.0 - 80.0 * clamped
            : 800.0 - 100.0 * (clamped - 5.0);
    }

    /// <summary>
    /// Computes exact audio-clock-driven Approach Circle scale:
    /// starts at 4.0x at (hitTimeMs - preemptMs) and closes linearly to exactly 1.0x at hitTimeMs.
    /// </summary>
    public static float ApproachCircleScale(double hitTimeMs, double currentTimeMs, double preemptMs)
    {
        if (!double.IsFinite(hitTimeMs) || !double.IsFinite(currentTimeMs) || !double.IsFinite(preemptMs) || preemptMs <= 0.0)
            return ApproachCircleEndScale;

        double remaining01 = System.Math.Clamp((hitTimeMs - currentTimeMs) / preemptMs, 0.0, 1.0);
        return ApproachCircleEndScale + (ApproachCircleStartScale - ApproachCircleEndScale) * (float)remaining01;
    }

    /// <summary>
    /// Computes smooth audio-clock-driven Approach Circle opacity:
    /// fades smoothly from 0 to 0.90 across TimeFadeIn starting at (hitTimeMs - preemptMs),
    /// holds crisp through hitTimeMs, and gently fades out during any late hit window after hitTimeMs.
    /// </summary>
    public static float ApproachCircleAlpha(
        double hitTimeMs,
        double currentTimeMs,
        double preemptMs,
        double fadeInMs,
        double lateWindowMs = 0.0)
    {
        if (!double.IsFinite(hitTimeMs) || !double.IsFinite(currentTimeMs) || !double.IsFinite(preemptMs) || preemptMs <= 0.0)
            return 0f;

        double appearTimeMs = hitTimeMs - preemptMs;
        if (currentTimeMs <= appearTimeMs)
            return 0f;

        double safeFadeIn = double.IsFinite(fadeInMs) && fadeInMs > 1.0 ? System.Math.Min(fadeInMs, preemptMs) : preemptMs;
        float fadeIn01 = (float)System.Math.Clamp((currentTimeMs - appearTimeMs) / safeFadeIn, 0.0, 1.0);
        // Smoothstep-like ease-out on fade-in for silky appearance
        float smoothIn = fadeIn01 * (2f - fadeIn01);

        if (currentTimeMs > hitTimeMs && lateWindowMs > 1.0)
        {
            float lateFade = 1f - (float)System.Math.Clamp((currentTimeMs - hitTimeMs) / lateWindowMs, 0.0, 1.0);
            return ApproachCircleMaxAlpha * smoothIn * lateFade;
        }

        return ApproachCircleMaxAlpha * smoothIn;
    }

    /// <summary>
    /// Computes classic osu!standard Overall Difficulty (OD) Hit Windows (ms):
    /// 300 (Great) = 80 - 6 * OD, 100 (Ok) = 140 - 8 * OD, 50 (Meh) = 200 - 10 * OD, Miss = 400.
    /// </summary>
    public static (double Window300, double Window100, double Window50, double MissWindow) HitWindowsMs(float od)
    {
        double clamped = float.IsFinite(od) ? System.Math.Clamp(od, 0.0, 11.0) : 5.0;
        return (80.0 - 6.0 * clamped, 140.0 - 8.0 * clamped, 200.0 - 10.0 * clamped, 400.0);
    }

    /// <summary>
    /// Classifies an input hit by absolute timing delta |InputTime - HitTime| against OD windows.
    /// </summary>
    public static HitJudgment EvaluateHitJudgment(
        double absDeltaMs,
        double window300Ms,
        double window100Ms,
        double window50Ms)
    {
        if (!double.IsFinite(absDeltaMs) || absDeltaMs < 0.0)
            return HitJudgment.Miss;

        if (absDeltaMs <= window300Ms)
            return HitJudgment.Hit300;
        if (absDeltaMs <= window100Ms)
            return HitJudgment.Hit100;
        if (absDeltaMs <= window50Ms)
            return HitJudgment.Hit50;

        return HitJudgment.Miss;
    }

    public static int DifficultyMultiplier(float cs, float od, float hp) =>
        (int)System.Math.Clamp(System.Math.Round((cs + od + hp) / 6.0), 2, 4);
}
