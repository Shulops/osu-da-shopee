using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Core.Gameplay;

public enum HitJudgment
{
    None,
    Miss,
    Hit50,
    Hit100,
    Hit300
}

/// <summary>
/// Computes osu!standard accuracy percentage and letter grades (SS through D).
/// </summary>
public static class GradeCalculator
{
    public static double ComputeAccuracy(int n300, int n100, int n50, int nMiss)
    {
        int c300 = System.Math.Max(0, n300);
        int c100 = System.Math.Max(0, n100);
        int c50 = System.Math.Max(0, n50);
        int cMiss = System.Math.Max(0, nMiss);

        int total = c300 + c100 + c50 + cMiss;
        if (total == 0)
            return 100.0;

        return (300.0 * c300 + 100.0 * c100 + 50.0 * c50) / (300.0 * total) * 100.0;
    }

    public static Grade ComputeGrade(int n300, int n100, int n50, int nMiss)
    {
        int c300 = System.Math.Max(0, n300);
        int c100 = System.Math.Max(0, n100);
        int c50 = System.Math.Max(0, n50);
        int cMiss = System.Math.Max(0, nMiss);

        int total = c300 + c100 + c50 + cMiss;
        if (total == 0 || (cMiss == 0 && c100 == 0 && c50 == 0))
            return Grade.SS;

        double ratio300 = (double)c300 / total;
        double ratio50 = (double)c50 / total;

        if (ratio300 > 0.90 && ratio50 <= 0.01 && cMiss == 0)
            return Grade.S;

        if ((ratio300 > 0.80 && cMiss == 0) || ratio300 > 0.90)
            return Grade.A;

        if ((ratio300 > 0.70 && cMiss == 0) || ratio300 > 0.80)
            return Grade.B;

        if (ratio300 > 0.60)
            return Grade.C;

        return Grade.D;
    }
}
