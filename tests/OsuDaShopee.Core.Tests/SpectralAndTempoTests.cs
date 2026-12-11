using OsuDaShopee.Core.Generator;

namespace OsuDaShopee.Core.Tests;

public class SpectralAndTempoTests
{
    private const int SampleRate = 44100;

    [Fact]
    public void SpectralAnalyzer_SeparatesSineAndImpulsesViaHpss()
    {
        const double durationSec = 6.0;
        int sampleCount = (int)(durationSec * SampleRate);
        float[] samples = new float[sampleCount];

        // Steady 440 Hz harmonic tone
        for (int n = 0; n < sampleCount; n++)
        {
            samples[n] = 0.35f * MathF.Sin(2f * MathF.PI * 440f * n / SampleRate);
        }

        // Sharp 5 ms broadband/low-mid impulses every 500 ms (t = 0.5, 1.0, ..., 5.5 s)
        var rng = new Random(42);
        int impulseLen = (int)(0.005 * SampleRate);
        for (double tSec = 0.5; tSec <= 5.5; tSec += 0.5)
        {
            int start = (int)System.Math.Round(tSec * SampleRate);
            for (int i = 0; i < impulseLen && start + i < sampleCount; i++)
            {
                float env = MathF.Exp(-i / (0.0015f * SampleRate));
                float lowMid = MathF.Sin(2f * MathF.PI * 95f * i / SampleRate);
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                samples[start + i] += 0.8f * env * (0.5f * lowMid + 0.5f * noise);
            }
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        Assert.Equal(SampleRate, features.SampleRate);
        Assert.Equal(SpectralAnalyzer.HopSize, features.HopSize);
        Assert.True(features.FrameCount > 400);
        Assert.Equal(features.FrameCount, features.KickFlux.Length);
        Assert.Equal(features.FrameCount, features.SnareFlux.Length);
        Assert.Equal(features.FrameCount, features.HarmonicSustain.Length);

        int windowFrames = 3; // ~35 ms tolerance around event timestamps
        double impulseKickSum = 0.0;
        double impulseSnareSum = 0.0;
        double midKickSum = 0.0;
        double midSnareSum = 0.0;
        int impulseCount = 0;
        int midCount = 0;

        for (double tSec = 0.5; tSec <= 5.0; tSec += 0.5)
        {
            int impulseFrame = (int)System.Math.Round(tSec * 1000.0 / features.FrameDurationMs);
            impulseKickSum += MaxAround(features.KickFlux, impulseFrame, windowFrames);
            impulseSnareSum += MaxAround(features.SnareFlux, impulseFrame, windowFrames);
            impulseCount++;

            int midFrame = (int)System.Math.Round((tSec + 0.25) * 1000.0 / features.FrameDurationMs);
            midKickSum += MeanAround(features.KickFlux, midFrame, windowFrames);
            midSnareSum += MeanAround(features.SnareFlux, midFrame, windowFrames);
            midCount++;
        }

        double meanImpulseKick = impulseKickSum / impulseCount;
        double meanMidKick = midKickSum / midCount;
        double meanImpulseSnare = impulseSnareSum / impulseCount;
        double meanMidSnare = midSnareSum / midCount;

        Assert.True(meanImpulseKick >= 3.0 * System.Math.Max(meanMidKick, 1e-6),
            $"Expected impulse KickFlux ({meanImpulseKick:F4}) >= 3x mid-interval ({meanMidKick:F4}).");
        Assert.True(meanImpulseSnare >= 3.0 * System.Math.Max(meanMidSnare, 1e-6),
            $"Expected impulse SnareFlux ({meanImpulseSnare:F4}) >= 3x mid-interval ({meanMidSnare:F4}).");

        // HarmonicSustain must stay high and smooth between impulses
        var betweenSustain = new List<float>();
        for (double tSec = 0.5; tSec <= 5.0; tSec += 0.5)
        {
            int startF = (int)System.Math.Round((tSec + 0.12) * 1000.0 / features.FrameDurationMs);
            int endF = (int)System.Math.Round((tSec + 0.38) * 1000.0 / features.FrameDurationMs);
            for (int f = System.Math.Max(0, startF); f <= System.Math.Min(features.FrameCount - 1, endF); f++)
            {
                betweenSustain.Add(features.HarmonicSustain[f]);
            }
        }

        double sustainMean = betweenSustain.Average();
        Assert.True(sustainMean > 0.4, $"Expected HarmonicSustain mean > 0.4, got {sustainMean:F4}");

        double sustainVariance = betweenSustain.Select(v => (v - sustainMean) * (v - sustainMean)).Average();
        Assert.True(System.Math.Sqrt(sustainVariance) < 0.15,
            $"Expected smooth HarmonicSustain between impulses, got stddev {System.Math.Sqrt(sustainVariance):F4}");
    }

    [Fact]
    public void TempoDetector_Steady128BpmWith150msOffset_ConsolidatesSingleTimingPoint()
    {
        const double targetBpm = 128.0;
        const double periodMs = 60000.0 / targetBpm; // 468.75 ms
        const double offsetMs = 150.0;

        float[] samples = new float[SampleRate * 24];
        AddClickTrack(samples, SampleRate, offsetMs, 23800.0, periodMs, seed: 101);

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.Single(result.TimingPoints);
        Assert.True(System.Math.Abs(result.PrimaryBpm - targetBpm) < 0.5,
            $"Expected PrimaryBpm near {targetBpm}, got {result.PrimaryBpm:F4}");

        double startMs = result.TimingPoints[0].StartTimeMs;
        double mod = ((startMs - offsetMs) % periodMs + periodMs) % periodMs;
        double phaseErrorMs = System.Math.Min(mod, periodMs - mod);

        Assert.True(phaseErrorMs < 12.0,
            $"Expected phase distance < 12.0 ms from {offsetMs} ms mod {periodMs} ms, got {phaseErrorMs:F2} ms (StartTimeMs={startMs:F2})");
    }

    [Fact]
    public void TempoDetector_StepChange110To150Bpm_EmitsMultipleTimingPoints()
    {
        const double bpm1 = 110.0;
        const double bpm2 = 150.0;
        double period1 = 60000.0 / bpm1;
        double period2 = 60000.0 / bpm2;

        float[] samples = new float[SampleRate * 40];
        AddClickTrack(samples, SampleRate, 180.0, 19800.0, period1, seed: 202);
        AddClickTrack(samples, SampleRate, 20000.0, 39800.0, period2, seed: 303);

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.True(result.TimingPoints.Count >= 2,
            $"Expected >= 2 timing points on 110->150 BPM shift, got {result.TimingPoints.Count}");

        for (int i = 1; i < result.TimingPoints.Count; i++)
        {
            Assert.True(result.TimingPoints[i].StartTimeMs > result.TimingPoints[i - 1].StartTimeMs,
                "TimingPoints must be sorted in strictly increasing StartTimeMs order.");
        }

        Assert.InRange(result.TimingPoints[0].Bpm, bpm1 - 2.0, bpm1 + 2.0);
        Assert.InRange(result.TimingPoints[^1].Bpm, bpm2 - 2.0, bpm2 + 2.0);
        Assert.True(result.MinBpm <= bpm1 + 2.0 && result.MaxBpm >= bpm2 - 2.0);
    }

    [Fact]
    public void SpectralAndTempo_SilentOrShortClip_DoesNotThrowOrEmitNaN()
    {
        float[] silence2s = new float[SampleRate * 2];
        float[] dc3s = new float[SampleRate * 3];
        Array.Fill(dc3s, 1e-5f);

        var analyzer = new SpectralAnalyzer();
        var detector = new TempoDetector();

        foreach (float[] clip in new[] { silence2s, dc3s })
        {
            SpectralFeatures features = analyzer.Analyze(clip, SampleRate);
            AssertAllFinite(features);

            TempoAnalysisResult tempo = detector.Detect(features);
            Assert.NotEmpty(tempo.TimingPoints);
            Assert.Equal(120.0, tempo.PrimaryBpm);
            Assert.Equal(120.0, tempo.TimingPoints[0].Bpm);
            Assert.True(double.IsFinite(tempo.MinBpm) && double.IsFinite(tempo.MaxBpm));
            Assert.All(tempo.BeatTimesMs, t => Assert.True(double.IsFinite(t)));
        }
    }

    [Fact]
    public void SpectralAndTempo_EmptyAndNonFiniteSamples_HandledGracefully()
    {
        float[] hostile = new float[1024];
        hostile[10] = float.NaN;
        hostile[20] = float.PositiveInfinity;
        hostile[30] = float.NegativeInfinity;

        var analyzer = new SpectralAnalyzer();
        var detector = new TempoDetector();

        foreach (float[] clip in new[] { Array.Empty<float>(), hostile })
        {
            SpectralFeatures features = analyzer.Analyze(clip, SampleRate);
            Assert.True(features.FrameCount >= 1);
            AssertAllFinite(features);

            TempoAnalysisResult tempo = detector.Detect(features);
            Assert.NotEmpty(tempo.TimingPoints);
            Assert.Equal(120.0, tempo.PrimaryBpm);
        }
    }

    [Fact]
    public void SpectralAnalyzer_ChorusPreviewTimeMs_FindsHighEnergyClimaxWithinClampedBounds()
    {
        const double durationSec = 30.0;
        float[] samples = new float[(int)(durationSec * SampleRate)];

        // Quiet verse background
        for (int n = 0; n < samples.Length; n++)
        {
            samples[n] = 0.05f * MathF.Sin(2f * MathF.PI * 220f * n / SampleRate);
        }

        // Loud chorus plateau from 14s to 21s (inside [4.5s, 22.5s] clamp window)
        int start = 14 * SampleRate;
        int end = 21 * SampleRate;
        for (int n = start; n < end; n++)
        {
            samples[n] += 0.65f * MathF.Sin(2f * MathF.PI * 440f * n / SampleRate);
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        Assert.InRange(features.ChorusPreviewTimeMs, 0.15 * features.DurationMs - 1e-3, 0.75 * features.DurationMs + 1e-3);
        Assert.InRange(features.ChorusPreviewTimeMs, 12000.0, 22500.0);
    }

    [Fact]
    public void TempoDetector_SteadyFractional137_45Bpm_SubHundredthBpmPrecision()
    {
        const double targetBpm = 137.45;
        double periodMs = 60000.0 / targetBpm;
        const double offsetMs = 212.0;

        float[] samples = new float[SampleRate * 30];
        AddClickTrack(samples, SampleRate, offsetMs, 29800.0, periodMs, seed: 404);

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.Single(result.TimingPoints);
        Assert.True(System.Math.Abs(result.PrimaryBpm - targetBpm) < 0.01,
            $"Expected sub-0.01 BPM precision near {targetBpm}, got {result.PrimaryBpm:F5}");

        double mod = ((result.TimingPoints[0].StartTimeMs - offsetMs) % periodMs + periodMs) % periodMs;
        double phaseErrorMs = System.Math.Min(mod, periodMs - mod);
        Assert.True(phaseErrorMs < 10.0,
            $"Expected first-beat alignment < 10.0 ms, got {phaseErrorMs:F2} ms");
    }

    [Fact]
    public void TempoDetector_FourOnFloorWithOffbeatHiHats150Bpm_ResolvesOctaveAndConsolidates()
    {
        const double targetBpm = 150.0;
        double periodMs = 60000.0 / targetBpm; // 400.0 ms
        const double offsetMs = 100.0;

        float[] samples = new float[SampleRate * 24];
        var rng = new Random(505);
        int beatIdx = 0;
        for (double tMs = offsetMs; tMs < 23800.0; tMs += periodMs, beatIdx++)
        {
            int start = (int)System.Math.Round(tMs * SampleRate / 1000.0);
            bool isKick = (beatIdx % 2) == 0;
            int hitLen = (int)(0.025 * SampleRate);
            for (int i = 0; i < hitLen && start + i < samples.Length; i++)
            {
                float env = MathF.Exp(-i / (0.006f * SampleRate));
                if (isKick)
                    samples[start + i] += 0.8f * env * MathF.Sin(2f * MathF.PI * 75f * i / SampleRate);
                else
                    samples[start + i] += 0.65f * env * (0.4f * MathF.Sin(2f * MathF.PI * 220f * i / SampleRate) + 0.6f * (float)(rng.NextDouble() * 2.0 - 1.0));
            }

            // Quiet 1/2-beat hi-hat on offbeat
            int hatStart = (int)System.Math.Round((tMs + 0.5 * periodMs) * SampleRate / 1000.0);
            int hatLen = (int)(0.010 * SampleRate);
            for (int i = 0; i < hatLen && hatStart + i < samples.Length; i++)
            {
                float env = MathF.Exp(-i / (0.002f * SampleRate));
                samples[hatStart + i] += 0.25f * env * MathF.Sin(2f * MathF.PI * 6500f * i / SampleRate);
            }
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.Single(result.TimingPoints);
        Assert.InRange(result.PrimaryBpm, targetBpm - 0.1, targetBpm + 0.1);
        Assert.True(result.BeatTimesMs.Count >= 50,
            $"Expected tracked beats across 24s at 150 BPM, got {result.BeatTimesMs.Count}");
    }

    [Fact]
    public void TempoDetector_GradualDrift118To134Bpm_EmitsMultipleTimingPoints()
    {
        float[] samples = new float[SampleRate * 32];
        var rng = new Random(606);
        int clickLen = (int)(0.008 * SampleRate);

        double tMs = 120.0;
        while (tMs < 31800.0)
        {
            double frac = System.Math.Clamp(tMs / 32000.0, 0.0, 1.0);
            double localBpm = 118.0 + frac * (134.0 - 118.0);
            double localPeriod = 60000.0 / localBpm;

            int startSample = (int)System.Math.Round(tMs * SampleRate / 1000.0);
            for (int i = 0; i < clickLen && startSample + i < samples.Length; i++)
            {
                float env = MathF.Exp(-i / (0.002f * SampleRate));
                float punch = MathF.Sin(2f * MathF.PI * 85f * i / SampleRate);
                float snap = (float)(rng.NextDouble() * 2.0 - 1.0);
                samples[startSample + i] += 0.85f * env * (0.6f * punch + 0.4f * snap);
            }

            tMs += localPeriod;
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.True(result.TimingPoints.Count >= 2,
            $"Expected >= 2 timing points on gradual 118->134 BPM drift, got {result.TimingPoints.Count}");
        Assert.True(result.TimingPoints[^1].Bpm > result.TimingPoints[0].Bpm + 6.0,
            $"Expected rising BPM across timing points, got {result.TimingPoints[0].Bpm:F2} -> {result.TimingPoints[^1].Bpm:F2}");
    }

    private static void AddClickTrack(float[] samples, int sampleRate, double startMs, double endMs, double periodMs, int seed)
    {
        var rng = new Random(seed);
        int clickLen = (int)(0.008 * sampleRate);
        for (double tMs = startMs; tMs < endMs; tMs += periodMs)
        {
            int startSample = (int)System.Math.Round(tMs * sampleRate / 1000.0);
            for (int i = 0; i < clickLen && startSample + i < samples.Length; i++)
            {
                if (startSample + i < 0) continue;
                float env = MathF.Exp(-i / (0.002f * sampleRate));
                float punch = MathF.Sin(2f * MathF.PI * 85f * i / sampleRate);
                float snap = (float)(rng.NextDouble() * 2.0 - 1.0);
                samples[startSample + i] += 0.85f * env * (0.6f * punch + 0.4f * snap);
            }
        }
    }

    private static float MaxAround(float[] values, int center, int radius)
    {
        int start = System.Math.Max(0, center - radius);
        int end = System.Math.Min(values.Length - 1, center + radius);
        float max = 0f;
        for (int i = start; i <= end; i++)
        {
            if (values[i] > max) max = values[i];
        }
        return max;
    }

    private static double MeanAround(float[] values, int center, int radius)
    {
        int start = System.Math.Max(0, center - radius);
        int end = System.Math.Min(values.Length - 1, center + radius);
        double sum = 0.0;
        int count = 0;
        for (int i = start; i <= end; i++)
        {
            sum += values[i];
            count++;
        }
        return count > 0 ? sum / count : 0.0;
    }

    private static void AssertAllFinite(SpectralFeatures features)
    {
        Assert.True(double.IsFinite(features.FrameDurationMs));
        Assert.True(double.IsFinite(features.DurationMs));
        Assert.True(double.IsFinite(features.ChorusPreviewTimeMs) && features.ChorusPreviewTimeMs >= 0.0);

        float[][] arrays =
        [
            features.KickFlux,
            features.SnareFlux,
            features.HighFlux,
            features.MelodyFlux,
            features.CombinedPercussiveNovelty,
            features.HarmonicCentroidHz,
            features.HarmonicSustain,
            features.MacroEnergy2s,
            features.MacroEnergy8s
        ];

        foreach (float[] arr in arrays)
        {
            Assert.Equal(features.FrameCount, arr.Length);
            foreach (float v in arr)
            {
                Assert.True(float.IsFinite(v), "Found non-finite value in SpectralFeatures.");
            }
        }
    }
}
