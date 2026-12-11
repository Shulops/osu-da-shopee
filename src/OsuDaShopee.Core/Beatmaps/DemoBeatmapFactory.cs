using System.Numerics;
using OsuDaShopee.Core.Gameplay;
using OsuDaShopee.Core.Generator;
using SliderCurve = OsuDaShopee.Core.Math.SliderCurve;

namespace OsuDaShopee.Core.Beatmaps;

public sealed record DemoTrackBundle(
    BeatmapSetMetadata Metadata,
    Dictionary<DifficultyPreset, Beatmap> Beatmaps,
    float[] StereoPcm48000,
    int SampleRate);

/// <summary>
/// Synthesizes the built-in ~20.6s 128 BPM electronic demo track and matched Easy, Normal, and Hard
/// beatmaps covering Hit Circles, Bezier and Catmull-Rom sliders (including a reverse slider on Hard),
/// and a finale Spinner.
/// </summary>
public static class DemoBeatmapFactory
{
    private const double Bpm = 128.0;
    private const double BeatMs = 60000.0 / Bpm; // 468.75 ms
    private const int TotalBeats = 44;            // 20,625 ms (~20.625s)
    private const double SpinnerStartBeat = 36.0; // 16,875.0 ms
    private const double SpinnerEndMs = 19375.0;  // 2.5s sustained chord

    private const float SafeMinX = 56f;
    private const float SafeMaxX = 456f;
    private const float SafeMinY = 56f;
    private const float SafeMaxY = 328f;

    public static DemoTrackBundle Create(int sampleRate = 48000)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Sample rate must be positive.");

        double durationMs = TotalBeats * BeatMs;
        float[] stereoPcm = SynthesizeDemoTrack(sampleRate, durationMs);
        float[] peaks = ComputeWaveformPeaks(stereoPcm, 128);

        var metadata = new BeatmapSetMetadata
        {
            SongId = "demo-neon-pulse-128",
            Title = "Neon Pulse (Demo)",
            Artist = "OsuDaShopee Synth",
            Album = "Starter Pack",
            DurationMs = durationMs,
            MinBpm = Bpm,
            MaxBpm = Bpm,
            PreviewTimeMs = 18.0 * BeatMs,
            WaveformPeaks = peaks,
            HasCoverArt = false
        };

        var srCalc = new StarRatingCalculator();
        var beatmaps = new Dictionary<DifficultyPreset, Beatmap>(3)
        {
            [DifficultyPreset.Easy] = BuildEasy(srCalc),
            [DifficultyPreset.Normal] = BuildNormal(srCalc),
            [DifficultyPreset.Hard] = BuildHard(srCalc)
        };

