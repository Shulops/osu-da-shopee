using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Math;

namespace OsuDaShopee.Core.Gameplay;

/// <summary>
/// Classic osu!standard gameplay modifiers.
/// </summary>
[Flags]
public enum GameplayMods
{
    None = 0,
    Hidden = 1 << 0,      // HD: approach circle hidden, notes fade out before hit time
    HardRock = 1 << 1,    // HR: vertical flip + CS*1.3, AR/OD/HP*1.4 (max 10)
    Easy = 1 << 2,        // EZ: CS/AR/OD/HP * 0.5 + 3 lives (2 revives)
    Flashlight = 1 << 3,  // FL: dark spotlight centered on cursor
    Relax = 1 << 4,       // RX: aim only, automatic clicks & holds
    Autopilot = 1 << 5    // AP: click only, automatic cursor movement
}

/// <summary>
/// Applies osu!standard gameplay modifiers (HR vertical flip, EZ/HR difficulty scaling),
/// score multipliers, and authentic osu!standard Stack Leniency (diagonal stack offsetting).
/// </summary>
public static class ModHelper
{
    private const float StackDistanceOsuPx = 3.0f;
    private const double DefaultStackLeniency = 0.7;

    public static GameplayMods Toggle(GameplayMods current, GameplayMods flag)
    {
        bool enabling = (current & flag) == 0;
        GameplayMods next = enabling ? (current | flag) : (current & ~flag);

        if (enabling)
        {
            // Mutually exclusive mod pairs
            if (flag == GameplayMods.HardRock) next &= ~GameplayMods.Easy;
            if (flag == GameplayMods.Easy) next &= ~GameplayMods.HardRock;
            if (flag == GameplayMods.Relax) next &= ~GameplayMods.Autopilot;
            if (flag == GameplayMods.Autopilot) next &= ~GameplayMods.Relax;
        }

        return next;
    }

    public static GameplayMods Normalize(GameplayMods mods)
    {
        if ((mods & GameplayMods.HardRock) != 0 && (mods & GameplayMods.Easy) != 0)
            mods &= ~GameplayMods.Easy;
        if ((mods & GameplayMods.Relax) != 0 && (mods & GameplayMods.Autopilot) != 0)
            mods &= ~GameplayMods.Autopilot;
        return mods;
    }

    public static bool IsUnranked(GameplayMods mods, bool autoplayEnabled) =>
        autoplayEnabled || (mods & (GameplayMods.Relax | GameplayMods.Autopilot)) != 0;

    public static double ComputeScoreMultiplier(GameplayMods mods, bool noFail, double playbackRate)
    {
        double mult = 1.0;
        if ((mods & GameplayMods.Hidden) != 0) mult *= 1.06;
        if ((mods & GameplayMods.HardRock) != 0) mult *= 1.06;
        if ((mods & GameplayMods.Flashlight) != 0) mult *= 1.12;
        if ((mods & GameplayMods.Easy) != 0) mult *= 0.50;
        if (noFail) mult *= 0.50;

        double safeRate = double.IsFinite(playbackRate) ? System.Math.Clamp(playbackRate, 0.50, 4.00) : 1.0;
        if (safeRate > 1.001)
            mult *= 1.0 + (safeRate - 1.0) * 0.25;
        else if (safeRate < 0.999)
            mult *= 0.50 + 0.50 * safeRate;

        return mult;
    }

    public static string FormatBadgeString(GameplayMods mods, bool noFail, bool autoplay, double playbackRate)
    {
        var parts = new List<string>(8);
        if (autoplay) parts.Add("AT");
        if ((mods & GameplayMods.Hidden) != 0) parts.Add("HD");
        if ((mods & GameplayMods.HardRock) != 0) parts.Add("HR");
        if ((mods & GameplayMods.Easy) != 0) parts.Add("EZ");
        if ((mods & GameplayMods.Flashlight) != 0) parts.Add("FL");
        if ((mods & GameplayMods.Relax) != 0) parts.Add("RX");
        if ((mods & GameplayMods.Autopilot) != 0) parts.Add("AP");
        if (noFail) parts.Add("NF");
        if (System.Math.Abs(playbackRate - 1.0) > 0.01)
            parts.Add($"{playbackRate:F2}x");
        return string.Join(" ", parts);
    }

