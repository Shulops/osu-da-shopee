using OsuDaShopee.Core.Beatmaps;

namespace OsuDaShopee.Core.Generator;

public sealed class TempoAnalysisResult
{
    public List<TimingPoint> TimingPoints { get; init; } = new();
    public double PrimaryBpm { get; init; }
    public double MinBpm { get; init; }
    public double MaxBpm { get; init; }
    public List<double> BeatTimesMs { get; init; } = new();
}

public sealed class TempoDetector
{
    private const double MinBpmCandidate = 70.0;
    private const double MaxBpmCandidate = 200.0;
    private const double CoarseBpmStep = 0.25;
    private const double FineBpmRange = 1.0;
    private const double FineBpmStep = 0.02;
    private const double PriorCenterBpm = 128.0;
    private const double PriorSigma = 0.35;
    private const double FallbackBpm = 120.0;
    private const double FallbackBeatLengthMs = 500.0;
    private const float MinNoveltyThreshold = 1e-5f;
    private const double MinTrackDurationMs = 2000.0;
    private const double WindowDurationMs = 10000.0;
    private const double WindowHopMs = 5000.0;
    private const double MinSegmentDurationMs = 6000.0;
    private const double TempoShiftRelativeThreshold = 0.025;
    private const double MaxSteadyPhaseDriftMs = 15.0;
    private const double OffsetStepMs = 2.0;
    private const double EllisTransitionAlpha = 45.0;

    public TempoAnalysisResult Detect(SpectralFeatures features)
    {
        ArgumentNullException.ThrowIfNull(features);

        float[] rawNovelty = features.CombinedPercussiveNovelty;
        int frameCount = System.Math.Min(features.FrameCount, rawNovelty?.Length ?? 0);
        double frameDurationMs = features.FrameDurationMs;
        double durationMs = features.DurationMs;

        if (frameCount < 2
            || !double.IsFinite(durationMs)
            || durationMs < MinTrackDurationMs
            || frameDurationMs <= 0.0
            || !double.IsFinite(frameDurationMs))
            return CreateFallbackResult(double.IsFinite(durationMs) ? durationMs : 0.0);

        float maxNovelty = 0f;
        for (int i = 0; i < frameCount; i++)
        {
            float v = rawNovelty![i];
            if (float.IsFinite(v) && v > maxNovelty)
                maxNovelty = v;
        }

        if (maxNovelty < MinNoveltyThreshold)
            return CreateFallbackResult(durationMs);

        float[] normNovelty = NormalizeNovelty(rawNovelty!, frameCount, frameDurationMs, out float maxNorm);
        if (maxNorm < 1e-6f)
            return CreateFallbackResult(durationMs);

        float[] smoothNovelty = SmoothLight(normNovelty);

        // Require at least 3 distinct onset peaks across the track to avoid fitting noise/single clicks.
        List<OnsetPeak> allPeaks = ExtractOnsetPeaks(normNovelty, 0, frameCount, frameDurationMs, minSpacingMs: 100.0, minRelativeHeight: 0.08f);
        if (allPeaks.Count < 3)
            return CreateFallbackResult(durationMs);

        // Global tempo estimation + sub-0.01 BPM refinement
        double globalCoarseBpm = EstimateCoarseBpm(smoothNovelty, 0, frameCount, frameDurationMs);
        double globalBpm = RefineBpm(normNovelty, 0, frameCount, frameDurationMs, globalCoarseBpm);
        double globalPeriodMs = 60000.0 / globalBpm;
        double globalOffsetMs = AlignOffset(normNovelty, 0.0, durationMs, globalPeriodMs, frameDurationMs);

        // Windowed scan for variable BPM / tempo changes
        List<TempoWindow> windows = ScanWindows(smoothNovelty, normNovelty, frameCount, frameDurationMs, durationMs, globalBpm);
        List<TempoSegment> candidateSegments = DetectSustainedSegments(windows, smoothNovelty, normNovelty, frameCount, frameDurationMs, durationMs);

        bool hasExplicitShift = candidateSegments.Count >= 2;
        double[] localPeriodFrames = BuildLocalPeriodCurve(windows, candidateSegments, frameCount, frameDurationMs, globalBpm, hasExplicitShift);

        List<TrackedBeat> dpBeats = RunEllisDp(normNovelty, localPeriodFrames, frameDurationMs);

        if (!hasExplicitShift && durationMs >= 2.0 * MinSegmentDurationMs)
        {
            var (medianDriftMs, p90DriftMs) = MeasurePhaseDriftAgainstGrid(dpBeats, globalOffsetMs, globalPeriodMs);
            if (medianDriftMs >= MaxSteadyPhaseDriftMs || p90DriftMs >= MaxSteadyPhaseDriftMs)
            {
                candidateSegments = BuildDriftSegments(windows, durationMs, globalBpm);
                if (candidateSegments.Count >= 2)
                {
                    localPeriodFrames = BuildLocalPeriodCurve(windows, candidateSegments, frameCount, frameDurationMs, globalBpm, useSegments: true);
                    dpBeats = RunEllisDp(normNovelty, localPeriodFrames, frameDurationMs);
                }
            }
        }

        if (candidateSegments.Count <= 1)
        {
            var singleTp = new TimingPoint(globalOffsetMs, globalPeriodMs);
            List<double> beatTimes = ExtractBeatTimesList(dpBeats, durationMs);
            return new TempoAnalysisResult
            {
                TimingPoints = new List<TimingPoint> { singleTp },
                PrimaryBpm = singleTp.Bpm,
                MinBpm = singleTp.Bpm,
                MaxBpm = singleTp.Bpm,
                BeatTimesMs = beatTimes
            };
        }

        // Refine each segment independently and compute section-aligned TimingPoints
        List<TimingPoint> timingPoints = BuildSegmentedTimingPoints(candidateSegments, smoothNovelty, normNovelty, frameCount, frameDurationMs, durationMs);
        if (timingPoints.Count == 1)
        {
            TimingPoint tp = timingPoints[0];
            List<double> beatTimes = ExtractBeatTimesList(dpBeats, durationMs);
            return new TempoAnalysisResult
            {
                TimingPoints = timingPoints,
                PrimaryBpm = tp.Bpm,
                MinBpm = tp.Bpm,
                MaxBpm = tp.Bpm,
                BeatTimesMs = beatTimes
            };
        }

        // Re-run Ellis DP with piecewise refined segment tempos for accurate BeatTimesMs
        double[] segmentPeriods = BuildSegmentPeriodCurve(timingPoints, frameCount, frameDurationMs);
        dpBeats = RunEllisDp(normNovelty, segmentPeriods, frameDurationMs);

        double primaryBpm = SelectPrimaryBpm(timingPoints, durationMs);
        double minBpm = timingPoints.Min(tp => tp.Bpm);
        double maxBpm = timingPoints.Max(tp => tp.Bpm);

        return new TempoAnalysisResult
        {
            TimingPoints = timingPoints,
            PrimaryBpm = primaryBpm,
            MinBpm = minBpm,
            MaxBpm = maxBpm,
            BeatTimesMs = ExtractBeatTimesList(dpBeats, durationMs)
        };
    }

