using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Generator;
using OsuDaShopee.Core.Math;
using Xunit.Abstractions;

namespace OsuDaShopee.Core.Tests;

public class BeatmapGeneratorTests
{
    private const int SampleRate = 44100;
    private readonly ITestOutputHelper _output;

    public BeatmapGeneratorTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Pipeline_GeneratesThreeOrderedDifficulties_EasyNormalHard()
    {
        float[] samples = SynthesizeRich30SecondTrack140Bpm();
        var pipeline = new BeatmapGeneratorPipeline();
        var progressUpdates = new List<GenerationProgress>();

        BeatmapGenerationResult result = pipeline.GenerateFromMonoPcm(
            samples,
            SampleRate,
            seed: 42,
            onProgress: p => progressUpdates.Add(p));

        Assert.NotNull(result);
        Assert.NotNull(result.Features);
        Assert.NotNull(result.Tempo);
        Assert.NotEmpty(progressUpdates);
        Assert.True(progressUpdates[^1].Progress01 >= 0.99f);

        Assert.Equal(3, result.Beatmaps.Count);
        Beatmap easy = result.Beatmaps[DifficultyPreset.Easy];
        Beatmap normal = result.Beatmaps[DifficultyPreset.Normal];
        Beatmap hard = result.Beatmaps[DifficultyPreset.Hard];

        Assert.Equal(5.0f, easy.Ar);
        Assert.Equal(3.0f, easy.Cs);
        Assert.Equal(4.0f, easy.Od);
        Assert.Equal(3.0f, easy.Hp);
        Assert.Equal(1.0f, easy.SliderVelocity);

        Assert.Equal(7.5f, normal.Ar);
        Assert.Equal(4.0f, normal.Cs);
        Assert.Equal(6.5f, normal.Od);
        Assert.Equal(5.0f, normal.Hp);
        Assert.Equal(1.4f, normal.SliderVelocity);

        Assert.Equal(9.0f, hard.Ar);
        Assert.Equal(4.5f, hard.Cs);
        Assert.Equal(8.0f, hard.Od);
        Assert.Equal(6.5f, hard.Hp);
        Assert.Equal(1.8f, hard.SliderVelocity);

        Assert.True(easy.Objects.Count >= 10, $"Expected Easy count >= 10, got {easy.Objects.Count}");
        Assert.True(easy.Objects.Count < normal.Objects.Count,
            $"Expected Easy ({easy.Objects.Count}) < Normal ({normal.Objects.Count})");
        Assert.True(normal.Objects.Count < hard.Objects.Count,
            $"Expected Normal ({normal.Objects.Count}) < Hard ({hard.Objects.Count})");

        Assert.True(double.IsFinite(easy.StarRating) && easy.StarRating > 0.0);
        Assert.True(double.IsFinite(normal.StarRating) && normal.StarRating > 0.0);
        Assert.True(double.IsFinite(hard.StarRating) && hard.StarRating > 0.0);
        Assert.True(easy.StarRating < normal.StarRating,
            $"Expected Easy SR ({easy.StarRating:F2}) < Normal SR ({normal.StarRating:F2})");
        Assert.True(normal.StarRating < hard.StarRating,
            $"Expected Normal SR ({normal.StarRating:F2}) < Hard SR ({hard.StarRating:F2})");

        Assert.Contains(normal.Objects, o => o is Slider);
        Assert.Contains(hard.Objects, o => o is Slider);
        Assert.Contains(normal.Objects, o => o is Spinner);
        Assert.Contains(hard.Objects, o => o is Spinner);

        bool hardHasQuarterBeatInterval = false;
        for (int i = 1; i < hard.Objects.Count; i++)
        {
            double dt = hard.Objects[i].StartTimeMs - hard.Objects[i - 1].StartTimeMs;
            if (dt > 50.0 && dt < 170.0)
            {
                hardHasQuarterBeatInterval = true;
                break;
            }
        }
        Assert.True(hardHasQuarterBeatInterval, "Expected Hard beatmap to contain at least one 1/4-beat interval (< 170 ms).");

        foreach (Beatmap map in new[] { easy, normal, hard })
        {
            Assert.InRange(map.HpDrainMultiplier, 0.05f, 1.0f);
            double minHp = SimulateIdealSsRun(map);
            Assert.True(minHp >= 24.5,
                $"Expected ideal 100% SS run on {map.Difficulty} to stay >= 24.5 HP, got {minHp:F2}");

            int circles = map.Objects.Count(o => o is HitCircle);
            int sliders = map.Objects.Count(o => o is Slider);
            int spinners = map.Objects.Count(o => o is Spinner);
            _output.WriteLine(
                $"{map.Difficulty}: total={map.Objects.Count} (C={circles}, S={sliders}, Sp={spinners}), SR={map.StarRating:F2}, HPmult={map.HpDrainMultiplier:F3}, minHp={minHp:F2}");
        }

        _output.WriteLine($"Detected Tempo: PrimaryBpm={result.Tempo.PrimaryBpm:F2}, TimingPoints={result.Tempo.TimingPoints.Count}");
    }

    [Fact]
    public void FlowPlacer_AllObjectsAndSliderCurves_StayInsideSafeMarginsAndSpeedCaps()
    {
        float[] samples = SynthesizeRich30SecondTrack140Bpm();
        var pipeline = new BeatmapGeneratorPipeline();
        BeatmapGenerationResult result = pipeline.GenerateFromMonoPcm(samples, SampleRate, seed: 1337);

        AssertBoundsAndSpeedCaps(result.Beatmaps[DifficultyPreset.Easy], maxSpeedOsuPxPerMs: 0.60);
        AssertBoundsAndSpeedCaps(result.Beatmaps[DifficultyPreset.Normal], maxSpeedOsuPxPerMs: 0.85);
        AssertBoundsAndSpeedCaps(result.Beatmaps[DifficultyPreset.Hard], maxSpeedOsuPxPerMs: 1.15);
    }

