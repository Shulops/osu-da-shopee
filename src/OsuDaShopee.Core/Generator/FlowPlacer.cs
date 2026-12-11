using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Math;

namespace OsuDaShopee.Core.Generator;

/// <summary>
/// Places selected rhythmic events across the 512x384 osu! playfield using ergonomic velocity-bounded
/// cursor flow, angular momentum, harmonic centroid contour steering, safe margins, and slider curve synthesis.
/// </summary>
public sealed class FlowPlacer
{
    private static readonly Vector2 PlayfieldCenter = new(256f, 192f);

    public List<HitObject> Place(
        IReadOnlyList<SelectedNoteEvent> events,
        TempoAnalysisResult tempo,
        DifficultyPreset difficulty,
        float cs,
        float sliderVelocity,
        int seed)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(tempo);

        var objects = new List<HitObject>(events.Count);
        if (events.Count == 0)
            return objects;

        float safeCs = float.IsFinite(cs) ? System.Math.Clamp(cs, 0f, 10f) : 4f;
        float safeSv = float.IsFinite(sliderVelocity) && sliderVelocity > 0.05f ? sliderVelocity : 1.0f;
        float radius = DifficultyMetrics.CircleRadiusOsuPx(safeCs);

        float minX = System.Math.Max(48f, radius + 12f);
        float maxX = System.Math.Min(464f, PlayfieldTransform.PlayfieldWidth - radius - 12f);
        float minY = System.Math.Max(48f, radius + 12f);
        float maxY = System.Math.Min(336f, PlayfieldTransform.PlayfieldHeight - radius - 12f);
        if (minX > maxX)
        {
            minX = maxX = PlayfieldCenter.X;
        }
        if (minY > maxY)
        {
            minY = maxY = PlayfieldCenter.Y;
        }

        double maxSpeedCap = difficulty switch
        {
            DifficultyPreset.Easy => 0.55,
            DifficultyPreset.Normal => 0.80,
            DifficultyPreset.Hard => 1.05,
            _ => 0.80
        };

        float spacingScale = difficulty switch
        {
            DifficultyPreset.Easy => 0.65f,
            DifficultyPreset.Normal => 0.88f,
            DifficultyPreset.Hard => 1.0f,
            _ => 0.88f
        };

        List<TimingPoint> timingPoints = TimingPointUtility.Normalize(tempo.TimingPoints);
        var rng = new Random(seed);

        double initAngle = rng.NextDouble() * System.Math.PI * 2.0;
        float initOffset = 35f + (float)rng.NextDouble() * 55f;
        Vector2 cursorPos = ClampToSafe(
            PlayfieldCenter + new Vector2(initOffset * MathF.Cos((float)initAngle), initOffset * MathF.Sin((float)initAngle)),
            minX, maxX, minY, maxY);

        double heading = initAngle + System.Math.PI * 0.5 + (rng.NextDouble() - 0.5) * 0.5;
        double angularVel = (rng.NextDouble() >= 0.5 ? 1.0 : -1.0) * (0.22 + rng.NextDouble() * 0.25);

        bool hasPrevNonSpinner = false;
        Vector2 prevNonSpinnerEndPos = cursorPos;
        double prevNonSpinnerEndTimeMs = 0.0;
        bool prevWasSpinner = false;
        double prevStartTimeMs = 0.0;

        int comboColorIdx = 0;
        int comboNumber = 0;
        int objectsInCombo = 0;
        int comboCap = difficulty switch
        {
            DifficultyPreset.Easy => 4,
            DifficultyPreset.Normal => 6,
            DifficultyPreset.Hard => 8,
            _ => 6
        };

