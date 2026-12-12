using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Core.Gameplay;

/// <summary>
/// Manages osu!standard health drain, hit/slider/spinner recovery, miss penalties,
/// and per-beatmap drain calibration guaranteeing a 100% SS run stays at or above 25% HP.
/// </summary>
public sealed class HpSystem
{
    private const double BreakGapThresholdMs = 2000.0;
    private const double MinCalibrationMultiplier = 0.05;
    private const double TargetCalibrationMinHp = 25.0;

    private readonly float _hp;
    private readonly float _drainMultiplier;
    private readonly bool _noFail;

    public HpSystem(float hp, float drainMultiplier = 1.0f, bool noFail = false, int extraLives = 0)
    {
        _hp = float.IsFinite(hp) ? hp : 5.0f;
        _drainMultiplier = float.IsFinite(drainMultiplier) ? System.Math.Max(0.0f, drainMultiplier) : 1.0f;
        _noFail = noFail;
        RemainingExtraLives = System.Math.Max(0, extraLives);
        CurrentHp = 100.0;
    }

    public double CurrentHp { get; private set; }
    public bool IsFailed { get; private set; }
    public int RemainingExtraLives { get; private set; }

    public static double BaseDrainPerSec(float hp) => 1.6 + 0.55 * hp;

    public void UpdateDrain(double dtSec, bool isDrainActive)
    {
        if (!isDrainActive || IsFailed || !double.IsFinite(dtSec) || dtSec <= 0.0)
            return;

        double drain = BaseDrainPerSec(_hp) * _drainMultiplier * dtSec;
        AdjustHp(-drain);
    }

    public void ApplyJudgment(HitJudgment judgment)
    {
        double delta = judgment switch
        {
            HitJudgment.Hit300 => 6.0,
            HitJudgment.Hit100 => 2.2,
            HitJudgment.Hit50 => 0.5,
            HitJudgment.Miss => -(6.5 + 1.1 * _hp),
            _ => 0.0
        };

        if (delta != 0.0)
            AdjustHp(delta);
    }

    public void ApplySliderTick() => AdjustHp(1.5);

    public void ApplySliderEnd() => AdjustHp(3.0);

    public void ApplySliderBreak() => AdjustHp(-(3.5 + 0.6 * _hp));

    public void ApplySpinnerBonus() => AdjustHp(2.0);

    public static float CalibrateDrainMultiplier(Beatmap beatmap)
    {
        ArgumentNullException.ThrowIfNull(beatmap);

        if (beatmap.Objects is null || beatmap.Objects.Count == 0)
            return 1.0f;

        HitObject[] sorted = SortObjectsByStartTime(beatmap.Objects);
        DrainInterval[] activeIntervals = BuildActiveDrainIntervals(sorted, out double firstStart, out double lastEnd);
        if (activeIntervals.Length == 0 || lastEnd <= firstStart)
            return 1.0f;

        List<(double TimeMs, double Heal)> events = BuildIdealSsHealEvents(sorted);
        float hp = float.IsFinite(beatmap.Hp) ? beatmap.Hp : 5.0f;

        if (SimulateIdealMinHp(hp, 1.0, activeIntervals, events, firstStart, lastEnd) >= TargetCalibrationMinHp)
            return 1.0f;

        if (SimulateIdealMinHp(hp, MinCalibrationMultiplier, activeIntervals, events, firstStart, lastEnd) <= TargetCalibrationMinHp)
            return (float)MinCalibrationMultiplier;

        double lo = MinCalibrationMultiplier;
        double hi = 1.0;
        for (int iter = 0; iter < 48; iter++)
        {
            double mid = 0.5 * (lo + hi);
            if (SimulateIdealMinHp(hp, mid, activeIntervals, events, firstStart, lastEnd) >= TargetCalibrationMinHp)
                lo = mid;
            else
                hi = mid;
        }

        float result = System.Math.Clamp((float)lo, (float)MinCalibrationMultiplier, 1.0f);
        if (SimulateIdealMinHp(hp, result, activeIntervals, events, firstStart, lastEnd) < TargetCalibrationMinHp
            && result > (float)MinCalibrationMultiplier)
        {
            result = System.Math.Max((float)MinCalibrationMultiplier, MathF.BitDecrement(result));
        }

        return result;
    }

    private void AdjustHp(double delta)
    {
        if (IsFailed)
            return;

        CurrentHp = System.Math.Clamp(CurrentHp + delta, 0.0, 100.0);
        if (!_noFail && CurrentHp <= 0.0)
        {
            if (RemainingExtraLives > 0)
            {
                RemainingExtraLives--;
                CurrentHp = 100.0;
            }
            else
            {
                IsFailed = true;
            }
        }
    }

    internal readonly record struct DrainInterval(double StartMs, double EndMs);

    internal static HitObject[] SortObjectsByStartTime(IReadOnlyList<HitObject> objects)
    {
        if (objects.Count == 0)
            return Array.Empty<HitObject>();

        var indexed = new (HitObject Obj, int OriginalIndex)[objects.Count];
        for (int i = 0; i < objects.Count; i++)
            indexed[i] = (objects[i], i);

        Array.Sort(indexed, static (a, b) =>
        {
            int cmp = a.Obj.StartTimeMs.CompareTo(b.Obj.StartTimeMs);
            return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
        });

        var sorted = new HitObject[objects.Count];
        for (int i = 0; i < indexed.Length; i++)
            sorted[i] = indexed[i].Obj;

        return sorted;
    }

