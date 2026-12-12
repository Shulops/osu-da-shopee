using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Core.Generator;

public enum RawEventKind
{
    Circle,
    Slider,
    Spinner
}

public sealed record SelectedNoteEvent(
    double TimeMs,
    double DurationMs,
    RawEventKind Kind,
    int Repeats,
    float Strength,
    float Energy01,
    float CentroidHz,
    HitSoundFlags HitSound,
    bool IsStreamStep,
    bool IsPhraseStart);

public sealed record OnsetSelectionProfile(
    DifficultyPreset BasePreset,
    float SignalKStd,
    float SignalFloorFrac,
    float VocalKStd,
    float VocalFloorFrac,
    float BandKStd,
    float BandFloorFrac,
    float HighKStd,
    float HighFloorFrac,
    float MinProminenceRatio,
    float HalfBeatMinP95Frac,
    float QuarterMinP95Frac,
    float QuarterVocalFrac,
    float QuarterPercFrac,
    float QuarterBurstPercFrac,
    double MinIoiBeatMultiplier,
    double MinIoiFloorMs,
    int MaxBurstLength,
    bool AllowBursts,
    bool ReduceChorusSliders = false)
{
    public static OnsetSelectionProfile FromPreset(DifficultyPreset preset) => preset switch
    {
        DifficultyPreset.Easy => new OnsetSelectionProfile(
            BasePreset: DifficultyPreset.Easy,
            SignalKStd: 1.32f,
            SignalFloorFrac: 0.25f,
            VocalKStd: 1.45f,
            VocalFloorFrac: 0.28f,
            BandKStd: 1.35f,
            BandFloorFrac: 0.32f,
            HighKStd: 1.60f,
            HighFloorFrac: 0.50f,
            MinProminenceRatio: 0.30f,
            HalfBeatMinP95Frac: 0.58f,
            QuarterMinP95Frac: 0.78f,
            QuarterVocalFrac: 0.65f,
            QuarterPercFrac: 0.62f,
            QuarterBurstPercFrac: 0.70f,
            MinIoiBeatMultiplier: 1.0,
            MinIoiFloorMs: 340.0,
            MaxBurstLength: 1,
            AllowBursts: false),

        DifficultyPreset.Normal => new OnsetSelectionProfile(
            BasePreset: DifficultyPreset.Normal,
            SignalKStd: 1.04f,
            SignalFloorFrac: 0.18f,
            VocalKStd: 1.08f,
            VocalFloorFrac: 0.20f,
            BandKStd: 1.15f,
            BandFloorFrac: 0.26f,
            HighKStd: 1.50f,
            HighFloorFrac: 0.45f,
            MinProminenceRatio: 0.28f,
            HalfBeatMinP95Frac: 0.20f,
            QuarterMinP95Frac: 0.62f,
            QuarterVocalFrac: 0.56f,
            QuarterPercFrac: 0.54f,
            QuarterBurstPercFrac: 0.64f,
            MinIoiBeatMultiplier: 0.5,
            MinIoiFloorMs: 185.0,
            MaxBurstLength: 2,
            AllowBursts: false),

        DifficultyPreset.Hard => new OnsetSelectionProfile(
            BasePreset: DifficultyPreset.Hard,
            SignalKStd: 0.90f,
            SignalFloorFrac: 0.16f,
            VocalKStd: 0.94f,
            VocalFloorFrac: 0.18f,
            BandKStd: 1.06f,
            BandFloorFrac: 0.25f,
            HighKStd: 1.32f,
            HighFloorFrac: 0.42f,
            MinProminenceRatio: 0.28f,
            HalfBeatMinP95Frac: 0.18f,
            QuarterMinP95Frac: 0.58f,
            QuarterVocalFrac: 0.52f,
            QuarterPercFrac: 0.54f,
            QuarterBurstPercFrac: 0.58f,
            MinIoiBeatMultiplier: 0.25,
            MinIoiFloorMs: 95.0,
            MaxBurstLength: 7,
            AllowBursts: true),

        _ => FromPreset(DifficultyPreset.Normal)
    };
}

/// <summary>
/// Selects difficulty-scaled rhythmic events from HPSS spectral features and dynamic timing points,
/// snapping to local beat subdivisions and classifying circles, sliders, and plateau spinners.
/// DSP v4 adds pre-onset prominence filtering, quiet-section protection, and strict 1/4-beat acoustic verification
/// so higher difficulties never hallucinate off-music notes.
/// </summary>
public sealed class OnsetSelector
{
    private const double GridSnapToleranceMs = 26.0;
    private const double TripletSnapToleranceMs = 18.0;
    private const double CoalesceToleranceMs = 30.0;
    private const double PhraseGapThresholdMs = 1200.0;

    public List<SelectedNoteEvent> Select(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        DifficultyPreset difficulty,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto) =>
        Select(features, tempo, OnsetSelectionProfile.FromPreset(difficulty), focusMode);

    public List<SelectedNoteEvent> Select(
        SpectralFeatures features,
        TempoAnalysisResult tempo,
        OnsetSelectionProfile profile,
        BeatmapFocusMode focusMode = BeatmapFocusMode.Auto)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(tempo);
        ArgumentNullException.ThrowIfNull(profile);

        DifficultyPreset difficulty = profile.BasePreset;

        int n = features.FrameCount;
        double frameDurationMs = features.FrameDurationMs;
        double durationMs = features.DurationMs;

        if (n < 2
            || !double.IsFinite(frameDurationMs)
            || frameDurationMs <= 0.0
            || !double.IsFinite(durationMs)
            || durationMs < 200.0)
        {
            return new List<SelectedNoteEvent>();
        }

        float[] kick = SanitizeArray(features.KickFlux, n, 0f);
        float[] snare = SanitizeArray(features.SnareFlux, n, 0f);
        float[] high = SanitizeArray(features.HighFlux, n, 0f);
        float[] melody = SanitizeArray(features.MelodyFlux, n, 0f);
        float[] vocal = features.VocalFlux is { Length: > 0 }
            ? SanitizeArray(features.VocalFlux, n, 0f)
            : melody;
        float[] combinedPerc = SanitizeArray(features.CombinedPercussiveNovelty, n, 0f);
        float[] sustain = SanitizeArray(features.HarmonicSustain, n, 0f);
        float[] macro2 = SanitizeArray(features.MacroEnergy2s, n, 0f);
        float[] centroid = SanitizeArray(features.HarmonicCentroidHz, n, 800f);

        float maxKick = MaxValue(kick);
        float maxSnare = MaxValue(snare);
        float maxHigh = MaxValue(high);
        float maxMelody = MaxValue(melody);
        float maxVocal = MaxValue(vocal);
        float maxPerc = MaxValue(combinedPerc);
        float maxMacro = MaxValue(macro2);

        if (maxPerc < 1e-4f && maxMelody < 1e-4f && maxVocal < 1e-4f && maxMacro < 1e-4f)
            return new List<SelectedNoteEvent>();

        List<TimingPoint> timingPoints = TimingPointUtility.Normalize(tempo.TimingPoints);

        float refMax = System.Math.Max(maxPerc, System.Math.Max(maxMelody, maxVocal));
        float kickGain = ComputeBandGain(kick, maxKick, maxPerc);
        float snareGain = ComputeBandGain(snare, maxSnare, maxPerc);
        float highGain = ComputeBandGain(high, maxHigh, maxPerc);
        float melodyGain = ComputeBandGain(melody, maxMelody, refMax);
        float vocalGain = ComputeBandGain(vocal, maxVocal, refMax);

