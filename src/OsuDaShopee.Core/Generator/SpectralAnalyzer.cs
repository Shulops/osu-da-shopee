using System.Collections.Concurrent;
using NWaves.Transforms;

namespace OsuDaShopee.Core.Generator;

public sealed class SpectralFeatures
{
    public int SampleRate { get; init; }
    public int HopSize { get; init; }
    public double FrameDurationMs { get; init; }
    public int FrameCount { get; init; }
    public double DurationMs { get; init; }
    public float[] KickFlux { get; init; } = Array.Empty<float>();
    public float[] SnareFlux { get; init; } = Array.Empty<float>();
    public float[] HighFlux { get; init; } = Array.Empty<float>();
    public float[] MelodyFlux { get; init; } = Array.Empty<float>();
    public float[] VocalFlux { get; init; } = Array.Empty<float>();
    public float[] CombinedPercussiveNovelty { get; init; } = Array.Empty<float>();
    public float[] HarmonicCentroidHz { get; init; } = Array.Empty<float>();
    public float[] HarmonicSustain { get; init; } = Array.Empty<float>();
    public float[] MacroEnergy2s { get; init; } = Array.Empty<float>();
    public float[] MacroEnergy8s { get; init; } = Array.Empty<float>();
    public double ChorusPreviewTimeMs { get; init; }
}

public sealed class SpectralAnalyzer
{
    public const int FftSize = 2048;
    public const int HopSize = 512;

    private const int BinCount = FftSize / 2 + 1; // 1025 bins (DC..Nyquist)
    private const int HpssKernelSize = 17;
    private const int HpssHalfKernel = HpssKernelSize / 2;
    private const float WienerEps = 1e-9f;
    private const float DefaultCentroidHz = 800f;

    private static readonly float[] HannWindow = BuildHannWindow();

    public SpectralFeatures Analyze(ReadOnlySpan<float> monoSamples, int sampleRate = 44100, Action<float>? onProgress = null)
    {
        if (sampleRate <= 0)
            sampleRate = 44100;

        double frameDurationMs = HopSize * 1000.0 / sampleRate;
        onProgress?.Invoke(0f);

        if (monoSamples.IsEmpty)
        {
            onProgress?.Invoke(1f);
            return CreateSilentFeatures(sampleRate, frameDurationMs, 0.0, 1);
        }

        double durationMs = monoSamples.Length * 1000.0 / sampleRate;
        int frameCount = System.Math.Max(1, (monoSamples.Length + HopSize - 1) / HopSize);

        // Compute global DC offset while checking for finite samples so constant DC signals yield zero false edge flux.
        double dcSum = 0.0;
        int finiteCount = 0;
        for (int i = 0; i < monoSamples.Length; i++)
        {
            float s = monoSamples[i];
            if (float.IsFinite(s))
            {
                dcSum += s;
                finiteCount++;
            }
        }

        float dcOffset = finiteCount > 0 ? (float)(dcSum / finiteCount) : 0f;

        float[] logSpectrogram = new float[frameCount * BinCount];
        float[] frameRms = new float[frameCount];

        ComputeStftAndRms(monoSamples, dcOffset, frameCount, logSpectrogram, frameRms);
        onProgress?.Invoke(0.45f);

        float[] kickFlux = new float[frameCount];
        float[] snareFlux = new float[frameCount];
        float[] highFlux = new float[frameCount];
        float[] melodyFlux = new float[frameCount];
        float[] vocalFlux = new float[frameCount];
        float[] combinedNovelty = new float[frameCount];
        float[] harmonicCentroidHz = new float[frameCount];
        float[] rawHarmonicEnergy = new float[frameCount];

        BandBounds bands = ComputeBandBounds(sampleRate);
        double binHz = (double)sampleRate / FftSize;

        ExtractHpssFeatures(
            logSpectrogram,
            frameCount,
            bands,
            binHz,
            kickFlux,
            snareFlux,
            highFlux,
            melodyFlux,
            vocalFlux,
            combinedNovelty,
            harmonicCentroidHz,
            rawHarmonicEnergy);

        onProgress?.Invoke(0.85f);

        float[] harmonicSustain = BuildHarmonicSustain(rawHarmonicEnergy, frameDurationMs);
        float[] macro2s = BuildMacroEnergy(frameRms, frameDurationMs, 2000.0);
        float[] macro8s = BuildMacroEnergy(frameRms, frameDurationMs, 8000.0);
        double chorusPreviewMs = SelectChorusPreviewTimeMs(macro8s, frameDurationMs, durationMs);

        onProgress?.Invoke(1f);

        return new SpectralFeatures
        {
            SampleRate = sampleRate,
            HopSize = HopSize,
            FrameDurationMs = frameDurationMs,
            FrameCount = frameCount,
            DurationMs = durationMs,
            KickFlux = kickFlux,
            SnareFlux = snareFlux,
            HighFlux = highFlux,
            MelodyFlux = melodyFlux,
            VocalFlux = vocalFlux,
            CombinedPercussiveNovelty = combinedNovelty,
            HarmonicCentroidHz = harmonicCentroidHz,
            HarmonicSustain = harmonicSustain,
            MacroEnergy2s = macro2s,
            MacroEnergy8s = macro8s,
            ChorusPreviewTimeMs = chorusPreviewMs
        };
    }