    private static TempoAnalysisResult CreateFallbackResult(double durationMs)
    {
        var tp = new TimingPoint(0.0, FallbackBeatLengthMs);
        var beats = new List<double>();
        double limit = System.Math.Max(0.0, durationMs);
        for (double t = 0.0; t < limit; t += FallbackBeatLengthMs)
        {
            beats.Add(t);
        }

        return new TempoAnalysisResult
        {
            TimingPoints = new List<TimingPoint> { tp },
            PrimaryBpm = FallbackBpm,
            MinBpm = FallbackBpm,
            MaxBpm = FallbackBpm,
            BeatTimesMs = beats
        };
    }

    private static float[] NormalizeNovelty(float[] raw, int frameCount, double frameDurationMs, out float maxOut)
    {
        int halfWin = System.Math.Max(4, (int)System.Math.Round(220.0 / frameDurationMs));
        double[] prefix = new double[frameCount + 1];
        for (int i = 0; i < frameCount; i++)
        {
            float v = float.IsFinite(raw[i]) && raw[i] > 0f ? raw[i] : 0f;
            prefix[i + 1] = prefix[i] + v;
        }

        float[] normalized = new float[frameCount];
        maxOut = 0f;
        for (int i = 0; i < frameCount; i++)
        {
            int lo = System.Math.Max(0, i - halfWin);
            int hi = System.Math.Min(frameCount - 1, i + halfWin);
            float localMean = (float)((prefix[hi + 1] - prefix[lo]) / (hi - lo + 1));
            float rawVal = float.IsFinite(raw[i]) ? raw[i] : 0f;
            float rectified = MathF.Max(0f, rawVal - localMean);
            normalized[i] = rectified;
            if (rectified > maxOut)
                maxOut = rectified;
        }

        if (maxOut >= 1e-6f)
        {
            float inv = 1f / maxOut;
            for (int i = 0; i < frameCount; i++)
            {
                normalized[i] *= inv;
            }
        }

        return normalized;
    }

    private static float[] SmoothLight(float[] values)
    {
        int n = values.Length;
        float[] smoothed = new float[n];
        for (int i = 0; i < n; i++)
        {
            float prev = i > 0 ? values[i - 1] : 0f;
            float next = i + 1 < n ? values[i + 1] : 0f;
            smoothed[i] = 0.25f * prev + 0.5f * values[i] + 0.25f * next;
        }
        return smoothed;
    }

    private static double EstimateCoarseBpm(float[] smoothNovelty, int startFrame, int endFrame, double frameDurationMs)
    {
        int len = endFrame - startFrame;
        if (len < 16)
            return FallbackBpm;

        int maxLag = System.Math.Min(len - 2, (int)System.Math.Ceiling(4.0 * (60000.0 / MinBpmCandidate) / frameDurationMs) + 2);
        if (maxLag < 4)
            return FallbackBpm;

        double[] acf = new double[maxLag + 1];
        for (int lag = 1; lag <= maxLag; lag++)
        {
            double sum = 0.0;
            int count = len - lag;
            for (int i = 0; i < count; i++)
            {
                sum += smoothNovelty[startFrame + i] * smoothNovelty[startFrame + i + lag];
            }
            acf[lag] = count > 0 ? sum / count : 0.0;
        }

        double bestBpm = FallbackBpm;
        double bestScore = double.NegativeInfinity;

        for (double bpm = MinBpmCandidate; bpm <= MaxBpmCandidate + 1e-9; bpm += CoarseBpmStep)
        {
            double periodFrames = (60000.0 / bpm) / frameDurationMs;
            double comb = 0.0;
            double weightSum = 0.0;

            for (int m = 1; m <= 4; m++)
            {
                double lag = m * periodFrames;
                if (lag > maxLag)
                    break;

                double w = 1.0 / (1 << (m - 1)); // 1.0, 0.5, 0.25, 0.125
                comb += w * LerpArray(acf, lag);
                weightSum += w;
            }

            if (weightSum <= 0.0)
                continue;

            comb /= weightSum;
            double z = System.Math.Log(bpm / PriorCenterBpm) / PriorSigma;
            double prior = System.Math.Exp(-0.5 * z * z);
            double score = comb * prior;

            if (score > bestScore)
            {
                bestScore = score;
                bestBpm = bpm;
            }
        }

        return bestScore > 0.0 ? bestBpm : FallbackBpm;
    }

