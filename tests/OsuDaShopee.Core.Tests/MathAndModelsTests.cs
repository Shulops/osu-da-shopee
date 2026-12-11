using System.Numerics;
using System.Text.Json;
using OsuDaShopee.Core.Beatmaps;
using OsuDaShopee.Core.Math;
using OsuDaShopee.Core.Settings;

namespace OsuDaShopee.Core.Tests;

public class MathAndModelsTests
{
    [Theory]
    [InlineData(1920f, 1080f)]
    [InlineData(2560f, 1080f)]
    public void PlayfieldTransform_RoundTrip_1080pAndUltrawide(float screenWidth, float screenHeight)
    {
        var transform = PlayfieldTransform.Create(screenWidth, screenHeight);

        Assert.True(transform.Offset.X > 0f);
        Assert.InRange(transform.Scale * PlayfieldTransform.PlayfieldHeight,
            0.85f * screenHeight - 1f,
            0.85f * screenHeight + 1f);

        Vector2[] samples =
        [
            Vector2.Zero,
            new(256f, 192f),
            new(512f, 384f),
            new(123.4f, 298.7f)
        ];

        foreach (Vector2 expected in samples)
        {
            Vector2 screen = transform.PlayfieldToScreen(expected);
            Vector2 roundTrip = transform.ScreenToPlayfield(screen);
            Assert.True(Vector2.Distance(expected, roundTrip) < 1e-3f,
                $"Round-trip drift too large for {expected}: got {roundTrip}");
        }

        Assert.Equal(100f * transform.Scale, transform.ScaleLength(100f), precision: 4);
    }

    [Fact]
    public void PlayfieldTransform_NarrowScreen_FitsWidthWithMargin()
    {
        var transform = PlayfieldTransform.Create(600f, 800f);

        Assert.True(transform.Offset.X > 0f);
        Assert.True(transform.Offset.Y > 0f);
        Assert.True(transform.Scale * PlayfieldTransform.PlayfieldWidth <= 600f * 0.86f);
    }

    [Fact]
    public void SliderCurve_BezierAndCatmull_ConstantArcLengthSpeed()
    {
        var bezier = SliderCurve.Build(
            SliderCurveType.Bezier,
            [new(50f, 50f), new(80f, 300f), new(450f, 300f)],
            480.0);

        AssertArcLengthHalfSymmetry(bezier);

        var catmull = SliderCurve.Build(
            SliderCurveType.CatmullRom,
            [new(60f, 120f), new(140f, 280f), new(310f, 90f), new(440f, 250f)],
            460.0);

        AssertArcLengthHalfSymmetry(catmull);
    }

    [Fact]
    public void SliderCurve_RepeatsPingPong_ReversesOnOddSpans()
    {
        var curve = SliderCurve.Build(
            SliderCurveType.Bezier,
            [new(50f, 50f), new(80f, 300f), new(450f, 300f)],
            480.0);

        Vector2 q1 = curve.PositionAtSpanProgress(0.25, 2);
        Vector2 q3 = curve.PositionAtSpanProgress(0.75, 2);
        Assert.True(Vector2.Distance(q1, q3) < 1e-2f,
            $"Expected ping-pong symmetry at 0.25 and 0.75, got {q1} vs {q3}");

        Vector2 mid = curve.PositionAtSpanProgress(0.5, 2);
        Vector2 end = curve.PositionAtProgress(1.0);
        Assert.True(Vector2.Distance(mid, end) < 1e-2f,
            $"Expected span midpoint to reach curve end, got {mid} vs {end}");

        Vector2 finalPos = curve.PositionAtSpanProgress(1.0, 2);
        Vector2 startPos = curve.PositionAtProgress(0.0);
        Assert.True(Vector2.Distance(finalPos, startPos) < 1e-2f,
            $"Expected even-repeat slider end to return to start, got {finalPos} vs {startPos}");
    }