    /// <summary>
    /// Creates a gameplay-ready copy of <paramref name="source"/> with HR/EZ difficulty & coordinate
    /// transforms and osu!standard Stack Leniency diagonal offsets applied.
    /// </summary>
    public static Beatmap PreparePlayableBeatmap(Beatmap source, GameplayMods mods)
    {
        ArgumentNullException.ThrowIfNull(source);
        mods = Normalize(mods);

        bool hr = (mods & GameplayMods.HardRock) != 0;
        bool ez = (mods & GameplayMods.Easy) != 0;

        float cs = hr ? System.Math.Min(10f, source.Cs * 1.3f) : (ez ? source.Cs * 0.5f : source.Cs);
        float ar = hr ? System.Math.Min(10f, source.Ar * 1.4f) : (ez ? source.Ar * 0.5f : source.Ar);
        float od = hr ? System.Math.Min(10f, source.Od * 1.4f) : (ez ? source.Od * 0.5f : source.Od);
        float hp = hr ? System.Math.Min(10f, source.Hp * 1.4f) : (ez ? source.Hp * 0.5f : source.Hp);

        var clonedObjects = new List<HitObject>(source.Objects.Count);
        for (int i = 0; i < source.Objects.Count; i++)
        {
            HitObject src = source.Objects[i];
            switch (src)
            {
                case HitCircle c:
                    clonedObjects.Add(new HitCircle
                    {
                        StartTimeMs = c.StartTimeMs,
                        Position = hr ? FlipY(c.Position) : c.Position,
                        NewCombo = c.NewCombo,
                        ComboNumber = c.ComboNumber,
                        ComboColorIndex = c.ComboColorIndex,
                        HitSound = c.HitSound
                    });
                    break;

                case Slider s:
                    var pts = new List<Vector2>(s.ControlPoints.Count);
                    for (int p = 0; p < s.ControlPoints.Count; p++)
                        pts.Add(hr ? FlipY(s.ControlPoints[p]) : s.ControlPoints[p]);
                    clonedObjects.Add(new Slider
                    {
                        StartTimeMs = s.StartTimeMs,
                        EndTimeMs = s.EndTimeMs,
                        Position = hr ? FlipY(s.Position) : s.Position,
                        NewCombo = s.NewCombo,
                        ComboNumber = s.ComboNumber,
                        ComboColorIndex = s.ComboColorIndex,
                        HitSound = s.HitSound,
                        CurveType = s.CurveType,
                        ControlPoints = pts,
                        Repeats = s.Repeats,
                        PixelLength = s.PixelLength,
                        TickTimesMs = new List<double>(s.TickTimesMs),
                        EdgeHitSounds = new List<HitSoundFlags>(s.EdgeHitSounds)
                    });
                    break;

                case Spinner sp:
                    clonedObjects.Add(new Spinner
                    {
                        StartTimeMs = sp.StartTimeMs,
                        EndTimeMs = sp.EndTimeMs,
                        Position = sp.Position,
                        NewCombo = sp.NewCombo,
                        ComboNumber = sp.ComboNumber,
                        ComboColorIndex = sp.ComboColorIndex,
                        HitSound = sp.HitSound
                    });
                    break;
            }
        }

        // Apply authentic osu!standard Stack Leniency diagonal offsets so overlapping notes are clearly readable!
        ApplyStacking(clonedObjects, cs, ar);

        return new Beatmap
        {
            Id = source.Id,
            Difficulty = source.Difficulty,
            DifficultyName = source.DifficultyName,
            IsImportedOsu = source.IsImportedOsu,
            Creator = source.Creator,
            Ar = ar,
            Cs = cs,
            Od = od,
            Hp = hp,
            HpDrainMultiplier = source.HpDrainMultiplier,
            SliderVelocity = source.SliderVelocity,
            StarRating = source.StarRating,
            Seed = source.Seed,
            TimingPoints = new List<TimingPoint>(source.TimingPoints),
            Objects = clonedObjects
        };
    }

    /// <summary>
    /// Standard osu! Stack Leniency algorithm: consecutive notes within 3 osu!px and (0.7 * preemptMs)
    /// are offset diagonally by (-stackHeight * radius / 10f) so stacked bursts/notes are visually distinct.
    /// </summary>
    public static void ApplyStacking(List<HitObject> objects, float cs, float ar)
    {
        if (objects.Count < 2)
            return;

        double stackThresholdMs = DifficultyMetrics.PreemptMs(ar) * DefaultStackLeniency;
        float radius = DifficultyMetrics.CircleRadiusOsuPx(cs);
        float stackStep = radius / 10f; // classic osu! stack offset (~3.2 - 4.0 osu!px per stack level)
        var stackHeights = new int[objects.Count];

        for (int i = objects.Count - 1; i > 0; i--)
        {
            if (stackHeights[i] > 0 || objects[i] is Spinner)
                continue;

            int n = i;
            HitObject objectI = objects[i];

            for (int j = i - 1; j >= 0; j--)
            {
                HitObject objectJ = objects[j];
                if (objectJ is Spinner)
                    continue;

                double endTimeJ = System.Math.Max(objectJ.StartTimeMs, objectJ.EndTimeMs);
                if (objectI.StartTimeMs - endTimeJ > stackThresholdMs)
                    break;

                if (Vector2.Distance(objectI.Position, objectJ.Position) < StackDistanceOsuPx)
                {
                    stackHeights[j] = stackHeights[n] + 1;
                    objectI = objectJ;
                    n = j;
                }
            }
        }

        for (int i = 0; i < objects.Count; i++)
        {
            int h = stackHeights[i];
            if (h <= 0)
                continue;

            Vector2 offset = new(-h * stackStep, -h * stackStep);
            HitObject obj = objects[i];
            obj.Position = ClampPlayfield(obj.Position + offset);
            if (obj is Slider s)
            {
                for (int p = 0; p < s.ControlPoints.Count; p++)
                    s.ControlPoints[p] = ClampPlayfield(s.ControlPoints[p] + offset);
            }
        }
    }

    private static Vector2 FlipY(Vector2 p) => new(p.X, PlayfieldTransform.PlayfieldHeight - p.Y);

    private static Vector2 ClampPlayfield(Vector2 p) => new(
        System.Math.Clamp(p.X, 0f, PlayfieldTransform.PlayfieldWidth),
        System.Math.Clamp(p.Y, 0f, PlayfieldTransform.PlayfieldHeight));
}