        // 1. Detect high-energy sparse-percussive plateaus for Spinners before note selection
        List<SpinnerCandidate> spinners = DetectSpinnerPlateaus(
            difficulty,
            n,
            frameDurationMs,
            durationMs,
            combinedPerc,
            sustain,
            macro2,
            timingPoints,
            maxPerc);

        // 2. Build focus-aware onset signal per difficulty (Auto / Vocals / Beat)
        float[] signal = BuildDifficultySignal(difficulty, focusMode, n, kick, snare, high, melody, vocal, kickGain, snareGain, highGain, melodyGain, vocalGain);
        float maxSig = MaxValue(signal);
        if (maxSig < 1e-4f && spinners.Count == 0)
            return new List<SelectedNoteEvent>();

        float p95Sig = PercentilePositive(signal, 0.95f);

        // 3. Adaptive local peak picking with pre-onset prominence check to reject sustained compression/reverb wash
        var rawCandidates = new List<CandidatePeak>();
        CollectAdaptivePeaks(
            signal,
            frameDurationMs,
            durationMs,
            kStd: profile.SignalKStd,
            minAbsFloor: MathF.Max(difficulty == DifficultyPreset.Easy ? 0.10f : 0.055f, profile.SignalFloorFrac * maxSig),
            minProminenceRatio: profile.MinProminenceRatio,
            weightMultiplier: 1.0f,
            rawCandidates);

        if (focusMode == BeatmapFocusMode.Vocals)
        {
            // Vocals focus: harvest vocal syllable attacks & sung phrasing strongly, ignore drum-only hits
            if (vocalGain > 0f)
            {
                float vocalFloor = MathF.Max(difficulty == DifficultyPreset.Easy ? 0.060f : 0.042f, profile.VocalFloorFrac * 0.80f * maxVocal);
                CollectAdaptivePeaks(vocal, frameDurationMs, durationMs, MathF.Max(0.68f, profile.VocalKStd - 0.16f), vocalFloor, MathF.Max(0.20f, profile.MinProminenceRatio - 0.05f), vocalGain * 1.65f, rawCandidates);
            }
            if (melodyGain > 0f && vocalGain <= 0f)
            {
                CollectAdaptivePeaks(melody, frameDurationMs, durationMs, profile.BandKStd, MathF.Max(0.05f, profile.BandFloorFrac * 0.90f * maxMelody), profile.MinProminenceRatio, melodyGain * 1.05f, rawCandidates);
            }
        }
        else if (focusMode == BeatmapFocusMode.Melody)
        {
            // Melody focus: harvest harmonic/instrumental melodic lines (piano, guitar, lead synth)
            if (melodyGain > 0f)
            {
                float melFloor = MathF.Max(difficulty == DifficultyPreset.Easy ? 0.060f : 0.045f, profile.BandFloorFrac * 0.82f * maxMelody);
                CollectAdaptivePeaks(melody, frameDurationMs, durationMs, MathF.Max(0.72f, profile.BandKStd - 0.14f), melFloor, MathF.Max(0.22f, profile.MinProminenceRatio - 0.04f), melodyGain * 1.55f, rawCandidates);
            }
            if (vocalGain > 0f && difficulty != DifficultyPreset.Easy)
            {
                float vocalFloor = MathF.Max(0.06f, profile.VocalFloorFrac * maxVocal);
                CollectAdaptivePeaks(vocal, frameDurationMs, durationMs, profile.VocalKStd + 0.08f, vocalFloor, profile.MinProminenceRatio, vocalGain * 0.72f, rawCandidates);
            }
        }
        else if (focusMode == BeatmapFocusMode.Beat)
        {
            // Beat focus: harvest strong kick, snare, and percussive attacks exclusively
            if (kickGain > 0f)
            {
                float kickFloor = MathF.Max(difficulty == DifficultyPreset.Easy ? 0.075f : 0.050f, profile.BandFloorFrac * 0.85f * maxKick);
                CollectAdaptivePeaks(kick, frameDurationMs, durationMs, MathF.Max(0.75f, profile.BandKStd - 0.12f), kickFloor, profile.MinProminenceRatio, kickGain * 1.40f, rawCandidates);
            }
            if (snareGain > 0f)
            {
                float snareFloor = MathF.Max(0.055f, profile.BandFloorFrac * 0.90f * maxSnare);
                CollectAdaptivePeaks(snare, frameDurationMs, durationMs, profile.BandKStd, snareFloor, profile.MinProminenceRatio, snareGain * 1.25f, rawCandidates);
            }
            if (difficulty != DifficultyPreset.Easy && highGain > 0f && profile.AllowBursts)
            {
                float highFloor = MathF.Max(0.075f, MathF.Max(profile.HighFloorFrac * maxHigh, 0.22f * maxPerc));
                CollectAdaptivePeaks(high, frameDurationMs, durationMs, profile.HighKStd, highFloor, MathF.Max(0.30f, profile.MinProminenceRatio + 0.04f), highGain * 0.82f, rawCandidates);
            }
        }
        else
        {
            // Auto (balanced): vocal/melody-led sing-along combined with percussive groove
            if (vocalGain > 0f)
            {
                float vocalFloor = MathF.Max(difficulty == DifficultyPreset.Easy ? 0.08f : 0.055f, profile.VocalFloorFrac * maxVocal);
                CollectAdaptivePeaks(vocal, frameDurationMs, durationMs, profile.VocalKStd, vocalFloor, profile.MinProminenceRatio, vocalGain * 1.18f, rawCandidates);
            }

            if (difficulty != DifficultyPreset.Easy)
            {
                if (melodyGain > 0f)
                    CollectAdaptivePeaks(melody, frameDurationMs, durationMs, profile.BandKStd, MathF.Max(0.06f, profile.BandFloorFrac * maxMelody), profile.MinProminenceRatio, melodyGain * 0.95f, rawCandidates);

                if (snareGain > 0f)
                    CollectAdaptivePeaks(snare, frameDurationMs, durationMs, profile.BandKStd + 0.08f, MathF.Max(0.065f, (profile.BandFloorFrac + 0.03f) * maxSnare), profile.MinProminenceRatio, snareGain * 0.90f, rawCandidates);

                if (highGain > 0f && profile.AllowBursts)
                {
                    float highFloor = MathF.Max(0.08f, MathF.Max(profile.HighFloorFrac * maxHigh, 0.24f * maxPerc));
                    CollectAdaptivePeaks(high, frameDurationMs, durationMs, profile.HighKStd, highFloor, MathF.Max(0.32f, profile.MinProminenceRatio + 0.06f), highGain * 0.65f, rawCandidates);
                }
            }
        }

        // 4. Multi-TimingPoint grid snapping (+/- 26 ms) & strict musical subdivision verification
        var snappedCandidates = SnapAndFilterCandidates(
            rawCandidates,
            timingPoints,
            profile,
            durationMs,
            frameDurationMs,
            signal,
            combinedPerc,
            kick,
            snare,
            high,
            melody,
            vocal,
            macro2,
            maxKick,
            maxSnare,
            maxVocal,
            maxPerc,
            maxSig,
            p95Sig,
            kickGain,
            snareGain,
            highGain,
            melodyGain,
            vocalGain);

        // 5. Coalesce duplicates within 30 ms
        List<SnappedPeak> coalesced = CoalescePeaks(snappedCandidates);