    private static double RefineBpm(float[] normNovelty, int startFrame, int endFrame, double frameDurationMs, double coarseBpm)
    {
        double coarsePeriodMs = 60000.0 / coarseBpm;
        List<OnsetPeak> peaks = ExtractOnsetPeaks(
            normNovelty,
            startFrame,
            endFrame,
            frameDurationMs,
            minSpacingMs: 0.55 * coarsePeriodMs,
            minRelativeHeight: 0.12f);

        if (peaks.Count < 4)
            return coarseBpm;

        // 1. Fine grid search (+/- 1.0 BPM in 0.02 BPM steps) via circular phase lock
        double minSearch = System.Math.Max(MinBpmCandidate, coarseBpm - FineBpmRange);
        double maxSearch = System.Math.Min(MaxBpmCandidate, coarseBpm + FineBpmRange);

        double bestFineBpm = coarseBpm;
        double bestFinePhase = 0.0;
        double bestFineScore = double.NegativeInfinity;

        for (double bpm = minSearch; bpm <= maxSearch + 1e-9; bpm += FineBpmStep)
        {
            double period = 60000.0 / bpm;
            double sumCos = 0.0;
            double sumSin = 0.0;

            foreach (OnsetPeak peak in peaks)
            {
                double angle = 2.0 * System.Math.PI * peak.TimeMs / period;
                sumCos += peak.Strength * System.Math.Cos(angle);
                sumSin += peak.Strength * System.Math.Sin(angle);
            }

            double phase = WrapPhase(System.Math.Atan2(sumSin, sumCos) * period / (2.0 * System.Math.PI), period);
            double score = ScorePhaseAlignmentOnPeaks(peaks, phase, period, sigmaMs: 14.0);

            if (score > bestFineScore)
            {
                bestFineScore = score;
                bestFineBpm = bpm;
                bestFinePhase = phase;
            }
        }

        // 2. Phase-slope weighted linear regression on matched strong peaks (2 passes)
        double regPeriod = 60000.0 / bestFineBpm;
        double regPhase = bestFinePhase;

        for (int iter = 0; iter < 2; iter++)
        {
            double toleranceMs = System.Math.Min(35.0, 0.18 * regPeriod);
            double sumW = 0.0;
            double sumWk = 0.0;
            double sumWt = 0.0;
            int minK = int.MaxValue;
            int maxK = int.MinValue;
            int inlierCount = 0;

            foreach (OnsetPeak peak in peaks)
            {
                double kReal = (peak.TimeMs - regPhase) / regPeriod;
                int k = (int)System.Math.Round(kReal);
                double err = (peak.TimeMs - regPhase) - k * regPeriod;
                if (System.Math.Abs(err) <= toleranceMs)
                {
                    double w = peak.Strength;
                    sumW += w;
                    sumWk += w * k;
                    sumWt += w * peak.TimeMs;
                    if (k < minK) minK = k;
                    if (k > maxK) maxK = k;
                    inlierCount++;
                }
            }

            if (inlierCount < 4 || maxK - minK < 2 || sumW <= 1e-9)
                break;

            double meanK = sumWk / sumW;
            double meanT = sumWt / sumW;
            double num = 0.0;
            double den = 0.0;

            foreach (OnsetPeak peak in peaks)
            {
                double kReal = (peak.TimeMs - regPhase) / regPeriod;
                int k = (int)System.Math.Round(kReal);
                double err = (peak.TimeMs - regPhase) - k * regPeriod;
                if (System.Math.Abs(err) <= toleranceMs)
                {
                    double dk = k - meanK;
                    double dt = peak.TimeMs - meanT;
                    num += peak.Strength * dk * dt;
                    den += peak.Strength * dk * dk;
                }
            }

            if (den <= 1e-9 || num <= 1e-9)
                break;

            double slopePeriod = num / den;
            double candidateBpm = 60000.0 / slopePeriod;
            if (double.IsFinite(candidateBpm)
                && candidateBpm >= MinBpmCandidate
                && candidateBpm <= MaxBpmCandidate
                && System.Math.Abs(candidateBpm - coarseBpm) <= 1.5)
            {
                regPeriod = slopePeriod;
                regPhase = WrapPhase(meanT - slopePeriod * meanK, regPeriod);
            }
        }

        double refinedBpm = 60000.0 / regPeriod;
        return double.IsFinite(refinedBpm) ? System.Math.Clamp(refinedBpm, MinBpmCandidate, MaxBpmCandidate) : bestFineBpm;
    }