    private static void ComputeStftAndRms(
        ReadOnlySpan<float> monoSamples,
        float dcOffset,
        int frameCount,
        float[] logSpectrogram,
        float[] frameRms)
    {
        var fft = new RealFft(FftSize);
        float[] frameBuffer = new float[FftSize];
        float[] magBuffer = new float[BinCount];
        int halfFft = FftSize / 2;

        for (int t = 0; t < frameCount; t++)
        {
            int center = t * HopSize;
            int start = center - halfFft;
            double sumSq = 0.0;

            for (int i = 0; i < FftSize; i++)
            {
                int sampleIdx = start + i;
                float sample = 0f;
                if ((uint)sampleIdx < (uint)monoSamples.Length)
                {
                    float raw = monoSamples[sampleIdx];
                    if (float.IsFinite(raw))
                        sample = raw - dcOffset;
                }

                sumSq += (double)sample * sample;
                frameBuffer[i] = sample * HannWindow[i];
            }

            frameRms[t] = (float)System.Math.Sqrt(sumSq / FftSize);
            fft.MagnitudeSpectrum(frameBuffer, magBuffer, normalize: true);

            int rowOffset = t * BinCount;
            for (int f = 0; f < BinCount; f++)
            {
                float mag = magBuffer[f];
                logSpectrogram[rowOffset + f] = mag > 0f && float.IsFinite(mag)
                    ? MathF.Log(1f + 10f * mag)
                    : 0f;
            }
        }
    }

    private static void ExtractHpssFeatures(
        float[] logSpectrogram,
        int frameCount,
        BandBounds bands,
        double binHz,
        float[] kickFlux,
        float[] snareFlux,
        float[] highFlux,
        float[] melodyFlux,
        float[] vocalFlux,
        float[] combinedNovelty,
        float[] harmonicCentroidHz,
        float[] rawHarmonicEnergy)
    {
        if (frameCount < 32)
        {
            ProcessFrameRange(
                0,
                frameCount,
                logSpectrogram,
                frameCount,
                bands,
                binHz,
                kickFlux,
                snareFlux,
                highFlux,
                melodyFlux,
                vocalFlux,
                combinedNovelty,
                harmonicCentroidHz,
                rawHarmonicEnergy);
            return;
        }

        Parallel.ForEach(
            Partitioner.Create(0, frameCount),
            range => ProcessFrameRange(
                range.Item1,
                range.Item2,
                logSpectrogram,
                frameCount,
                bands,
                binHz,
                kickFlux,
                snareFlux,
                highFlux,
                melodyFlux,
                vocalFlux,
                combinedNovelty,
                harmonicCentroidHz,
                rawHarmonicEnergy));
    }