        // 6. Enforce minimum IOI greedily by priority, avoiding spinners
        List<SnappedPeak> ioiFiltered = EnforceMinimumIoi(coalesced, spinners, timingPoints, profile, macro2);

        // 7. Enforce burst cap and mark IsStreamStep on true consecutive 1/4 bursts
        if (profile.AllowBursts)
            ioiFiltered = CapHardBurstsAndMarkStreams(ioiFiltered, timingPoints, profile.MaxBurstLength);

        // 8. Merge circles + spinners chronologically, then build Sliders tailored to focus mode
        float effectiveVocalGain = focusMode == BeatmapFocusMode.Beat ? 0f : vocalGain;
        return BuildFinalEvents(
            ioiFiltered,
            spinners,
            timingPoints,
            profile,
            durationMs,
            frameDurationMs,
            combinedPerc,
            vocal,
            sustain,
            macro2,
            centroid,
            maxPerc,
            effectiveVocalGain);
    }

    private static List<SpinnerCandidate> DetectSpinnerPlateaus(
        DifficultyPreset difficulty,
        int frameCount,
        double frameDurationMs,
        double durationMs,
        float[] combinedPerc,
        float[] sustain,
        float[] macro2,
        List<TimingPoint> timingPoints,
        float maxPerc)
    {
        var result = new List<SpinnerCandidate>();
        if (durationMs < 5000.0)
            return result;

        double minPlateauMs = difficulty == DifficultyPreset.Easy ? 1800.0 : 1500.0;
        int maxSpinners = difficulty == DifficultyPreset.Easy ? 1 : 2;
        double minDurationMs = difficulty == DifficultyPreset.Easy ? 1100.0 : 1200.0;
        double maxDurationMs = difficulty == DifficultyPreset.Easy ? 2200.0 : 3400.0;

        float quietPercCeiling = System.Math.Max(0.08f, 0.18f * maxPerc);
        int edgeSkipFrames = System.Math.Max(1, (int)System.Math.Round(120.0 / frameDurationMs));

        var rawPlateaus = new List<(int StartFrame, int EndFrame, float Score)>();
        int runStart = -1;

        for (int t = 0; t < frameCount; t++)
        {
            bool highEnergy = macro2[t] >= 0.38f && (sustain[t] >= 0.24f || macro2[t] >= 0.52f);
            bool quietPerc = combinedPerc[t] <= quietPercCeiling;

            if (highEnergy && quietPerc)
            {
                if (runStart < 0)
                    runStart = t;
            }
            else if (runStart >= 0)
            {
                EvaluatePlateauRun(runStart, t - 1, frameDurationMs, minPlateauMs, edgeSkipFrames, macro2, sustain, rawPlateaus);
                runStart = -1;
            }
        }

        if (runStart >= 0)
            EvaluatePlateauRun(runStart, frameCount - 1, frameDurationMs, minPlateauMs, edgeSkipFrames, macro2, sustain, rawPlateaus);

        if (rawPlateaus.Count == 0)
            return result;

        rawPlateaus.Sort(static (a, b) => b.Score.CompareTo(a.Score));

        foreach ((int startF, int endF, float score) in rawPlateaus)
        {
            if (result.Count >= maxSpinners)
                break;

            double tA = startF * frameDurationMs + 140.0;
            double tB = endF * frameDurationMs - 140.0;
            double avail = tB - tA;
            if (avail < minDurationMs)
                continue;

            TimingPoint tp = TimingPointUtility.GetAt(timingPoints, tA);
            double step = tp.BeatLengthMs * 0.5;
            double k = System.Math.Ceiling((tA - tp.StartTimeMs) / step);
            double snappedStart = tp.StartTimeMs + k * step;
            if (snappedStart < tA || snappedStart > tB - minDurationMs)
                snappedStart = tA;

            double targetDur = System.Math.Clamp(tB - snappedStart, minDurationMs, maxDurationMs);
            double snappedEnd = System.Math.Min(durationMs - 150.0, snappedStart + targetDur);
            if (snappedEnd - snappedStart < minDurationMs)
                continue;

            bool overlapsExisting = false;
            foreach (SpinnerCandidate existing in result)
            {
                if (snappedStart < existing.EndTimeMs + 1500.0 && snappedEnd > existing.StartTimeMs - 1500.0)
                {
                    overlapsExisting = true;
                    break;
                }
            }

            if (!overlapsExisting)
            {
                result.Add(new SpinnerCandidate(snappedStart, snappedEnd, System.Math.Clamp(score, 0.5f, 1.0f)));
            }
        }

        result.Sort(static (a, b) => a.StartTimeMs.CompareTo(b.StartTimeMs));
        return result;
    }

    private static void EvaluatePlateauRun(
        int startF,
        int endF,
        double frameDurationMs,
        double minPlateauMs,
        int edgeSkipFrames,
        float[] macro2,
        float[] sustain,
        List<(int StartFrame, int EndFrame, float Score)> output)
    {
        double spanMs = (endF - startF + 1) * frameDurationMs;
        if (spanMs < minPlateauMs)
            return;

        int evalStart = System.Math.Min(endF, startF + edgeSkipFrames);
        int evalEnd = System.Math.Max(evalStart, endF - edgeSkipFrames);
        double sum = 0.0;
        int count = 0;
        for (int f = evalStart; f <= evalEnd; f++)
        {
            sum += 0.6 * macro2[f] + 0.4 * sustain[f];
            count++;
        }

        float score = count > 0 ? (float)(sum / count) : 0f;
        if (score >= 0.38f)
            output.Add((startF, endF, score));
    }

    private static float[] BuildDifficultySignal(
        DifficultyPreset difficulty,
        BeatmapFocusMode focusMode,
        int n,
        float[] kick,
        float[] snare,
        float[] high,
        float[] melody,
        float[] vocal,
        float kickGain,
        float snareGain,
        float highGain,
        float melodyGain,
        float vocalGain)
    {
        float[] signal = new float[n];
        for (int t = 0; t < n; t++)
        {
            float k = kick[t] * kickGain;
            float s = snare[t] * snareGain;
            float h = high[t] * highGain;
            float m = melody[t] * melodyGain;
            float v = vocal[t] * vocalGain;

            if (focusMode == BeatmapFocusMode.Vocals)
            {
                signal[t] = difficulty switch
                {
                    DifficultyPreset.Easy => 2.55f * v + 0.55f * m + 0.12f * k + 0.08f * s,
                    DifficultyPreset.Normal => 2.65f * v + 0.65f * m + 0.10f * k + 0.10f * s,
                    DifficultyPreset.Hard => 2.75f * v + 0.75f * m + 0.08f * k + 0.10f * s + 0.04f * h,
                    _ => 2.65f * v + 0.65f * m + 0.10f * k + 0.10f * s
                };
            }
            else if (focusMode == BeatmapFocusMode.Melody)
            {
                signal[t] = difficulty switch
                {
                    DifficultyPreset.Easy => 2.30f * m + 0.55f * v + 0.22f * k + 0.12f * s,
                    DifficultyPreset.Normal => 2.45f * m + 0.65f * v + 0.18f * k + 0.16f * s + 0.08f * h,
                    DifficultyPreset.Hard => 2.55f * m + 0.72f * v + 0.16f * k + 0.18f * s + 0.12f * h,
                    _ => 2.45f * m + 0.65f * v + 0.18f * k + 0.16f * s
                };
            }
            else if (focusMode == BeatmapFocusMode.Beat)
            {
                signal[t] = difficulty switch
                {
                    DifficultyPreset.Easy => 2.05f * k + 1.10f * s + 0.08f * m,
                    DifficultyPreset.Normal => 1.88f * k + 1.55f * s + 0.28f * h + 0.08f * m,
                    DifficultyPreset.Hard => 1.92f * k + 1.68f * s + 0.52f * h + 0.10f * m,
                    _ => 1.88f * k + 1.55f * s + 0.28f * h
                };
            }
            else
            {
                signal[t] = difficulty switch
                {
                    DifficultyPreset.Easy => 1.00f * k + 0.55f * s + 1.38f * v + 0.75f * m,
                    DifficultyPreset.Normal => 0.92f * k + 0.88f * s + 1.55f * v + 1.02f * m + 0.14f * h,
                    DifficultyPreset.Hard => 0.98f * k + 1.00f * s + 1.62f * v + 1.08f * m + 0.26f * h,
                    _ => 0.92f * k + 0.88f * s + 1.55f * v + 1.02f * m
                };
            }
        }
        return signal;
    }

    private static void CollectAdaptivePeaks(
        float[] values,
        double frameDurationMs,
        double durationMs,
        float kStd,
        float minAbsFloor,
        float minProminenceRatio,
        float weightMultiplier,
        List<CandidatePeak> output)
    {
        int n = values.Length;
        if (n < 3)
            return;

        int halfWin = System.Math.Max(4, (int)System.Math.Round(750.0 / frameDurationMs));
        int preLookback = System.Math.Clamp((int)System.Math.Round(35.0 / frameDurationMs), 1, 4);
        double[] prefixSum = new double[n + 1];
        double[] prefixSq = new double[n + 1];

        for (int i = 0; i < n; i++)
        {
            double v = values[i];
            prefixSum[i + 1] = prefixSum[i] + v;
            prefixSq[i + 1] = prefixSq[i] + v * v;
        }

        for (int t = 1; t < n - 1; t++)
        {
            float v = values[t];
            if (v < minAbsFloor || v < values[t - 1] || v <= values[t + 1])
                continue;

            // Pre-onset prominence gate: real musical attacks (vocals/drums/plucks) rise sharply from a pre-onset valley,
            // rejecting compressed loudness wall / reverb smear ripples.
            float preValley = values[t - 1];
            int valleyStart = System.Math.Max(0, t - preLookback);
            for (int k = valleyStart; k < t; k++)
            {
                if (values[k] < preValley)
                    preValley = values[k];
            }
            if ((v - preValley) < v * minProminenceRatio)
                continue;

            int lo = System.Math.Max(0, t - halfWin);
            int hi = System.Math.Min(n - 1, t + halfWin);
            int count = hi - lo + 1;
            double mean = (prefixSum[hi + 1] - prefixSum[lo]) / count;
            double meanSq = (prefixSq[hi + 1] - prefixSq[lo]) / count;
            double variance = System.Math.Max(0.0, meanSq - mean * mean);
            double std = System.Math.Sqrt(variance);
            double threshold = mean + kStd * std;

            if (v > threshold)
            {
                double denom = values[t - 1] - 2.0 * v + values[t + 1];
                double delta = System.Math.Abs(denom) > 1e-7
                    ? System.Math.Clamp(0.5 * (values[t - 1] - values[t + 1]) / denom, -0.5, 0.5)
                    : 0.0;
                double timeMs = System.Math.Clamp((t + delta) * frameDurationMs, 0.0, durationMs);
                output.Add(new CandidatePeak(timeMs, t, v * weightMultiplier));
            }
        }
    }

    private static List<SnappedPeak> SnapAndFilterCandidates(
        List<CandidatePeak> rawCandidates,
        List<TimingPoint> timingPoints,
        OnsetSelectionProfile profile,
        double durationMs,
        double frameDurationMs,
        float[] signal,
        float[] combinedPerc,
        float[] kick,
        float[] snare,
        float[] high,
        float[] melody,
        float[] vocal,
        float[] macro2,
        float maxKick,
        float maxSnare,
        float maxVocal,
        float maxPerc,
        float maxSig,
        float p95Sig,
        float kickGain,
        float snareGain,
        float highGain,
        float melodyGain,
        float vocalGain)
    {
        DifficultyPreset difficulty = profile.BasePreset;
        var snapped = new List<SnappedPeak>(rawCandidates.Count);
        const int div = 4; // Always evaluate 1/4-beat grid so 3-3-2 Funk/Pop syncopations snap cleanly!
        double maxEventTimeMs = System.Math.Max(0.0, durationMs - 60.0);

        foreach (CandidatePeak peak in rawCandidates)
        {
            int frame = System.Math.Clamp(peak.Frame, 0, kick.Length - 1);

            // Suppress phantom MP3 decoder/intro edge blips in the first 120ms unless genuinely loud in raw audio
            if (peak.TimeMs < 120.0)
            {
                bool quietIntroBlip = maxPerc > 1e-4f
                    ? MaxNeighborhood(combinedPerc, frame, 1) < 0.55f * maxPerc
                    : MaxNeighborhood(signal, frame, 1) < 0.65f * maxSig;
                if (quietIntroBlip)
                    continue;
            }

            float localEnergy = macro2[frame];
            // Suppress near-silence & quiet breakdown low-amplitude ripples unless unmistakably audible
            if (localEnergy < 0.06f && peak.Strength < 0.52f * p95Sig)
                continue;
            if (localEnergy < 0.22f && peak.Strength < 0.44f * p95Sig)
                continue;

            TimingPoint tp = TimingPointUtility.GetAt(timingPoints, peak.TimeMs);
            double beatLengthMs = tp.BeatLengthMs;
            double stepMs = beatLengthMs / div;
            double k = System.Math.Round((peak.TimeMs - tp.StartTimeMs) / stepMs);
            double snappedTimeMs = tp.StartTimeMs + k * stepMs;
            double snapErrorMs = System.Math.Abs(snappedTimeMs - peak.TimeMs);

            // Also check 1/3 triplet grid on Normal/Hard when a strong peak falls right on a triplet
            double tripletStepMs = beatLengthMs / 3.0;
            double kTriplet = System.Math.Round((peak.TimeMs - tp.StartTimeMs) / tripletStepMs);
            double tripletTimeMs = tp.StartTimeMs + kTriplet * tripletStepMs;
            double tripletErrorMs = System.Math.Abs(tripletTimeMs - peak.TimeMs);

            double finalTimeMs;
            float subWeight;
            bool isQuarterStep = false;
            bool isOffGrid = false;

            float localKick = MaxNeighborhood(kick, frame, 1);
            float localSnare = MaxNeighborhood(snare, frame, 1);
            float localVocal = MaxNeighborhood(vocal, frame, 1);
            float localPerc = MaxNeighborhood(combinedPerc, frame, 1);

            if (snapErrorMs <= GridSnapToleranceMs && snappedTimeMs >= 0.0 && snappedTimeMs <= maxEventTimeMs)
            {
                finalTimeMs = snappedTimeMs;
                int mod = ((int)System.Math.Round(k) % div + div) % div;

                if (mod == 0)
                {
                    subWeight = 1.24f; // Strong downbeat priority without drowning dominant syncopated kicks
                }
                else if (mod == 2)
                {
                    if (difficulty == DifficultyPreset.Easy)
                    {
                        bool strongOffbeat = peak.Strength >= profile.HalfBeatMinP95Frac * p95Sig
                            || (maxKick > 0f && localKick >= 0.42f * maxKick);
                        if (!strongOffbeat)
                            continue;
                    }
                    else if (peak.Strength < profile.HalfBeatMinP95Frac * p95Sig
                        && !(maxKick > 0f && localKick >= 0.25f * maxKick)
                        && !(maxSnare > 0f && localSnare >= 0.25f * maxSnare)
                        && !(maxVocal > 0f && localVocal >= 0.26f * maxVocal))
                    {
                        continue;
                    }
                    subWeight = 1.12f;
                }
                else
                {
                    // 1/4 or 3/4 syncopation / burst step: ALWAYS acoustically verified (zero phantom 1/4 spam!)
                    float quietBoost = localEnergy < 0.34f ? 1.42f : 1.0f;
                    bool strongQuarter =
                        peak.Strength >= profile.QuarterMinP95Frac * quietBoost * p95Sig
                        || (maxVocal > 0f && vocalGain > 0f && localVocal >= profile.QuarterVocalFrac * quietBoost * maxVocal && peak.Strength >= 0.32f * p95Sig)
                        || (maxKick > 0f && localKick >= profile.QuarterPercFrac * quietBoost * maxKick)
                        || (maxSnare > 0f && localSnare >= profile.QuarterPercFrac * quietBoost * maxSnare)
                        || (profile.AllowBursts && localEnergy >= 0.50f && maxPerc > 0f && localPerc >= profile.QuarterBurstPercFrac * maxPerc);

                    if (!strongQuarter)
                        continue;

                    subWeight = difficulty == DifficultyPreset.Easy ? 0.96f : (difficulty == DifficultyPreset.Normal ? 1.06f : 1.00f);
                    isQuarterStep = difficulty != DifficultyPreset.Easy;
                }
            }
            else if (difficulty != DifficultyPreset.Easy
                     && tripletErrorMs <= TripletSnapToleranceMs
                     && tripletTimeMs >= 0.0
                     && tripletTimeMs <= maxEventTimeMs
                     && peak.Strength >= 0.66f * p95Sig)
            {
                finalTimeMs = tripletTimeMs;
                subWeight = 0.94f;
                isQuarterStep = true;
            }
            else
            {
                // Strict off-grid rejection: keep only rare unmistakable transients so notes stay musically locked
                float offGridMin = difficulty == DifficultyPreset.Easy ? 0.95f * p95Sig : 0.90f * p95Sig;
                if (peak.Strength < offGridMin || peak.TimeMs > maxEventTimeMs)
                    continue;

                finalTimeMs = peak.TimeMs;
                subWeight = 0.84f;
                isOffGrid = true;
            }

            float kBand = MaxNeighborhood(kick, frame, 1) * kickGain;
            float sBand = MaxNeighborhood(snare, frame, 1) * snareGain;
            float hBand = MaxNeighborhood(high, frame, 1) * highGain;
            float mBand = System.Math.Max(MaxNeighborhood(melody, frame, 1) * melodyGain, MaxNeighborhood(vocal, frame, 1) * vocalGain);

            DominantBand band = ClassifyBand(kBand, sBand, hBand, mBand);
            int snappedFrame = System.Math.Clamp((int)System.Math.Round(finalTimeMs / frameDurationMs), 0, kick.Length - 1);

            snapped.Add(new SnappedPeak(
                finalTimeMs,
                snappedFrame,
                peak.Strength,
                peak.Strength * subWeight,
                band,
                isQuarterStep,
                isOffGrid));
        }

        return snapped;
    }

    private static List<SnappedPeak> CoalescePeaks(List<SnappedPeak> peaks)
    {
        if (peaks.Count <= 1)
            return peaks;

        peaks.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));
        var merged = new List<SnappedPeak>(peaks.Count);

        SnappedPeak current = peaks[0];
        for (int i = 1; i < peaks.Count; i++)
        {
            SnappedPeak next = peaks[i];
            if (next.TimeMs - current.TimeMs <= CoalesceToleranceMs)
            {
                if (next.Priority > current.Priority)
                {
                    current = next with
                    {
                        Strength = System.Math.Max(current.Strength, next.Strength),
                        Priority = System.Math.Max(current.Priority, next.Priority)
                    };
                }
                else
                {
                    current = current with
                    {
                        Strength = System.Math.Max(current.Strength, next.Strength)
                    };
                }
            }
            else
            {
                merged.Add(current);
                current = next;
            }
        }

        merged.Add(current);
        return merged;
    }

    private static List<SnappedPeak> EnforceMinimumIoi(
        List<SnappedPeak> candidates,
        List<SpinnerCandidate> spinners,
        List<TimingPoint> timingPoints,
        OnsetSelectionProfile profile,
        float[] macro2)
    {
        DifficultyPreset difficulty = profile.BasePreset;
        var orderedByPriority = new List<SnappedPeak>(candidates);
        orderedByPriority.Sort(static (a, b) => b.Priority.CompareTo(a.Priority));

        var accepted = new List<SnappedPeak>(orderedByPriority.Count);

        foreach (SnappedPeak cand in orderedByPriority)
        {
            TimingPoint tp = TimingPointUtility.GetAt(timingPoints, cand.TimeMs);
            double minIoi = System.Math.Max(tp.BeatLengthMs * profile.MinIoiBeatMultiplier - 2.0, profile.MinIoiFloorMs);

            if (difficulty == DifficultyPreset.Easy)
            {
                int frame = System.Math.Clamp(cand.Frame, 0, macro2.Length - 1);
                if (macro2[frame] < 0.62f)
                {
                    minIoi = System.Math.Max(minIoi, tp.BeatLengthMs * 1.45);
                }
            }

            bool blockedBySpinner = false;
            foreach (SpinnerCandidate sp in spinners)
            {
                if (cand.TimeMs >= sp.StartTimeMs - minIoi && cand.TimeMs <= sp.EndTimeMs + minIoi)
                {
                    blockedBySpinner = true;
                    break;
                }
            }
            if (blockedBySpinner)
                continue;

            bool tooClose = false;
            for (int i = 0; i < accepted.Count; i++)
            {
                double dt = System.Math.Abs(cand.TimeMs - accepted[i].TimeMs);
                if (dt < minIoi)
                {
                    tooClose = true;
                    break;
                }
            }

            if (!tooClose)
                accepted.Add(cand);
        }

        accepted.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return accepted;
    }

    private static List<SnappedPeak> CapHardBurstsAndMarkStreams(
        List<SnappedPeak> chronological,
        List<TimingPoint> timingPoints,
        int maxBurstLength)
    {
        if (chronological.Count == 0)
            return chronological;

        int safeBurstCap = System.Math.Max(3, maxBurstLength);
        var capped = new List<SnappedPeak>(chronological.Count) { chronological[0] };
        int burstRunCount = 1;
        bool requirePostBurstIsolation = false;

        for (int i = 1; i < chronological.Count; i++)
        {
            SnappedPeak curr = chronological[i];
            SnappedPeak prev = capped[^1];

            if (IsQuarterBurstStep(prev, curr, timingPoints))
            {
                if (burstRunCount >= safeBurstCap || requirePostBurstIsolation)
                {
                    // Skip immediate 1/4-beat step after a max burst (and keep the release anchor isolated)
                    continue;
                }

                capped.Add(curr);
                burstRunCount++;
            }
            else
            {
                bool justEndedMaxBurst = burstRunCount >= safeBurstCap;
                capped.Add(curr);
                burstRunCount = 1;
                requirePostBurstIsolation = justEndedMaxBurst;
            }
        }

        // Mark runs of >= 3 consecutive 1/4-beat events (capped <= 7) as IsStreamStep = true
        var result = new List<SnappedPeak>(capped);
        int runStart = 0;
        while (runStart < result.Count)
        {
            int runEnd = runStart;
            while (runEnd + 1 < result.Count && IsQuarterBurstStep(result[runEnd], result[runEnd + 1], timingPoints))
            {
                runEnd++;
            }

            int runLen = runEnd - runStart + 1;
            if (runLen >= 3)
            {
                for (int j = runStart; j <= runEnd; j++)
                    result[j] = result[j] with { IsStreamStep = true };
            }

            runStart = runEnd + 1;
        }

        return result;
    }

    private static bool IsQuarterBurstStep(SnappedPeak prev, SnappedPeak curr, List<TimingPoint> timingPoints)
    {
        TimingPoint tpPrev = TimingPointUtility.GetAt(timingPoints, prev.TimeMs);
        TimingPoint tpCurr = TimingPointUtility.GetAt(timingPoints, curr.TimeMs);
        double beatMs = System.Math.Min(tpPrev.BeatLengthMs, tpCurr.BeatLengthMs);
        double dt = curr.TimeMs - prev.TimeMs;
        if (dt <= 0.0 || dt > beatMs * 0.34)
            return false;

        return prev.IsQuarterStep || curr.IsQuarterStep || prev.IsOffGrid || curr.IsOffGrid;
    }

    private static List<SelectedNoteEvent> BuildFinalEvents(
        List<SnappedPeak> notes,
        List<SpinnerCandidate> spinners,
        List<TimingPoint> timingPoints,
        OnsetSelectionProfile profile,
        double durationMs,
        double frameDurationMs,
        float[] combinedPerc,
        float[] vocal,
        float[] sustain,
        float[] macro2,
        float[] centroid,
        float maxPerc,
        float vocalGain)
    {
        DifficultyPreset difficulty = profile.BasePreset;
        var merged = new List<(bool IsSpinner, SnappedPeak? Peak, SpinnerCandidate? Spinner, double TimeMs)>(notes.Count + spinners.Count);
        foreach (SnappedPeak p in notes)
            merged.Add((false, p, null, p.TimeMs));
        foreach (SpinnerCandidate s in spinners)
            merged.Add((true, null, s, s.StartTimeMs));

        merged.Sort(static (a, b) => a.TimeMs.CompareTo(b.TimeMs));

        float maxStrength = 0f;
        foreach (SnappedPeak p in notes)
        {
            if (p.Strength > maxStrength)
                maxStrength = p.Strength;
        }
        float invMaxStrength = maxStrength > 1e-6f ? 1f / maxStrength : 1f;

        var events = new List<SelectedNoteEvent>(merged.Count);
        int consecutiveSliders = 0;
        int notesInPhrase = 0;
        int prevTpIndex = -1;

        for (int i = 0; i < merged.Count; i++)
        {
            var entry = merged[i];
            if (entry.IsSpinner)
            {
                SpinnerCandidate sp = entry.Spinner!.Value;
                int spFrame = System.Math.Clamp((int)System.Math.Round(sp.StartTimeMs / frameDurationMs), 0, macro2.Length - 1);
                events.Add(new SelectedNoteEvent(
                    sp.StartTimeMs,
                    sp.EndTimeMs - sp.StartTimeMs,
                    RawEventKind.Spinner,
                    1,
                    1.0f,
                    macro2[spFrame],
                    centroid[spFrame],
                    HitSoundFlags.Normal | HitSoundFlags.Finish,
                    IsStreamStep: false,
                    IsPhraseStart: true));

                consecutiveSliders = 0;
                notesInPhrase = 0;
                continue;
            }

            SnappedPeak p = entry.Peak!.Value;
            int f = System.Math.Clamp(p.Frame, 0, macro2.Length - 1);
            float energy01 = macro2[f];
            float centHz = centroid[f];
            float normStrength = System.Math.Clamp(p.Strength * invMaxStrength, 0.05f, 1f);

            int tpIdx = TimingPointUtility.GetIndexAt(timingPoints, p.TimeMs);
            TimingPoint tp = timingPoints[tpIdx];
            double beatMs = tp.BeatLengthMs;

            double prevEndMs = events.Count > 0 ? events[^1].TimeMs + events[^1].DurationMs : 0.0;
            bool prevWasSpinner = events.Count > 0 && events[^1].Kind == RawEventKind.Spinner;
            double gapFromPrev = events.Count > 0 ? p.TimeMs - prevEndMs : 0.0;

            int lookbackFrames = System.Math.Max(1, (int)System.Math.Round(1500.0 / frameDurationMs));
            int prevMacroFrame = System.Math.Max(0, f - lookbackFrames);
            float macroJump = energy01 - macro2[prevMacroFrame];
            bool isChorusJump = macroJump >= 0.14f && energy01 >= 0.50f;

            bool isPhraseStart = i == 0
                || prevWasSpinner
                || gapFromPrev > PhraseGapThresholdMs
                || (prevTpIndex >= 0 && tpIdx != prevTpIndex)
                || isChorusJump
                || (notesInPhrase >= 8 && !p.IsStreamStep);

            if (isPhraseStart)
                notesInPhrase = 1;
            else
                notesInPhrase++;

            prevTpIndex = tpIdx;

            HitSoundFlags hitSound = MapHitSound(difficulty, p.Band, energy01, isPhraseStart, isChorusJump);

            // Classify Slider vs Circle:
            // First try Sing-Along Vocal/Melody Slider Absorption — converts held syllables into expressive
            // 1/2-beat or 1-beat sliders whose tail lands on the next background pulse (matching human osu! phrasing!).
            RawEventKind kind = RawEventKind.Circle;
            double sliderDurMs = 0.0;
            int repeats = 1;
            int absorbedCount = 0;

            bool nextIsStreamStep = i + 1 < merged.Count && !merged[i + 1].IsSpinner && merged[i + 1].Peak!.Value.IsStreamStep;
            double nextTimeMs = i + 1 < merged.Count
                ? merged[i + 1].TimeMs
                : System.Math.Max(p.TimeMs, durationMs - 60.0);
            double gapToNext = nextTimeMs - p.TimeMs;

            bool skipSliderForChorusAim = profile.ReduceChorusSliders && energy01 >= 0.56f && gapToNext <= beatMs * 1.15;
            if (!skipSliderForChorusAim && !p.IsStreamStep && !(nextIsStreamStep && gapToNext < beatMs * 0.6))
            {
                if (TryAbsorbHeldPhraseSlider(
                    merged,
                    i,
                    p,
                    difficulty,
                    beatMs,
                    durationMs,
                    frameDurationMs,
                    vocal,
                    sustain,
                    vocalGain,
                    consecutiveSliders,
                    out double absDurMs,
                    out int absRepeats,
                    out int skipFollowing))
                {
                    kind = RawEventKind.Slider;
                    sliderDurMs = absDurMs;
                    repeats = absRepeats;
                    absorbedCount = skipFollowing;
                    consecutiveSliders++;
                }
                else if (TryBuildSliderTiming(
                    difficulty,
                    p.TimeMs,
                    gapToNext,
                    beatMs,
                    frameDurationMs,
                    sustain,
                    combinedPerc,
                    maxPerc,
                    consecutiveSliders,
                    i,
                    out double durMs,
                    out int rep))
                {
                    kind = RawEventKind.Slider;
                    sliderDurMs = durMs;
                    repeats = rep;
                    consecutiveSliders++;
                }
                else
                {
                    consecutiveSliders = 0;
                }
            }
            else
            {
                consecutiveSliders = 0;
            }

            events.Add(new SelectedNoteEvent(
                p.TimeMs,
                sliderDurMs,
                kind,
                repeats,
                normStrength,
                energy01,
                centHz,
                hitSound,
                p.IsStreamStep,
                isPhraseStart));

            if (absorbedCount > 0)
                i += absorbedCount;
        }

        return events;
    }

    private static bool TryAbsorbHeldPhraseSlider(
        List<(bool IsSpinner, SnappedPeak? Peak, SpinnerCandidate? Spinner, double TimeMs)> merged,
        int index,
        SnappedPeak current,
        DifficultyPreset difficulty,
        double beatMs,
        double durationMs,
        double frameDurationMs,
        float[] vocal,
        float[] sustain,
        float vocalGain,
        int consecutiveSliders,
        out double sliderDurationMs,
        out int repeats,
        out int skipFollowing)
    {
        sliderDurationMs = 0.0;
        repeats = 1;
        skipFollowing = 0;

        // Require genuine harmonic/vocal presence (pure percussive grooves like Funk kicks stay crisp circles!)
        if (vocalGain <= 0f)
            return false;

        int maxConsec = difficulty == DifficultyPreset.Easy ? 3 : 4;
        if (consecutiveSliders >= maxConsec)
            return false;

        if (index + 1 >= merged.Count || merged[index + 1].IsSpinner)
            return false;

        SnappedPeak next1 = merged[index + 1].Peak!.Value;
        if (next1.IsStreamStep)
            return false;

        double dt1 = next1.TimeMs - current.TimeMs;
        double minPostGap = difficulty switch
        {
            DifficultyPreset.Easy => System.Math.Max(beatMs * 0.45, 175.0),
            DifficultyPreset.Normal => System.Math.Max(beatMs * 0.35, 130.0),
            DifficultyPreset.Hard => System.Math.Max(beatMs * 0.25, 95.0),
            _ => 130.0
        };

        float curVocal = MaxNeighborhood(vocal, current.Frame, 1) * vocalGain;
        float next1Vocal = MaxNeighborhood(vocal, next1.Frame, 1) * vocalGain;

        // Option A0 (Hard): crisp 1/2-beat or 1/4-beat slider absorbing a weak background 1/4-beat hi-hat under a held vocal
        if (difficulty == DifficultyPreset.Hard && dt1 >= beatMs * 0.20 && dt1 <= beatMs * 0.30)
        {
            double afterNext1Time = index + 2 < merged.Count ? merged[index + 2].TimeMs : System.Math.Max(next1.TimeMs, durationMs - 60.0);
            double spanToNext2 = afterNext1Time - current.TimeMs;
            bool next1IsWeakBg = next1Vocal <= curVocal * 0.85f && next1.Strength <= current.Strength * 0.92f;
            if (next1IsWeakBg)
            {
                if (spanToNext2 >= beatMs * 0.5 + minPostGap)
                {
                    float avgSust = AverageRange(sustain, current.TimeMs + 25.0, current.TimeMs + beatMs * 0.5, frameDurationMs);
                    if (avgSust >= 0.22f)
                    {
                        sliderDurationMs = beatMs * 0.5;
                        repeats = 1;
                        skipFollowing = 1;
                        return true;
                    }
                }
                else if (beatMs >= 420.0 && spanToNext2 >= beatMs * 0.25 + minPostGap)
                {
                    float avgSust = AverageRange(sustain, current.TimeMs + 20.0, current.TimeMs + beatMs * 0.25, frameDurationMs);
                    if (avgSust >= 0.20f)
                    {
                        sliderDurationMs = beatMs * 0.25;
                        repeats = 1;
                        skipFollowing = 1;
                        return true;
                    }
                }
            }
        }

        // Option A: 1.0-beat held vocal slider absorbing a weaker 0.5-beat background tick (when next2 is >= 1.0 beat + postGap)
        if (dt1 >= beatMs * 0.42 && dt1 <= beatMs * 0.58)
        {
            double afterNext1Time = index + 2 < merged.Count ? merged[index + 2].TimeMs : System.Math.Max(next1.TimeMs, durationMs - 60.0);
            double spanToNext2 = afterNext1Time - current.TimeMs;

            // Check 1.0-beat sustain slider first (e.g., held chorus note while drums tick underneath)
            if (spanToNext2 >= beatMs + minPostGap)
            {
                float avgSust1 = AverageRange(sustain, current.TimeMs + 30.0, current.TimeMs + beatMs - 20.0, frameDurationMs);
                bool next1NotStrongerSyllable = next1Vocal <= curVocal * 1.12f && next1.Strength <= current.Strength * 1.08f;
                if (avgSust1 >= 0.26f && next1NotStrongerSyllable)
                {
                    sliderDurationMs = beatMs;
                    repeats = 1;
                    skipFollowing = 1;
                    return true;
                }
            }

            // Check 0.5-beat expressive vocal slider (head on current syllable, tail releases on next1, breathing gap to next2!)
            if (difficulty != DifficultyPreset.Easy && spanToNext2 >= beatMs * 0.5 + minPostGap)
            {
                float avgSustHalf = AverageRange(sustain, current.TimeMs + 25.0, current.TimeMs + beatMs * 0.5, frameDurationMs);
                bool next1IsTailOrBg = next1Vocal <= curVocal * 1.20f && next1.Strength <= current.Strength * 1.15f;
                if (avgSustHalf >= 0.18f && next1IsTailOrBg)
                {
                    sliderDurationMs = beatMs * 0.5;
                    repeats = 1;
                    skipFollowing = 1;
                    return true;
                }
            }
        }

        // Option B (Easy): 1.0-beat slider absorbing a weaker 1.0-beat background hit when next2 is >= 1.5 beats away
        if (difficulty == DifficultyPreset.Easy && dt1 >= beatMs * 0.88 && dt1 <= beatMs * 1.12)
        {
            double afterNext1Time = index + 2 < merged.Count ? merged[index + 2].TimeMs : System.Math.Max(next1.TimeMs, durationMs - 60.0);
            double spanToNext2 = afterNext1Time - current.TimeMs;
            if (spanToNext2 >= beatMs + minPostGap)
            {
                float avgSust = AverageRange(sustain, current.TimeMs + 35.0, current.TimeMs + beatMs - 20.0, frameDurationMs);
                if (avgSust >= 0.24f && next1Vocal <= curVocal * 1.15f)
                {
                    sliderDurationMs = beatMs;
                    repeats = 1;
                    skipFollowing = 1;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryBuildSliderTiming(
        DifficultyPreset difficulty,
        double startMs,
        double gapToNextMs,
        double beatMs,
        double frameDurationMs,
        float[] sustain,
        float[] combinedPerc,
        float maxPerc,
        int consecutiveSliders,
        int index,
        out double durationMs,
        out int repeats)
    {
        durationMs = 0.0;
        repeats = 1;

        double minPostGapMs = difficulty switch
        {
            DifficultyPreset.Easy => System.Math.Max(beatMs * 0.45, 175.0),
            DifficultyPreset.Normal => System.Math.Max(beatMs * 0.30, 115.0),
            DifficultyPreset.Hard => System.Math.Max(beatMs * 0.22, 85.0),
            _ => 115.0
        };

        double minTotalSpanMs = difficulty == DifficultyPreset.Easy ? beatMs : beatMs * 0.5;
        if (gapToNextMs < minTotalSpanMs + minPostGapMs)
            return false;

        if (consecutiveSliders >= (difficulty == DifficultyPreset.Easy ? 3 : 4))
            return false;

        double evalEndMs = startMs + System.Math.Min(minTotalSpanMs, gapToNextMs - minPostGapMs);
        float avgSustain = AverageRange(sustain, startMs + 25.0, evalEndMs, frameDurationMs);
        float bodyPerc = AverageRange(combinedPerc, startMs + 50.0, evalEndMs - 30.0, frameDurationMs);

        float sustainThreshold = difficulty switch
        {
            DifficultyPreset.Easy => 0.22f,
            DifficultyPreset.Normal => 0.18f,
            DifficultyPreset.Hard => 0.16f,
            _ => 0.18f
        };

        if (avgSustain < sustainThreshold)
            return false;

        float bodyPercCap = System.Math.Max(0.14f, 0.45f * maxPerc);
        if (bodyPerc > bodyPercCap && avgSustain < 0.36f)
            return false;

        double maxAvailableDur = gapToNextMs - minPostGapMs;

        switch (difficulty)
        {
            case DifficultyPreset.Easy:
                repeats = 1;
                durationMs = maxAvailableDur >= beatMs * 1.5 && avgSustain >= 0.42f
                    ? beatMs * 1.5
                    : beatMs;
                return durationMs <= maxAvailableDur + 1e-6;

            case DifficultyPreset.Normal:
                if (maxAvailableDur >= beatMs * 1.0)
                {
                    if ((index % 5) == 0 && avgSustain >= 0.38f)
                    {
                        repeats = 2;
                        durationMs = beatMs; // 2 spans of 0.5 beat
                    }
                    else
                    {
                        repeats = 1;
                        durationMs = beatMs;
                    }
                }
                else
                {
                    repeats = 1;
                    durationMs = beatMs * 0.5;
                }
                return durationMs <= maxAvailableDur + 1e-6;

            case DifficultyPreset.Hard:
                if (maxAvailableDur >= beatMs * 1.5 && avgSustain >= 0.36f && (index % 2) == 0)
                {
                    repeats = 3;
                    durationMs = beatMs * 1.5; // 3 spans of 0.5 beat
                }
                else if (maxAvailableDur >= beatMs * 1.0 && avgSustain >= 0.28f)
                {
                    repeats = (index % 2) == 0 ? 2 : 1; // 2 spans of 0.5 beat reverse or 1 beat sweep
                    durationMs = beatMs;
                }
                else if (maxAvailableDur >= beatMs * 0.5)
                {
                    if ((index % 3) == 0 && beatMs * 0.25 >= 95.0)
                    {
                        repeats = 2; // 2 spans of 0.25 beat bouncing at 1/2 beat
                        durationMs = beatMs * 0.5;
                    }
                    else
                    {
                        repeats = 1;
                        durationMs = beatMs * 0.5;
                    }
                }
                else
                {
                    return false;
                }
                return durationMs <= maxAvailableDur + 1e-6;

            default:
                return false;
        }
    }

    private static HitSoundFlags MapHitSound(
        DifficultyPreset difficulty,
        DominantBand band,
        float energy01,
        bool isPhraseStart,
        bool isChorusJump)
    {
        if (difficulty == DifficultyPreset.Easy)
        {
            return (isPhraseStart && energy01 >= 0.62f) || isChorusJump
                ? HitSoundFlags.Normal | HitSoundFlags.Finish
                : HitSoundFlags.Normal;
        }

        if (isChorusJump || (isPhraseStart && energy01 >= 0.72f))
            return HitSoundFlags.Normal | HitSoundFlags.Finish;

        return band switch
        {
            DominantBand.Snare => HitSoundFlags.Normal | HitSoundFlags.Clap,
            DominantBand.MelodyOrHigh => HitSoundFlags.Normal | HitSoundFlags.Whistle,
            _ => HitSoundFlags.Normal
        };
    }

    private static DominantBand ClassifyBand(float kick, float snare, float high, float melody)
    {
        float melodyOrHigh = System.Math.Max(high, melody);
        if (snare > kick * 1.05f && snare >= melodyOrHigh)
            return DominantBand.Snare;
        if (melodyOrHigh > kick * 1.05f && melodyOrHigh > snare)
            return DominantBand.MelodyOrHigh;
        return DominantBand.Kick;
    }

    private static float ComputeBandGain(float[] band, float bandMax, float referenceMax)
    {
        float activityFloor = System.Math.Max(0.025f, 0.06f * referenceMax);
        if (bandMax < activityFloor)
            return 0f;

        float p95 = PercentilePositive(band, 0.95f);
        float denom = System.Math.Max(p95, 0.08f);
        return System.Math.Clamp(1.0f / denom, 0.25f, 3.0f);
    }

    private static float PercentilePositive(float[] values, float quantile)
    {
        var positives = new List<float>();
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] > 1e-4f)
                positives.Add(values[i]);
        }

        if (positives.Count == 0)
            return 0f;

        positives.Sort();
        int idx = System.Math.Clamp((int)System.Math.Floor(quantile * (positives.Count - 1)), 0, positives.Count - 1);
        return positives[idx];
    }

    private static float AverageRange(float[] values, double startMs, double endMs, double frameDurationMs)
    {
        if (values.Length == 0 || endMs <= startMs)
            return 0f;

        int f0 = System.Math.Clamp((int)System.Math.Round(startMs / frameDurationMs), 0, values.Length - 1);
        int f1 = System.Math.Clamp((int)System.Math.Round(endMs / frameDurationMs), f0, values.Length - 1);
        double sum = 0.0;
        for (int f = f0; f <= f1; f++)
            sum += values[f];
        return (float)(sum / (f1 - f0 + 1));
    }

    private static float MaxNeighborhood(float[] values, int center, int radius)
    {
        int lo = System.Math.Max(0, center - radius);
        int hi = System.Math.Min(values.Length - 1, center + radius);
        float max = 0f;
        for (int i = lo; i <= hi; i++)
        {
            if (values[i] > max)
                max = values[i];
        }
        return max;
    }

    private static float[] SanitizeArray(float[]? source, int length, float fallback)
    {
        float[] copy = new float[length];
        if (source is null)
        {
            if (fallback != 0f)
                Array.Fill(copy, fallback);
            return copy;
        }

        int copyLen = System.Math.Min(source.Length, length);
        for (int i = 0; i < copyLen; i++)
        {
            float v = source[i];
            copy[i] = float.IsFinite(v) ? v : fallback;
        }

        if (copyLen < length && fallback != 0f)
        {
            for (int i = copyLen; i < length; i++)
                copy[i] = fallback;
        }

        return copy;
    }

    private static float MaxValue(float[] values)
    {
        float max = 0f;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] > max)
                max = values[i];
        }
        return max;
    }

    private enum DominantBand
    {
        Kick,
        Snare,
        MelodyOrHigh
    }

    private readonly record struct CandidatePeak(double TimeMs, int Frame, float Strength);
    private readonly record struct SnappedPeak(
        double TimeMs,
        int Frame,
        float Strength,
        float Priority,
        DominantBand Band,
        bool IsQuarterStep,
        bool IsOffGrid,
        bool IsStreamStep = false);
    private readonly record struct SpinnerCandidate(double StartTimeMs, double EndTimeMs, float Energy01);
}