    private static double ScorePhaseAlignmentOnPeaks(List<OnsetPeak> peaks, double phase, double period, double sigmaMs)
    {
        double invTwoSigma2 = 0.5 / (sigmaMs * sigmaMs);
        double total = 0.0;
        foreach (OnsetPeak peak in peaks)
        {
            double k = System.Math.Round((peak.TimeMs - phase) / period);
            double err = peak.TimeMs - (phase + k * period);
            total += peak.Strength * System.Math.Exp(-(err * err) * invTwoSigma2);
        }
        return total;
    }

    private static List<OnsetPeak> ExtractOnsetPeaks(
        float[] normNovelty,
        int startFrame,
        int endFrame,
        double frameDurationMs,
        double minSpacingMs,
        float minRelativeHeight)
    {
        float localMax = 0f;
        for (int t = startFrame; t < endFrame; t++)
        {
            if (normNovelty[t] > localMax)
                localMax = normNovelty[t];
        }

        if (localMax < 1e-5f)
            return new List<OnsetPeak>();

        float threshold = localMax * minRelativeHeight;
        var rawCandidates = new List<OnsetPeak>();

        for (int t = System.Math.Max(1, startFrame); t < System.Math.Min(normNovelty.Length - 1, endFrame); t++)
        {
            float v = normNovelty[t];
            if (v > threshold && v >= normNovelty[t - 1] && v >= normNovelty[t + 1])
            {
                double denom = normNovelty[t - 1] - 2.0 * v + normNovelty[t + 1];
                double delta = System.Math.Abs(denom) > 1e-7 ? 0.5 * (normNovelty[t - 1] - normNovelty[t + 1]) / denom : 0.0;
                delta = System.Math.Clamp(delta, -0.5, 0.5);
                rawCandidates.Add(new OnsetPeak((t + delta) * frameDurationMs, v));
            }
        }

        // Greedy selection by descending strength to respect minimum inter-peak spacing without losing strong beats
        var ordered = rawCandidates.OrderByDescending(p => p.Strength).ToList();
        var selected = new List<OnsetPeak>();

        foreach (OnsetPeak candidate in ordered)
        {
            bool tooClose = false;
            foreach (OnsetPeak existing in selected)
            {
                if (System.Math.Abs(candidate.TimeMs - existing.TimeMs) < minSpacingMs)
                {
                    tooClose = true;
                    break;
                }
            }

            if (!tooClose)
                selected.Add(candidate);
        }

        selected.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        return selected;
    }

    private static List<TempoWindow> ScanWindows(
        float[] smoothNovelty,
        float[] normNovelty,
        int frameCount,
        double frameDurationMs,
        double durationMs,
        double fallbackBpm)
    {
        var windows = new List<TempoWindow>();
        if (durationMs < 2.0 * MinSegmentDurationMs)
        {
            windows.Add(new TempoWindow(0.0, durationMs, durationMs * 0.5, fallbackBpm, true));
            return windows;
        }

        double lastActiveBpm = fallbackBpm;
        double? firstActiveBpm = null;
        for (double startMs = 0.0; startMs < durationMs - MinSegmentDurationMs + 1.0; startMs += WindowHopMs)
        {
            double endMs = System.Math.Min(durationMs, startMs + WindowDurationMs);
            if (endMs - startMs < MinSegmentDurationMs && windows.Count > 0)
                break;

            int startFrame = System.Math.Clamp((int)System.Math.Round(startMs / frameDurationMs), 0, frameCount - 1);
            int endFrame = System.Math.Clamp((int)System.Math.Round(endMs / frameDurationMs), startFrame + 1, frameCount);

            float maxWin = 0f;
            for (int t = startFrame; t < endFrame; t++)
            {
                if (normNovelty[t] > maxWin)
                    maxWin = normNovelty[t];
            }

            List<OnsetPeak> winPeaks = ExtractOnsetPeaks(normNovelty, startFrame, endFrame, frameDurationMs, 100.0, 0.12f);
            bool active = maxWin >= 0.12f && winPeaks.Count >= 4;
            double bpm = active
                ? RefineBpm(normNovelty, startFrame, endFrame, frameDurationMs, EstimateCoarseBpm(smoothNovelty, startFrame, endFrame, frameDurationMs))
                : lastActiveBpm;

            if (active)
            {
                lastActiveBpm = bpm;
                firstActiveBpm ??= bpm;
            }

            windows.Add(new TempoWindow(startMs, endMs, 0.5 * (startMs + endMs), bpm, active));

            if (endMs >= durationMs)
                break;
        }

        if (firstActiveBpm.HasValue)
        {
            for (int i = 0; i < windows.Count && !windows[i].IsActive; i++)
            {
                windows[i] = windows[i] with { Bpm = firstActiveBpm.Value };
            }
        }

        return windows;
    }