    [Fact]
    public void Pipeline_DeterministicSeedAndRegenerate_ProducesConsistentOrVariedLayouts()
    {
        float[] samples = SynthesizeRich30SecondTrack140Bpm();
        var pipeline = new BeatmapGeneratorPipeline();

        BeatmapGenerationResult run1 = pipeline.GenerateFromMonoPcm(samples, SampleRate, seed: 42);
        BeatmapGenerationResult run2 = pipeline.GenerateFromMonoPcm(samples, SampleRate, seed: 42);
        Dictionary<DifficultyPreset, Beatmap> regen = pipeline.RegenerateWithSeed(run1.Features, run1.Tempo, newSeed: 999);

        foreach (DifficultyPreset diff in new[] { DifficultyPreset.Easy, DifficultyPreset.Normal, DifficultyPreset.Hard })
        {
            Beatmap a = run1.Beatmaps[diff];
            Beatmap b = run2.Beatmaps[diff];
            Beatmap c = regen[diff];

            Assert.Equal(a.Objects.Count, b.Objects.Count);
            Assert.Equal(a.Objects.Count, c.Objects.Count);

            int diffCoordCount = 0;
            for (int i = 0; i < a.Objects.Count; i++)
            {
                Assert.Equal(a.Objects[i].GetType(), b.Objects[i].GetType());
                Assert.Equal(a.Objects[i].StartTimeMs, b.Objects[i].StartTimeMs, precision: 6);
                Assert.Equal(a.Objects[i].EndTimeMs, b.Objects[i].EndTimeMs, precision: 6);
                Assert.Equal(a.Objects[i].Position, b.Objects[i].Position);

                Assert.Equal(a.Objects[i].GetType(), c.Objects[i].GetType());
                Assert.Equal(a.Objects[i].StartTimeMs, c.Objects[i].StartTimeMs, precision: 6);
                Assert.Equal(a.Objects[i].EndTimeMs, c.Objects[i].EndTimeMs, precision: 6);

                if (a.Objects[i] is Slider sA && b.Objects[i] is Slider sB)
                {
                    Assert.Equal(sA.ControlPoints, sB.ControlPoints);
                }

                if (a.Objects[i] is not Spinner && Vector2.Distance(a.Objects[i].Position, c.Objects[i].Position) > 1f)
                {
                    diffCoordCount++;
                }
            }

            Assert.True(diffCoordCount > 0, $"Expected seed 999 to vary coordinates on {diff}.");
        }
    }

    [Fact]
    public void Pipeline_SilentTrack_ReturnsValidEmptyOrMinimalMapsWithoutThrowing()
    {
        float[] silence = new float[SampleRate * 8];
        var pipeline = new BeatmapGeneratorPipeline();

        BeatmapGenerationResult result = pipeline.GenerateFromMonoPcm(silence, SampleRate, seed: 42);

        Assert.Equal(3, result.Beatmaps.Count);
        foreach (DifficultyPreset diff in new[] { DifficultyPreset.Easy, DifficultyPreset.Normal, DifficultyPreset.Hard })
        {
            Beatmap map = result.Beatmaps[diff];
            Assert.NotEmpty(map.TimingPoints);
            Assert.True(double.IsFinite(map.StarRating) && map.StarRating >= 0.0);
            Assert.InRange(map.HpDrainMultiplier, 0.05f, 1.0f);
            Assert.True(map.Objects.Count <= 2, $"Expected empty or minimal map on silence, got {map.Objects.Count}");
        }

        var srCalc = new StarRatingCalculator();
        var emptyMap = new Beatmap();
        Assert.Equal(0.0, srCalc.ComputeStarRating(emptyMap));

        var singleObjMap = new Beatmap { Objects = [new HitCircle { StartTimeMs = 1000, Position = new Vector2(256f, 192f) }] };
        Assert.Equal(0.0, srCalc.ComputeStarRating(singleObjMap));

        var hugeGapMap = new Beatmap
        {
            Objects =
            [
                new HitCircle { StartTimeMs = 0, Position = new Vector2(100f, 100f) },
                new HitCircle { StartTimeMs = 1e9, Position = new Vector2(400f, 300f) }
            ]
        };
        double hugeGapSr = srCalc.ComputeStarRating(hugeGapMap);
        Assert.True(double.IsFinite(hugeGapSr) && hugeGapSr >= 0.0);
    }

