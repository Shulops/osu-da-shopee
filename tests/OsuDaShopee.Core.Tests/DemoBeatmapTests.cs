using System.Numerics;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Math;

namespace OsuDaShopee.Core.Tests;

public class DemoBeatmapTests
{
    [Fact]
    public void DemoBeatmapFactory_CreatesPlayableMultiObjectBeatmaps_AndValidAudio()
    {
        DemoTrackBundle bundle = DemoBeatmapFactory.Create(48000);

        Assert.NotNull(bundle);
        Assert.Equal(48000, bundle.SampleRate);
        Assert.NotNull(bundle.StereoPcm48000);
        Assert.True(bundle.StereoPcm48000.Length > 0);
        Assert.Equal(0, bundle.StereoPcm48000.Length % 2);

        double audioDurationSec = (bundle.StereoPcm48000.Length / 2.0) / bundle.SampleRate;
        Assert.InRange(audioDurationSec, 18.0, 23.0);

        float peak = 0f;
        double sumSq = 0.0;
        for (int i = 0; i < bundle.StereoPcm48000.Length; i++)
        {
            float s = bundle.StereoPcm48000[i];
            Assert.True(float.IsFinite(s), $"Non-finite audio sample at index {i}");
            Assert.InRange(s, -1.0f, 1.0f);
            float abs = MathF.Abs(s);
            if (abs > peak)
                peak = abs;
            sumSq += s * s;
        }

        double rms = System.Math.Sqrt(sumSq / bundle.StereoPcm48000.Length);
        Assert.True(peak > 0.25f, $"Expected audible demo audio peak > 0.25, got {peak:F3}");
        Assert.True(rms > 0.02, $"Expected audible demo audio RMS > 0.02, got {rms:F4}");

        Assert.NotNull(bundle.Metadata);
        Assert.False(string.IsNullOrWhiteSpace(bundle.Metadata.SongId));
        Assert.False(string.IsNullOrWhiteSpace(bundle.Metadata.Title));
        Assert.False(string.IsNullOrWhiteSpace(bundle.Metadata.Artist));
        Assert.InRange(bundle.Metadata.DurationMs, 18000.0, 23000.0);
        Assert.Equal(128.0, bundle.Metadata.MinBpm, precision: 2);
        Assert.Equal(128.0, bundle.Metadata.MaxBpm, precision: 2);
        Assert.NotEmpty(bundle.Metadata.WaveformPeaks);
        Assert.All(bundle.Metadata.WaveformPeaks, p => Assert.InRange(p, 0f, 1f));

        Assert.Equal(3, bundle.Beatmaps.Count);
        Assert.True(bundle.Beatmaps.ContainsKey(DifficultyPreset.Easy));
        Assert.True(bundle.Beatmaps.ContainsKey(DifficultyPreset.Normal));
        Assert.True(bundle.Beatmaps.ContainsKey(DifficultyPreset.Hard));

        Beatmap easy = bundle.Beatmaps[DifficultyPreset.Easy];
        Beatmap normal = bundle.Beatmaps[DifficultyPreset.Normal];
        Beatmap hard = bundle.Beatmaps[DifficultyPreset.Hard];

        Assert.True(easy.StarRating > 0.0 && double.IsFinite(easy.StarRating));
        Assert.True(normal.StarRating > easy.StarRating, $"Expected Normal SR ({normal.StarRating:F2}) > Easy SR ({easy.StarRating:F2})");
        Assert.True(hard.StarRating > normal.StarRating, $"Expected Hard SR ({hard.StarRating:F2}) > Normal SR ({normal.StarRating:F2})");

        Assert.Contains(hard.Objects, o => o is Slider s && s.Repeats >= 2);

        foreach (DifficultyPreset preset in new[] { DifficultyPreset.Easy, DifficultyPreset.Normal, DifficultyPreset.Hard })
        {
            Beatmap map = bundle.Beatmaps[preset];
            Assert.Equal(preset, map.Difficulty);
            Assert.NotEmpty(map.TimingPoints);
            Assert.Equal(128.0, map.TimingPoints[0].Bpm, precision: 2);
            Assert.InRange(map.HpDrainMultiplier, 0.05f, 1.0f);

            Assert.Contains(map.Objects, o => o is HitCircle);
            Assert.Contains(map.Objects, o => o is Slider s && s.CurveType == SliderCurveType.Bezier);
            Assert.Contains(map.Objects, o => o is Slider s && s.CurveType == SliderCurveType.CatmullRom);
            Assert.Contains(map.Objects, o => o is Spinner);

            float radius = DifficultyMetrics.CircleRadiusOsuPx(map.Cs);
            double prevEndMs = 0.0;

            for (int i = 0; i < map.Objects.Count; i++)
            {
                HitObject obj = map.Objects[i];
                if (i > 0)
                {
                    Assert.True(obj.StartTimeMs > prevEndMs,
                        $"{preset} object {i} overlaps previous object ({obj.StartTimeMs:F1} <= {prevEndMs:F1})");
                }

                AssertSafePoint(obj.Position, radius, preset, obj.GetType().Name);

                if (obj is Slider slider)
                {
                    Assert.Equal(slider.Repeats + 1, slider.EdgeHitSounds.Count);
                    Assert.True(slider.PixelLength > 0.0);
                    SliderCurve curve = SliderCurve.Build(slider.CurveType, slider.ControlPoints, slider.PixelLength);
                    Assert.NotEmpty(curve.SampledPoints);
                    foreach (Vector2 pt in curve.SampledPoints)
                        AssertSafePoint(pt, radius, preset, "SliderSample");

                    double prevTick = double.NegativeInfinity;
                    foreach (double tick in slider.TickTimesMs)
                    {
                        Assert.True(tick > slider.StartTimeMs + 25.0 && tick < slider.EndTimeMs - 36.0);
                        Assert.True(tick > prevTick);
                        prevTick = tick;
                    }
                }

                prevEndMs = System.Math.Max(obj.StartTimeMs, obj.EndTimeMs);
            }

            SimulateAndAssertIdealSsPass(map);
        }
    }