    private static List<TempoSegment> DetectSustainedSegments(
        List<TempoWindow> windows,
        float[] smoothNovelty,
        float[] normNovelty,
        int frameCount,
        double frameDurationMs,
        double durationMs)
    {
        int firstActiveIdx = windows.FindIndex(w => w.IsActive);
        if (firstActiveIdx < 0)
            return new List<TempoSegment> { new(0.0, durationMs, FallbackBpm) };

        double initialBpm = windows[firstActiveIdx].Bpm;
        if (windows.Count - firstActiveIdx < 3)
            return new List<TempoSegment> { new(0.0, durationMs, initialBpm) };

        var changeWindows = new List<(int PrevIdx, int NextIdx, double NextBpm)>();
        double currentAnchorBpm = initialBpm;
        int currentStartWindow = firstActiveIdx;

        for (int i = firstActiveIdx + 1; i < windows.Count; i++)
        {
            if (!windows[i].IsActive)
                continue;

            double relDiff = System.Math.Abs(windows[i].Bpm - currentAnchorBpm) / System.Math.Min(windows[i].Bpm, currentAnchorBpm);
            if (relDiff <= TempoShiftRelativeThreshold)
                continue;

            // Check whether this shifted tempo (within 2.5%) sustains over >= 6s starting at window i
            double targetBpm = windows[i].Bpm;
            double sustainedEndMs = windows[i].EndMs;
            int lastMatchingIdx = i;

            for (int j = i + 1; j < windows.Count; j++)
            {
                if (!windows[j].IsActive)
                {
                    sustainedEndMs = windows[j].EndMs;
                    continue;
                }

                double jDiff = System.Math.Abs(windows[j].Bpm - targetBpm) / System.Math.Min(windows[j].Bpm, targetBpm);
                if (jDiff <= TempoShiftRelativeThreshold)
                {
                    sustainedEndMs = windows[j].EndMs;
                    lastMatchingIdx = j;
                }
                else
                {
                    break;
                }
            }

            // Require >= 2 matching windows (unless at the very tail of the track) to avoid isolated straddle windows
            if (lastMatchingIdx == i && i + 1 < windows.Count)
                continue;

            bool holdsLongEnough = (lastMatchingIdx > i) || (sustainedEndMs - windows[i].StartMs >= MinSegmentDurationMs);
            if (!holdsLongEnough)
                continue;

            // Only emit transition if previous segment already covers enough duration
            if (windows[i].CenterMs - windows[currentStartWindow].StartMs < MinSegmentDurationMs)
                continue;

            // Find the cleanest matching anchor window on the new tempo (avoid mixed boundary window if i+1 is cleaner)
            int prevCleanIdx = System.Math.Max(currentStartWindow, i - 1);
            int nextCleanIdx = (lastMatchingIdx > i && System.Math.Abs(windows[i].Bpm - windows[i + 1].Bpm) > 1.0)
                ? i + 1
                : i;

            changeWindows.Add((prevCleanIdx, nextCleanIdx, windows[nextCleanIdx].Bpm));
            currentAnchorBpm = windows[nextCleanIdx].Bpm;
            currentStartWindow = nextCleanIdx;
            i = nextCleanIdx;
        }

        // Reserve at least MinSegmentDurationMs for each resulting segment so splits remain strictly feasible
        while (changeWindows.Count > 0 && (changeWindows.Count + 1) * MinSegmentDurationMs > durationMs)
        {
            changeWindows.RemoveAt(changeWindows.Count - 1);
        }

        if (changeWindows.Count == 0)
            return new List<TempoSegment> { new(0.0, durationMs, initialBpm) };

        var segments = new List<TempoSegment>(changeWindows.Count + 1);
        double segStart = 0.0;
        double currentSegBpm = initialBpm;

        for (int idx = 0; idx < changeWindows.Count; idx++)
        {
            var ch = changeWindows[idx];
            int remainingAfterSplit = changeWindows.Count - idx;
            double minAllowedSplitMs = segStart + MinSegmentDurationMs;
            double maxAllowedSplitMs = durationMs - remainingAfterSplit * MinSegmentDurationMs;

            if (minAllowedSplitMs > maxAllowedSplitMs)
                break;

            double searchStartMs = System.Math.Max(minAllowedSplitMs, windows[ch.PrevIdx].StartMs);
            double searchEndMs = System.Math.Min(maxAllowedSplitMs, windows[ch.NextIdx].EndMs);
            double splitMs = searchEndMs > searchStartMs
                ? FindSharpChangePointMs(smoothNovelty, frameCount, frameDurationMs, searchStartMs, searchEndMs, currentSegBpm, ch.NextBpm)
                : 0.5 * (windows[ch.PrevIdx].CenterMs + windows[ch.NextIdx].CenterMs);

            splitMs = System.Math.Clamp(splitMs, minAllowedSplitMs, maxAllowedSplitMs);
            segments.Add(new TempoSegment(segStart, splitMs, currentSegBpm));
            segStart = splitMs;
            currentSegBpm = ch.NextBpm;
        }

        segments.Add(new TempoSegment(segStart, durationMs, currentSegBpm));
        return segments;
    }