    [Fact]
    public void OnsetSelector_MultiTimingPointAndHardBurstCap_SnapsLocallyAndCapsBurstsAtSeven()
    {
        // TimingPoint 0: 0 ms @ 120 BPM (500 ms/beat)
        // TimingPoint 1: 10000 ms @ 150 BPM (400 ms/beat)
        const double frameDurationMs = 10.0;
        const double durationMs = 20000.0;
        int frameCount = (int)(durationMs / frameDurationMs);

        var kick = new float[frameCount];
        var high = new float[frameCount];
        var perc = new float[frameCount];
        var macro = new float[frameCount];
        var sustain = new float[frameCount];
        var centroid = new float[frameCount];
        Array.Fill(macro, 0.7f);
        Array.Fill(centroid, 800f);

        // Section 1 peaks: near 120 BPM beats (500ms) slightly shifted +18ms (within +/-28ms snap),
        // plus one strong off-grid transient at 5280 ms (+80 ms from 5200, outside +/-28ms).
        for (double t = 500.0; t < 9500.0; t += 500.0)
        {
            int f = (int)System.Math.Round((t + 18.0) / frameDurationMs);
            kick[f] = 1.0f;
            perc[f] = 1.4f;
        }
        int offGridFrame = (int)System.Math.Round(5280.0 / frameDurationMs);
        kick[offGridFrame] = 1.2f;
        perc[offGridFrame] = 1.6f;

        // Section 2 peaks: 150 BPM (400ms), plus a long 12-note 1/4-beat burst (100ms apart) at [12000..13100 ms]
        for (double t = 10000.0; t < 19000.0; t += 400.0)
        {
            int f = (int)System.Math.Round((t - 18.0) / frameDurationMs);
            kick[f] = 1.0f;
            perc[f] = 1.4f;
        }
        for (int b = 0; b < 12; b++)
        {
            double burstTime = 12000.0 + b * 100.0;
            int f = (int)System.Math.Round((burstTime + 12.0) / frameDurationMs);
            high[f] = 1.1f;
            perc[f] = System.Math.Max(perc[f], 1.1f);
        }

        var features = new SpectralFeatures
        {
            SampleRate = SampleRate,
            HopSize = 441,
            FrameDurationMs = frameDurationMs,
            FrameCount = frameCount,
            DurationMs = durationMs,
            KickFlux = kick,
            SnareFlux = new float[frameCount],
            HighFlux = high,
            MelodyFlux = new float[frameCount],
            CombinedPercussiveNovelty = perc,
            HarmonicCentroidHz = centroid,
            HarmonicSustain = sustain,
            MacroEnergy2s = macro,
            MacroEnergy8s = macro,
            ChorusPreviewTimeMs = 5000.0
        };

        var tempo = new TempoAnalysisResult
        {
            TimingPoints = [new TimingPoint(0.0, 500.0), new TimingPoint(10000.0, 400.0)],
            PrimaryBpm = 120.0,
            MinBpm = 120.0,
            MaxBpm = 150.0
        };

        var selector = new OnsetSelector();
        List<SelectedNoteEvent> hardEvents = selector.Select(features, tempo, DifficultyPreset.Hard);

        // Verify Section 1 peak snapped to 1500ms (from 1518ms) and off-grid 5280ms preserved
        Assert.Contains(hardEvents, e => System.Math.Abs(e.TimeMs - 1500.0) < 1e-3);
        Assert.Contains(hardEvents, e => System.Math.Abs(e.TimeMs - 5280.0) < 20.0 && System.Math.Abs(e.TimeMs - 5250.0) > 5.0);

        // Verify Section 2 peak snapped to 150 BPM grid (e.g. 10800.0 ms, NOT 120 BPM 10750/11000)
        Assert.Contains(hardEvents, e => System.Math.Abs(e.TimeMs - 10800.0) < 1e-3);

        // Verify Hard 1/4-beat burst is marked IsStreamStep=true and NEVER exceeds 7 consecutive stream steps
        Assert.Contains(hardEvents, e => e.IsStreamStep);
        int maxRun = 0;
        int curRun = 0;
        foreach (SelectedNoteEvent ev in hardEvents)
        {
            if (ev.IsStreamStep)
            {
                curRun++;
                if (curRun > maxRun)
                    maxRun = curRun;
            }
            else
            {
                curRun = 0;
            }
        }
        Assert.InRange(maxRun, 3, 7);
    }

    [Fact]
    public void Pipeline_EmptyAndHostileAudio_DoesNotThrowOrProduceNaN()
    {
        float[] hostile = new float[SampleRate * 3];
        hostile[5] = float.NaN;
        hostile[50] = float.PositiveInfinity;
        hostile[500] = float.NegativeInfinity;

        var pipeline = new BeatmapGeneratorPipeline();

        foreach (float[] clip in new[] { Array.Empty<float>(), hostile })
        {
            BeatmapGenerationResult result = pipeline.GenerateFromMonoPcm(clip, SampleRate, seed: 7);
            Assert.Equal(3, result.Beatmaps.Count);

            foreach (Beatmap map in result.Beatmaps.Values)
            {
                Assert.NotEmpty(map.TimingPoints);
                Assert.True(double.IsFinite(map.StarRating) && map.StarRating >= 0.0);
                Assert.InRange(map.HpDrainMultiplier, 0.05f, 1.0f);
                AssertBoundsAndSpeedCaps(map, maxSpeedOsuPxPerMs: 1.15);
            }
        }
    }