    private static void ProcessFrameRange(
        int rangeStart,
        int rangeEnd,
        float[] logSpectrogram,
        int frameCount,
        BandBounds bands,
        double binHz,
        float[] kickFlux,
        float[] snareFlux,
        float[] highFlux,
        float[] melodyFlux,
        float[] vocalFlux,
        float[] combinedNovelty,
        float[] harmonicCentroidHz,
        float[] rawHarmonicEnergy)
    {
        float[] prevHarmonic = new float[BinCount];
        float[] currHarmonic = new float[BinCount];
        float[] prevPercussive = new float[BinCount];
        float[] currPercussive = new float[BinCount];

        if (rangeStart > 0)
        {
            ComputeSeparatedFrame(logSpectrogram, frameCount, rangeStart - 1, prevHarmonic, prevPercussive);
        }

        for (int t = rangeStart; t < rangeEnd; t++)
        {
            ComputeSeparatedFrame(logSpectrogram, frameCount, t, currHarmonic, currPercussive);

            if (t > 0)
            {
                float kick = HalfWaveFlux(prevPercussive, currPercussive, bands.KickStart, bands.KickEnd);
                float snare = HalfWaveFlux(prevPercussive, currPercussive, bands.SnareStart, bands.SnareEnd);
                float high = HalfWaveFlux(prevPercussive, currPercussive, bands.HighStart, bands.HighEnd);
                float melody = HalfWaveFlux(prevHarmonic, currHarmonic, bands.MelodyStart, bands.MelodyEnd);

                kickFlux[t] = kick;
                snareFlux[t] = snare;
                highFlux[t] = high;
                melodyFlux[t] = melody;
                combinedNovelty[t] = 1.4f * kick + 1.0f * snare + 0.4f * high;

                // Fast vocal & lead-melody syllable flux (300-3500 Hz, 2-frame ~23ms delta weighted by tonal prominence)
                // Captures sung syllable attacks & melodic pitch steps without 200ms HPSS smearing.
                int prevRow = System.Math.Max(0, t - 2) * BinCount;
                int currRow = t * BinCount;
                float vSum = 0f;
                for (int f = bands.VocalStart; f <= bands.VocalEnd; f++)
                {
                    float diff = logSpectrogram[currRow + f] - logSpectrogram[prevRow + f];
                    if (diff > 0f)
                    {
                        float h = currHarmonic[f];
                        float p = currPercussive[f];
                        float tonalWeight = h / (h + 0.65f * p + 1e-6f);
                        vSum += diff * tonalWeight;
                    }
                }
                vocalFlux[t] = vSum;
            }

            float harmEnergy = 0f;
            double weightedFreq = 0.0;
            for (int f = bands.MelodyStart; f <= bands.MelodyEnd; f++)
            {
                float e = currHarmonic[f];
                harmEnergy += e;
                weightedFreq += e * (f * binHz);
            }

            rawHarmonicEnergy[t] = harmEnergy;
            harmonicCentroidHz[t] = harmEnergy > 1e-4f
                ? (float)(weightedFreq / harmEnergy)
                : DefaultCentroidHz;

            (prevHarmonic, currHarmonic) = (currHarmonic, prevHarmonic);
            (prevPercussive, currPercussive) = (currPercussive, prevPercussive);
        }
    }