    private static double FindSharpChangePointMs(
        float[] smoothNovelty,
        int frameCount,
        double frameDurationMs,
        double searchStartMs,
        double searchEndMs,
        double bpmA,
        double bpmB)
    {
        double lagA = (60000.0 / bpmA) / frameDurationMs;
        double lagB = (60000.0 / bpmB) / frameDurationMs;

        int stepFrames = System.Math.Max(1, (int)System.Math.Round(250.0 / frameDurationMs));
        int evalHalfWin = System.Math.Max(10, (int)System.Math.Round(1500.0 / frameDurationMs));

        int startF = System.Math.Clamp((int)System.Math.Round(searchStartMs / frameDurationMs), 0, frameCount - 1);
        int endF = System.Math.Clamp((int)System.Math.Round(searchEndMs / frameDurationMs), startF, frameCount - 1);

        var gridFrames = new List<int>();
        var diffScores = new List<double>();

        for (int f = startF; f <= endF; f += stepFrames)
        {
            double corrA = LocalPeriodicityCorrelation(smoothNovelty, frameCount, f, evalHalfWin, lagA);
            double corrB = LocalPeriodicityCorrelation(smoothNovelty, frameCount, f, evalHalfWin, lagB);
            gridFrames.Add(f);
            diffScores.Add(corrA - corrB);
        }

        if (gridFrames.Count == 0)
            return 0.5 * (searchStartMs + searchEndMs);

        // Prefix sum of (corrA - corrB): split k maximizes sum_{i < k}(corrA - corrB) - sum_{i >= k}(corrA - corrB)
        double totalDiff = diffScores.Sum();
        double prefix = 0.0;
        double bestObj = double.NegativeInfinity;
        int bestIdx = gridFrames.Count / 2;

        for (int k = 0; k < gridFrames.Count; k++)
        {
            double obj = 2.0 * prefix - totalDiff;
            if (obj > bestObj)
            {
                bestObj = obj;
                bestIdx = k;
            }
            prefix += diffScores[k];
        }

        return gridFrames[bestIdx] * frameDurationMs;
    }

    private static double LocalPeriodicityCorrelation(
        float[] smoothNovelty,
        int frameCount,
        int centerFrame,
        int halfWin,
        double lagFrames)
    {
        int lo = System.Math.Max(0, centerFrame - halfWin);
        int hi = System.Math.Min(frameCount - 1, centerFrame + halfWin);

        double num = 0.0;
        double energy = 0.0;
        for (int t = lo; t <= hi; t++)
        {
            float v = smoothNovelty[t];
            energy += (double)v * v;
            double tNext = t + lagFrames;
            double tPrev = t - lagFrames;
            double neighbor = 0.0;
            int count = 0;
            if (tNext >= 0.0 && tNext <= frameCount - 1)
            {
                neighbor += LerpFloatArray(smoothNovelty, tNext);
                count++;
            }
            if (tPrev >= 0.0 && tPrev <= frameCount - 1)
            {
                neighbor += LerpFloatArray(smoothNovelty, tPrev);
                count++;
            }
            if (count > 0)
                num += v * (neighbor / count);
        }

        return energy > 1e-8 ? num / energy : 0.0;
    }

    private static List<TempoSegment> BuildDriftSegments(List<TempoWindow> windows, double durationMs, double fallbackBpm)
    {
        int firstActiveIdx = windows.FindIndex(w => w.IsActive);
        if (firstActiveIdx < 0 || windows.Count - firstActiveIdx < 2)
            return new List<TempoSegment> { new(0.0, durationMs, firstActiveIdx >= 0 ? windows[firstActiveIdx].Bpm : fallbackBpm) };

        var segments = new List<TempoSegment>();
        double segStart = 0.0;
        double anchorBpm = windows[firstActiveIdx].Bpm;

        for (int i = firstActiveIdx + 1; i < windows.Count; i++)
        {
            if (!windows[i].IsActive)
                continue;

            double relDiff = System.Math.Abs(windows[i].Bpm - anchorBpm) / System.Math.Min(windows[i].Bpm, anchorBpm);
            if (relDiff > 0.015 && windows[i].CenterMs - segStart >= MinSegmentDurationMs && durationMs - windows[i].CenterMs >= MinSegmentDurationMs)
            {
                segments.Add(new TempoSegment(segStart, windows[i].CenterMs, anchorBpm));
                segStart = windows[i].CenterMs;
                anchorBpm = windows[i].Bpm;
            }
        }

        segments.Add(new TempoSegment(segStart, durationMs, anchorBpm));
        return segments;
    }

    private static List<TimingPoint> BuildSegmentedTimingPoints(
        List<TempoSegment> segments,
        float[] smoothNovelty,
        float[] normNovelty,
        int frameCount,
        double frameDurationMs,
        double durationMs)
    {
        var points = new List<TimingPoint>(segments.Count);

        for (int s = 0; s < segments.Count; s++)
        {
            TempoSegment seg = segments[s];
            int startFrame = System.Math.Clamp((int)System.Math.Round(seg.StartMs / frameDurationMs), 0, frameCount - 1);
            int endFrame = System.Math.Clamp((int)System.Math.Round(seg.EndMs / frameDurationMs), startFrame + 1, frameCount);

            double coarseBpm = EstimateCoarseBpm(smoothNovelty, startFrame, endFrame, frameDurationMs);
            double refinedBpm = RefineBpm(normNovelty, startFrame, endFrame, frameDurationMs, coarseBpm);
            double periodMs = 60000.0 / refinedBpm;

            double localOffset = AlignOffset(normNovelty, seg.StartMs, seg.EndMs, periodMs, frameDurationMs);
            double tpStartMs;
            if (s == 0)
            {
                tpStartMs = localOffset;
            }
            else
            {
                double minAllowed = System.Math.Max(seg.StartMs - 0.25 * periodMs, points[^1].StartTimeMs + 1.0);
                double k = System.Math.Ceiling((minAllowed - localOffset) / periodMs);
                tpStartMs = localOffset + System.Math.Max(0.0, k) * periodMs;
                if (tpStartMs >= durationMs)
                    tpStartMs = System.Math.Max(points[^1].StartTimeMs + 1.0, seg.StartMs);
            }

            points.Add(new TimingPoint(tpStartMs, periodMs));
        }

        return points;
    }

