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

        double impulseHighSum = 0.0;
        double midHighSum = 0.0;
        for (double tSec = 0.5; tSec <= 5.0; tSec += 0.5)
        {
            int impulseFrame = (int)System.Math.Round(tSec * 1000.0 / features.FrameDurationMs);
            impulseHighSum += MaxAround(features.HighFlux, impulseFrame, windowFrames);
            int midFrame = (int)System.Math.Round((tSec + 0.25) * 1000.0 / features.FrameDurationMs);
            midHighSum += MeanAround(features.HighFlux, midFrame, windowFrames);
        }

        double meanImpulseHigh = impulseHighSum / impulseCount;
        double meanMidHigh = midHighSum / midCount;
        Assert.True(meanImpulseHigh >= 3.0 * System.Math.Max(meanMidHigh, 1e-6),
            $"Expected impulse HighFlux ({meanImpulseHigh:F4}) >= 3x mid-interval ({meanMidHigh:F4}).");

        // HarmonicSustain must stay high and smooth, and HarmonicCentroidHz near 440 Hz between impulses
        var betweenSustain = new List<float>();
        var betweenCentroids = new List<float>();
        for (double tSec = 0.5; tSec <= 5.0; tSec += 0.5)
        {
            int startF = (int)System.Math.Round((tSec + 0.12) * 1000.0 / features.FrameDurationMs);
            int endF = (int)System.Math.Round((tSec + 0.38) * 1000.0 / features.FrameDurationMs);
            for (int f = System.Math.Max(0, startF); f <= System.Math.Min(features.FrameCount - 1, endF); f++)
            {
                betweenSustain.Add(features.HarmonicSustain[f]);
                betweenCentroids.Add(features.HarmonicCentroidHz[f]);
            }
        }

        double sustainMean = betweenSustain.Average();
        Assert.True(sustainMean > 0.4, $"Expected HarmonicSustain mean > 0.4, got {sustainMean:F4}");

        double sustainVariance = betweenSustain.Select(v => (v - sustainMean) * (v - sustainMean)).Average();
        Assert.True(System.Math.Sqrt(sustainVariance) < 0.15,
            $"Expected smooth HarmonicSustain between impulses, got stddev {System.Math.Sqrt(sustainVariance):F4}");

        double centroidMean = betweenCentroids.Average();
        Assert.InRange(centroidMean, 400.0, 480.0);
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
            Assert.All(features.HarmonicCentroidHz, c => Assert.Equal(800f, c));
            Assert.All(features.MacroEnergy2s, e => Assert.Equal(0f, e));
            Assert.All(features.MacroEnergy8s, e => Assert.Equal(0f, e));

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

        int verseStart = (int)System.Math.Round(2000.0 / features.FrameDurationMs);
        int verseEnd = (int)System.Math.Round(6000.0 / features.FrameDurationMs);
        int chorusStart = (int)System.Math.Round(15000.0 / features.FrameDurationMs);
        int chorusEnd = (int)System.Math.Round(20000.0 / features.FrameDurationMs);

        double verseMean2s = SliceMean(features.MacroEnergy2s, verseStart, verseEnd);
        double chorusMean2s = SliceMean(features.MacroEnergy2s, chorusStart, chorusEnd);
        double verseMean8s = SliceMean(features.MacroEnergy8s, verseStart, verseEnd);
        double chorusMean8s = SliceMean(features.MacroEnergy8s, chorusStart, chorusEnd);

        Assert.InRange(chorusMean2s, 0.5, 1.0);
        Assert.InRange(chorusMean8s, 0.5, 1.0);
        Assert.True(chorusMean2s >= 2.0 * verseMean2s,
            $"Expected chorus MacroEnergy2s ({chorusMean2s:F3}) >= 2x verse ({verseMean2s:F3})");
        Assert.True(chorusMean8s >= 2.0 * verseMean8s,
            $"Expected chorus MacroEnergy8s ({chorusMean8s:F3}) >= 2x verse ({verseMean8s:F3})");
    }

    [Fact]
    public void SpectralAnalyzer_MelodyFlux_DetectsHarmonicPitchShifts()
    {
        float[] samples = new float[SampleRate * 6];
        for (int n = 0; n < samples.Length; n++)
        {
            double t = (double)n / SampleRate;
            float freq = t < 2.0 ? 261.63f : (t < 4.0 ? 523.25f : 880.0f);
            samples[n] = 0.4f * MathF.Sin(2f * MathF.PI * freq * n / SampleRate);
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        int shift1Frame = (int)System.Math.Round(2000.0 / features.FrameDurationMs);
        int shift2Frame = (int)System.Math.Round(4000.0 / features.FrameDurationMs);
        int steadyFrame = (int)System.Math.Round(1000.0 / features.FrameDurationMs);

        float shift1Peak = MaxAround(features.MelodyFlux, shift1Frame, 4);
        float shift2Peak = MaxAround(features.MelodyFlux, shift2Frame, 4);
        double steadyMean = MeanAround(features.MelodyFlux, steadyFrame, 6);

        Assert.True(shift1Peak >= 3.0 * System.Math.Max(steadyMean, 1e-6),
            $"Expected MelodyFlux spike at 2.0s pitch shift ({shift1Peak:F4}) >= 3x steady ({steadyMean:F4})");
        Assert.True(shift2Peak >= 3.0 * System.Math.Max(steadyMean, 1e-6),
            $"Expected MelodyFlux spike at 4.0s pitch shift ({shift2Peak:F4}) >= 3x steady ({steadyMean:F4})");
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

    [Fact]
    public void TempoDetector_ThreeTempoSections_110To140To110_EmitsThreeValidTimingPoints()
    {
        float[] samples = new float[SampleRate * 36];
        AddClickTrack(samples, SampleRate, 150.0, 11800.0, 60000.0 / 110.0, seed: 701);
        AddClickTrack(samples, SampleRate, 12000.0, 23800.0, 60000.0 / 140.0, seed: 702);
        AddClickTrack(samples, SampleRate, 24000.0, 35800.0, 60000.0 / 110.0, seed: 703);

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.True(result.TimingPoints.Count >= 3,
            $"Expected >= 3 timing points for 110->140->110 BPM track, got {result.TimingPoints.Count}");
        for (int i = 1; i < result.TimingPoints.Count; i++)
        {
            Assert.True(result.TimingPoints[i].StartTimeMs > result.TimingPoints[i - 1].StartTimeMs);
        }

        Assert.InRange(result.TimingPoints[0].Bpm, 108.0, 112.0);
        Assert.Contains(result.TimingPoints, tp => tp.Bpm >= 138.0 && tp.Bpm <= 142.0);
        Assert.InRange(result.TimingPoints[^1].Bpm, 108.0, 112.0);
    }

    [Fact]
    public void TempoDetector_Compact24sMultiShift_DoesNotThrowArgumentExceptionFromClamp()
    {
        // Tight multi-shift geometry where split 1 around 12.5s and tail window [15s, 24s]
        // previously caused segStart + 6000 > durationMs - 6000 in Math.Clamp.
        float[] samples = new float[SampleRate * 24];
        AddClickTrack(samples, SampleRate, 120.0, 12300.0, 60000.0 / 110.0, seed: 801);
        AddClickTrack(samples, SampleRate, 12500.0, 17800.0, 60000.0 / 150.0, seed: 802);
        AddClickTrack(samples, SampleRate, 18000.0, 23800.0, 60000.0 / 110.0, seed: 803);

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.NotEmpty(result.TimingPoints);
        for (int i = 1; i < result.TimingPoints.Count; i++)
        {
            Assert.True(result.TimingPoints[i].StartTimeMs > result.TimingPoints[i - 1].StartTimeMs);
        }
        Assert.All(result.TimingPoints, tp => Assert.InRange(tp.Bpm, 70.0, 200.0));
    }

    [Fact]
    public void TempoDetector_ThirtyTwoSecondFourShiftGeometry_DoesNotThrowArgumentExceptionFromClamp()
    {
        // Split 1 near 9s, split 2 near 21s (> 32 - 2*6 = 20s), followed by a tail shift on [25s, 32s].
        float[] samples = new float[SampleRate * 32];
        AddClickTrack(samples, SampleRate, 100.0, 8800.0, 60000.0 / 110.0, seed: 811);
        AddClickTrack(samples, SampleRate, 9000.0, 20800.0, 60000.0 / 145.0, seed: 812);
        AddClickTrack(samples, SampleRate, 21000.0, 26300.0, 60000.0 / 110.0, seed: 813);
        AddClickTrack(samples, SampleRate, 26500.0, 31800.0, 60000.0 / 155.0, seed: 814);

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.NotEmpty(result.TimingPoints);
        for (int i = 1; i < result.TimingPoints.Count; i++)
        {
            Assert.True(result.TimingPoints[i].StartTimeMs > result.TimingPoints[i - 1].StartTimeMs);
        }
        Assert.All(result.TimingPoints, tp => Assert.InRange(tp.Bpm, 70.0, 200.0));
    }

    [Fact]
    public void TempoDetector_SilentIntroBefore110To150Shift_DoesNotEmitPhantomIntroTransition()
    {
        // 10s silent intro -> 10s @ 110 BPM -> 16s @ 150 BPM (so globalBpm ~ 150 BPM)
        float[] samples = new float[SampleRate * 36];
        AddClickTrack(samples, SampleRate, 10100.0, 19800.0, 60000.0 / 110.0, seed: 901);
        AddClickTrack(samples, SampleRate, 20000.0, 35800.0, 60000.0 / 150.0, seed: 902);

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.True(result.TimingPoints.Count >= 2,
            $"Expected >= 2 timing points, got {result.TimingPoints.Count}");
        Assert.InRange(result.TimingPoints[0].Bpm, 108.0, 112.0);
        Assert.InRange(result.TimingPoints[^1].Bpm, 148.0, 152.0);
        Assert.DoesNotContain(result.TimingPoints, tp => tp.StartTimeMs < 10000.0 && tp.Bpm > 130.0);
    }

    [Fact]
    public void TempoDetector_SilentIntroBeforeGradualDrift_DoesNotEmitPhantomIntroSegment()
    {
        // 10s silent intro -> 26s gradual drift 118 -> 134 BPM (globalBpm ~ 126)
        float[] samples = new float[SampleRate * 36];
        var rng = new Random(909);
        int clickLen = (int)(0.008 * SampleRate);

        double tMs = 10100.0;
        while (tMs < 35800.0)
        {
            double frac = System.Math.Clamp((tMs - 10000.0) / 26000.0, 0.0, 1.0);
            double localBpm = 118.0 + frac * (134.0 - 118.0);
            int startSample = (int)System.Math.Round(tMs * SampleRate / 1000.0);
            for (int i = 0; i < clickLen && startSample + i < samples.Length; i++)
            {
                float env = MathF.Exp(-i / (0.002f * SampleRate));
                float punch = MathF.Sin(2f * MathF.PI * 85f * i / SampleRate);
                float snap = (float)(rng.NextDouble() * 2.0 - 1.0);
                samples[startSample + i] += 0.85f * env * (0.6f * punch + 0.4f * snap);
            }
            tMs += 60000.0 / localBpm;
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.True(result.TimingPoints.Count >= 2);
        Assert.InRange(result.TimingPoints[0].Bpm, 116.0, 122.0);
        Assert.True(result.TimingPoints[^1].Bpm > result.TimingPoints[0].Bpm + 4.0,
            $"Expected rising BPM after silent intro, got {result.TimingPoints[0].Bpm:F2} -> {result.TimingPoints[^1].Bpm:F2}");
    }

    private static double SliceMean(float[] values, int start, int end)
    {
        int s = System.Math.Clamp(start, 0, values.Length - 1);
        int e = System.Math.Clamp(end, s, values.Length - 1);
        double sum = 0.0;
        for (int i = s; i <= e; i++)
        {
            sum += values[i];
        }
        return sum / (e - s + 1);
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

    [Fact]
    public void TempoDetector_Fast185Bpm60sTrack_ResolvesTrueTempoWithoutSubharmonicSplit()
    {
        const double targetBpm = 184.6;
        const double beatMs = 60000.0 / targetBpm;
        const double offsetMs = 364.0;
        const int durationSec = 60;

        float[] samples = new float[SampleRate * durationSec];
        var rng = new Random(77);

        for (int beat = 0; offsetMs + beat * beatMs < durationSec * 1000.0 - 400.0; beat++)
        {
            double t = offsetMs + beat * beatMs;
            if (beat % 2 == 0)
                AddSynthKick(samples, SampleRate, t, 0.95f);
            else
                AddSynthSnare(samples, SampleRate, t, 0.85f, rng);

            AddSynthSnare(samples, SampleRate, t + 0.5 * beatMs, 0.35f, rng);
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures features = analyzer.Analyze(samples, SampleRate);

        var detector = new TempoDetector();
        TempoAnalysisResult result = detector.Detect(features);

        Assert.Single(result.TimingPoints);
        Assert.True(System.Math.Abs(result.PrimaryBpm - targetBpm) < 0.5,
            $"Expected PrimaryBpm near {targetBpm:F2} (not 123 BPM subharmonic), got {result.PrimaryBpm:F4}");
    }

    [Fact]
    public void TempoDetector_BrazilianFunk332Groove_LocksTempoAndCapturesSyncopations()
    {
        const double targetBpm = 129.2;
        const double beatMs = 60000.0 / targetBpm;
        const double offsetMs = 240.0;
        const int durationSec = 60;

        float[] samples = new float[SampleRate * durationSec];
        for (int bar = 0; offsetMs + bar * 4.0 * beatMs < durationSec * 1000.0 - 500.0; bar++)
        {
            double barStart = offsetMs + bar * 4.0 * beatMs;
            for (int half = 0; half < 2; half++)
            {
                double b = barStart + half * 2.0 * beatMs;
                AddSynthKick(samples, SampleRate, b, 1.0f);
                AddSynthKick(samples, SampleRate, b + 0.75 * beatMs, 0.90f);
                AddSynthKick(samples, SampleRate, b + 1.50 * beatMs, 0.92f);
            }
        }

        var pipeline = new BeatmapGeneratorPipeline();
        BeatmapGenerationResult gen = pipeline.GenerateFromMonoPcm(samples, SampleRate, seed: 42);

        Assert.Single(gen.Tempo.TimingPoints);
        Assert.True(System.Math.Abs(gen.Tempo.PrimaryBpm - targetBpm) < 0.15,
            $"Expected PrimaryBpm near {targetBpm:F2}, got {gen.Tempo.PrimaryBpm:F4}");

        // Verify drift stays < 12ms across the full 60-second groove
        var tp = gen.Tempo.TimingPoints[0];
        double qStep = tp.BeatLengthMs * 0.25;
        double checkEnd = offsetMs + 110.0 * beatMs;
        double kEnd = System.Math.Round((checkEnd - tp.StartTimeMs) / qStep);
        double endErr = System.Math.Abs((tp.StartTimeMs + kEnd * qStep) - checkEnd);
        Assert.True(endErr < 12.0, $"Expected < 12ms end-of-track error, got {endErr:F2}ms");

        // Verify Normal difficulty captures the signature 3/4-beat Brazilian Funk syncopations
        var normalObjs = gen.Beatmaps[OsuDaShopee.Core.Beatmaps.DifficultyPreset.Normal].Objects;
        int sync34Count = normalObjs.Count(o =>
        {
            double q = System.Math.Round((o.StartTimeMs - offsetMs) / (beatMs * 0.25));
            int mod = ((int)q % 4 + 4) % 4;
            return mod == 3 && System.Math.Abs(o.StartTimeMs - (offsetMs + q * beatMs * 0.25)) < 25.0;
        });
        Assert.True(sync34Count >= 40, $"Expected Normal to capture >= 40 3/4-beat Funk syncopations, got {sync34Count}");
    }

    [Fact]
    public void SpectralAnalyzer_VocalFlux_DetectsMelodicSyllableOnsets()
    {
        const double durationSec = 4.0;
        var samples = new float[(int)(durationSec * SampleRate)];

        // Synthesize 4 distinct vocal/lead-melody syllables switching pitch every 0.75s (523Hz -> 659Hz -> 784Hz -> 1046Hz)
        double[] freqs = [523.25, 659.25, 783.99, 1046.50];
        for (int s = 0; s < freqs.Length; s++)
        {
            int start = (int)((0.5 + s * 0.75) * SampleRate);
            int len = (int)(0.65 * SampleRate);
            for (int i = 0; i < len && start + i < samples.Length; i++)
            {
                double t = (double)i / SampleRate;
                double env = (1.0 - System.Math.Exp(-t * 80.0)) * System.Math.Exp(-t * 1.2);
                samples[start + i] += (float)(0.5 * env * (System.Math.Sin(2.0 * System.Math.PI * freqs[s] * t) + 0.4 * System.Math.Sin(4.0 * System.Math.PI * freqs[s] * t)));
            }
        }

        var analyzer = new SpectralAnalyzer();
        SpectralFeatures feat = analyzer.Analyze(samples, SampleRate);

        Assert.Equal(feat.FrameCount, feat.VocalFlux.Length);
        Assert.All(feat.VocalFlux, v => Assert.True(float.IsFinite(v) && v >= 0f));

        // Each syllable onset should produce a clear VocalFlux spike > 3x mid-syllable steady state
        double onsetPeakSum = 0.0;
        double steadySum = 0.0;
        for (int s = 0; s < freqs.Length; s++)
        {
            int onsetFrame = (int)System.Math.Round((500.0 + s * 750.0) / feat.FrameDurationMs);
            int steadyFrame = (int)System.Math.Round((850.0 + s * 750.0) / feat.FrameDurationMs);
            onsetPeakSum += MaxAround(feat.VocalFlux, onsetFrame, 4);
            steadySum += MeanAround(feat.VocalFlux, steadyFrame, 3);
        }

        Assert.True(onsetPeakSum > 3.0 * System.Math.Max(steadySum, 1e-4),
            $"Expected VocalFlux onset peaks ({onsetPeakSum:F3}) > 3x steady vocal sustain ({steadySum:F3}).");
    }

    private static void AddSynthKick(float[] buf, int sr, double timeMs, float amp)
    {
        int startIdx = (int)System.Math.Round(timeMs * sr / 1000.0);
        int len = (int)(0.13 * sr);
        for (int i = 0; i < len && startIdx + i < buf.Length; i++)
        {
            if (startIdx + i < 0) continue;
            double t = (double)i / sr;
            double freq = 52.0 + 130.0 * System.Math.Exp(-t * 38.0);
            double env = System.Math.Exp(-t * 24.0) * (1.0 - System.Math.Exp(-t * 900.0));
            double click = i < 60 ? 0.45 * System.Math.Exp(-i / 18.0) * System.Math.Sin(2.0 * System.Math.PI * 1600.0 * t) : 0.0;
            buf[startIdx + i] += amp * (float)(env * System.Math.Sin(2.0 * System.Math.PI * freq * t) + click);
        }
    }

    private static void AddSynthSnare(float[] buf, int sr, double timeMs, float amp, Random rng)
    {
        int startIdx = (int)System.Math.Round(timeMs * sr / 1000.0);
        int len = (int)(0.10 * sr);
        for (int i = 0; i < len && startIdx + i < buf.Length; i++)
        {
            if (startIdx + i < 0) continue;
            double t = (double)i / sr;
            double env = System.Math.Exp(-t * 32.0) * (1.0 - System.Math.Exp(-t * 1100.0));
            double body = 0.5 * System.Math.Sin(2.0 * System.Math.PI * 210.0 * t);
            double noise = (rng.NextDouble() * 2.0 - 1.0) * 0.8;
            buf[startIdx + i] += amp * (float)(env * (body + noise));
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