    [Fact]
    public void SliderCurve_DegenerateZeroLengthOrCollinear_NeverReturnsNaN()
    {
        Vector2 anchor = new(142f, 218f);

        SliderCurve[] degenerateCases =
        [
            SliderCurve.Build(SliderCurveType.Bezier, [anchor], 120.0),
            SliderCurve.Build(SliderCurveType.CatmullRom, [anchor, anchor, anchor], 120.0),
            SliderCurve.Build(SliderCurveType.Linear, [anchor, new(300f, 250f)], 0.0),
            SliderCurve.Build(SliderCurveType.Bezier, [anchor, new(300f, 250f)], -50.0)
        ];

        foreach (SliderCurve curve in degenerateCases)
        {
            Assert.NotEmpty(curve.SampledPoints);
            foreach (Vector2 pt in curve.SampledPoints)
            {
                AssertFinite(pt);
                Assert.True(Vector2.Distance(anchor, pt) < 1e-3f);
            }

            foreach (double t in new[] { -0.2, 0.0, 0.5, 1.0, 1.5 })
            {
                Vector2 p = curve.PositionAtProgress(t);
                AssertFinite(p);
                Assert.True(Vector2.Distance(anchor, p) < 1e-3f);

                Vector2 sp = curve.PositionAtSpanProgress(t, 2);
                AssertFinite(sp);
                Assert.True(Vector2.Distance(anchor, sp) < 1e-3f);
            }
        }

        var empty = SliderCurve.Build(SliderCurveType.Linear, Array.Empty<Vector2>(), 100.0);
        AssertFinite(empty.PositionAtProgress(0.5));

        var collinear = SliderCurve.Build(
            SliderCurveType.Bezier,
            [new(100f, 150f), new(200f, 150f), new(350f, 150f)],
            200.0);
        Assert.True(collinear.TotalLength > 199f);
        for (int i = 0; i <= 10; i++)
        {
            Vector2 p = collinear.PositionAtProgress(i / 10.0);
            AssertFinite(p);
            Assert.InRange(p.Y, 149.9f, 150.1f);
        }
    }

    [Fact]
    public void UserSettings_JsonRoundTrip_PreservesThemeAndSensitivity()
    {
        var original = new UserSettings
        {
            Theme = VisualThemeId.FrutigerAero,
            MouseSensitivity = 1.75f,
            RawInputEnabled = false,
            DisableMouseButtonsInGameplay = true,
            GlobalAudioOffsetMs = -24.5,
            BackgroundDim = 0.6f,
            FpsCap = FpsCapMode.VSync,
            CursorSize = 1.4f,
            NoFailEnabled = true
        };

        string json = original.ToJson();
        var roundTripped = UserSettings.FromJson(json);

        Assert.Equal(VisualThemeId.FrutigerAero, roundTripped.Theme);
        Assert.Equal(1.75f, roundTripped.MouseSensitivity);
        Assert.False(roundTripped.RawInputEnabled);
        Assert.True(roundTripped.DisableMouseButtonsInGameplay);
        Assert.Equal(-24.5, roundTripped.GlobalAudioOffsetMs);
        Assert.Equal(0.6f, roundTripped.BackgroundDim);
        Assert.Equal(FpsCapMode.VSync, roundTripped.FpsCap);
        Assert.Equal(1.4f, roundTripped.CursorSize);
        Assert.True(roundTripped.NoFailEnabled);

        var clamped = UserSettings.FromJson(
            """{"MouseSensitivity": 99.0, "GlobalAudioOffsetMs": -500.0, "BackgroundDim": 2.0, "CursorSize": 0.1, "Theme": 999}""");
        Assert.Equal(3.0f, clamped.MouseSensitivity);
        Assert.Equal(-150.0, clamped.GlobalAudioOffsetMs);
        Assert.Equal(1.0f, clamped.BackgroundDim);
        Assert.Equal(0.5f, clamped.CursorSize);
        Assert.Equal(VisualThemeId.NeonGlass, clamped.Theme);

        var fallback = UserSettings.FromJson("{not-valid-json");
        Assert.Equal(VisualThemeId.NeonGlass, fallback.Theme);
        Assert.Equal(1.0f, fallback.MouseSensitivity);
        Assert.True(fallback.RawInputEnabled);
    }