    internal static DrainInterval[] BuildActiveDrainIntervals(
        HitObject[] sortedObjects,
        out double firstStart,
        out double lastEnd)
    {
        if (sortedObjects.Length == 0)
        {
            firstStart = 0.0;
            lastEnd = 0.0;
            return Array.Empty<DrainInterval>();
        }

        firstStart = sortedObjects[0].StartTimeMs;
        lastEnd = EffectiveEndMs(sortedObjects[0]);
        double runningMaxEnd = lastEnd;

        var excluded = new List<DrainInterval>();
        for (int i = 0; i < sortedObjects.Length; i++)
        {
            HitObject obj = sortedObjects[i];
            double objStart = obj.StartTimeMs;
            double objEnd = EffectiveEndMs(obj);

            if (i > 0 && objStart - runningMaxEnd >= BreakGapThresholdMs)
                excluded.Add(new DrainInterval(runningMaxEnd, objStart));

            if (obj is Spinner && objEnd > objStart)
                excluded.Add(new DrainInterval(objStart, objEnd));

            if (objEnd > runningMaxEnd)
                runningMaxEnd = objEnd;

            if (objEnd > lastEnd)
                lastEnd = objEnd;
        }

        if (lastEnd <= firstStart)
            return Array.Empty<DrainInterval>();

        if (excluded.Count == 0)
            return [new DrainInterval(firstStart, lastEnd)];

        excluded.Sort(static (a, b) => a.StartMs.CompareTo(b.StartMs));

        var active = new List<DrainInterval>();
        double cursor = firstStart;
        foreach (DrainInterval ex in excluded)
        {
            double exStart = System.Math.Clamp(ex.StartMs, firstStart, lastEnd);
            double exEnd = System.Math.Clamp(ex.EndMs, firstStart, lastEnd);

            if (exStart > cursor)
                active.Add(new DrainInterval(cursor, exStart));

            if (exEnd > cursor)
                cursor = exEnd;
        }

        if (cursor < lastEnd)
            active.Add(new DrainInterval(cursor, lastEnd));

        return active.ToArray();
    }

    internal static double ActiveDrainSecondsBetween(DrainInterval[] activeIntervals, double t0, double t1)
    {
        if (t1 <= t0 || activeIntervals.Length == 0)
            return 0.0;

        double activeMs = 0.0;
        for (int i = 0; i < activeIntervals.Length; i++)
        {
            DrainInterval interval = activeIntervals[i];
            if (interval.EndMs <= t0)
                continue;
            if (interval.StartMs >= t1)
                break;

            double overlapStart = System.Math.Max(t0, interval.StartMs);
            double overlapEnd = System.Math.Min(t1, interval.EndMs);
            if (overlapEnd > overlapStart)
                activeMs += overlapEnd - overlapStart;
        }

        return activeMs / 1000.0;
    }

    private static double EffectiveEndMs(HitObject obj) =>
        System.Math.Max(obj.StartTimeMs, obj.EndTimeMs);

    private static List<(double TimeMs, double Heal)> BuildIdealSsHealEvents(HitObject[] sorted)
    {
        var events = new List<(double TimeMs, double Heal)>(sorted.Length * 2);

        for (int i = 0; i < sorted.Length; i++)
        {
            switch (sorted[i])
            {
                case HitCircle circle:
                    events.Add((circle.StartTimeMs, 6.0));
                    break;

                case Slider slider:
                    double sliderEnd = EffectiveEndMs(slider);
                    double duration = System.Math.Max(1.0, sliderEnd - slider.StartTimeMs);
                    int repeats = System.Math.Max(1, slider.Repeats);

                    for (int t = 0; t < slider.TickTimesMs.Count; t++)
                    {
                        double tickTime = System.Math.Clamp(slider.TickTimesMs[t], slider.StartTimeMs, sliderEnd);
                        events.Add((tickTime, 1.5));
                    }

                    for (int r = 1; r < repeats; r++)
                    {
                        double repeatTime = slider.StartTimeMs + duration * r / repeats;
                        events.Add((repeatTime, 1.5));
                    }

                    // Tail end (+3.0) + final Hit300 verdict (+6.0)
                    events.Add((sliderEnd, 3.0));
                    events.Add((sliderEnd, 6.0));
                    break;

                case Spinner spinner:
                    events.Add((EffectiveEndMs(spinner), 6.0));
                    break;
            }
        }

        events.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return events;
    }

    private static double SimulateIdealMinHp(
        float hp,
        double multiplier,
        DrainInterval[] activeIntervals,
        List<(double TimeMs, double Heal)> events,
        double firstStart,
        double lastEnd)
    {
        double currentHp = 100.0;
        double minHp = 100.0;
        double prevTime = firstStart;
        double drainRate = BaseDrainPerSec(hp) * multiplier;

        for (int i = 0; i < events.Count; i++)
        {
            (double timeMs, double heal) = events[i];
            if (timeMs > prevTime)
            {
                double activeSec = ActiveDrainSecondsBetween(activeIntervals, prevTime, timeMs);
                currentHp = System.Math.Max(0.0, currentHp - activeSec * drainRate);
                if (currentHp < minHp)
                    minHp = currentHp;
                prevTime = timeMs;
            }

            currentHp = System.Math.Min(100.0, currentHp + heal);
        }

        if (lastEnd > prevTime)
        {
            double trailingSec = ActiveDrainSecondsBetween(activeIntervals, prevTime, lastEnd);
            currentHp = System.Math.Max(0.0, currentHp - trailingSec * drainRate);
            if (currentHp < minHp)
                minHp = currentHp;
        }

        return minHp;
    }
}