        return new DemoTrackBundle(metadata, beatmaps, stereoPcm, sampleRate);
    }

    private static Beatmap BuildEasy(StarRatingCalculator srCalc)
    {
        var objects = new List<HitObject>();
        int comboIdx = 0;
        int comboNum = 1;

        void Circle(double beat, float x, float y, bool newCombo = false, HitSoundFlags sound = HitSoundFlags.Normal)
        {
            if (newCombo && objects.Count > 0)
            {
                comboIdx = (comboIdx + 1) % 4;
                comboNum = 1;
            }

            objects.Add(new HitCircle
            {
                StartTimeMs = beat * BeatMs,
                Position = ClampSafe(new Vector2(x, y)),
                NewCombo = newCombo || objects.Count == 0,
                ComboNumber = comboNum++,
                ComboColorIndex = comboIdx,
                HitSound = sound
            });
        }

        void SliderObj(
            double startBeat,
            double durationBeats,
            SliderCurveType curveType,
            Vector2[] controlPoints,
            int repeats,
            float sv,
            bool newCombo = false,
            HitSoundFlags sound = HitSoundFlags.Normal)
        {
            if (newCombo && objects.Count > 0)
            {
                comboIdx = (comboIdx + 1) % 4;
                comboNum = 1;
            }

            objects.Add(CreateValidatedSlider(
                startBeat * BeatMs,
                (startBeat + durationBeats) * BeatMs,
                curveType,
                controlPoints,
                repeats,
                sv,
                tickRate: 1.0,
                newCombo || objects.Count == 0,
                comboNum++,
                comboIdx,
                sound));
        }

        const float sv = 1.0f;

        // Intro & Verse A (gentle 2-beat cadence)
        Circle(2.0, 140f, 192f, newCombo: true);
        Circle(4.0, 230f, 140f);
        SliderObj(6.0, 2.0, SliderCurveType.Bezier,
            [new(320f, 150f), new(385f, 210f), new(340f, 275f)],
            repeats: 1, sv, sound: HitSoundFlags.Clap);

        // Verse B
        Circle(10.0, 240f, 270f, newCombo: true);
        Circle(12.0, 145f, 220f);
        SliderObj(14.0, 2.0, SliderCurveType.CatmullRom,
            [new(150f, 130f), new(215f, 95f), new(295f, 125f), new(350f, 105f)],
            repeats: 1, sv, sound: HitSoundFlags.Whistle);

        // Chorus A
        Circle(18.0, 390f, 170f, newCombo: true, HitSoundFlags.Finish);
        Circle(20.0, 330f, 265f);
        Circle(22.0, 220f, 265f);
        SliderObj(24.0, 1.5, SliderCurveType.Bezier,
            [new(135f, 225f), new(120f, 135f), new(200f, 105f)],
            repeats: 1, sv, sound: HitSoundFlags.Clap);

        // Chorus B
        Circle(26.5, 290f, 120f, newCombo: true);
        Circle(28.0, 375f, 185f);
        Circle(30.0, 315f, 275f);
        SliderObj(32.0, 2.0, SliderCurveType.CatmullRom,
            [new(225f, 275f), new(175f, 230f), new(210f, 155f), new(256f, 125f)],
            repeats: 1, sv, sound: HitSoundFlags.Whistle);

        // Build-up lead-in to Spinner
        Circle(35.0, 256f, 192f, newCombo: true, HitSoundFlags.Clap);

        // Finale Spinner
        objects.Add(CreateFinaleSpinner((comboIdx + 1) % 4));

        return FinalizeBeatmap(
            "demo-easy",
            DifficultyPreset.Easy,
            ar: 5.0f,
            cs: 3.0f,
            od: 4.0f,
            hp: 3.0f,
            sv: sv,
            seed: 101,
            objects,
            srCalc);
    }

    private static Beatmap BuildNormal(StarRatingCalculator srCalc)
    {
        var objects = new List<HitObject>();
        int comboIdx = 0;
        int comboNum = 1;

        void Circle(double beat, float x, float y, bool newCombo = false, HitSoundFlags sound = HitSoundFlags.Normal)
        {
            if (newCombo && objects.Count > 0)
            {
                comboIdx = (comboIdx + 1) % 4;
                comboNum = 1;
            }

            objects.Add(new HitCircle
            {
                StartTimeMs = beat * BeatMs,
                Position = ClampSafe(new Vector2(x, y)),
                NewCombo = newCombo || objects.Count == 0,
                ComboNumber = comboNum++,
                ComboColorIndex = comboIdx,
                HitSound = sound
            });
        }

        void SliderObj(
            double startBeat,
            double durationBeats,
            SliderCurveType curveType,
            Vector2[] controlPoints,
            int repeats,
            float sv,
            bool newCombo = false,
            HitSoundFlags sound = HitSoundFlags.Normal)
        {
            if (newCombo && objects.Count > 0)
            {
                comboIdx = (comboIdx + 1) % 4;
                comboNum = 1;
            }

            objects.Add(CreateValidatedSlider(
                startBeat * BeatMs,
                (startBeat + durationBeats) * BeatMs,
                curveType,
                controlPoints,
                repeats,
                sv,
                tickRate: 1.0,
                newCombo || objects.Count == 0,
                comboNum++,
                comboIdx,
                sound));
        }

        const float sv = 1.4f;

        // Verse A
        Circle(2.0, 120f, 190f, newCombo: true);
        Circle(3.0, 200f, 125f, sound: HitSoundFlags.Clap);
        Circle(4.0, 295f, 125f);
        SliderObj(5.0, 1.5, SliderCurveType.Bezier,
            [new(375f, 155f), new(415f, 225f), new(345f, 275f)],
            repeats: 1, sv, sound: HitSoundFlags.Whistle);

        Circle(7.0, 250f, 285f);
        Circle(8.0, 165f, 240f, sound: HitSoundFlags.Clap);
        Circle(9.0, 125f, 160f);

        // Verse B
        SliderObj(10.0, 1.5, SliderCurveType.CatmullRom,
            [new(165f, 100f), new(245f, 78f), new(310f, 125f), new(385f, 105f)],
            repeats: 1, sv, newCombo: true, HitSoundFlags.Normal);
        Circle(12.0, 415f, 185f, sound: HitSoundFlags.Clap);
        Circle(13.0, 360f, 270f);
        Circle(13.5, 295f, 295f);
        Circle(14.0, 215f, 260f, sound: HitSoundFlags.Clap);
        SliderObj(15.0, 2.0, SliderCurveType.Bezier,
            [new(145f, 215f), new(105f, 130f), new(195f, 95f), new(260f, 140f)],
            repeats: 1, sv, sound: HitSoundFlags.Whistle);

        // Chorus A
        Circle(18.0, 345f, 115f, newCombo: true, HitSoundFlags.Finish);
        Circle(19.0, 415f, 190f, sound: HitSoundFlags.Clap);
        Circle(19.5, 390f, 265f);
        Circle(20.0, 305f, 290f);
        Circle(21.0, 215f, 250f, sound: HitSoundFlags.Clap);
        SliderObj(22.0, 1.5, SliderCurveType.CatmullRom,
            [new(145f, 200f), new(105f, 145f), new(165f, 90f), new(245f, 110f)],
            repeats: 1, sv, sound: HitSoundFlags.Whistle);
        Circle(24.0, 325f, 140f, sound: HitSoundFlags.Clap);
        Circle(25.0, 385f, 215f);

        // Chorus B & Build-up
        Circle(26.0, 325f, 285f, newCombo: true, HitSoundFlags.Normal);
        Circle(27.0, 235f, 285f, sound: HitSoundFlags.Clap);
        Circle(27.5, 175f, 240f);
        Circle(28.0, 135f, 170f);
        SliderObj(29.0, 1.5, SliderCurveType.Bezier,
            [new(175f, 105f), new(265f, 80f), new(335f, 135f)],
            repeats: 1, sv, sound: HitSoundFlags.Clap);
        Circle(31.0, 395f, 210f);
        Circle(32.0, 330f, 275f, sound: HitSoundFlags.Clap);
        Circle(33.0, 245f, 245f);

        Circle(34.0, 185f, 185f, newCombo: true);
        Circle(34.5, 220f, 145f);
        Circle(35.0, 256f, 192f, sound: HitSoundFlags.Finish);

        // Finale Spinner
        objects.Add(CreateFinaleSpinner((comboIdx + 1) % 4));

        return FinalizeBeatmap(
            "demo-normal",
            DifficultyPreset.Normal,
            ar: 7.5f,
            cs: 4.0f,
            od: 6.5f,
            hp: 5.0f,
            sv: sv,
            seed: 202,
            objects,
            srCalc);
    }

    private static Beatmap BuildHard(StarRatingCalculator srCalc)
    {
        var objects = new List<HitObject>();
        int comboIdx = 0;
        int comboNum = 1;

        void Circle(double beat, float x, float y, bool newCombo = false, HitSoundFlags sound = HitSoundFlags.Normal)
        {
            if (newCombo && objects.Count > 0)
            {
                comboIdx = (comboIdx + 1) % 4;
                comboNum = 1;
            }

            objects.Add(new HitCircle
            {
                StartTimeMs = beat * BeatMs,
                Position = ClampSafe(new Vector2(x, y)),
                NewCombo = newCombo || objects.Count == 0,
                ComboNumber = comboNum++,
                ComboColorIndex = comboIdx,
                HitSound = sound
            });
        }

        void SliderObj(
            double startBeat,
            double durationBeats,
            SliderCurveType curveType,
            Vector2[] controlPoints,
            int repeats,
            float sv,
            bool newCombo = false,
            HitSoundFlags sound = HitSoundFlags.Normal)
        {
            if (newCombo && objects.Count > 0)
            {
                comboIdx = (comboIdx + 1) % 4;
                comboNum = 1;
            }

            objects.Add(CreateValidatedSlider(
                startBeat * BeatMs,
                (startBeat + durationBeats) * BeatMs,
                curveType,
                controlPoints,
                repeats,
                sv,
                tickRate: 2.0,
                newCombo || objects.Count == 0,
                comboNum++,
                comboIdx,
                sound));
        }

        const float sv = 1.8f;

        // Verse A: rhythmic 1/2-beat triangles + Bezier slider
        Circle(2.0, 110f, 180f, newCombo: true);
        Circle(2.5, 165f, 115f);
        Circle(3.0, 245f, 95f, sound: HitSoundFlags.Clap);
        Circle(3.5, 325f, 125f);
        Circle(4.0, 395f, 180f);
        SliderObj(4.5, 1.5, SliderCurveType.Bezier,
            [new(410f, 240f), new(345f, 305f), new(255f, 285f)],
            repeats: 1, sv, sound: HitSoundFlags.Whistle);

        Circle(6.5, 175f, 265f, newCombo: true);
        Circle(7.0, 120f, 200f, sound: HitSoundFlags.Clap);
        Circle(7.5, 145f, 125f);
        Circle(8.0, 225f, 100f);
        Circle(8.5, 295f, 155f);
        Circle(9.0, 365f, 115f, sound: HitSoundFlags.Clap);
        Circle(9.5, 420f, 180f);

        // Verse B: S-shaped Catmull-Rom slider + jump flow
        SliderObj(10.0, 1.5, SliderCurveType.CatmullRom,
            [new(385f, 245f), new(315f, 295f), new(235f, 230f), new(155f, 275f)],
            repeats: 1, sv, newCombo: true, HitSoundFlags.Normal);
        Circle(12.0, 110f, 215f, sound: HitSoundFlags.Clap);
        Circle(12.5, 150f, 130f);
        Circle(13.0, 235f, 95f);
        Circle(13.5, 315f, 140f);
        Circle(14.0, 385f, 100f, sound: HitSoundFlags.Clap);
        Circle(14.5, 425f, 175f);
        Circle(15.0, 375f, 255f);
        Circle(15.5, 295f, 285f);
        Circle(16.0, 205f, 255f, sound: HitSoundFlags.Clap);
        Circle(16.5, 140f, 190f);
        Circle(17.0, 180f, 115f);

        // Chorus A: energetic wide jumps + REVERSE SLIDER (Repeats = 2)
        Circle(18.0, 275f, 90f, newCombo: true, HitSoundFlags.Finish);
        Circle(18.5, 375f, 135f);
        Circle(19.0, 420f, 225f, sound: HitSoundFlags.Clap);
        Circle(19.5, 340f, 290f);
        SliderObj(20.0, 2.0, SliderCurveType.Bezier,
            [new(240f, 280f), new(165f, 215f), new(130f, 125f)],
            repeats: 2, sv, newCombo: true, HitSoundFlags.Whistle);

        Circle(22.5, 210f, 95f);
        Circle(23.0, 310f, 115f, sound: HitSoundFlags.Clap);
        Circle(23.5, 390f, 185f);
        Circle(24.0, 345f, 275f);
        Circle(24.5, 250f, 290f);
        Circle(25.0, 165f, 235f, sound: HitSoundFlags.Clap);
        Circle(25.5, 130f, 145f);

        // Chorus B: curved reverse/forward sliders + high-energy finale burst
        SliderObj(26.0, 1.5, SliderCurveType.CatmullRom,
            [new(190f, 95f), new(275f, 80f), new(355f, 130f), new(410f, 195f)],
            repeats: 1, sv, newCombo: true, HitSoundFlags.Normal);
        Circle(28.0, 360f, 275f, sound: HitSoundFlags.Clap);
        Circle(28.5, 265f, 285f);
        Circle(29.0, 180f, 240f);
        Circle(29.5, 125f, 165f);
        Circle(30.0, 175f, 100f, sound: HitSoundFlags.Clap);
        Circle(30.5, 275f, 105f);
        Circle(31.0, 365f, 155f);
        Circle(31.5, 405f, 240f);
        Circle(32.0, 325f, 290f, sound: HitSoundFlags.Clap);
        Circle(32.5, 230f, 265f);
        Circle(33.0, 155f, 210f);

        // Build-up 1/4-beat 5-note stream into Spinner!
        Circle(34.00, 145f, 145f, newCombo: true, HitSoundFlags.Normal);
        Circle(34.25, 175f, 120f, sound: HitSoundFlags.Normal);
        Circle(34.50, 212f, 116f, sound: HitSoundFlags.Normal);
        Circle(34.75, 244f, 140f, sound: HitSoundFlags.Normal);
        Circle(35.00, 256f, 176f, sound: HitSoundFlags.Finish);

        // Finale Spinner
        objects.Add(CreateFinaleSpinner((comboIdx + 1) % 4));

        return FinalizeBeatmap(
            "demo-hard",
            DifficultyPreset.Hard,
            ar: 9.0f,
            cs: 4.5f,
            od: 8.0f,
            hp: 6.5f,
            sv: sv,
            seed: 303,
            objects,
            srCalc);
    }

    private static Spinner CreateFinaleSpinner(int comboColorIdx) => new()
    {
        StartTimeMs = SpinnerStartBeat * BeatMs,
        EndTimeMs = SpinnerEndMs,
        Position = new Vector2(256f, 192f),
        NewCombo = true,
        ComboNumber = 1,
        ComboColorIndex = comboColorIdx,
        HitSound = HitSoundFlags.Finish
    };

    private static Slider CreateValidatedSlider(
        double startMs,
        double endMs,
        SliderCurveType curveType,
        Vector2[] rawControlPoints,
        int repeats,
        float sv,
        double tickRate,
        bool newCombo,
        int comboNum,
        int comboColorIdx,
        HitSoundFlags sound)
    {
        var pts = new List<Vector2>(rawControlPoints.Length);
        for (int i = 0; i < rawControlPoints.Length; i++)
            pts.Add(ClampSafe(rawControlPoints[i]));

        double durationMs = System.Math.Max(120.0, endMs - startMs);
        double singleSpanMs = durationMs / repeats;
        double targetPixelLen = (singleSpanMs / BeatMs) * 100.0 * sv;

        SliderCurve curve = SliderCurve.Build(curveType, pts, targetPixelLen);
        double effectiveLen = curve.TotalLength > 10f ? curve.TotalLength : targetPixelLen;

        // Compute ticks strictly inside (startMs + 25, endMs - 36)
        var ticks = new List<double>();
        double tickInterval = BeatMs / tickRate;
        double minTick = startMs + 25.0;
        double maxTick = endMs - 36.0;
        for (int s = 0; s < repeats; s++)
        {
            double spanStart = startMs + s * singleSpanMs;
            double spanEnd = spanStart + singleSpanMs;
            for (int k = 1; ; k++)
            {
                double offset = k * tickInterval;
                if (offset >= singleSpanMs - 12.0)
                    break;
                double tickTime = (s & 1) == 0 ? spanStart + offset : spanEnd - offset;
                if (tickTime > minTick && tickTime < maxTick)
                    ticks.Add(tickTime);
            }
        }
        ticks.Sort();

        var edgeSounds = new List<HitSoundFlags>(repeats + 1);
        for (int e = 0; e <= repeats; e++)
        {
            if (e == 0)
                edgeSounds.Add(sound);
            else if (e < repeats)
                edgeSounds.Add(HitSoundFlags.Normal | HitSoundFlags.Clap);
            else
                edgeSounds.Add(HitSoundFlags.Normal | HitSoundFlags.Whistle);
        }

        return new Slider
        {
            StartTimeMs = startMs,
            EndTimeMs = endMs,
            Position = pts[0],
            NewCombo = newCombo,
            ComboNumber = comboNum,
            ComboColorIndex = comboColorIdx,
            HitSound = sound,
            CurveType = curveType,
            ControlPoints = pts,
            Repeats = repeats,
            PixelLength = effectiveLen,
            TickTimesMs = ticks,
            EdgeHitSounds = edgeSounds
        };
    }

    private static Beatmap FinalizeBeatmap(
        string id,
        DifficultyPreset difficulty,
        float ar,
        float cs,
        float od,
        float hp,
        float sv,
        int seed,
        List<HitObject> objects,
        StarRatingCalculator srCalc)
    {
        var map = new Beatmap
        {
            Id = id,
            Difficulty = difficulty,
            Ar = ar,
            Cs = cs,
            Od = od,
            Hp = hp,
            SliderVelocity = sv,
            Seed = seed,
            TimingPoints = [new TimingPoint(0.0, BeatMs)],
            Objects = objects
        };

        map.HpDrainMultiplier = HpSystem.CalibrateDrainMultiplier(map);
        map.StarRating = srCalc.ComputeStarRating(map);
        return map;
    }

    private static Vector2 ClampSafe(Vector2 pos) => new(
        System.Math.Clamp(pos.X, SafeMinX, SafeMaxX),
        System.Math.Clamp(pos.Y, SafeMinY, SafeMaxY));

    private static float[] SynthesizeDemoTrack(int sampleRate, double durationMs)
    {
        int totalFrames = System.Math.Max(1, (int)System.Math.Round((durationMs / 1000.0) * sampleRate));
        float[] pcm = new float[totalFrames * 2];
        var rng = new Random(2026128);

        // Am - F - C - G chord progression (roots + triads)
        float[] bassRoots = [110.00f, 87.31f, 130.81f, 98.00f];
        float[][] chordNotes =
        [
            [220.00f, 261.63f, 329.63f, 440.00f], // Am
            [174.61f, 220.00f, 261.63f, 349.23f], // F
            [261.63f, 329.63f, 392.00f, 523.25f], // C
            [196.00f, 246.94f, 293.66f, 392.00f]  // G
        ];
        float[] chorusMelody =
        [
            440.00f, 523.25f, 659.25f, 587.33f,
            349.23f, 440.00f, 523.25f, 440.00f,
            523.25f, 659.25f, 783.99f, 659.25f,
            392.00f, 493.88f, 587.33f, 493.88f
        ];

        double beatSec = BeatMs / 1000.0;
        double halfBeatSec = beatSec * 0.5;
        double quarterBeatSec = beatSec * 0.25;

        double padPhaseL = 0.0, padPhaseR = 0.0;
        double bassPhase = 0.0;
        double leadPhase = 0.0;
        float noiseLpL = 0f, noiseLpR = 0f;

        // 1. Continuous synth pad, bassline, chorus lead & final sustained spinner chord
        for (int f = 0; f < totalFrames; f++)
        {
            double tSec = (double)f / sampleRate;
            double beatPos = tSec / beatSec;

            // Global envelope: gentle 40ms fade-in, smooth 1.1s fade-out after spinner
            float globalEnv = MathF.Min(1f, (float)(tSec / 0.04));
            if (tSec > 19.4)
            {
                double rem = System.Math.Max(0.0, (durationMs / 1000.0) - tSec);
                globalEnv *= (float)System.Math.Clamp(rem / 1.225, 0.0, 1.0);
            }

            // Sidechain pumping depth aligned to beat (disabled during spinner chord)
            double beatFrac = beatPos - System.Math.Floor(beatPos);
            bool activeGroove = beatPos >= 2.0 && beatPos < 34.0;
            float sidechain = activeGroove ? (0.38f + 0.62f * MathF.Min(1f, (float)(beatFrac / 0.35))) : 1.0f;

            // Determine chord bar (bars 0..8 -> Am F C G cycle)
            int barIdx = (int)System.Math.Max(0, System.Math.Floor((beatPos - 2.0) / 4.0)) % 4;
            float bassFreq = bassRoots[barIdx];
            float[] triad = chordNotes[barIdx];

            // Warm stereo synth pad (always active, swells up into Chorus and Finale)
            float padLevel = beatPos < 2.0 ? (float)(0.12 + 0.14 * (beatPos / 2.0)) :
                             beatPos < 18.0 ? 0.22f :
                             beatPos < 36.0 ? 0.28f : 0.44f;

            if (beatPos >= SpinnerStartBeat)
            {
                // Final sustained Am9 chord for the Spinner
                triad = [220.00f, 261.63f, 329.63f, 493.88f];
                bassFreq = 110.00f;
            }

            double padL = 0.0;
            double padR = 0.0;
            for (int n = 0; n < triad.Length; n++)
            {
                double freqL = triad[n] * 1.002;
                double freqR = triad[n] * 0.998;
                padL += System.Math.Sin(2.0 * System.Math.PI * freqL * tSec + n * 0.4);
                padR += System.Math.Sin(2.0 * System.Math.PI * freqR * tSec + n * 0.7);
            }
            padPhaseL += 2.0 * System.Math.PI * (triad[0] * 0.5) / sampleRate;
            padPhaseR += 2.0 * System.Math.PI * (triad[0] * 0.501) / sampleRate;
            padL = (padL * 0.25 + 0.25 * System.Math.Sin(padPhaseL)) * padLevel * sidechain;
            padR = (padR * 0.25 + 0.25 * System.Math.Sin(padPhaseR)) * padLevel * sidechain;

            // Driving 1/8th-note synth bass during [2..34] beats & sustained sub during Spinner
            double bassSample = 0.0;
            if (beatPos >= 2.0 && beatPos < 36.0)
            {
                double eighthFrac = (tSec / halfBeatSec) - System.Math.Floor(tSec / halfBeatSec);
                float bassEnv = beatPos < 34.0 ? MathF.Exp((float)(-eighthFrac * 2.2)) : 0.7f;
                bassPhase += 2.0 * System.Math.PI * bassFreq / sampleRate;
                double sawLike = System.Math.Sin(bassPhase) + 0.35 * System.Math.Sin(bassPhase * 2.0) + 0.15 * System.Math.Sin(bassPhase * 3.0);
                bassSample = sawLike * 0.24 * bassEnv * sidechain;
            }
            else if (beatPos >= SpinnerStartBeat)
            {
                bassPhase += 2.0 * System.Math.PI * 110.0 / sampleRate;
                bassSample = System.Math.Sin(bassPhase) * 0.26;
            }

            // Plucky 1/4-beat / 1/2-beat arpeggio in Verse & Chorus
            double arpL = 0.0;
            double arpR = 0.0;
            if (beatPos >= 2.0 && beatPos < 34.0)
            {
                int arpStep = (int)System.Math.Floor(tSec / halfBeatSec);
                double arpFrac = (tSec / halfBeatSec) - arpStep;
                float arpEnv = MathF.Min(1f, (float)(arpFrac / 0.03)) * MathF.Exp((float)(-arpFrac * 3.8));
                float arpFreq = triad[arpStep % triad.Length] * ((arpStep % 8) >= 4 ? 2.0f : 1.0f);
                double arpTone = System.Math.Sin(2.0 * System.Math.PI * arpFreq * tSec) + 0.25 * System.Math.Sin(4.0 * System.Math.PI * arpFreq * tSec);
                float pan = (arpStep & 1) == 0 ? 0.65f : 0.35f;
                float arpGain = beatPos >= 18.0 ? 0.19f : 0.14f;
                arpL = arpTone * arpEnv * arpGain * (1.0f - pan * 0.45f);
                arpR = arpTone * arpEnv * arpGain * (0.55f + pan * 0.45f);
            }

            // Chorus melody lead [18..34 beats]
            double leadSample = 0.0;
            if (beatPos >= 18.0 && beatPos < 34.0)
            {
                int melStep = (int)System.Math.Floor((beatPos - 18.0) / 1.0);
                double melFrac = beatPos - System.Math.Floor(beatPos);
                float melEnv = MathF.Min(1f, (float)(melFrac / 0.04)) * MathF.Exp((float)(-melFrac * 1.4));
                float melFreq = chorusMelody[melStep % chorusMelody.Length];
                leadPhase += 2.0 * System.Math.PI * melFreq / sampleRate;
                leadSample = (0.75 * System.Math.Sin(leadPhase) + 0.25 * System.Math.Sin(leadPhase * 2.0)) * 0.20 * melEnv;
            }

            // Build-up rising sweep [34..36 beats]
            double riserSample = 0.0;
            if (beatPos >= 34.0 && beatPos < 36.0)
            {
                double rProg = (beatPos - 34.0) / 2.0;
                double rFreq = 220.0 + 660.0 * rProg * rProg;
                float whiteL = (float)(rng.NextDouble() * 2.0 - 1.0);
                float whiteR = (float)(rng.NextDouble() * 2.0 - 1.0);
                noiseLpL = noiseLpL * 0.85f + whiteL * 0.15f;
                noiseLpR = noiseLpR * 0.85f + whiteR * 0.15f;
                riserSample = (0.28 * System.Math.Sin(2.0 * System.Math.PI * rFreq * tSec) + 0.14 * (noiseLpL + noiseLpR)) * rProg;
            }

            // Spinner airy shimmer [36..41.33 beats]
            double shimmerL = 0.0;
            double shimmerR = 0.0;
            if (beatPos >= SpinnerStartBeat && tSec <= 19.45)
            {
                double spProg = System.Math.Clamp((tSec - SpinnerStartBeat * beatSec) / 2.5, 0.0, 1.0);
                double vib = 1.0 + 0.004 * System.Math.Sin(2.0 * System.Math.PI * 5.5 * tSec);
                shimmerL = System.Math.Sin(2.0 * System.Math.PI * 880.0 * vib * tSec) * 0.10 * (0.4 + 0.6 * spProg);
                shimmerR = System.Math.Sin(2.0 * System.Math.PI * 1318.5 * vib * tSec) * 0.09 * (0.4 + 0.6 * spProg);
            }

            pcm[f * 2] = (float)((padL + bassSample + arpL + leadSample + riserSample + shimmerL) * globalEnv);
            pcm[f * 2 + 1] = (float)((padR + bassSample + arpR + leadSample + riserSample + shimmerR) * globalEnv);
        }

        // 2. Drums: punchy four-on-the-floor kick, snappy snare/clap on 2 & 4, crisp hi-hats & build-up fill
        for (int b = 2; b < 36; b++)
        {
            double beatTimeSec = b * beatSec;
            AddKick(pcm, sampleRate, beatTimeSec, 0.56f);

            if ((b % 2) == 1 && b < 34)
                AddSnareClap(pcm, sampleRate, beatTimeSec, rng, 0.36f);

            // Off-beat open/closed hi-hat
            if (b >= 4 && b < 34)
                AddHiHat(pcm, sampleRate, beatTimeSec + halfBeatSec, rng, 0.18f);

            // Build-up 1/4-beat snare roll on beats 34 and 35
            if (b >= 34)
            {
                for (int q = 0; q < 4; q++)
                {
                    float rollGain = 0.22f + 0.06f * ((b - 34) * 4 + q);
                    AddSnareClap(pcm, sampleRate, beatTimeSec + q * quarterBeatSec, rng, rollGain);
                }
            }
        }

        // Crash impact on Chorus start (beat 18) and Spinner entry (beat 36)
        AddCrash(pcm, sampleRate, 18.0 * beatSec, rng, 0.35f);
        AddCrash(pcm, sampleRate, SpinnerStartBeat * beatSec, rng, 0.42f);

        // 3. Master soft tanh limiter so output stays strictly finite in [-1, 1] with peak ~0.85
        for (int i = 0; i < pcm.Length; i++)
        {
            float s = pcm[i];
            if (!float.IsFinite(s))
                s = 0f;
            pcm[i] = MathF.Tanh(s * 1.15f) * 0.88f;
        }

        return pcm;
    }

    private static void AddKick(float[] pcm, int sampleRate, double startSec, float gain)
    {
        int startFrame = (int)System.Math.Round(startSec * sampleRate);
        int len = (int)(0.16 * sampleRate);
        int totalFrames = pcm.Length / 2;
        double phase = 0.0;

        for (int i = 0; i < len && startFrame + i < totalFrames; i++)
        {
            double t = (double)i / sampleRate;
            double freq = 48.0 + 115.0 * System.Math.Exp(-t / 0.022);
            phase += 2.0 * System.Math.PI * freq / sampleRate;
            float env = (float)(System.Math.Min(1.0, t / 0.0015) * System.Math.Exp(-t / 0.055));
            float s = (float)(System.Math.Sin(phase) * env * gain);
            int idx = (startFrame + i) * 2;
            pcm[idx] += s;
            pcm[idx + 1] += s;
        }
    }

    private static void AddSnareClap(float[] pcm, int sampleRate, double startSec, Random rng, float gain)
    {
        int startFrame = (int)System.Math.Round(startSec * sampleRate);
        int len = (int)(0.13 * sampleRate);
        int totalFrames = pcm.Length / 2;
        float prevL = 0f, prevR = 0f;

        for (int i = 0; i < len && startFrame + i < totalFrames; i++)
        {
            double t = (double)i / sampleRate;
            float env = (float)(System.Math.Min(1.0, t / 0.002) * System.Math.Exp(-t / 0.038));
            double body = System.Math.Sin(2.0 * System.Math.PI * 195.0 * t) * System.Math.Exp(-t / 0.020);
            float wL = (float)(rng.NextDouble() * 2.0 - 1.0);
            float wR = (float)(rng.NextDouble() * 2.0 - 1.0);
            float hpL = wL - 0.78f * prevL;
            float hpR = wR - 0.78f * prevR;
            prevL = wL;
            prevR = wR;

            int idx = (startFrame + i) * 2;
            pcm[idx] += (float)((0.40 * body + 0.60 * hpL) * env * gain);
            pcm[idx + 1] += (float)((0.40 * body + 0.60 * hpR) * env * gain);
        }
    }

    private static void AddHiHat(float[] pcm, int sampleRate, double startSec, Random rng, float gain)
    {
        int startFrame = (int)System.Math.Round(startSec * sampleRate);
        int len = (int)(0.05 * sampleRate);
        int totalFrames = pcm.Length / 2;
        float prev = 0f;

        for (int i = 0; i < len && startFrame + i < totalFrames; i++)
        {
            double t = (double)i / sampleRate;
            float env = (float)System.Math.Exp(-t / 0.012);
            float w = (float)(rng.NextDouble() * 2.0 - 1.0);
            float hp = w - 0.90f * prev;
            prev = w;
            float s = hp * env * gain;
            int idx = (startFrame + i) * 2;
            pcm[idx] += s * 0.9f;
            pcm[idx + 1] += s * 1.1f;
        }
    }

    private static void AddCrash(float[] pcm, int sampleRate, double startSec, Random rng, float gain)
    {
        int startFrame = (int)System.Math.Round(startSec * sampleRate);
        int len = (int)(0.75 * sampleRate);
        int totalFrames = pcm.Length / 2;
        float prevL = 0f, prevR = 0f;

        for (int i = 0; i < len && startFrame + i < totalFrames; i++)
        {
            double t = (double)i / sampleRate;
            float env = (float)(System.Math.Min(1.0, t / 0.005) * System.Math.Exp(-t / 0.24));
            float wL = (float)(rng.NextDouble() * 2.0 - 1.0);
            float wR = (float)(rng.NextDouble() * 2.0 - 1.0);
            float hpL = wL - 0.85f * prevL;
            float hpR = wR - 0.85f * prevR;
            prevL = wL;
            prevR = wR;

            int idx = (startFrame + i) * 2;
            pcm[idx] += hpL * env * gain;
            pcm[idx + 1] += hpR * env * gain;
        }
    }

    private static float[] ComputeWaveformPeaks(float[] stereoPcm, int bucketCount)
    {
        int totalFrames = stereoPcm.Length / 2;
        var peaks = new float[bucketCount];
        if (totalFrames == 0)
            return peaks;

        float maxPeak = 0f;
        for (int b = 0; b < bucketCount; b++)
        {
            int f0 = (int)((long)b * totalFrames / bucketCount);
            int f1 = (int)((long)(b + 1) * totalFrames / bucketCount);
            float bucketMax = 0f;
            for (int f = f0; f < f1; f++)
            {
                float mono = 0.5f * (MathF.Abs(stereoPcm[f * 2]) + MathF.Abs(stereoPcm[f * 2 + 1]));
                if (mono > bucketMax)
                    bucketMax = mono;
            }
            peaks[b] = bucketMax;
            if (bucketMax > maxPeak)
                maxPeak = bucketMax;
        }

        if (maxPeak > 1e-6f)
        {
            for (int b = 0; b < bucketCount; b++)
                peaks[b] = System.Math.Clamp(peaks[b] / maxPeak, 0f, 1f);
        }

        return peaks;
    }
}