    [Fact]
    public void GeneratedBeatmaps_ComboPhrasingAndSliderProperties_AreWellFormed()
    {
        float[] samples = SynthesizeRich30SecondTrack140Bpm();
        var pipeline = new BeatmapGeneratorPipeline();
        BeatmapGenerationResult result = pipeline.GenerateFromMonoPcm(samples, SampleRate, seed: 42);

        foreach (Beatmap map in result.Beatmaps.Values)
        {
            double prevEnd = 0.0;
            for (int i = 0; i < map.Objects.Count; i++)
            {
                HitObject obj = map.Objects[i];
                Assert.InRange(obj.ComboColorIndex, 0, 3);
                Assert.True(obj.ComboNumber >= 1);
                if (obj.NewCombo)
                    Assert.Equal(1, obj.ComboNumber);

                if (i > 0)
                {
                    Assert.True(obj.StartTimeMs > prevEnd,
                        $"{map.Difficulty} overlapping objects at {obj.StartTimeMs:F1}ms <= prevEnd {prevEnd:F1}ms");
                }

                if (obj is Slider slider)
                {
                    Assert.Equal(slider.Repeats + 1, slider.EdgeHitSounds.Count);
                    Assert.True(slider.PixelLength > 0.0 && double.IsFinite(slider.PixelLength));
                    if (map.Difficulty == DifficultyPreset.Easy)
                    {
                        Assert.Equal(1, slider.Repeats);
                        Assert.True(slider.CurveType is SliderCurveType.Linear or SliderCurveType.Bezier);
                    }

                    double prevTick = double.NegativeInfinity;
                    foreach (double tick in slider.TickTimesMs)
                    {
                        Assert.True(tick > slider.StartTimeMs + 25.0 && tick < slider.EndTimeMs - 36.0);
                        Assert.True(tick > prevTick);
                        prevTick = tick;
                    }
                }

                prevEnd = System.Math.Max(obj.StartTimeMs, obj.EndTimeMs);
            }
        }
    }

    [Fact]
    public void OnsetSelector_IsolatedQuarterSyncopation_DoesNotLeakIsStreamStep_WhileTrueBurstsMarkStream()
    {
        const double frameDurationMs = 10.0;
        const double durationMs = 10000.0;
        int frameCount = (int)(durationMs / frameDurationMs);

        var kick = new float[frameCount];
        var high = new float[frameCount];
        var perc = new float[frameCount];
        var macro = new float[frameCount];
        var sustain = new float[frameCount];
        var centroid = new float[frameCount];
        Array.Fill(macro, 0.7f);
        Array.Fill(centroid, 800f);

        // 120 BPM (500 ms/beat)
        // Standalone beats at 1000, 1500, 2000; isolated 1/4-beat syncopation at 2375 ms (runLen = 1)
        // Two-note 1/4-beat pair at 4000, 4125 ms (runLen = 2 < 3)
        // True 10-note 1/4-beat burst at [6000..7125 ms]
        double[] kickTimes = [1000, 1500, 2000, 3000, 3500, 4000, 5000, 5500, 8000, 8500, 9000];
        foreach (double t in kickTimes)
        {
            int f = (int)System.Math.Round(t / frameDurationMs);
            kick[f] = 1.0f;
            perc[f] = 1.4f;
        }

        double[] isolatedQuarterTimes = [2375, 4125];
        foreach (double t in isolatedQuarterTimes)
        {
            int f = (int)System.Math.Round(t / frameDurationMs);
            high[f] = 1.1f;
            perc[f] = 1.2f;
        }

        for (int b = 0; b < 10; b++)
        {
            double t = 6000.0 + b * 125.0;
            int f = (int)System.Math.Round(t / frameDurationMs);
            high[f] = 1.1f;
            perc[f] = 1.2f;
        }

        var features = new SpectralFeatures
        {
            SampleRate = SampleRate,
            HopSize = 441,
            FrameDurationMs = frameDurationMs,
            FrameCount = frameCount,
            DurationMs = durationMs,
            KickFlux = kick,
            SnareFlux = new float[frameCount],
            HighFlux = high,
            MelodyFlux = new float[frameCount],
            CombinedPercussiveNovelty = perc,
            HarmonicCentroidHz = centroid,
            HarmonicSustain = sustain,
            MacroEnergy2s = macro,
            MacroEnergy8s = macro,
            ChorusPreviewTimeMs = 5000.0
        };

        var tempo = new TempoAnalysisResult
        {
            TimingPoints = [new TimingPoint(0.0, 500.0)],
            PrimaryBpm = 120.0,
            MinBpm = 120.0,
            MaxBpm = 120.0
        };

        var selector = new OnsetSelector();
        List<SelectedNoteEvent> events = selector.Select(features, tempo, DifficultyPreset.Hard);

        SelectedNoteEvent isolated = Assert.Single(events, e => System.Math.Abs(e.TimeMs - 2375.0) < 1e-3);
        Assert.False(isolated.IsStreamStep, "Standalone 1/4-beat syncopation must have IsStreamStep == false.");

        SelectedNoteEvent pairLead = Assert.Single(events, e => System.Math.Abs(e.TimeMs - 4000.0) < 1e-3);
        SelectedNoteEvent pairFollow = Assert.Single(events, e => System.Math.Abs(e.TimeMs - 4125.0) < 1e-3);
        Assert.False(pairLead.IsStreamStep, "2-note 1/4 pair (< 3 notes) must have IsStreamStep == false.");
        Assert.False(pairFollow.IsStreamStep, "2-note 1/4 pair (< 3 notes) must have IsStreamStep == false.");

        var burstEvents = events.Where(e => e.TimeMs >= 6000.0 && e.TimeMs <= 7200.0).ToList();
        Assert.Contains(burstEvents, e => e.IsStreamStep);

        int maxRun = 0;
        int curRun = 0;
        foreach (SelectedNoteEvent ev in burstEvents)
        {
            if (ev.IsStreamStep)
            {
                curRun++;
                if (curRun > maxRun)
                    maxRun = curRun;
            }
            else
            {
                curRun = 0;
            }
        }
        Assert.InRange(maxRun, 3, 7);
    }