    private static void ComputeSeparatedFrame(
        float[] logSpectrogram,
        int frameCount,
        int t,
        float[] outHarmonic,
        float[] outPercussive)
    {
        Span<float> timeScratch = stackalloc float[HpssKernelSize];
        Span<float> freqScratch = stackalloc float[HpssKernelSize];

        int rowOffset = t * BinCount;
        int tStart = System.Math.Max(0, t - HpssHalfKernel);
        int tEnd = System.Math.Min(frameCount - 1, t + HpssHalfKernel);
        int tCount = tEnd - tStart + 1;

        for (int f = 0; f < BinCount; f++)
        {
            int idx = 0;
            for (int tt = tStart; tt <= tEnd; tt++)
            {
                timeScratch[idx++] = logSpectrogram[tt * BinCount + f];
            }
            float h = MedianInsertionSort(timeScratch, tCount);

            int fStart = System.Math.Max(0, f - HpssHalfKernel);
            int fEnd = System.Math.Min(BinCount - 1, f + HpssHalfKernel);
            int fCount = fEnd - fStart + 1;

            idx = 0;
            for (int ff = fStart; ff <= fEnd; ff++)
            {
                freqScratch[idx++] = logSpectrogram[rowOffset + ff];
            }
            float p = MedianInsertionSort(freqScratch, fCount);

            float h2 = h * h;
            float p2 = p * p;
            float denom = h2 + p2 + WienerEps;
            float sVal = logSpectrogram[rowOffset + f];

            outHarmonic[f] = (h2 / denom) * sVal;
            outPercussive[f] = (p2 / denom) * sVal;
        }
    }

    private static float MedianInsertionSort(Span<float> buffer, int count)
    {
        for (int i = 1; i < count; i++)
        {
            float key = buffer[i];
            int j = i - 1;
            while (j >= 0 && buffer[j] > key)
            {
                buffer[j + 1] = buffer[j];
                j--;
            }
            buffer[j + 1] = key;
        }

        return (count & 1) == 1
            ? buffer[count >> 1]
            : 0.5f * (buffer[(count >> 1) - 1] + buffer[count >> 1]);
    }

    private static float HalfWaveFlux(float[] prev, float[] curr, int startBin, int endBin)
    {
        if (startBin > endBin)
            return 0f;

        float sum = 0f;
        for (int f = startBin; f <= endBin; f++)
        {
            float diff = curr[f] - prev[f];
            if (diff > 0f)
                sum += diff;
        }
        return sum;
    }

    private static float[] BuildHarmonicSustain(float[] rawHarmonicEnergy, double frameDurationMs)
    {
        int halfWin = System.Math.Max(1, (int)System.Math.Round(50.0 / frameDurationMs));
        return MovingAverageNormalized(rawHarmonicEnergy, halfWin, minMaxThreshold: 1e-6f);
    }

    private static float[] BuildMacroEnergy(float[] frameRms, double frameDurationMs, double windowMs)
    {
        float maxRms = 0f;
        for (int i = 0; i < frameRms.Length; i++)
        {
            if (frameRms[i] > maxRms)
                maxRms = frameRms[i];
        }

        if (maxRms < 1e-6f)
            return new float[frameRms.Length];

        int halfWin = System.Math.Max(1, (int)System.Math.Round((windowMs * 0.5) / frameDurationMs));
        return MovingAverageNormalized(frameRms, halfWin, minMaxThreshold: 1e-6f);
    }

    private static float[] MovingAverageNormalized(float[] values, int halfWin, float minMaxThreshold)
    {
        int n = values.Length;
        float[] output = new float[n];
        if (n == 0)
            return output;

        double[] prefix = new double[n + 1];
        for (int i = 0; i < n; i++)
        {
            prefix[i + 1] = prefix[i] + values[i];
        }

        float maxVal = 0f;
        for (int i = 0; i < n; i++)
        {
            int lo = System.Math.Max(0, i - halfWin);
            int hi = System.Math.Min(n - 1, i + halfWin);
            float avg = (float)((prefix[hi + 1] - prefix[lo]) / (hi - lo + 1));
            output[i] = avg;
            if (avg > maxVal)
                maxVal = avg;
        }

        if (maxVal < minMaxThreshold)
        {
            Array.Clear(output);
            return output;
        }

        float invMax = 1f / maxVal;
        for (int i = 0; i < n; i++)
        {
            output[i] = System.Math.Clamp(output[i] * invMax, 0f, 1f);
        }

        return output;
    }