    [Fact]
    public void DemoBeatmapFactory_InvalidSampleRate_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DemoBeatmapFactory.Create(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DemoBeatmapFactory.Create(-48000));
    }

    private static void AssertSafePoint(Vector2 pt, float radius, DifficultyPreset diff, string kind)
    {
        Assert.True(float.IsFinite(pt.X) && float.IsFinite(pt.Y), $"{diff} {kind} non-finite position {pt}");
        Assert.InRange(pt.X, 32f, 480f);
        Assert.InRange(pt.Y, 32f, 352f);
        Assert.InRange(pt.X, radius, 512f - radius);
        Assert.InRange(pt.Y, radius, 384f - radius);
    }

    private static void SimulateAndAssertIdealSsPass(Beatmap map)
    {
        var session = new GameplaySession(map, noFail: false);
        var events = new List<HitEvent>();

        HitObject[] sorted = map.Objects.OrderBy(o => o.StartTimeMs).ToArray();
        var curves = new Dictionary<Slider, SliderCurve>();
        foreach (HitObject obj in sorted)
        {
            if (obj is Slider slider)
                curves[slider] = SliderCurve.Build(slider.CurveType, slider.ControlPoints, slider.PixelLength);
        }

        double maxEndMs = sorted.Max(o => System.Math.Max(o.StartTimeMs, o.EndTimeMs)) + 60.0;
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
        }

        Assert.False(session.IsFailed, $"{map.Difficulty} failed during ideal SS pass (HP={session.CurrentHp:F2}).");
        Assert.True(session.IsFinished, $"{map.Difficulty} did not finish during ideal SS pass.");
        Assert.Equal(0, session.CountMiss);
        Assert.Equal(0, session.Count100);
        Assert.Equal(0, session.Count50);
        Assert.Equal(100.0, session.Accuracy, precision: 6);
    }
}