    [Fact]
    public void OnsetSelector_Fast195BpmHalfBeatPhrase_NotMisclassifiedAsStreamOrTruncated()
    {
        // 195 BPM -> beat = 307.692 ms, 1/2 beat = 153.846 ms (< 165 ms!)
        const double bpm = 195.0;
        double beatMs = 60000.0 / bpm;
        double halfBeatMs = beatMs * 0.5;
        const double frameDurationMs = 8.0;
        const double durationMs = 8000.0;
        int frameCount = (int)(durationMs / frameDurationMs);

        var kick = new float[frameCount];
        var snare = new float[frameCount];
        var perc = new float[frameCount];
        var macro = new float[frameCount];
        var sustain = new float[frameCount];
        var centroid = new float[frameCount];
        Array.Fill(centroid, 800f);

        const int halfBeatCount = 20;
        const double startTimeMs = 1000.0;
        int phraseStartFrame = System.Math.Max(0, (int)System.Math.Round((startTimeMs - 200.0) / frameDurationMs));
        int phraseEndFrame = System.Math.Min(frameCount - 1, (int)System.Math.Round((startTimeMs + halfBeatCount * halfBeatMs + 200.0) / frameDurationMs));
        for (int f = phraseStartFrame; f <= phraseEndFrame; f++)
            macro[f] = 0.75f;
        for (int i = 0; i < halfBeatCount; i++)
        {
            double t = startTimeMs + i * halfBeatMs;
            int f = (int)System.Math.Round(t / frameDurationMs);
            if ((i & 1) == 0)
            {
                kick[f] = 1.0f;
                perc[f] = 1.4f;
            }
            else
            {
                snare[f] = 1.0f;
                perc[f] = 1.1f;
            }
        }

        var features = new SpectralFeatures
        {
            SampleRate = SampleRate,
            HopSize = 352,
            FrameDurationMs = frameDurationMs,
            FrameCount = frameCount,
            DurationMs = durationMs,
            KickFlux = kick,
            SnareFlux = snare,
            HighFlux = new float[frameCount],
            MelodyFlux = new float[frameCount],
            CombinedPercussiveNovelty = perc,
            HarmonicCentroidHz = centroid,
            HarmonicSustain = sustain,
            MacroEnergy2s = macro,
            MacroEnergy8s = macro,
            ChorusPreviewTimeMs = 3000.0
        };

        var tempo = new TempoAnalysisResult
        {
            TimingPoints = [new TimingPoint(startTimeMs, beatMs)],
            PrimaryBpm = bpm,
            MinBpm = bpm,
            MaxBpm = bpm
        };

        var selector = new OnsetSelector();
        List<SelectedNoteEvent> events = selector.Select(features, tempo, DifficultyPreset.Hard);

        Assert.Equal(halfBeatCount, events.Count);
        Assert.All(events, ev => Assert.False(ev.IsStreamStep, $"195 BPM 1/2-beat note at {ev.TimeMs:F1}ms was misclassified as IsStreamStep."));

        for (int i = 1; i < events.Count; i++)
        {
            double dt = events[i].TimeMs - events[i - 1].TimeMs;
            Assert.InRange(dt, halfBeatMs - 2.0, halfBeatMs + 2.0);
        }
    }

    private static void AssertBoundsAndSpeedCaps(Beatmap map, double maxSpeedOsuPxPerMs)
    {
        float radius = DifficultyMetrics.CircleRadiusOsuPx(map.Cs);

        Vector2? prevEndPos = null;
        double prevEndTimeMs = 0.0;

        foreach (HitObject obj in map.Objects)
        {
            if (obj is HitCircle circle)
            {
                AssertSafePlayfieldPoint(circle.Position, radius, map.Difficulty, "HitCircle");

                if (prevEndPos.HasValue)
                {
                    double dt = System.Math.Max(1.0, circle.StartTimeMs - prevEndTimeMs);
                    double speed = Vector2.Distance(prevEndPos.Value, circle.Position) / dt;
                    Assert.True(speed <= maxSpeedOsuPxPerMs,
                        $"{map.Difficulty} speed {speed:F3} px/ms > cap {maxSpeedOsuPxPerMs:F3} at {circle.StartTimeMs:F1}ms (dt={dt:F1}ms)");
                }

                prevEndPos = circle.Position;
                prevEndTimeMs = circle.StartTimeMs;
            }
            else if (obj is Slider slider)
            {
                AssertSafePlayfieldPoint(slider.Position, radius, map.Difficulty, "SliderStart");
                SliderCurve curve = SliderCurve.Build(slider.CurveType, slider.ControlPoints, slider.PixelLength);
                Assert.NotEmpty(curve.SampledPoints);

                foreach (Vector2 pt in curve.SampledPoints)
                {
                    AssertSafePlayfieldPoint(pt, radius, map.Difficulty, "SliderCurvePoint");
                }

                if (prevEndPos.HasValue)
                {
                    double dt = System.Math.Max(1.0, slider.StartTimeMs - prevEndTimeMs);
                    double speed = Vector2.Distance(prevEndPos.Value, slider.Position) / dt;
                    Assert.True(speed <= maxSpeedOsuPxPerMs,
                        $"{map.Difficulty} speed {speed:F3} px/ms > cap {maxSpeedOsuPxPerMs:F3} into slider at {slider.StartTimeMs:F1}ms (dt={dt:F1}ms)");
                }

                prevEndPos = curve.PositionAtSpanProgress(1.0, slider.Repeats);
                prevEndTimeMs = slider.EndTimeMs;
            }
            else if (obj is Spinner)
            {
                prevEndPos = null;
            }
        }
    }