    private static double AlignOffset(
        float[] novelty,
        double segStartMs,
        double segEndMs,
        double beatPeriodMs,
        double frameDurationMs)
    {
        double bestOffset = 0.0;
        double bestScore = double.NegativeInfinity;

        for (double offset = 0.0; offset < beatPeriodMs; offset += OffsetStepMs)
        {
            double kStart = System.Math.Ceiling((segStartMs - offset) / beatPeriodMs);
            double tStart = offset + System.Math.Max(0.0, kStart) * beatPeriodMs;

            double sumMain = 0.0;
            int countMain = 0;
            double sumHalf = 0.0;
            int countHalf = 0;

            for (double t = tStart; t < segEndMs; t += beatPeriodMs)
            {
                sumMain += LerpNoveltyAtMs(novelty, t, frameDurationMs);
                countMain++;

                double tHalf = t + 0.5 * beatPeriodMs;
                if (tHalf < segEndMs)
                {
                    sumHalf += LerpNoveltyAtMs(novelty, tHalf, frameDurationMs);
                    countHalf++;
                }
            }

            if (countMain == 0)
                continue;

            double score = (sumMain / countMain) + (countHalf > 0 ? 0.45 * (sumHalf / countHalf) : 0.0);
            if (score > bestScore)
            {
                bestScore = score;
                bestOffset = offset;
            }
        }

        return bestOffset;
    }

    private static double[] BuildLocalPeriodCurve(
        List<TempoWindow> windows,
        List<TempoSegment> segments,
        int frameCount,
        double frameDurationMs,
        double globalBpm,
        bool useSegments)
    {
        double[] periods = new double[frameCount];
        if (useSegments && segments.Count >= 2)
        {
            for (int t = 0; t < frameCount; t++)
            {
                double ms = t * frameDurationMs;
                double bpm = segments[^1].Bpm;
                foreach (TempoSegment seg in segments)
                {
                    if (ms >= seg.StartMs && ms < seg.EndMs)
                    {
                        bpm = seg.Bpm;
                        break;
                    }
                }
                periods[t] = (60000.0 / bpm) / frameDurationMs;
            }
            return periods;
        }

        if (windows.Count <= 1)
        {
            double p = (60000.0 / globalBpm) / frameDurationMs;
            Array.Fill(periods, p);
            return periods;
        }

        for (int t = 0; t < frameCount; t++)
        {
            double ms = t * frameDurationMs;
            double bpm = InterpolateWindowBpm(windows, ms);
            periods[t] = (60000.0 / bpm) / frameDurationMs;
        }

        return periods;
    }

    private static double[] BuildSegmentPeriodCurve(List<TimingPoint> timingPoints, int frameCount, double frameDurationMs)
    {
        double[] periods = new double[frameCount];
        int tpIdx = 0;
        for (int t = 0; t < frameCount; t++)
        {
            double ms = t * frameDurationMs;
            while (tpIdx + 1 < timingPoints.Count && ms >= timingPoints[tpIdx + 1].StartTimeMs)
            {
                tpIdx++;
            }
            periods[t] = timingPoints[tpIdx].BeatLengthMs / frameDurationMs;
        }
        return periods;
    }

    private static double InterpolateWindowBpm(List<TempoWindow> windows, double timeMs)
    {
        if (timeMs <= windows[0].CenterMs)
            return windows[0].Bpm;
        if (timeMs >= windows[^1].CenterMs)
            return windows[^1].Bpm;

        for (int i = 1; i < windows.Count; i++)
        {
            if (timeMs <= windows[i].CenterMs)
            {
                double span = windows[i].CenterMs - windows[i - 1].CenterMs;
                if (span <= 1e-6)
                    return windows[i].Bpm;

                double alpha = (timeMs - windows[i - 1].CenterMs) / span;
                return windows[i - 1].Bpm + alpha * (windows[i].Bpm - windows[i - 1].Bpm);
            }
        }

        return windows[^1].Bpm;
    }

