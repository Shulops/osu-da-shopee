using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Math;

namespace OsuDaShopee.Core.Generator;

public sealed record PlacementProfile(
    DifficultyPreset BasePreset,
    double MaxSpeedCap,
    float SpacingScale,
    float JumpAngleSharpness,
    float StreamSpacingFactor,
    int ComboCap,
    double TickRate,
    float MinEdgeMargin = 48f)
{
    public static PlacementProfile FromPreset(DifficultyPreset preset) => preset switch
    {
        DifficultyPreset.Easy => new PlacementProfile(DifficultyPreset.Easy, 0.55, 0.65f, 0.10f, 0.90f, 4, 1.0, 48f),
        DifficultyPreset.Normal => new PlacementProfile(DifficultyPreset.Normal, 0.80, 0.88f, 0.35f, 0.95f, 6, 1.0, 48f),
        DifficultyPreset.Hard => new PlacementProfile(DifficultyPreset.Hard, 1.05, 1.00f, 0.50f, 1.00f, 8, 2.0, 48f),
        _ => FromPreset(DifficultyPreset.Normal)
    };
}

/// <summary>
/// Places selected rhythmic events across the 512x384 osu! playfield using ergonomic velocity-bounded
/// cursor flow, angular momentum, harmonic centroid contour steering, safe margins, and slider curve synthesis.
/// Supports both classic 3-tier presets and extended 2★–9★ aim-geometry profiles.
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
        int seed) =>
        Place(events, tempo, PlacementProfile.FromPreset(difficulty), cs, sliderVelocity, seed);

    public List<HitObject> Place(
        IReadOnlyList<SelectedNoteEvent> events,
        TempoAnalysisResult tempo,
        PlacementProfile profile,
        float cs,
        float sliderVelocity,
        int seed)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(tempo);
        ArgumentNullException.ThrowIfNull(profile);

        DifficultyPreset difficulty = profile.BasePreset;
        var objects = new List<HitObject>(events.Count);
        if (events.Count == 0)
            return objects;

        float safeCs = float.IsFinite(cs) ? System.Math.Clamp(cs, 0f, 10f) : 4f;
        float safeSv = float.IsFinite(sliderVelocity) && sliderVelocity > 0.05f ? sliderVelocity : 1.0f;
        float radius = DifficultyMetrics.CircleRadiusOsuPx(safeCs);

        float edgePad = System.Math.Clamp(profile.MinEdgeMargin, 36f, 56f);
        float minX = System.Math.Max(edgePad, radius + 8f);
        float maxX = System.Math.Min(PlayfieldTransform.PlayfieldWidth - edgePad, PlayfieldTransform.PlayfieldWidth - radius - 8f);
        float minY = System.Math.Max(edgePad, radius + 8f);
        float maxY = System.Math.Min(PlayfieldTransform.PlayfieldHeight - edgePad, PlayfieldTransform.PlayfieldHeight - radius - 8f);
        if (minX > maxX)
        {
            minX = maxX = PlayfieldCenter.X;
        }
        if (minY > maxY)
        {
            minY = maxY = PlayfieldCenter.Y;
        }

        double maxSpeedCap = profile.MaxSpeedCap;
        float spacingScale = profile.SpacingScale;
        float angleSharpness = System.Math.Clamp(profile.JumpAngleSharpness, 0f, 1f);
        float streamSpacingFactor = System.Math.Clamp(profile.StreamSpacingFactor, 0.70f, 4.20f);

        List<TimingPoint> timingPoints = TimingPointUtility.Normalize(tempo.TimingPoints);
        var rng = new Random(seed);

        // Seed-driven geometric archetype so every "Novo Layout" produces a genuinely distinct playfield flow!
        int layoutStyle = rng.Next(5); // 0=SweepingArcs, 1=SharpZigZag, 2=TriangularJumps, 3=PerimeterOrbit, 4=AsymmetricClusters
        bool mirrorX = rng.Next(2) == 1;
        bool mirrorY = rng.Next(2) == 1;
        int turnPhase = rng.Next(3);
        float seedSpacingJitter = 0.88f + (float)rng.NextDouble() * 0.24f; // [0.88, 1.12]

        // Start across varied playfield quadrants rather than always hovering near dead center
        double initAngle = rng.NextDouble() * System.Math.PI * 2.0;
        float initRadiusX = (maxX - minX) * (0.14f + (float)rng.NextDouble() * 0.30f);
        float initRadiusY = (maxY - minY) * (0.14f + (float)rng.NextDouble() * 0.30f);
        Vector2 cursorPos = ClampToSafe(
            PlayfieldCenter + new Vector2(initRadiusX * MathF.Cos((float)initAngle), initRadiusY * MathF.Sin((float)initAngle)),
            minX, maxX, minY, maxY);

        double heading = initAngle + System.Math.PI * (0.45 + rng.NextDouble() * 0.85);
        double angularVel = (rng.NextDouble() >= 0.5 ? 1.0 : -1.0) * (0.24 + rng.NextDouble() * 0.36);

        bool hasPrevNonSpinner = false;
        Vector2 prevNonSpinnerEndPos = cursorPos;
        double prevNonSpinnerEndTimeMs = 0.0;
        bool prevWasSpinner = false;
        double prevStartTimeMs = 0.0;

        int comboColorIdx = 0;
        int comboNumber = 0;
        int objectsInCombo = 0;
        int comboCap = System.Math.Max(3, profile.ComboCap);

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
                bool isStream = (ev.IsStreamStep && events[i - 1].IsStreamStep && dt <= 175.0)
                    || (dt <= 135.0 && angleSharpness < 0.72f);

                float targetDist;
                if (isStream)
                {
                    float frac = 0.5f * evEnergy + 0.5f * (float)rng.NextDouble();
                    targetDist = radius * (0.75f + 0.42f * frac) * streamSpacingFactor;
                    heading += angularVel * (0.65 + 0.35 * angleSharpness) + (rng.NextDouble() - 0.5) * 0.18;
                }
                else if (dt <= 350.0)
                {
                    float frac = 0.55f * evEnergy + 0.45f * (float)rng.NextDouble();
                    targetDist = radius * (1.8f + 1.5f * frac) * spacingScale * seedSpacingJitter;
                    if (layoutStyle == 1 || (angleSharpness >= 0.55f && evEnergy >= 0.32f))
                    {
                        // Crisp zig-zag / alternating acute jumps
                        double sharpTurn = (1.35 + 1.35 * System.Math.Max(angleSharpness, 0.45f)) + (rng.NextDouble() - 0.5) * 0.55;
                        double turnDir = ((i + turnPhase) % 2 == 0) ? 1.0 : -1.0;
                        heading += turnDir * sharpTurn;
                    }
                    else if (layoutStyle == 2)
                    {
                        // Triangular / star jump geometry (~120° steps)
                        double triTurn = ((i + turnPhase) % 3 == 0 ? 2.15 : 1.75) + (rng.NextDouble() - 0.5) * 0.45;
                        heading += (angularVel >= 0 ? 1.0 : -1.0) * triTurn;
                    }
                    else if (layoutStyle == 3)
                    {
                        // Perimeter orbit flow with smooth sweeping turns
                        heading += angularVel * 1.45 + (rng.NextDouble() - 0.5) * 0.40;
                    }
                    else if (layoutStyle == 4)
                    {
                        // Asymmetric clusters: tight pairs followed by sudden directional leaps
                        bool isClusterBreak = ((i + turnPhase) % 3) == 0;
                        targetDist *= isClusterBreak ? 1.28f : 0.72f;
                        heading += isClusterBreak ? ((rng.NextDouble() - 0.5) * 3.8) : (angularVel * 0.65);
                    }
                    else
                    {
                        heading += angularVel + (rng.NextDouble() - 0.5) * (0.55 + 0.55 * angleSharpness);
                    }
                }
                else
                {
                    if (evEnergy >= 0.45f)
                    {
                        float hiFrac = System.Math.Clamp((evEnergy - 0.45f) / 0.55f * 0.60f + (float)rng.NextDouble() * 0.40f, 0f, 1f);
                        targetDist = radius * (3.4f + 1.9f * hiFrac) * spacingScale * seedSpacingJitter;
                        double turnMag = difficulty == DifficultyPreset.Easy
                            ? 0.55 + rng.NextDouble() * 0.90
                            : (1.15 + 1.25 * angleSharpness) + rng.NextDouble() * 1.10;
                        double turnDir = (layoutStyle is 1 or 2 || angleSharpness >= 0.60f)
                            ? (((i + turnPhase) % 2 == 0) ? 1.0 : -1.0)
                            : (angularVel >= 0 ? 1.0 : -1.0);
                        heading += turnDir * turnMag;
                    }
                    else
                    {
                        float loFrac = System.Math.Clamp(evEnergy / 0.45f * 0.60f + (float)rng.NextDouble() * 0.40f, 0f, 1f);
                        targetDist = radius * (2.0f + 1.5f * loFrac) * spacingScale * seedSpacingJitter;
                        heading += angularVel * (layoutStyle == 3 ? 1.6 : 1.2) + (rng.NextDouble() - 0.5) * (0.95 + 0.65 * angleSharpness);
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
                        double pitchBias = System.Math.Clamp(MathF.Abs(deltaCentroid) / 1200.0, 0.0, 0.35 * (1.0 - 0.5 * angleSharpness));
                        heading += angleDiff * pitchBias;
                    }
                }

                targetDist = System.Math.Min(targetDist, maxAllowedDist);
                if (angleSharpness >= 0.72f && targetDist >= 185f && (!isStream || streamSpacingFactor >= 2.2f))
                {
                    placedPos = StepCrossPlayfieldJump(
                        prevNonSpinnerEndPos,
                        heading,
                        targetDist,
                        minX, maxX, minY, maxY,
                        rng,
                        ref heading);
                }
                else
                {
                    placedPos = StepInsideSafeBounds(
                        prevNonSpinnerEndPos,
                        heading,
                        targetDist,
                        minX, maxX, minY, maxY,
                        ref heading,
                        preferWideReach: angleSharpness >= 0.55f && targetDist >= 145f);
                }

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
                    profile.TickRate,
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

        // Apply seed-driven global symmetry mirroring (preserves all safe bounds, distances & velocity caps!)
        if (mirrorX || mirrorY)
        {
            for (int i = 0; i < objects.Count; i++)
            {
                HitObject obj = objects[i];
                if (obj is Spinner)
                    continue;

                obj.Position = MirrorPoint(obj.Position, mirrorX, mirrorY);
                if (obj is Slider sl)
                {
                    for (int c = 0; c < sl.ControlPoints.Count; c++)
                        sl.ControlPoints[c] = MirrorPoint(sl.ControlPoints[c], mirrorX, mirrorY);
                }
            }
        }

        return objects;
    }

    private static Vector2 MirrorPoint(Vector2 p, bool mirrorX, bool mirrorY) => new(
        mirrorX ? (PlayfieldTransform.PlayfieldWidth - p.X) : p.X,
        mirrorY ? (PlayfieldTransform.PlayfieldHeight - p.Y) : p.Y);

    private static Slider BuildSafeSlider(
        SelectedNoteEvent ev,
        Vector2 startPos,
        double heading,
        DifficultyPreset difficulty,
        float sliderVelocity,
        double tickRate,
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
        ref double heading,
        bool preferWideReach = false)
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

        // For high-star cross-screen jumps, if full distance didn't fit on exact circle, pick the in-bounds ray with maximum reach!
        if (preferWideReach)
        {
            Vector2 bestPt = ClampToSafe(origin, minX, maxX, minY, maxY);
            float bestScore = -1f;
            double bestAngle = centerAngle;
            for (int k = 0; k < 24; k++)
            {
                double a = preferredAngle + k * (System.Math.PI * 2.0 / 24.0);
                Vector2 cand = ClampToSafe(origin + new Vector2(distance * MathF.Cos((float)a), distance * MathF.Sin((float)a)), minX, maxX, minY, maxY);
                float d = Vector2.Distance(origin, cand);
                float angleAlignment = (float)(1.0 - System.Math.Abs(WrapPi(a - preferredAngle)) / System.Math.PI);
                float score = d + angleAlignment * 24f;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPt = cand;
                    bestAngle = System.Math.Atan2(cand.Y - origin.Y, cand.X - origin.X);
                }
            }
            heading = bestAngle;
            return bestPt;
        }

        heading = centerAngle;
        return ClampToSafe(
            origin + new Vector2(distance * MathF.Cos((float)centerAngle), distance * MathF.Sin((float)centerAngle)),
            minX, maxX, minY, maxY);
    }

    /// <summary>
    /// Synthesizes authentic high-star (7★–9★) osu! cross-screen jump patterns (wide diagonals, sharp stars,
    /// opposite-quadrant snaps) strictly within safe playfield margins without getting stuck in corners.
    /// </summary>
    private static Vector2 StepCrossPlayfieldJump(
        Vector2 origin,
        double preferredAngle,
        float desiredDist,
        float minX,
        float maxX,
        float minY,
        float maxY,
        Random rng,
        ref double heading)
    {
        float targetXSide = origin.X < PlayfieldCenter.X ? maxX : minX;
        float targetYSide = origin.Y < PlayfieldCenter.Y ? maxY : minY;

        float spanX = maxX - minX;
        float spanY = maxY - minY;

        // Evaluate 3 classic high-star jump destinations: opposite corner, opposite horizontal edge, opposite vertical edge.
        // For extreme 9★ full-screen jumps (desiredDist >= 330px), tighten corner jitter so full diagonal reach (~430-465px) is unlocked.
        float cornerJitterX = desiredDist >= 330f ? 0.08f : 0.22f;
        float cornerJitterY = desiredDist >= 330f ? 0.10f : 0.26f;
        Vector2 oppCorner = new(
            targetXSide + (origin.X < PlayfieldCenter.X ? -1f : 1f) * (float)rng.NextDouble() * spanX * cornerJitterX,
            targetYSide + (origin.Y < PlayfieldCenter.Y ? -1f : 1f) * (float)rng.NextDouble() * spanY * cornerJitterY);
        Vector2 oppHoriz = new(
            targetXSide + (origin.X < PlayfieldCenter.X ? -1f : 1f) * (float)rng.NextDouble() * spanX * 0.14f,
            minY + (float)rng.NextDouble() * spanY);
        Vector2 oppVert = new(
            minX + (float)rng.NextDouble() * spanX,
            targetYSide + (origin.Y < PlayfieldCenter.Y ? -1f : 1f) * (float)rng.NextDouble() * spanY * 0.14f);

        Vector2 bestAnchor = oppCorner;
        float bestErr = float.MaxValue;
        foreach (Vector2 cand in new[] { oppCorner, oppHoriz, oppVert })
        {
            Vector2 clamped = ClampToSafe(cand, minX, maxX, minY, maxY);
            float d = Vector2.Distance(origin, clamped);
            // Prefer anchors that can reach at least desiredDist (or as close as physically possible inside safe bounds)
            float err = d >= desiredDist ? (d - desiredDist) * 0.25f : (desiredDist - d);
            if (err < bestErr)
            {
                bestErr = err;
                bestAnchor = clamped;
            }
        }

        Vector2 delta = bestAnchor - origin;
        float fullDist = delta.Length();
        if (fullDist < 1e-3f)
            return StepInsideSafeBounds(origin, preferredAngle, desiredDist, minX, maxX, minY, maxY, ref heading, preferWideReach: true);

        float stepLen = System.Math.Min(desiredDist, fullDist);
        Vector2 result = ClampToSafe(origin + (delta / fullDist) * stepLen, minX, maxX, minY, maxY);
        Vector2 actual = result - origin;
        if (actual.LengthSquared() > 1e-3f)
            heading = System.Math.Atan2(actual.Y, actual.X);
        return result;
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