    private static void AssertSafePlayfieldPoint(Vector2 pt, float radius, DifficultyPreset diff, string kind)
    {
        Assert.True(float.IsFinite(pt.X) && float.IsFinite(pt.Y), $"{diff} {kind} has non-finite position {pt}");
        Assert.InRange(pt.X, 32f, 480f);
        Assert.InRange(pt.Y, 32f, 352f);
        Assert.InRange(pt.X, radius, 512f - radius);
        Assert.InRange(pt.Y, radius, 384f - radius);
    }

    private static double SimulateIdealSsRun(Beatmap map)
    {
        var session = new GameplaySession(map, noFail: false);
        var events = new List<HitEvent>();
        double minHp = session.CurrentHp;

        if (map.Objects.Count == 0)
            return minHp;

        HitObject[] sorted = map.Objects.OrderBy(o => o.StartTimeMs).ToArray();
        var curves = new Dictionary<Slider, SliderCurve>();
        foreach (HitObject obj in sorted)
        {
            if (obj is Slider s)
            {
                curves[s] = SliderCurve.Build(s.CurveType, s.ControlPoints, s.PixelLength);
            }
        }

        double maxEndMs = sorted.Max(o => System.Math.Max(o.StartTimeMs, o.EndTimeMs)) + 50.0;
        var pressedIndices = new HashSet<int>();
        var center = new Vector2(256f, 192f);
        double spinAngle = 0.0;

        for (double t = 0.0; t <= maxEndMs; t += 10.0)
        {
            int press = 0;
            bool hold = false;
            Vector2 cursor = center;

            for (int i = 0; i < sorted.Length; i++)
            {
                HitObject obj = sorted[i];
                if (!pressedIndices.Contains(i) && obj is not Spinner && System.Math.Abs(t - obj.StartTimeMs) <= 5.0)
                {
                    cursor = obj.Position;
                    press = 1;
                    hold = true;
                    pressedIndices.Add(i);
                    break;
                }
            }

            if (press == 0)
            {
                foreach (HitObject obj in sorted)
                {
                    if (obj is Slider slider && t >= slider.StartTimeMs && t <= slider.EndTimeMs)
                    {
                        double dur = System.Math.Max(1.0, slider.EndTimeMs - slider.StartTimeMs);
                        double spanT = System.Math.Clamp((t - slider.StartTimeMs) / dur, 0.0, 1.0);
                        cursor = curves[slider].PositionAtSpanProgress(spanT, slider.Repeats);
                        hold = true;
                        break;
                    }
                    if (obj is Spinner spinner && t >= spinner.StartTimeMs && t <= spinner.EndTimeMs)
                    {
                        spinAngle += 0.45;
                        cursor = center + new Vector2(70f * MathF.Cos((float)spinAngle), 70f * MathF.Sin((float)spinAngle));
                        hold = true;
                        break;
                    }
                }
            }

            session.Update(t, new GameplayInputState(cursor, press, hold), events);
            if (session.CurrentHp < minHp)
                minHp = session.CurrentHp;
        }

        Assert.False(session.IsFailed, $"{map.Difficulty} failed during ideal SS run.");
        Assert.True(session.IsFinished, $"{map.Difficulty} did not finish during ideal SS run.");
        Assert.Equal(0, session.CountMiss);
        return minHp;
    }