    private static List<TrackedBeat> RunEllisDp(float[] normNovelty, double[] localPeriodFrames, double frameDurationMs)
    {
        int n = normNovelty.Length;
        if (n == 0)
            return new List<TrackedBeat>();

        double[] cumScore = new double[n];
        int[] prev = new int[n];
        Array.Fill(prev, -1);

        for (int t = 0; t < n; t++)
        {
            double p = System.Math.Max(4.0, localPeriodFrames[t]);
            int minPrev = System.Math.Max(0, t - (int)System.Math.Ceiling(2.0 * p));
            int maxPrev = t - System.Math.Max(1, (int)System.Math.Floor(0.5 * p));

            double bestPrevScore = t < (int)System.Math.Ceiling(1.5 * p) ? 0.0 : double.NegativeInfinity;
            int bestPrevIdx = -1;

            for (int pred = minPrev; pred <= maxPrev; pred++)
            {
                int dt = t - pred;
                double logRatio = System.Math.Log(dt / p);
                double candidateScore = cumScore[pred] - EllisTransitionAlpha * logRatio * logRatio;
                if (candidateScore > bestPrevScore)
                {
                    bestPrevScore = candidateScore;
                    bestPrevIdx = pred;
                }
            }

            if (double.IsNegativeInfinity(bestPrevScore))
            {
                bestPrevScore = 0.0;
                bestPrevIdx = -1;
            }

            cumScore[t] = normNovelty[t] + bestPrevScore;
            prev[t] = bestPrevIdx;
        }

        double lastPeriod = System.Math.Max(4.0, localPeriodFrames[^1]);
        int tailStart = System.Math.Max(0, n - (int)System.Math.Ceiling(2.0 * lastPeriod));
        int bestEnd = n - 1;
        double bestEndScore = double.NegativeInfinity;
        for (int t = tailStart; t < n; t++)
        {
            if (cumScore[t] > bestEndScore)
            {
                bestEndScore = cumScore[t];
                bestEnd = t;
            }
        }

        var beats = new List<TrackedBeat>();
        int cur = bestEnd;
        while (cur >= 0)
        {
            float strength = normNovelty[cur];
            double refinedFrame = cur;
            if (cur > 0 && cur < n - 1 && strength > 0.05f)
            {
                double denom = normNovelty[cur - 1] - 2.0 * strength + normNovelty[cur + 1];
                if (System.Math.Abs(denom) > 1e-7)
                {
                    double delta = 0.5 * (normNovelty[cur - 1] - normNovelty[cur + 1]) / denom;
                    refinedFrame += System.Math.Clamp(delta, -0.5, 0.5);
                }
            }

            beats.Add(new TrackedBeat(refinedFrame * frameDurationMs, strength));
            cur = prev[cur];
        }

        beats.Reverse();
        return beats;
    }

    private static (double MedianDriftMs, double P90DriftMs) MeasurePhaseDriftAgainstGrid(
        List<TrackedBeat> beats,
        double gridStartMs,
        double periodMs)
    {
        var activeErrors = new List<double>();
        foreach (TrackedBeat beat in beats)
        {
            if (beat.Strength < 0.1f)
                continue;

            double diff = beat.TimeMs - gridStartMs;
            double k = System.Math.Round(diff / periodMs);
            double err = System.Math.Abs(diff - k * periodMs);
            activeErrors.Add(err);
        }

        if (activeErrors.Count < 4)
            return (0.0, 0.0);

        activeErrors.Sort();
        double median = activeErrors[activeErrors.Count / 2];
        int p90Idx = System.Math.Clamp((int)System.Math.Floor(0.90 * (activeErrors.Count - 1)), 0, activeErrors.Count - 1);
        double p90 = activeErrors[p90Idx];
        return (median, p90);
    }

    private static double SelectPrimaryBpm(List<TimingPoint> timingPoints, double durationMs)
    {
        double bestBpm = timingPoints[0].Bpm;
        double longestSpan = -1.0;

        for (int i = 0; i < timingPoints.Count; i++)
        {
            double start = i == 0 ? 0.0 : timingPoints[i].StartTimeMs;
            double end = i + 1 < timingPoints.Count ? timingPoints[i + 1].StartTimeMs : durationMs;
            double span = end - start;
            if (span > longestSpan)
            {
                longestSpan = span;
                bestBpm = timingPoints[i].Bpm;
            }
        }

        return bestBpm;
    }

    private static List<double> ExtractBeatTimesList(List<TrackedBeat> beats, double durationMs)
    {
        var list = new List<double>(beats.Count);
        double prev = -1.0;
        foreach (TrackedBeat b in beats)
        {
            double t = System.Math.Clamp(b.TimeMs, 0.0, durationMs);
            if (t > prev)
            {
                list.Add(t);
                prev = t;
            }
        }
        return list;
    }

    private static double WrapPhase(double phase, double period)
    {
        double mod = phase % period;
        return mod < 0.0 ? mod + period : mod;
    }

    private static double LerpArray(double[] values, double index)
    {
        int lo = (int)System.Math.Floor(index);
        if (lo < 0) return values[0];
        if (lo >= values.Length - 1) return values[^1];
        double frac = index - lo;
        return values[lo] + frac * (values[lo + 1] - values[lo]);
    }

    private static double LerpFloatArray(float[] values, double index)
    {
        int lo = (int)System.Math.Floor(index);
        if (lo < 0) return values[0];
        if (lo >= values.Length - 1) return values[^1];
        double frac = index - lo;
        return values[lo] + frac * (values[lo + 1] - values[lo]);
    }

    private static double LerpNoveltyAtMs(float[] novelty, double timeMs, double frameDurationMs)
    {
        double idx = timeMs / frameDurationMs;
        if (idx < 0.0 || idx > novelty.Length - 1)
            return 0.0;
        return LerpFloatArray(novelty, idx);
    }

    private readonly record struct OnsetPeak(double TimeMs, float Strength);
    private readonly record struct TempoWindow(double StartMs, double EndMs, double CenterMs, double Bpm, bool IsActive);
    private readonly record struct TempoSegment(double StartMs, double EndMs, double Bpm);
    private readonly record struct TrackedBeat(double TimeMs, float Strength);
}
