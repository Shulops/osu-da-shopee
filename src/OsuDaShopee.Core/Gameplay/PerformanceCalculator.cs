namespace OsuDaShopee.Core.Gameplay;

/// <summary>
/// Local osu!standard-calibrated Performance Points (PP) calculator factoring Star Rating,
/// Overall Difficulty (OD), Accuracy, Combo completion, Miss count, active Mods, and Playback Speed.
/// </summary>
public static class PerformanceCalculator
{
    public static double ComputePp(
        double effectiveStarRating,
        float effectiveOd,
        double accuracyPercent,
        int maxCombo,
        int totalObjects,
        int countMiss,
        GameplayMods mods,
        double playbackRate = 1.0)
    {
        if (!double.IsFinite(effectiveStarRating) || effectiveStarRating <= 0.05 || totalObjects <= 0 || ModHelper.IsUnranked(mods, false))
            return 0.0;

        double sr = System.Math.Clamp(effectiveStarRating, 0.1, 15.0);
        double acc01 = double.IsFinite(accuracyPercent) ? System.Math.Clamp(accuracyPercent / 100.0, 0.0, 1.0) : 0.0;
        double od = float.IsFinite(effectiveOd) ? System.Math.Clamp(effectiveOd, 0.0, 11.0) : 5.0;
        int safeMiss = System.Math.Max(0, countMiss);

        // 1. Aim/Speed base PP (~5★ SS ≈ 180-220pp, 7★ SS ≈ 480-550pp, 9★ SS ≈ 950-1100pp)
        double lengthBonus = 0.95 + 0.35 * System.Math.Min(1.0, totalObjects / 1200.0);
        double baseStrain = System.Math.Pow(5.0 * System.Math.Max(1.0, sr / 0.0675) - 4.0, 3.0) / 100_000.0;
        double comboRatio = System.Math.Clamp((double)maxCombo / System.Math.Max(1, totalObjects), 0.15, 1.0);
        double missPenalty = System.Math.Pow(0.97, safeMiss);
        double aimSpeedPp = baseStrain * lengthBonus * System.Math.Pow(comboRatio, 0.65) * missPenalty * (0.5 + 0.5 * acc01);

        // 2. Accuracy PP (scales with OD & high accuracy)
        double accPp = System.Math.Pow(1.52163, od) * System.Math.Pow(acc01, 24.0) * 2.83
            * System.Math.Min(1.15, System.Math.Pow(totalObjects / 1000.0, 0.3));

        // 3. Mod bonuses/penalties
        double modMult = 1.12;
        if ((mods & GameplayMods.Hidden) != 0) modMult *= 1.08;
        if ((mods & GameplayMods.Flashlight) != 0) modMult *= 1.12;
        if ((mods & GameplayMods.Easy) != 0) modMult *= 0.85;
        if (playbackRate < 0.99) modMult *= 0.75 + 0.25 * playbackRate;

        double total = System.Math.Pow(
            System.Math.Pow(aimSpeedPp, 1.1) + System.Math.Pow(accPp, 1.1),
            1.0 / 1.1) * modMult;

        return double.IsFinite(total) && total > 0.0 ? System.Math.Round(total, 1) : 0.0;
    }
}