    private static float[] SynthesizeRich30SecondTrack140Bpm()
    {
        const double durationSec = 30.0;
        const double bpm = 140.0;
        double beatMs = 60000.0 / bpm;
        int sampleCount = (int)(durationSec * SampleRate);
        float[] samples = new float[sampleCount];
        var rng = new Random(2026);

        // 1. Sustained harmonic chords on 2-beat intervals across [0.2s .. 22.8s]
        float[] chordRoots = [261.63f, 329.63f, 392.00f, 293.66f, 440.00f, 349.23f];
        int chordIdx = 0;
        for (double tMs = 200.0; tMs < 22600.0; tMs += beatMs * 2.0, chordIdx++)
        {
            double chordEndMs = System.Math.Min(22800.0, tMs + beatMs * 1.92);
            int s0 = (int)(tMs * SampleRate / 1000.0);
            int s1 = System.Math.Min(sampleCount, (int)(chordEndMs * SampleRate / 1000.0));
            float f0 = chordRoots[chordIdx % chordRoots.Length];
            float f1 = f0 * 1.5f;
            float f2 = f0 * 2.0f;

            for (int n = s0; n < s1; n++)
            {
                double localSec = (double)(n - s0) / SampleRate;
                double remSec = (double)(s1 - n) / SampleRate;
                float attack = MathF.Min(1f, (float)(localSec / 0.015));
                float release = MathF.Min(1f, (float)(remSec / 0.025));
                float env = attack * release;
                float tone = 0.55f * MathF.Sin(2f * MathF.PI * f0 * n / SampleRate)
                           + 0.30f * MathF.Sin(2f * MathF.PI * f1 * n / SampleRate)
                           + 0.15f * MathF.Sin(2f * MathF.PI * f2 * n / SampleRate);
                samples[n] += 0.28f * env * tone;
            }
        }

        // 2. Kicks on every beat, snares on 2 & 4, and 1/4-beat high-freq bursts in [8s..11.5s] and [16s..19.5s]
        int beatIdx = 0;
        for (double tMs = 200.0; tMs < 29600.0; tMs += beatMs, beatIdx++)
        {
            // Skip clicks inside the 3.8s spinner plateau [23000..26800 ms]
            if (tMs >= 22950.0 && tMs <= 26850.0)
                continue;

            int kickStart = (int)System.Math.Round(tMs * SampleRate / 1000.0);
            int kickLen = (int)(0.040 * SampleRate);
            for (int i = 0; i < kickLen && kickStart + i < sampleCount; i++)
            {
                float t = (float)i / SampleRate;
                float freq = 50f + 85f * MathF.Exp(-t / 0.008f);
                float env = MathF.Exp(-t / 0.012f);
                samples[kickStart + i] += 0.72f * env * MathF.Sin(2f * MathF.PI * freq * t);
            }

            if ((beatIdx % 2) == 1)
            {
                int snareLen = (int)(0.045 * SampleRate);
                for (int i = 0; i < snareLen && kickStart + i < sampleCount; i++)
                {
                    float t = (float)i / SampleRate;
                    float env = MathF.Exp(-t / 0.014f);
                    float body = MathF.Sin(2f * MathF.PI * 210f * t);
                    float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                    samples[kickStart + i] += 0.55f * env * (0.45f * body + 0.55f * noise);
                }
            }

            bool inBurstSection = (tMs >= 8000.0 && tMs <= 11500.0) || (tMs >= 16000.0 && tMs <= 19500.0);
            if (inBurstSection)
            {
                for (int sub = 1; sub <= 3; sub++)
                {
                    double hatMs = tMs + sub * 0.25 * beatMs;
                    int hatStart = (int)System.Math.Round(hatMs * SampleRate / 1000.0);
                    int hatLen = (int)(0.014 * SampleRate);
                    for (int i = 0; i < hatLen && hatStart + i < sampleCount; i++)
                    {
                        float t = (float)i / SampleRate;
                        float env = MathF.Exp(-t / 0.003f);
                        float hiTone = MathF.Sin(2f * MathF.PI * 6800f * t) + 0.5f * MathF.Sin(2f * MathF.PI * 8900f * t);
                        float hiNoise = (float)(rng.NextDouble() * 2.0 - 1.0);
                        samples[hatStart + i] += 0.42f * env * (0.6f * hiTone + 0.4f * hiNoise);
                    }
                }
            }
        }

        // 3. High-energy harmonic plateau without clicks [23000..26800 ms] for Spinner detection
        int pStart = (int)(23.0 * SampleRate);
        int pEnd = (int)(26.8 * SampleRate);
        for (int n = pStart; n < pEnd && n < sampleCount; n++)
        {
            double localSec = (double)(n - pStart) / SampleRate;
            double remSec = (double)(pEnd - n) / SampleRate;
            float env = MathF.Min(1f, (float)(localSec / 0.06)) * MathF.Min(1f, (float)(remSec / 0.06));
            float chord = 0.50f * MathF.Sin(2f * MathF.PI * 330.0f * n / SampleRate)
                        + 0.30f * MathF.Sin(2f * MathF.PI * 495.0f * n / SampleRate)
                        + 0.20f * MathF.Sin(2f * MathF.PI * 660.0f * n / SampleRate);
            samples[n] += 0.85f * env * chord;
        }

        return samples;
    }

    [Fact]
    public void Pipeline_GeneratesEightDifficultyStarLadder_Spanning2To9Stars_WithSafeBoundsAndPassableHp()
    {
        float[] samples = SynthesizeRich30SecondTrack140Bpm();
        var pipeline = new BeatmapGeneratorPipeline();

        BeatmapGenerationResult result = pipeline.GenerateFromMonoPcm(samples, SampleRate, seed: 42);

        Assert.Equal(8, result.AllBeatmaps.Count);
        string[] expectedNames = ["Easy", "Normal", "Hard", "Insane", "Expert", "Extra", "Master", "Godmode"];

        double prevSr = 0.0;
        for (int i = 0; i < result.AllBeatmaps.Count; i++)
        {
            Beatmap map = result.AllBeatmaps[i];
            Assert.Equal(expectedNames[i], map.DifficultyName);
            Assert.True(map.Objects.Count >= 10, $"{map.DifficultyName} should contain >= 10 objects, got {map.Objects.Count}");
            Assert.True(double.IsFinite(map.StarRating) && map.StarRating > prevSr,
                $"Expected strictly increasing SR on {map.DifficultyName}: got {map.StarRating:F2} <= prev {prevSr:F2}");

            // Every object & slider curve strictly inside safe playfield bounds, zero overlaps
            float radius = DifficultyMetrics.CircleRadiusOsuPx(map.Cs);
            double prevEnd = -1.0;
            foreach (HitObject obj in map.Objects)
            {
                if (obj is not Spinner)
                    AssertSafePlayfieldPoint(obj.Position, radius, map.Difficulty, map.DifficultyName);
                if (prevEnd >= 0.0)
                    Assert.True(obj.StartTimeMs > prevEnd, $"{map.DifficultyName} overlapping object at {obj.StartTimeMs:F1}ms");
                prevEnd = System.Math.Max(obj.StartTimeMs, obj.EndTimeMs);
            }

            double minHp = SimulateIdealSsRun(map);
            Assert.True(minHp >= 24.5, $"Ideal SS run failed HP check on {map.DifficultyName}: minHp={minHp:F2}");

            _output.WriteLine($"Tier {i + 1} ({map.DifficultyName}): SR={map.StarRating:F2}*, AR={map.Ar:F1}, CS={map.Cs:F1}, Objs={map.Objects.Count}, minHp={minHp:F1}");
            prevSr = map.StarRating;
        }

        // First tier near ~2★, top tier reaches 8★–9★+
        Assert.InRange(result.AllBeatmaps[0].StarRating, 1.4, 2.8);
        Assert.True(result.AllBeatmaps[^1].StarRating >= 7.8,
            $"Expected top Godmode tier to reach high 8★–9★ range, got {result.AllBeatmaps[^1].StarRating:F2}★");
    }