        for (int i = 0; i < events.Count; i++)
        {
            SelectedNoteEvent ev = events[i];
            double evTimeMs = double.IsFinite(ev.TimeMs) ? ev.TimeMs : prevStartTimeMs;
            double evDurationMs = double.IsFinite(ev.DurationMs) && ev.DurationMs >= 0.0 ? ev.DurationMs : 0.0;
            float evEnergy = float.IsFinite(ev.Energy01) ? System.Math.Clamp(ev.Energy01, 0f, 1f) : 0.5f;

            if (ev.Kind == RawEventKind.Spinner)
            {
                if (i > 0)
                    comboColorIdx = (comboColorIdx + 1) % 4;

                double spEndMs = System.Math.Max(evTimeMs + 500.0, evTimeMs + evDurationMs);
                objects.Add(new Spinner
                {
                    StartTimeMs = evTimeMs,
                    EndTimeMs = spEndMs,
                    Position = PlayfieldCenter,
                    NewCombo = true,
                    ComboNumber = 1,
                    ComboColorIndex = comboColorIdx,
                    HitSound = ev.HitSound
                });

                cursorPos = PlayfieldCenter;
                hasPrevNonSpinner = false;
                prevWasSpinner = true;
                prevStartTimeMs = spEndMs;
                comboNumber = 0;
                objectsInCombo = 0;
                heading = (rng.NextDouble() - 0.5) * System.Math.PI * 2.0;
                continue;
            }

            bool inStreamContinuation = i > 0 && ev.IsStreamStep && events[i - 1].IsStreamStep;
            bool startNewCombo = i == 0
                || ev.IsPhraseStart
                || prevWasSpinner
                || (i > 0 && evTimeMs - prevNonSpinnerEndTimeMs > 1200.0)
                || (objectsInCombo >= comboCap && !inStreamContinuation);

            if (startNewCombo)
            {
                if (i > 0)
                    comboColorIdx = (comboColorIdx + 1) % 4;

                comboNumber = 1;
                objectsInCombo = 1;
                if (i > 0 && !inStreamContinuation)
                {
                    double signFlip = rng.NextDouble() < 0.65 ? -1.0 : 1.0;
                    angularVel = signFlip * (0.20 + rng.NextDouble() * 0.30);
                }
            }
            else
            {
                comboNumber++;
                objectsInCombo++;
            }

            Vector2 placedPos;
            if (!hasPrevNonSpinner)
            {
                if (prevWasSpinner)
                {
                    double dtAfterSpinner = System.Math.Max(1.0, evTimeMs - prevStartTimeMs);
                    float maxAfterSpinner = (float)(maxSpeedCap * dtAfterSpinner * 0.98);
                    float exitDist = System.Math.Min(radius * (2.2f + 1.2f * evEnergy) * spacingScale, maxAfterSpinner);
                    placedPos = StepInsideSafeBounds(cursorPos, heading, exitDist, minX, maxX, minY, maxY, ref heading);
                }
                else
                {
                    placedPos = cursorPos;
                }
            }
            else
            {
                double dt = System.Math.Max(1.0, evTimeMs - prevNonSpinnerEndTimeMs);
                float maxAllowedDist = (float)(maxSpeedCap * dt * 0.98);
                bool isStream = (ev.IsStreamStep && events[i - 1].IsStreamStep && dt <= 175.0) || dt <= 150.0;

                float targetDist;
                if (isStream)
                {
                    float frac = 0.5f * evEnergy + 0.5f * (float)rng.NextDouble();
                    targetDist = radius * (0.75f + 0.40f * frac);
                    heading += angularVel * 0.65 + (rng.NextDouble() - 0.5) * 0.14;
                }
                else if (dt <= 350.0)
                {
                    float frac = 0.6f * evEnergy + 0.4f * (float)rng.NextDouble();
                    targetDist = radius * (1.8f + 1.4f * frac) * spacingScale;
                    heading += angularVel + (rng.NextDouble() - 0.5) * 0.55;
                }
                else
                {
                    if (evEnergy >= 0.45f)
                    {
                        float hiFrac = System.Math.Clamp((evEnergy - 0.45f) / 0.55f * 0.65f + (float)rng.NextDouble() * 0.35f, 0f, 1f);
                        targetDist = radius * (3.5f + 1.7f * hiFrac) * spacingScale;
                        double turnMag = difficulty == DifficultyPreset.Easy
                            ? 0.45 + rng.NextDouble() * 0.70
                            : 1.15 + rng.NextDouble() * 1.35;
                        heading += (angularVel >= 0 ? 1.0 : -1.0) * turnMag;
                    }
                    else
                    {
                        float loFrac = System.Math.Clamp(evEnergy / 0.45f * 0.65f + (float)rng.NextDouble() * 0.35f, 0f, 1f);
                        targetDist = radius * (2.0f + 1.4f * loFrac) * spacingScale;
                        heading += angularVel * 1.2 + (rng.NextDouble() - 0.5) * 0.8;
                    }
                }

                // Subtle harmonic pitch contour steering (higher pitch -> smaller Y / upward bias)
                if (i > 0 && float.IsFinite(ev.CentroidHz) && float.IsFinite(events[i - 1].CentroidHz))
                {
                    float deltaCentroid = ev.CentroidHz - events[i - 1].CentroidHz;
                    if (MathF.Abs(deltaCentroid) > 30f)
                    {
                        double desiredVerticalAngle = deltaCentroid > 0f ? -System.Math.PI * 0.5 : System.Math.PI * 0.5;
                        double angleDiff = WrapPi(desiredVerticalAngle - heading);
                        double pitchBias = System.Math.Clamp(MathF.Abs(deltaCentroid) / 1200.0, 0.0, 0.35);
                        heading += angleDiff * pitchBias;
                    }
                }

                targetDist = System.Math.Min(targetDist, maxAllowedDist);
                placedPos = StepInsideSafeBounds(prevNonSpinnerEndPos, heading, targetDist, minX, maxX, minY, maxY, ref heading);

                // Final strict velocity cap enforcement via convex pullback
                float actualDist = Vector2.Distance(prevNonSpinnerEndPos, placedPos);
                if (actualDist > maxAllowedDist && actualDist > 1e-4f)
                {
                    placedPos = Vector2.Lerp(prevNonSpinnerEndPos, placedPos, maxAllowedDist / actualDist);
                    placedPos = ClampToSafe(placedPos, minX, maxX, minY, maxY);
                }
            }

            if (ev.Kind == RawEventKind.Slider)
            {
                SelectedNoteEvent safeEv = ev with { TimeMs = evTimeMs, DurationMs = evDurationMs, Energy01 = evEnergy };
                Slider slider = BuildSafeSlider(
                    safeEv,
                    placedPos,
                    heading,
                    difficulty,
                    safeSv,
                    timingPoints,
                    minX, maxX, minY, maxY,
                    comboNumber,
                    comboColorIdx,
                    startNewCombo,
                    rng,
                    out Vector2 sliderEndPos,
                    out double exitHeading);

                objects.Add(slider);

                cursorPos = sliderEndPos;
                heading = exitHeading;
                prevNonSpinnerEndPos = sliderEndPos;
                prevNonSpinnerEndTimeMs = slider.EndTimeMs;
                hasPrevNonSpinner = true;
                prevWasSpinner = false;
                prevStartTimeMs = slider.StartTimeMs;
            }
            else
            {
                objects.Add(new HitCircle
                {
                    StartTimeMs = evTimeMs,
                    Position = placedPos,
                    NewCombo = startNewCombo,
                    ComboNumber = comboNumber,
                    ComboColorIndex = comboColorIdx,
                    HitSound = ev.HitSound
                });

                cursorPos = placedPos;
                prevNonSpinnerEndPos = placedPos;
                prevNonSpinnerEndTimeMs = evTimeMs;
                hasPrevNonSpinner = true;
                prevWasSpinner = false;
                prevStartTimeMs = evTimeMs;
            }
        }