    private static double SelectChorusPreviewTimeMs(float[] macroEnergy8s, double frameDurationMs, double durationMs)
    {
        if (durationMs < 2000.0 || macroEnergy8s.Length == 0)
            return 0.0;

        double minMs = 0.15 * durationMs;
        double maxMs = 0.75 * durationMs;

        int minFrame = System.Math.Clamp((int)System.Math.Ceiling(minMs / frameDurationMs), 0, macroEnergy8s.Length - 1);
        int maxFrame = System.Math.Clamp((int)System.Math.Floor(maxMs / frameDurationMs), minFrame, macroEnergy8s.Length - 1);

        int bestFrame = minFrame;
        float bestEnergy = -1f;
        for (int t = minFrame; t <= maxFrame; t++)
        {
            if (macroEnergy8s[t] > bestEnergy)
            {
                bestEnergy = macroEnergy8s[t];
                bestFrame = t;
            }
        }

        if (bestEnergy <= 0f)
            return 0.0;

        return System.Math.Clamp(bestFrame * frameDurationMs, minMs, maxMs);
    }

    private static BandBounds ComputeBandBounds(int sampleRate)
    {
        int kickStart = System.Math.Clamp((int)System.Math.Round(20.0 * FftSize / sampleRate), 1, BinCount - 1);
        int kickEnd = System.Math.Clamp((int)System.Math.Floor(160.0 * FftSize / sampleRate), kickStart, BinCount - 1);

        int snareStart = kickEnd + 1;
        int snareEnd = System.Math.Clamp((int)System.Math.Floor(2500.0 * FftSize / sampleRate), snareStart - 1, BinCount - 1);

        int highStart = snareEnd + 1;
        int highEnd = System.Math.Clamp((int)System.Math.Floor(10000.0 * FftSize / sampleRate), highStart - 1, BinCount - 1);

        int melodyStart = System.Math.Clamp((int)System.Math.Ceiling(200.0 * FftSize / sampleRate), 1, BinCount - 1);
        int melodyEnd = System.Math.Clamp((int)System.Math.Floor(3500.0 * FftSize / sampleRate), melodyStart - 1, BinCount - 1);

        int vocalStart = System.Math.Clamp((int)System.Math.Ceiling(300.0 * FftSize / sampleRate), 1, BinCount - 1);
        int vocalEnd = System.Math.Clamp((int)System.Math.Floor(3500.0 * FftSize / sampleRate), vocalStart - 1, BinCount - 1);

        return new BandBounds(kickStart, kickEnd, snareStart, snareEnd, highStart, highEnd, melodyStart, melodyEnd, vocalStart, vocalEnd);
    }

    private static float[] BuildHannWindow()
    {
        float[] window = new float[FftSize];
        for (int i = 0; i < FftSize; i++)
        {
            window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / FftSize));
        }
        return window;
    }

    private static SpectralFeatures CreateSilentFeatures(int sampleRate, double frameDurationMs, double durationMs, int frameCount)
    {
        float[] centroids = new float[frameCount];
        Array.Fill(centroids, DefaultCentroidHz);

        return new SpectralFeatures
        {
            SampleRate = sampleRate,
            HopSize = HopSize,
            FrameDurationMs = frameDurationMs,
            FrameCount = frameCount,
            DurationMs = durationMs,
            KickFlux = new float[frameCount],
            SnareFlux = new float[frameCount],
            HighFlux = new float[frameCount],
            MelodyFlux = new float[frameCount],
            VocalFlux = new float[frameCount],
            CombinedPercussiveNovelty = new float[frameCount],
            HarmonicCentroidHz = centroids,
            HarmonicSustain = new float[frameCount],
            MacroEnergy2s = new float[frameCount],
            MacroEnergy8s = new float[frameCount],
            ChorusPreviewTimeMs = 0.0
        };
    }

    private readonly record struct BandBounds(
        int KickStart,
        int KickEnd,
        int SnareStart,
        int SnareEnd,
        int HighStart,
        int HighEnd,
        int MelodyStart,
        int MelodyEnd,
        int VocalStart,
        int VocalEnd);
}