    [Fact]
    public void OnsetSelector_HighDifficulty_RejectsQuietSectionAndWeakHiHatSpam()
    {
        const double frameDurationMs = 10.0;
        const double durationMs = 12000.0;
        int frameCount = (int)(durationMs / frameDurationMs);

        var kick = new float[frameCount];
        var snare = new float[frameCount];
        var high = new float[frameCount];
        var perc = new float[frameCount];
        var macro = new float[frameCount];
        var sustain = new float[frameCount];
        var centroid = new float[frameCount];
        Array.Fill(centroid, 800f);

        // 120 BPM (500ms beat):
        // [1000..6000ms]: active loud chorus with clean 1/1 beats + continuous weak 1/4 hi-hat fuzz
        // [6500..11500ms]: quiet breakdown with weak compression ripples (should NOT trigger dense 1/4 spam!)
        for (int f = 0; f < frameCount; f++)
            macro[f] = f * frameDurationMs < 6200.0 ? 0.72f : 0.16f;

        for (double t = 1000.0; t <= 6000.0; t += 500.0)
        {
            int f = (int)System.Math.Round(t / frameDurationMs);
            kick[f] = 1.2f;
            perc[f] = 1.4f;
        }

        // Weak continuous closed-hat fuzz on 1/4 subdivisions (18% of peak, low prominence ripple)
        for (double t = 1125.0; t <= 11250.0; t += 125.0)
        {
            int f = (int)System.Math.Round(t / frameDurationMs);
            if (kick[f] <= 0f)
            {
                high[f] = 0.20f;
                high[System.Math.Max(0, f - 1)] = 0.16f;
                perc[f] = 0.18f;
                perc[System.Math.Max(0, f - 1)] = 0.15f;
            }
        }

        var features = new SpectralFeatures
        {
            SampleRate = SampleRate,
            HopSize = 441,
            FrameDurationMs = frameDurationMs,
            FrameCount = frameCount,
            DurationMs = durationMs,
            KickFlux = kick,
            SnareFlux = snare,
            HighFlux = high,
            MelodyFlux = new float[frameCount],
            CombinedPercussiveNovelty = perc,
            HarmonicCentroidHz = centroid,
            HarmonicSustain = sustain,
            MacroEnergy2s = macro,
            MacroEnergy8s = macro,
            ChorusPreviewTimeMs = 2000.0
        };

        var tempo = new TempoAnalysisResult
        {
            TimingPoints = [new TimingPoint(0.0, 500.0)],
            PrimaryBpm = 120.0,
            MinBpm = 120.0,
            MaxBpm = 120.0
        };

        var selector = new OnsetSelector();
        List<SelectedNoteEvent> hardEvents = selector.Select(features, tempo, DifficultyPreset.Hard);

        int quietSpamCount = hardEvents.Count(e => e.TimeMs >= 6500.0);
        Assert.True(quietSpamCount <= 1, $"Expected quiet breakdown to reject weak ripples, got {quietSpamCount} phantom notes.");
        Assert.True(hardEvents.Count <= 14, $"Expected clean beat hits without weak 1/4 hi-hat spam, got {hardEvents.Count} notes.");
    }

    [Fact]
    public void FocusModesAndNewLayout_ProduceDistinctMapsAcrossModesAndSeeds()
    {
        float[] samples = SynthesizeRich30SecondTrack140Bpm();
        var pipeline = new BeatmapGeneratorPipeline();

        BeatmapGenerationResult autoRes = pipeline.GenerateFromMonoPcm(samples, SampleRate, seed: 101, focusMode: BeatmapFocusMode.Auto);
        var (vocalMaps, _) = pipeline.RegenerateFullSetWithSeed(autoRes.Features, autoRes.Tempo, newSeed: 101, focusMode: BeatmapFocusMode.Vocals);
        var (melodyMaps, _) = pipeline.RegenerateFullSetWithSeed(autoRes.Features, autoRes.Tempo, newSeed: 101, focusMode: BeatmapFocusMode.Melody);
        var (beatMaps, _) = pipeline.RegenerateFullSetWithSeed(autoRes.Features, autoRes.Tempo, newSeed: 101, focusMode: BeatmapFocusMode.Beat);
        var (newLayoutMaps, _) = pipeline.RegenerateFullSetWithSeed(autoRes.Features, autoRes.Tempo, newSeed: 987654, focusMode: BeatmapFocusMode.Auto);

        Assert.Contains("Automático", autoRes.Beatmaps[DifficultyPreset.Normal].Creator);
        Assert.Contains("Voz", vocalMaps[DifficultyPreset.Normal].Creator);
        Assert.Contains("Melodia", melodyMaps[DifficultyPreset.Normal].Creator);
        Assert.Contains("Batida", beatMaps[DifficultyPreset.Normal].Creator);

        // Two different seeds ("Novo Layout") must produce substantially different object positions
        Beatmap mapA = autoRes.Beatmaps[DifficultyPreset.Normal];
        Beatmap mapB = newLayoutMaps[DifficultyPreset.Normal];
        int sharedCount = System.Math.Min(mapA.Objects.Count, mapB.Objects.Count);
        Assert.True(sharedCount >= 10);

        double totalDist = 0.0;
        for (int i = 0; i < sharedCount; i++)
            totalDist += Vector2.Distance(mapA.Objects[i].Position, mapB.Objects[i].Position);
        double avgShift = totalDist / sharedCount;
        Assert.True(avgShift >= 65.0, $"Expected Novo Layout to vary positions substantially (avgShift={avgShift:F1}px)");
    }
}