        return objects;
    }

    private static Slider BuildSafeSlider(
        SelectedNoteEvent ev,
        Vector2 startPos,
        double heading,
        DifficultyPreset difficulty,
        float sliderVelocity,
        List<TimingPoint> timingPoints,
        float minX,
        float maxX,
        float minY,
        float maxY,
        int comboNumber,
        int comboColorIdx,
        bool newCombo,
        Random rng,
        out Vector2 sliderEndPos,
        out double exitHeading)
    {
        int repeats = System.Math.Max(1, ev.Repeats);
        double durationMs = System.Math.Max(60.0, ev.DurationMs);
        double singleSpanMs = durationMs / repeats;
        TimingPoint tp = TimingPointUtility.GetAt(timingPoints, ev.TimeMs);
        double beatLengthMs = tp.BeatLengthMs;

        double rawPixelLength = (singleSpanMs / beatLengthMs) * 100.0 * sliderVelocity;
        double pixelLength = System.Math.Clamp(rawPixelLength, 40.0, 260.0);

        SliderCurveType curveType = SelectCurveType(difficulty, rng);
        double dirAngle = heading + (rng.NextDouble() - 0.5) * 0.45;

        float desiredChord = curveType == SliderCurveType.Linear
            ? (float)pixelLength
            : (float)(pixelLength * 0.88);

        Vector2 endAnchor = FindInBoundsEndpoint(startPos, dirAngle, desiredChord, minX, maxX, minY, maxY, out double chosenAngle);
        float actualChord = Vector2.Distance(startPos, endAnchor);
        if (actualChord < 20f)
        {
            // Fallback toward farthest safe corner
            Vector2 farCorner = new(
                startPos.X < PlayfieldCenter.X ? maxX : minX,
                startPos.Y < PlayfieldCenter.Y ? maxY : minY);
            Vector2 delta = farCorner - startPos;
            float len = delta.Length();
            if (len > 1e-3f)
            {
                Vector2 u = delta / len;
                endAnchor = ClampToSafe(startPos + u * System.Math.Min(desiredChord, len), minX, maxX, minY, maxY);
                actualChord = Vector2.Distance(startPos, endAnchor);
                chosenAngle = System.Math.Atan2(u.Y, u.X);
            }
        }

        Vector2 chordVec = endAnchor - startPos;
        Vector2 chordDir = actualChord > 1e-4f ? chordVec / actualChord : new Vector2(1f, 0f);
        Vector2 perp = new(-chordDir.Y, chordDir.X);
        if (rng.Next(2) == 1)
            perp = -perp;

        float bulgeRatio = difficulty switch
        {
            DifficultyPreset.Easy => 0.16f,
            DifficultyPreset.Normal => 0.28f,
            DifficultyPreset.Hard => 0.34f,
            _ => 0.25f
        };
        bool sCurve = difficulty != DifficultyPreset.Easy && rng.NextDouble() < 0.45;

        List<Vector2> controlPoints = BuildControlPoints(
            curveType,
            startPos,
            endAnchor,
            perp,
            actualChord * bulgeRatio,
            sCurve,
            minX, maxX, minY, maxY);

        SliderCurve builtCurve = SliderCurve.Build(curveType, controlPoints, pixelLength);

        // Shrink perpendicular bulge if any sampled curve point escapes safe bounds
        if (!AllPointsInBounds(builtCurve.SampledPoints, minX, maxX, minY, maxY))
        {
            foreach (float scale in new[] { 0.55f, 0.25f, 0.0f })
            {
                controlPoints = BuildControlPoints(
                    curveType,
                    startPos,
                    endAnchor,
                    perp,
                    actualChord * bulgeRatio * scale,
                    sCurve,
                    minX, maxX, minY, maxY);

                builtCurve = SliderCurve.Build(curveType, controlPoints, pixelLength);
                if (AllPointsInBounds(builtCurve.SampledPoints, minX, maxX, minY, maxY))
                    break;
            }
        }

        // Ultimate safety fallback to Linear strictly inside the convex safe box
        if (!AllPointsInBounds(builtCurve.SampledPoints, minX, maxX, minY, maxY) || builtCurve.TotalLength < 10f)
        {
            curveType = SliderCurveType.Linear;
            Vector2 safeEnd = ClampToSafe(endAnchor, minX, maxX, minY, maxY);
            double maxLinearLen = System.Math.Max(10.0, Vector2.Distance(startPos, safeEnd));
            pixelLength = System.Math.Min(pixelLength, maxLinearLen);
            controlPoints = [startPos, safeEnd];
            builtCurve = SliderCurve.Build(curveType, controlPoints, pixelLength);
        }

        double effectivePixelLength = builtCurve.TotalLength > 1e-3f ? builtCurve.TotalLength : pixelLength;

        double tickRate = difficulty == DifficultyPreset.Hard ? 2.0 : 1.0;
        List<double> tickTimes = ComputeTickTimes(ev.TimeMs, ev.TimeMs + durationMs, singleSpanMs, repeats, beatLengthMs, tickRate);
        List<HitSoundFlags> edgeSounds = BuildEdgeHitSounds(ev.HitSound, repeats);

        sliderEndPos = ClampToSafe(builtCurve.PositionAtSpanProgress(1.0, repeats), minX, maxX, minY, maxY);
        Vector2 preEnd = builtCurve.PositionAtSpanProgress(0.85, repeats);
        Vector2 exitVec = sliderEndPos - preEnd;
        exitHeading = exitVec.LengthSquared() > 1e-3f
            ? System.Math.Atan2(exitVec.Y, exitVec.X)
            : chosenAngle;

        return new Slider
        {
            StartTimeMs = ev.TimeMs,
            EndTimeMs = ev.TimeMs + durationMs,
            Position = startPos,
            NewCombo = newCombo,
            ComboNumber = comboNumber,
            ComboColorIndex = comboColorIdx,
            HitSound = ev.HitSound,
            CurveType = curveType,
            ControlPoints = controlPoints,
            Repeats = repeats,
            PixelLength = effectivePixelLength,
            TickTimesMs = tickTimes,
            EdgeHitSounds = edgeSounds
        };
    }

    private static SliderCurveType SelectCurveType(DifficultyPreset difficulty, Random rng) => difficulty switch
    {
        DifficultyPreset.Easy => rng.NextDouble() < 0.45 ? SliderCurveType.Linear : SliderCurveType.Bezier,
        DifficultyPreset.Normal => rng.NextDouble() < 0.35 ? SliderCurveType.CatmullRom : SliderCurveType.Bezier,
        DifficultyPreset.Hard => rng.NextDouble() < 0.40 ? SliderCurveType.CatmullRom : SliderCurveType.Bezier,
        _ => SliderCurveType.Bezier
    };

    private static List<Vector2> BuildControlPoints(
        SliderCurveType curveType,
        Vector2 start,
        Vector2 end,
        Vector2 perp,
        float bulge,
        bool sCurve,
        float minX,
        float maxX,
        float minY,
        float maxY)
    {
        if (curveType == SliderCurveType.Linear)
            return [start, end];

        if (curveType == SliderCurveType.Bezier && !sCurve)
        {
            Vector2 mid = ClampToSafe(0.5f * (start + end) + perp * bulge, minX, maxX, minY, maxY);
            return [start, mid, end];
        }

        Vector2 c1 = ClampToSafe(Vector2.Lerp(start, end, 0.33f) + perp * (bulge * 0.85f), minX, maxX, minY, maxY);
        Vector2 c2 = ClampToSafe(Vector2.Lerp(start, end, 0.67f) + perp * (sCurve ? -bulge * 0.65f : bulge * 0.85f), minX, maxX, minY, maxY);
        return [start, c1, c2, end];
    }

    private static bool AllPointsInBounds(
        IReadOnlyList<Vector2> points,
        float minX,
        float maxX,
        float minY,
        float maxY)
    {
        for (int i = 0; i < points.Count; i++)
        {
            Vector2 p = points[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)
                || p.X < minX || p.X > maxX || p.Y < minY || p.Y > maxY)
            {
                return false;
            }
        }
        return points.Count > 0;
    }

    private static Vector2 FindInBoundsEndpoint(
        Vector2 start,
        double preferredAngle,
        float chordLen,
        float minX,
        float maxX,
        float minY,
        float maxY,
        out double chosenAngle)
    {
        for (int step = 0; step <= 12; step++)
        {
            double offset = step * (System.Math.PI / 12.0);
            for (int sign = step == 0 ? 0 : -1; sign <= 1; sign += 2)
            {
                double a = preferredAngle + sign * offset;
                Vector2 cand = start + new Vector2(chordLen * MathF.Cos((float)a), chordLen * MathF.Sin((float)a));
                if (cand.X >= minX && cand.X <= maxX && cand.Y >= minY && cand.Y <= maxY)
                {
                    chosenAngle = a;
                    return cand;
                }
                if (step == 0)
                    break;
            }
        }

        double toCenter = System.Math.Atan2(PlayfieldCenter.Y - start.Y, PlayfieldCenter.X - start.X);
        chosenAngle = toCenter;
        return ClampToSafe(
            start + new Vector2(chordLen * MathF.Cos((float)toCenter), chordLen * MathF.Sin((float)toCenter)),
            minX, maxX, minY, maxY);
    }

    private static Vector2 StepInsideSafeBounds(
        Vector2 origin,
        double preferredAngle,
        float distance,
        float minX,
        float maxX,
        float minY,
        float maxY,
        ref double heading)
    {
        const float softPad = 8f;
        float sMinX = System.Math.Min(PlayfieldCenter.X, minX + softPad);
        float sMaxX = System.Math.Max(PlayfieldCenter.X, maxX - softPad);
        float sMinY = System.Math.Min(PlayfieldCenter.Y, minY + softPad);
        float sMaxY = System.Math.Max(PlayfieldCenter.Y, maxY - softPad);

        double centerAngle = System.Math.Atan2(PlayfieldCenter.Y - origin.Y, PlayfieldCenter.X - origin.X);
        double turnSign = WrapPi(centerAngle - preferredAngle) >= 0 ? 1.0 : -1.0;

        // First try keeping comfortably inside soft border margins, steering smoothly toward center
        for (int pass = 0; pass < 2; pass++)
        {
            float bMinX = pass == 0 ? sMinX : minX;
            float bMaxX = pass == 0 ? sMaxX : maxX;
            float bMinY = pass == 0 ? sMinY : minY;
            float bMaxY = pass == 0 ? sMaxY : maxY;

            for (int step = 0; step <= 16; step++)
            {
                double offset = step * (System.Math.PI / 16.0);
                double a1 = preferredAngle + turnSign * offset;
                Vector2 c1 = origin + new Vector2(distance * MathF.Cos((float)a1), distance * MathF.Sin((float)a1));
                if (c1.X >= bMinX && c1.X <= bMaxX && c1.Y >= bMinY && c1.Y <= bMaxY)
                {
                    heading = a1;
                    return c1;
                }

                if (step > 0 && step < 16)
                {
                    double a2 = preferredAngle - turnSign * offset;
                    Vector2 c2 = origin + new Vector2(distance * MathF.Cos((float)a2), distance * MathF.Sin((float)a2));
                    if (c2.X >= bMinX && c2.X <= bMaxX && c2.Y >= bMinY && c2.Y <= bMaxY)
                    {
                        heading = a2;
                        return c2;
                    }
                }
            }
        }

        heading = centerAngle;
        return ClampToSafe(
            origin + new Vector2(distance * MathF.Cos((float)centerAngle), distance * MathF.Sin((float)centerAngle)),
            minX, maxX, minY, maxY);
    }

    private static List<double> ComputeTickTimes(
        double startTimeMs,
        double endTimeMs,
        double singleSpanMs,
        int repeats,
        double beatLengthMs,
        double tickRate)
    {
        var ticks = new List<double>();
        double tickInterval = beatLengthMs / System.Math.Max(0.5, tickRate);
        if (tickInterval < 45.0)
            return ticks;

        double minValidTime = startTimeMs + 25.0;
        double maxValidTime = endTimeMs - 36.0;
        if (maxValidTime <= minValidTime)
            return ticks;

        for (int s = 0; s < repeats; s++)
        {
            double spanStart = startTimeMs + s * singleSpanMs;
            double spanEnd = spanStart + singleSpanMs;

            for (int k = 1; ; k++)
            {
                double offset = k * tickInterval;
                if (offset >= singleSpanMs - 12.0)
                    break;

                double tickTime = (s & 1) == 0 ? spanStart + offset : spanEnd - offset;
                if (tickTime > minValidTime && tickTime < maxValidTime)
                    ticks.Add(tickTime);
            }
        }

        ticks.Sort();
        return ticks;
    }

    private static List<HitSoundFlags> BuildEdgeHitSounds(HitSoundFlags baseSound, int repeats)
    {
        var sounds = new List<HitSoundFlags>(repeats + 1);
        for (int edge = 0; edge <= repeats; edge++)
        {
            if (edge == 0)
                sounds.Add(baseSound);
            else if (edge < repeats)
                sounds.Add(HitSoundFlags.Normal | HitSoundFlags.Clap);
            else
                sounds.Add(HitSoundFlags.Normal | HitSoundFlags.Whistle);
        }
        return sounds;
    }

    private static Vector2 ClampToSafe(Vector2 pos, float minX, float maxX, float minY, float maxY) =>
        new(
            System.Math.Clamp(float.IsFinite(pos.X) ? pos.X : PlayfieldCenter.X, minX, maxX),
            System.Math.Clamp(float.IsFinite(pos.Y) ? pos.Y : PlayfieldCenter.Y, minY, maxY));

    private static double WrapPi(double angle)
    {
        while (angle > System.Math.PI) angle -= 2.0 * System.Math.PI;
        while (angle < -System.Math.PI) angle += 2.0 * System.Math.PI;
        return angle;
    }
}