    [Fact]
    public void Beatmap_PolymorphicJsonRoundTrip_PreservesTypesAndVector2()
    {
        var beatmap = new Beatmap
        {
            Id = "song-001-hard",
            Difficulty = DifficultyPreset.Hard,
            Ar = 9.0f,
            Cs = 4.5f,
            Od = 8.0f,
            Hp = 6.5f,
            HpDrainMultiplier = 0.85f,
            SliderVelocity = 1.6f,
            StarRating = 5.42,
            Seed = 42,
            TimingPoints =
            [
                new TimingPoint(100.0, 500.0),
                new TimingPoint(10000.0, 400.0)
            ],
            Objects =
            [
                new HitCircle
                {
                    StartTimeMs = 1000,
                    Position = new Vector2(128.5f, 240.25f),
                    NewCombo = true,
                    ComboNumber = 1,
                    ComboColorIndex = 0,
                    HitSound = HitSoundFlags.Normal | HitSoundFlags.Finish
                },
                new Slider
                {
                    StartTimeMs = 2000,
                    EndTimeMs = 2500,
                    Position = new Vector2(200f, 150f),
                    NewCombo = false,
                    ComboNumber = 2,
                    ComboColorIndex = 0,
                    HitSound = HitSoundFlags.Normal,
                    CurveType = SliderCurveType.Bezier,
                    ControlPoints = [new(200f, 150f), new(260f, 300f), new(380f, 280f)],
                    Repeats = 2,
                    PixelLength = 210.5,
                    TickTimesMs = [2125, 2375],
                    EdgeHitSounds = [HitSoundFlags.Normal, HitSoundFlags.Clap, HitSoundFlags.Whistle]
                },
                new Spinner
                {
                    StartTimeMs = 5000,
                    EndTimeMs = 7500,
                    Position = new Vector2(256f, 192f),
                    NewCombo = true,
                    ComboNumber = 1,
                    ComboColorIndex = 1,
                    HitSound = HitSoundFlags.Finish
                }
            ]
        };

        string json = JsonSerializer.Serialize(beatmap, BeatmapJson.Options);
        var restored = JsonSerializer.Deserialize<Beatmap>(json, BeatmapJson.Options);

        Assert.NotNull(restored);
        Assert.Equal(beatmap.Id, restored.Id);
        Assert.Equal(DifficultyPreset.Hard, restored.Difficulty);
        Assert.Equal(3, restored.Objects.Count);

        var circle = Assert.IsType<HitCircle>(restored.Objects[0]);
        Assert.Equal(new Vector2(128.5f, 240.25f), circle.Position);
        Assert.Equal(1000, circle.EndTimeMs);

        var slider = Assert.IsType<Slider>(restored.Objects[1]);
        Assert.Equal(SliderCurveType.Bezier, slider.CurveType);
        Assert.Equal(3, slider.ControlPoints.Count);
        Assert.Equal(new Vector2(260f, 300f), slider.ControlPoints[1]);
        Assert.Equal(2500, slider.EndTimeMs);
        Assert.Equal(2, slider.Repeats);
        Assert.Equal([2125.0, 2375.0], slider.TickTimesMs);

        var spinner = Assert.IsType<Spinner>(restored.Objects[2]);
        Assert.Equal(new Vector2(256f, 192f), spinner.Position);
        Assert.Equal(7500, spinner.EndTimeMs);

        Assert.Equal(120.0, restored.GetTimingPointAt(50).Bpm, precision: 3);
        Assert.Equal(120.0, restored.GetTimingPointAt(5000).Bpm, precision: 3);
        Assert.Equal(150.0, restored.GetTimingPointAt(10000).Bpm, precision: 3);

        var emptyMap = new Beatmap();
        Assert.Equal(120.0, emptyMap.GetTimingPointAt(1234).Bpm, precision: 3);
    }

    private static void AssertArcLengthHalfSymmetry(SliderCurve curve)
    {
        const int stepsPerHalf = 100;
        float firstHalf = MeasureArcLength(curve, 0.0, 0.5, stepsPerHalf);
        float secondHalf = MeasureArcLength(curve, 0.5, 1.0, stepsPerHalf);

        Assert.True(firstHalf > 10f);
        Assert.True(secondHalf > 10f);

        float diffRatio = MathF.Abs(firstHalf - secondHalf) / ((firstHalf + secondHalf) * 0.5f);
        Assert.True(diffRatio < 0.02f,
            $"Arc-length speed not constant: firstHalf={firstHalf:F2}, secondHalf={secondHalf:F2}, diff={diffRatio:P2}");
    }

    private static float MeasureArcLength(SliderCurve curve, double tStart, double tEnd, int steps)
    {
        float length = 0f;
        Vector2 prev = curve.PositionAtProgress(tStart);
        for (int i = 1; i <= steps; i++)
        {
            double t = tStart + (tEnd - tStart) * i / steps;
            Vector2 next = curve.PositionAtProgress(t);
            length += Vector2.Distance(prev, next);
            prev = next;
        }
        return length;
    }

    private static void AssertFinite(Vector2 v)
    {
        Assert.True(float.IsFinite(v.X), $"Expected finite X, got {v.X}");
        Assert.True(float.IsFinite(v.Y), $"Expected finite Y, got {v.Y}");
    }
}
