namespace OsuDaShopee.Core.Gameplay;

/// <summary>
/// Pure osu!standard difficulty conversions for CS, AR, OD, and score difficulty multiplier.
/// </summary>
public static class DifficultyMetrics
{
    public static float CircleRadiusOsuPx(float cs) => 54.4f - 4.48f * cs;

    public static double PreemptMs(float ar) =>
        ar < 5f
            ? 1800.0 - 120.0 * ar
            : 1200.0 - 150.0 * (ar - 5.0);

    public static double FadeInMs(float ar) =>
        ar < 5f
            ? 1200.0 - 80.0 * ar
            : 800.0 - 100.0 * (ar - 5.0);

    public static (double Window300, double Window100, double Window50, double MissWindow) HitWindowsMs(float od) =>
        (80.0 - 6.0 * od, 140.0 - 8.0 * od, 200.0 - 10.0 * od, 400.0);

    public static int DifficultyMultiplier(float cs, float od, float hp) =>
        (int)System.Math.Clamp(System.Math.Round((cs + od + hp) / 6.0), 2, 4);
}
